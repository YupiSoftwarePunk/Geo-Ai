import { apiClient } from "./client";
import { collection, freshRead } from "./collection";
import type {
  DocumentAdministrationResponse, KnowledgeSourceResponse, ProcessingJobResponse,
  RegisterDocumentRequest, RetryProcessingJobRequest, ServerDocumentFileResponse, SetDocumentEnabledRequest,
} from "./generated";

// The worker exposes stage in the current DTO. Older BE-02 snapshots omit it.
export type IndexingJob = ProcessingJobResponse & { stage?: "extracting" | "chunking" | "indexing" | null };

const root = "/api/admin/documents";
const documentPath = (id: string) => `${root}/${encodeURIComponent(id)}`;

export const documentAdministrationApi = {
  documents: (signal: AbortSignal) => collection<DocumentAdministrationResponse>(root, signal),
  files: (signal: AbortSignal) => collection<ServerDocumentFileResponse>("/api/admin/document-files", signal),
  sources: (signal: AbortSignal) => collection<KnowledgeSourceResponse>("/api/admin/knowledge-sources", signal),
  jobs: (signal: AbortSignal) => collection<IndexingJob>("/api/jobs", signal),
  async getJob(id: string, signal: AbortSignal) {
    return (await apiClient.get<IndexingJob>(`/api/jobs/${encodeURIComponent(id)}`, { ...freshRead, signal })).data;
  },
  async getDocument(id: string, signal: AbortSignal) {
    return (await apiClient.get<DocumentAdministrationResponse>(documentPath(id), { ...freshRead, signal })).data;
  },
  async register(request: RegisterDocumentRequest, signal: AbortSignal) {
    return (await apiClient.post<DocumentAdministrationResponse>(root, request, { signal })).data;
  },
  async setEnabled(id: string, request: SetDocumentEnabledRequest, signal: AbortSignal) {
    return (await apiClient.put<DocumentAdministrationResponse>(`${documentPath(id)}/enabled`, request, { signal })).data;
  },
  async refresh(id: string, knowledgeSourceId: string, signal: AbortSignal) {
    return (await apiClient.post<IndexingJob>(`${documentPath(id)}/refresh`, undefined, {
      params: { knowledgeSourceId }, signal,
    })).data;
  },
  async retry(request: RetryProcessingJobRequest, signal: AbortSignal) {
    return (await apiClient.post<IndexingJob>("/api/admin/jobs/retry", request, { signal })).data;
  },
  async removeIndex(id: string, signal: AbortSignal) {
    await apiClient.delete(`${documentPath(id)}/index`, { signal });
  },
};
