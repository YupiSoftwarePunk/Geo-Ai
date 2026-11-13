import { apiClient } from "./client";
import type { AgentChatResponse, AgentResponse, CreateAgentChatRequest, SendAgentMessageRequest } from "./generated";
import type { ChatMessageResponse, GetMessagesParams } from "./types";

const chatPath = (id: string) => `/api/agent-chats/${encodeURIComponent(id)}`;
const fresh = { adapter: "fetch", fetchOptions: { cache: "no-store" as const } };

export const agentsApi = {
  async list(signal: AbortSignal) {
    const agents = new Map<string, AgentResponse>();
    let offset = 0;
    while (true) {
      const { data, headers } = await apiClient.get<AgentResponse[]>("/api/agents", {
        ...fresh, params: { offset }, signal,
      });
      for (const agent of data) {
        if (agent.status === "active") agents.set(agent.id, agent);
        else agents.delete(agent.id);
      }
      if (String(headers["x-has-more"]).toLowerCase() !== "true") return [...agents.values()];
      const nextOffset = Number(headers["x-next-offset"]);
      if (!Number.isSafeInteger(nextOffset) || nextOffset <= offset) {
        throw new Error("Invalid agent catalog pagination");
      }
      offset = nextOffset;
    }
  },

  async createChat(request: CreateAgentChatRequest, signal: AbortSignal) {
    return (await apiClient.post<AgentChatResponse>("/api/agent-chats", request, { signal })).data;
  },

  async getAgent(id: string, signal: AbortSignal) {
    return (await apiClient.get<AgentResponse>(`/api/agents/${encodeURIComponent(id)}`, { ...fresh, signal })).data;
  },

  async getChat(id: string, signal: AbortSignal) {
    return (await apiClient.get<AgentChatResponse>(chatPath(id), { ...fresh, signal })).data;
  },

  async getMessages(id: string, params: GetMessagesParams, signal: AbortSignal) {
    return (await apiClient.get<ChatMessageResponse[]>(`${chatPath(id)}/messages`, { ...fresh, params, signal })).data;
  },

  async sendMessage(id: string, request: SendAgentMessageRequest, signal: AbortSignal) {
    return (await apiClient.post<ChatMessageResponse>(`${chatPath(id)}/messages`, request, { signal })).data;
  },
};
