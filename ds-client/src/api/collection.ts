import { apiClient } from "./client";

export const freshRead = { adapter: "fetch", fetchOptions: { cache: "no-store" as const } };

export async function collection<T>(path: string, signal: AbortSignal): Promise<T[]> {
  const items: T[] = [];
  let offset = 0;
  while (true) {
    const { data, headers } = await apiClient.get<T[]>(path, { ...freshRead, params: { offset }, signal });
    items.push(...data);
    if (String(headers["x-has-more"]).toLowerCase() !== "true") return items;
    const next = Number(headers["x-next-offset"]);
    if (!Number.isSafeInteger(next) || next <= offset) throw new Error("Invalid collection pagination");
    offset = next;
  }
}
