import { apiClient } from "./client";

export interface Account {
  id: string;
  username: string;
  role: "user" | "admin";
  createdAtUtc: string;
}

export interface CreateAccountRequest {
  username: string;
  password: string;
  role: Account["role"];
}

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
  async list(signal?: AbortSignal) {
    return (await apiClient.get<Account[]>("/api/users", { signal })).data;
  },
  async create(request: CreateAccountRequest) {
    return (await apiClient.post<Account>("/api/users", request)).data;
  },
  async delete(accountId: string) {
    await apiClient.delete(`/api/users/${encodeURIComponent(accountId)}`);
  },
};
