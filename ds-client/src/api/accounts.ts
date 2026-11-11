import { apiClient } from "./client";
import { collection } from "./collection";
import type { ChatMessageResponse, ChatSummaryResponse, GetMessagesParams } from "./types";

import type { UserResponse, CreateUserRequest } from "./generated";

export type Account = UserResponse;
export type CreateAccountRequest = CreateUserRequest;

export const accountsApi = {
  async me(signal?: AbortSignal) {
    return (await apiClient.get<Account>("/api/auth/me", { signal })).data;
  },
  async login(username: string, password: string) {
    return (await apiClient.post<Account>("/api/auth/login", { username, password })).data;
  },
  async logout() {
    await apiClient.post("/api/auth/logout");
  },
  list: (signal?: AbortSignal, search?: string) => collection<Account>("/api/users", signal, { search: search || undefined }),
  async getChats(accountId: string, signal?: AbortSignal) {
    return (await apiClient.get<ChatSummaryResponse[]>(
      `/api/users/${encodeURIComponent(accountId)}/chats`, { signal },
    )).data;
  },
  async getChatMessages(accountId: string, chatId: string, params: GetMessagesParams = {}, signal?: AbortSignal) {
    return (await apiClient.get<ChatMessageResponse[]>(
      `/api/users/${encodeURIComponent(accountId)}/chats/${encodeURIComponent(chatId)}/messages`,
      { params, signal },
    )).data;
  },
  async create(request: CreateAccountRequest) {
    return (await apiClient.post<Account>("/api/users", request)).data;
  },
  async delete(accountId: string) {
    await apiClient.delete(`/api/users/${encodeURIComponent(accountId)}`);
  },
};
