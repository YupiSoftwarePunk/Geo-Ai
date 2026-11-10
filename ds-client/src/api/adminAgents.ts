import { apiClient } from "./client";
import type { AgentConfigurationResponse, AgentVersionResponse, SaveAgentRequest } from "./generated";

const root = "/api/admin/agents";
const agentPath = (id: string) => `${root}/${encodeURIComponent(id)}`;
const fresh = { adapter: "fetch", fetchOptions: { cache: "no-store" as const } };

async function collection<T>(path: string, signal: AbortSignal): Promise<T[]> {
  const items: T[] = [];
  let offset = 0;
  while (true) {
    const { data, headers } = await apiClient.get<T[]>(path, { ...fresh, params: { offset }, signal });
    items.push(...data);
    if (String(headers["x-has-more"]).toLowerCase() !== "true") return items;
    const next = Number(headers["x-next-offset"]);
    if (!Number.isSafeInteger(next) || next <= offset) throw new Error("Invalid agent administration pagination");
    offset = next;
  }
}

export const adminAgentsApi = {
  async save(id: string | undefined, request: SaveAgentRequest, signal: AbortSignal) {
    return (await apiClient.request<AgentConfigurationResponse>({
      url: id ? agentPath(id) : root, method: id ? "PUT" : "POST", data: request, signal,
    })).data;
  },
  list: (signal: AbortSignal) => collection<AgentConfigurationResponse>(root, signal),
  async get(id: string, signal: AbortSignal) {
    return (await apiClient.get<AgentConfigurationResponse>(agentPath(id), { ...fresh, signal })).data;
  },
  versions: (id: string, signal: AbortSignal) => collection<AgentVersionResponse>(`${agentPath(id)}/versions`, signal),
  async getVersion(id: string, versionId: string, signal: AbortSignal) {
    return (await apiClient.get<AgentVersionResponse>(`${agentPath(id)}/versions/${encodeURIComponent(versionId)}`, { ...fresh, signal })).data;
  },
};
