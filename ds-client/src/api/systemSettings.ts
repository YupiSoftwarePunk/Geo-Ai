import { apiClient } from "./client";
import { freshRead } from "./collection";
import type { SaveSystemSettingsRequest, SystemSettingsResponse } from "./generated";

const path = "/api/admin/settings";
export const settingLimits = {
  maxFileSizeBytes: "9223372036854775807",
  modelTimeoutSeconds: "2147483",
  maxConcurrentJobs: "2147483647",
} satisfies Record<keyof SystemSettingsResponse, string>;

export type SettingField = keyof typeof settingLimits;
export type SettingsValues = Record<SettingField, string>;

export function normalizeSetting(field: SettingField, input: string) {
  const text = input.trim();
  if (text === "") return "";
  if (!/^\d+$/.test(text)) return undefined;
  const digits = text.replace(/^0+/, "");
  const max = settingLimits[field];
  if (!digits || digits.length > max.length || (digits.length === max.length && digits > max)) return undefined;
  return digits;
}

export async function readSystemSettings(signal: AbortSignal): Promise<SettingsValues | null> {
  const { data, status } = await apiClient.get<unknown>(path, {
    ...freshRead, signal,
    // Preserve the integer from the wire before JavaScript's number rounding can change a file limit.
    parseReviver: (key, value: unknown, context) => {
      const source = context?.source;
      return key === "maxFileSizeBytes" && typeof value === "number" && !Number.isSafeInteger(value)
        && source && /^\d{1,19}$/.test(source) ? BigInt(source) : value;
    },
  });
  if (status !== 200 || !data || typeof data !== "object" || Array.isArray(data)) return null;
  const fields = data as Record<SettingField, unknown>;
  const readField = (field: SettingField) => {
    const value = fields[field];
    if (value === null) return "";
    if (typeof value === "bigint" || (typeof value === "number" && Number.isSafeInteger(value))) {
      return normalizeSetting(field, String(value));
    }
  };
  const maxFileSizeBytes = readField("maxFileSizeBytes");
  const modelTimeoutSeconds = readField("modelTimeoutSeconds");
  const maxConcurrentJobs = readField("maxConcurrentJobs");
  if (maxFileSizeBytes === undefined || modelTimeoutSeconds === undefined || maxConcurrentJobs === undefined) return null;
  return { maxFileSizeBytes, modelTimeoutSeconds, maxConcurrentJobs };
}

export async function saveSystemSettings(values: SettingsValues, signal: AbortSignal) {
  const payload: SaveSystemSettingsRequest = {
    maxFileSizeBytes: values.maxFileSizeBytes || null,
    modelTimeoutSeconds: values.modelTimeoutSeconds ? Number(values.modelTimeoutSeconds) : null,
    maxConcurrentJobs: values.maxConcurrentJobs ? Number(values.maxConcurrentJobs) : null,
  };
  const { status } = await apiClient.put(path, payload, { signal });
  if (status !== 200) throw new Error("Unexpected settings save response");
}
