import { FileSearchCornerIcon, Loader2, SendHorizonal } from "lucide-react";
import { isAxiosError } from "axios";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { chatsApi, type ApiErrorResponse, type ChatMessageResponse } from "../api";
import { SwitchButton } from "../components/SwitchButton";
import { Message } from "../components/Message";

const historyLimit = 50;

const errorText = (error: unknown) => {
  if (isAxiosError<ApiErrorResponse>(error)) {
    return error.response?.data?.error
      || error.response?.data?.detail
      || error.response?.data?.title
      || "Не удалось связаться с сервером. Попробуйте ещё раз.";
  }
  return "Не удалось выполнить запрос. Попробуйте ещё раз.";
};

export const ChatPage = () => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [chatId, setChatId] = useState<string>();
  const [prompt, setPrompt] = useState("");
  const [useDocuments, setUseDocuments] = useState(false);
  const [messageBeingSent, setMessageBeingSent] = useState(false);
  const [loading, setLoading] = useState(true);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [hasOlderMessages, setHasOlderMessages] = useState(false);
  const [error, setError] = useState<string>();
  const [loadAttempt, setLoadAttempt] = useState(0);
  const sending = useRef(false);
  const messageList = useRef<HTMLDivElement>(null);
  const lastMessageId = messages.at(-1)?.id;

  useEffect(() => {
    const controller = new AbortController();
    const loadChat = async () => {
      setLoading(true);
      setError(undefined);
      try {
        const chats = await chatsApi.list(controller.signal);
        const latestChat = chats[0];
        const history = latestChat
          ? await chatsApi.getMessages(latestChat.id, { limit: historyLimit }, controller.signal)
          : [];
        if (controller.signal.aborted) return;
        setChatId(latestChat?.id);
        setMessages(history);
        setHasOlderMessages(history.length === historyLimit);
      } catch (error) {
        if (!controller.signal.aborted) setError(errorText(error));
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    };
    void loadChat();
    return () => controller.abort();
  }, [loadAttempt]);

  useEffect(() => {
    const list = messageList.current;
    if (list) list.scrollTop = list.scrollHeight;
  }, [lastMessageId]);

  const loadOlderMessages = async () => {
    if (!chatId || !messages.length || loadingOlder) return;
    setLoadingOlder(true);
    setError(undefined);
    try {
      const older = await chatsApi.getMessages(chatId, {
        beforeMessageId: messages[0].id,
        limit: historyLimit,
      });
      setMessages((current) => [...older, ...current]);
      setHasOlderMessages(older.length === historyLimit);
    } catch (error) {
      setError(errorText(error));
    } finally {
      setLoadingOlder(false);
    }
  };

  const sendMessage = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const content = prompt.trim();
    if (!content || sending.current || loading || loadingOlder) return;
    sending.current = true;
    setMessageBeingSent(true);
    setError(undefined);
    let activeChatId = chatId;
    let reply: ChatMessageResponse | undefined;

    try {
      if (!activeChatId) {
        const chat = await chatsApi.create();
        activeChatId = chat.id;
        setChatId(chat.id);
      }
      reply = await chatsApi.sendMessage(activeChatId, { prompt: content, useDocuments });
      setPrompt("");
    } catch (error) {
      setError(errorText(error));
    }

    // Failed generation can still save a user message and a failed assistant reply.
    try {
      if (activeChatId) {
        const history = await chatsApi.getMessages(activeChatId, { limit: historyLimit });
        setMessages((current) => {
          const merged = new Map(current.map((message) => [message.id, message]));
          history.forEach((message) => merged.set(message.id, message));
          return [...merged.values()].sort((a, b) => a.id - b.id);
        });
        if (messages.length === 0) setHasOlderMessages(history.length === historyLimit);
      }
    } catch (error) {
      // Keep a successful reply visible if refreshing history fails.
      if (reply) {
        const receivedReply = reply;
        setMessages((current) => [...current, receivedReply]);
      }
      setError(errorText(error));
    } finally {
      sending.current = false;
      setMessageBeingSent(false);
    }
  };

  const busy = loading || loadingOlder || messageBeingSent;

  return (
    <div className="flex min-h-0 min-w-0 overflow-hidden page-text flex-col p-2 flex-1 gap-2 bg-(--terracotta-soft)">
      <div className="flex shrink-0 bg-(--panel-surface) px-2 shadow-md rounded-md">
        <h2 className="font-bold text-2xl">Чат с ботом</h2>
      </div>
      <div ref={messageList} aria-busy={loading || messageBeingSent} className="flex min-h-0 flex-col gap-3 overflow-x-hidden overflow-y-scroll p-3 shadow-md rounded-md bg-(--panel-surface) flex-1 [&>article]:shrink-0">
        {loading && <p role="status">Загрузка сообщений…</p>}
        {hasOlderMessages && (
          <button type="button" onClick={loadOlderMessages} disabled={busy} className="self-center text-sm underline disabled:opacity-50">
            {loadingOlder ? "Загрузка…" : "Загрузить предыдущие сообщения"}
          </button>
        )}
        {!loading && !error && messages.length === 0 && (
          <p className="text-sm">Отправьте сообщение, чтобы начать разговор.</p>
        )}
        {messages.map((message) => (
          <Message
            key={message.id}
            source={message.role === "assistant" ? "AI" : "user"}
            content={message.status === "failed"
              ? message.error || "Не удалось получить ответ."
              : message.status === "pending" ? "Ответ готовится…" : message.content}
            usedDocuments={message.role === "assistant" && message.usedDocuments}
            sources={message.sources}
            documentsSearched={message.documentsSearched}
          />
        ))}
        {messageBeingSent && <p role="status" className="text-sm">Бот готовит ответ…</p>}
      </div>
      {error && (
        <div role="alert" className="shrink-0 text-sm">
          {error}
          <button type="button" disabled={busy} onClick={() => setLoadAttempt((attempt) => attempt + 1)} className="ml-2 underline disabled:opacity-50">
            Обновить сообщения
          </button>
        </div>
      )}
      <form onSubmit={sendMessage} className="flex shrink-0 shadow-md rounded-md bg-(--panel-surface)">
        <div className="flex flex-col p-2 flex-1 transition-all gap-1 w-full">
          <textarea
            aria-label="Сообщение"
            rows={3}
            value={prompt}
            onChange={(event) => setPrompt(event.target.value)}
            disabled={busy}
            className="flex resize-none py-1 transition-all text-[15px] w-full pl-1 border border-(--input-border) rounded-md"
          />
          <div className="flex">
            <div className="flex flex-1">
              <SwitchButton
                disabled={busy}
                title="Использовать библиотеку"
                startState={false}
                onClick={setUseDocuments}
                icon={<FileSearchCornerIcon className="size-5 stroke-2" />}
              />
            </div>
            <button
              disabled={busy || !prompt.trim()}
              type="submit"
              aria-label="Отправить сообщение"
              className="button-contrast-active border self-start p-1 rounded-full border-(--input-border) transition-all enabled:active:bg-(--pan-surface) enabled:hover:bg-(--terracotta-soft) disabled:opacity-50 group"
            >
              {messageBeingSent
                ? <Loader2 className="size-6 animate-spin" />
                : <SendHorizonal className="size-6 group-active:text-(--white)" />}
            </button>
          </div>
        </div>
      </form>
    </div>
  );
};
