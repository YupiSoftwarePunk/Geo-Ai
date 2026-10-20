import { apiClient } from "./client";
import type {
  ChatDetailResponse,
  ChatMessageResponse,
  ChatSummaryResponse,
  CreateChatRequest,
  GetMessagesParams,
  SendChatMessageRequest,
} from "./types";

const chatPath = (chatId: string) => `/api/chats/${encodeURIComponent(chatId)}`;

export const chatsApi = {
  async create(request: CreateChatRequest = {}, signal?: AbortSignal) {
    const { data } = await apiClient.post<ChatSummaryResponse>("/api/chats", request, { signal });
    return data;
  },

  async list(signal?: AbortSignal) {
    const { data } = await apiClient.get<ChatSummaryResponse[]>("/api/chats", { signal });
    return data;
  },

  async get(chatId: string, signal?: AbortSignal) {
    const { data } = await apiClient.get<ChatDetailResponse>(chatPath(chatId), { signal });
    return data;
  },

  async getMessages(chatId: string, params: GetMessagesParams = {}, signal?: AbortSignal) {
    const { data } = await apiClient.get<ChatMessageResponse[]>(`${chatPath(chatId)}/messages`, {
      params,
      signal,
    });
    return data;
  },

  /** Returns the assistant reply; the backend saves both messages. */
  async sendMessage(chatId: string, request: SendChatMessageRequest, signal?: AbortSignal) {
    const { data } = await apiClient.post<ChatMessageResponse>(
      `${chatPath(chatId)}/messages`, request, { signal },
    );
    return data;
  },

  async delete(chatId: string, signal?: AbortSignal): Promise<void> {
    await apiClient.delete(chatPath(chatId), { signal });
  },
};
