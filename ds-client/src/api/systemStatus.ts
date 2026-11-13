import { apiClient } from "./client";
import { freshRead } from "./collection";
import type { SystemStatusResponse } from "./generated";

export type ServiceHealth = "healthy" | "degraded" | "unhealthy" | "unknown";

function serviceHealth(value: unknown): ServiceHealth {
  return value === "healthy" || value === "degraded" || value === "unhealthy" ? value : "unknown";
}

function jobCount(value: unknown): number | null {
  return typeof value === "number" && Number.isSafeInteger(value) && value >= 0 ? value : null;
}

export async function readSystemStatus(signal: AbortSignal) {
  const { data, status } = await apiClient.get<unknown>("/api/admin/status", { ...freshRead, signal });
  if (status !== 200 || !data || typeof data !== "object" || Array.isArray(data)) return null;
  const fields = data as Partial<Record<keyof SystemStatusResponse, unknown>>;
  if (!["backend", "model", "postgres", "qdrant", "queuedJobs", "processingJobs"].some(key => Object.hasOwn(fields, key))) {
    return null;
  }
  return {
    backend: serviceHealth(fields.backend),
    model: serviceHealth(fields.model),
    postgres: serviceHealth(fields.postgres),
    qdrant: serviceHealth(fields.qdrant),
    queuedJobs: jobCount(fields.queuedJobs),
    processingJobs: jobCount(fields.processingJobs),
  };
}
