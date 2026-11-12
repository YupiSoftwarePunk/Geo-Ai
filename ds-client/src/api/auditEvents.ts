import { apiClient } from "./client";
import { freshRead } from "./collection";
import type { AuditEventResponse } from "./generated";

const uuid = /^[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12}$/i;
const timestamp = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$/;
const nonBlank = (value: unknown): value is string => typeof value === "string" && value.trim().length > 0;
const isUuid = (value: unknown) => typeof value === "string" && uuid.test(value);

function isAuditEvent(value: unknown): value is AuditEventResponse {
  if (!value || typeof value !== "object") return false;
  const event = value as Partial<AuditEventResponse>;
  return isUuid(event.id) && (event.actorUserId === null || isUuid(event.actorUserId))
    && nonBlank(event.action) && nonBlank(event.entityType) && nonBlank(event.entityId)
    && typeof event.occurredAtUtc === "string" && timestamp.test(event.occurredAtUtc)
    && Number.isFinite(Date.parse(event.occurredAtUtc))
    && (event.requestId === null || nonBlank(event.requestId));
}

function readIntegerHeader(value: unknown) {
  return typeof value === "string" && /^\d+$/.test(value) ? Number(value) : NaN;
}

export async function readAuditEventsPage(offset: number, signal: AbortSignal) {
  const { status, data, headers } = await apiClient.get<unknown>("/api/admin/audit-events", {
    ...freshRead, params: { offset }, signal,
  });
  const limit = readIntegerHeader(headers["x-page-limit"]);
  const hasMore = headers["x-has-more"];
  const nextHeader = headers["x-next-offset"];
  if (status !== 200 || !Array.isArray(data) || !data.every(isAuditEvent)
    || new Set(data.map(event => event.id)).size !== data.length
    || !Number.isSafeInteger(limit) || limit < 1 || data.length > limit) return null;

  if (hasMore === "false" && nextHeader === undefined) return { items: data, nextOffset: null };
  const nextOffset = readIntegerHeader(nextHeader);
  if (hasMore === "true" && data.length === limit && nextOffset === offset + data.length) {
    return { items: data, nextOffset };
  }
  return null;
}
