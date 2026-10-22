export interface CreateChatRequest {
  title?: string | null;
}

export interface SendChatMessageRequest {
  prompt: string;
  useDocuments?: boolean;
  /** Total context window (prompt, history, documents and output), 1024–4096 tokens. */
  contextTokens?: number;
}

export interface ChatDetailResponse {
  id: string;
  title: string;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface ChatSummaryResponse extends ChatDetailResponse {
  messageCount: number;
}

export interface ChatMessageResponse {
  id: number;
  role: "user" | "assistant";
  content: string;
  createdAtUtc: string;
  usedDocuments: boolean;
  documentsSearched: number;
  sources: string[];
  status: "pending" | "completed" | "failed";
  error: string | null;
}

export interface GetMessagesParams {
  beforeMessageId?: number;
  /** The backend defaults to 50 and clamps this to 1–100. */
  limit?: number;
}

export interface QueryRequest {
  prompt: string;
  useDocuments?: boolean;
}

export interface QueryResponse {
  answer: string;
  usedDocuments: boolean;
  documentsSearched: number;
  sources: string[];
}

export interface ServiceInfoResponse {
  service: string;
  endpoints: string[];
}

/** Backend errors may be a custom error body or ASP.NET ProblemDetails. */
export interface ApiErrorResponse {
  error?: string;
  supportedExtensions?: string[];
  title?: string;
  detail?: string;
  status?: number;
  errors?: Record<string, string[]>;
}
