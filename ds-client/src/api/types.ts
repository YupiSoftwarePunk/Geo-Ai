import type { ChatMessageResponse as GeneratedChatMessage, DocumentLinkResponse } from "./generated";

export type {
  ApiErrorResponse, ChatDetailResponse, ChatSummaryResponse,
  CreateChatRequest, RenameChatRequest, QueryRequest, QueryResponse, SendChatMessageRequest, ServiceInfoResponse,
} from "./generated";

// The merged backend provides fragment references. Older BE-02 responses can omit them.
export type DocumentFragmentReference = {
  chunkId: string;
  fragmentId: string | null;
  ordinal: number;
  page: number | null;
  section: string | null;
  contentHash: string;
  extractionKey: string | null;
  modifiedAtUtc: string | null;
  isTruncated: boolean;
};

export type DocumentSource = DocumentLinkResponse & { fragments?: DocumentFragmentReference[] };
export type ChatMessageResponse = Omit<GeneratedChatMessage, "documentLinks"> & { documentLinks: DocumentSource[] };

/** Query parameters; message IDs and history cursors must remain decimal strings. */
export interface GetMessagesParams {
  beforeMessageId?: string;
  limit?: number;
}

export interface ListChatsParams {
  offset?: number;
  limit?: number;
}
