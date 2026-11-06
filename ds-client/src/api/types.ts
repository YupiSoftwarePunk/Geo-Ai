export type {
  ApiErrorResponse, ChatDetailResponse, ChatMessageResponse, ChatSummaryResponse,
  CreateChatRequest, RenameChatRequest, QueryRequest, QueryResponse, SendChatMessageRequest, ServiceInfoResponse,
} from "./generated";

/** Query parameters; message IDs and history cursors must remain decimal strings. */
export interface GetMessagesParams {
  beforeMessageId?: string;
  limit?: number;
}

export interface ListChatsParams {
  offset?: number;
  limit?: number;
}
