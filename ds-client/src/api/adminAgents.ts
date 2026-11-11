import { apiClient } from "./client";
import { collection, freshRead } from "./collection";
import type { AgentConfigurationResponse, AgentVersionResponse, SaveAgentRequest } from "./generated";

const root = "/api/admin/agents";
const agentPath = (id: string) => `${root}/${encodeURIComponent(id)}`;

export const adminAgentsApi = {
  async save(id: string | undefined, request: SaveAgentRequest, signal: AbortSignal) {
    return (await apiClient.request<AgentConfigurationResponse>({
      url: id ? agentPath(id) : root, method: id ? "PUT" : "POST", data: request, signal,
    })).data;
  },
  list: (signal: AbortSignal) => collection<AgentConfigurationResponse>(root, signal),
  async get(id: string, signal: AbortSignal) {
    return (await apiClient.get<AgentConfigurationResponse>(agentPath(id), { ...freshRead, signal })).data;
  },
  versions: (id: string, signal: AbortSignal) => collection<AgentVersionResponse>(`${agentPath(id)}/versions`, signal),
  async getVersion(id: string, versionId: string, signal: AbortSignal) {
    return (await apiClient.get<AgentVersionResponse>(`${agentPath(id)}/versions/${encodeURIComponent(versionId)}`, { ...freshRead, signal })).data;
  },
};
