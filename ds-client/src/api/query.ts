import { apiClient } from "./client";
import type { QueryRequest, QueryResponse, ServiceInfoResponse } from "./types";

export const queryApi = {
  async query(request: QueryRequest, signal?: AbortSignal) {
    const { data } = await apiClient.post<QueryResponse>("/query", request, { signal });
    return data;
  },

  async getServiceInfo(signal?: AbortSignal) {
    const { data } = await apiClient.get<ServiceInfoResponse>("/", { signal });
    return data;
  },
};
