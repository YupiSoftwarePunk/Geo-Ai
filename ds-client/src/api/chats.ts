import { apiClient } from "./client";
import { AxiosError, isAxiosError } from "axios";
import type {
  ApiErrorResponse,
  ChatDetailResponse,
  ChatMessageResponse,
  ChatSummaryResponse,
  CreateChatRequest,
  GetMessagesParams,
  ListChatsParams,
  RenameChatRequest,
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

  async listPage(params: ListChatsParams = {}, signal?: AbortSignal) {
    const { data, headers } = await apiClient.get<ChatSummaryResponse[]>("/api/chats", { params, signal });
    const offset = params.offset ?? 0;
    const limit = Number(headers["x-page-limit"]) || params.limit || 20;
    const hasMore = headers["x-has-more"] === undefined
      ? data.length === limit : String(headers["x-has-more"]).toLowerCase() === "true";
    const next = Number(headers["x-next-offset"]);
    return {
      items: data,
      hasMore,
      nextOffset: Number.isSafeInteger(next) && next > offset ? next : offset + data.length,
    };
  },

  async get(chatId: string, signal?: AbortSignal) {
    const { data } = await apiClient.get<ChatDetailResponse>(chatPath(chatId), { signal });
    return data;
  },

  async rename(chatId: string, request: RenameChatRequest, signal?: AbortSignal) {
    const { data } = await apiClient.patch<ChatDetailResponse>(chatPath(chatId), request, { signal });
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
  async sendMessage(chatId: string, request: SendChatMessageRequest, signal?: AbortSignal,
    onDelta?: (content: string) => void) {
    if (onDelta) return streamMessage(chatId, request, onDelta, signal);
    const { data } = await apiClient.post<ChatMessageResponse>(
      `${chatPath(chatId)}/messages`, request, { signal },
    );
    return data;
  },

  async delete(chatId: string, signal?: AbortSignal): Promise<void> {
    await apiClient.delete(chatPath(chatId), { signal });
  },
};

type ChatStreamEvent =
  | { type: "delta"; content: string }
  | { type: "completed"; message: ChatMessageResponse }
  | { type: "error"; error: ApiErrorResponse };

async function streamMessage(chatId: string, request: SendChatMessageRequest,
  onDelta: (content: string) => void, signal?: AbortSignal): Promise<ChatMessageResponse> {
  // The shared client retains CSRF, cookies, request IDs and session expiry.
  let response;
  try {
    response = await apiClient.post<ReadableStream<Uint8Array>>(`${chatPath(chatId)}/messages`, request, {
      signal, adapter: "fetch", responseType: "stream", headers: { Accept: "application/x-ndjson" },
    });
  } catch (error) {
    if (isAxiosError(error) && error.response?.data instanceof ReadableStream) {
      const text = await new Response(error.response.data).text();
      try { error.response.data = JSON.parse(text); }
      catch { error.response.data = undefined; }
    }
    throw error;
  }
  const fail = (error: ApiErrorResponse | { title: string }) => new AxiosError(
    error.title, "ERR_BAD_RESPONSE", response.config, response.request, { ...response, data: error },
  );
  if (!String(response.headers["content-type"]).includes("application/x-ndjson")) {
    await response.data.cancel();
    throw fail({ title: "Сервер не поддерживает потоковый ответ. Обновите и перезапустите backend." });
  }
  const reader = response.data.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  let completed: ChatMessageResponse | undefined;
  const consume = (line: string) => {
    if (!line.trim()) return;
    const event = JSON.parse(line) as ChatStreamEvent;
    if (event.type === "delta" && typeof event.content === "string") onDelta(event.content);
    else if (event.type === "completed" && event.message?.status === "completed") {
      if (!event.message.content?.trim()) throw fail({ title: "Модель вернула пустой ответ. Повторите запрос." });
      completed = event.message;
    }
    else if (event.type === "error") throw fail(event.error);
    else throw fail({ title: "Сервер вернул некорректный фрагмент ответа." });
  };
  try {
    while (!completed) {
      const { done, value } = await reader.read();
      buffer += decoder.decode(value, { stream: !done });
      let newline;
      while (!completed && (newline = buffer.indexOf("\n")) !== -1) {
        const line = buffer.slice(0, newline);
        buffer = buffer.slice(newline + 1);
        consume(line);
      }
      if (done) {
        if (!completed && buffer.trim()) consume(buffer);
        break;
      }
    }
    if (!completed) throw fail({ title: "Соединение прервано до завершения ответа. Обновите историю перед повторной отправкой." });
    return completed;
  } catch (error) {
    if (isAxiosError(error) || signal?.aborted) throw error;
    throw fail({ title: "Не удалось прочитать поток ответа. Обновите историю перед повторной отправкой." });
  } finally {
    await reader.cancel().catch(() => {});
    reader.releaseLock();
  }
}
