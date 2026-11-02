import {
  ArrowUp,
  ArrowUpRight,
  BookOpen,
  FileSearchCornerIcon,
  Loader2,
} from "lucide-react";
import {
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { chatsApi, apiErrorText, type ChatMessageResponse } from "../api";
import { SwitchButton } from "../components/SwitchButton";
import { Message } from "../components/Message";

import { ErrorState, LoadingState } from "../components/AsyncState";

const historyLimit = 50;
const generationTimeoutMs = 120_000;
const historyTimeoutMs = 15_000;

export const ChatPage = () => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [chatId, setChatId] = useState<string>();
  const selectedChatId = useRef<string | undefined>(undefined);
  const [prompt, setPrompt] = useState("");
  const [useDocuments, setUseDocuments] = useState(false);
  const [messageBeingSent, setMessageBeingSent] = useState(false);
  const [refreshingHistory, setRefreshingHistory] = useState(false);
  const [streamingReply, setStreamingReply] = useState("");
  const [sendingPrompt, setSendingPrompt] = useState("");
  const [unconfirmedReply, setUnconfirmedReply] = useState<ChatMessageResponse>();
  const [loading, setLoading] = useState(true);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [hasOlderMessages, setHasOlderMessages] = useState(false);
  const [error, setError] = useState<string>();
  const [loadAttempt, setLoadAttempt] = useState(0);
  const [needsRefresh, setNeedsRefresh] = useState(false);
  const lifetime = useRef(new AbortController());
  const followBottom = useRef(true);
  const prependPosition = useRef<{ height: number; top: number } | null>(null);
  const sending = useRef(false);
  const sendController = useRef<AbortController | null>(null);
  const messageList = useRef<HTMLDivElement>(null);
  const lastMessageId = messages.at(-1)?.id;

  useEffect(() => {
    lifetime.current = new AbortController();
    return () => {
      lifetime.current.abort();
      sendController.current?.abort();
    };
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(historyTimeoutMs)]);
    const loadChat = async () => {
      setLoading(true);
      setError(undefined);
      try {
        const chats = await chatsApi.list(signal);
        const currentChatId = selectedChatId.current;
        const latestChat = currentChatId ? { id: currentChatId } : chats[0];
        const history = latestChat
          ? await chatsApi.getMessages(
              latestChat.id,
              { limit: historyLimit },
              signal,
            )
          : [];
        if (controller.signal.aborted) return;
        setNeedsRefresh(false);
        setSendingPrompt("");
        setUnconfirmedReply(undefined);
        setChatId(latestChat?.id);
        selectedChatId.current = latestChat?.id;
        setMessages(history);
        setHasOlderMessages(history.length === historyLimit);
      } catch (error) {
        if (!controller.signal.aborted) {
          setNeedsRefresh(true);
          setError(apiErrorText(error));
        }
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    };
    void loadChat();
    return () => controller.abort();
  }, [loadAttempt]);

  useLayoutEffect(() => {
    const list = messageList.current;
    if (!list) return;
    if (prependPosition.current) {
      const { height, top } = prependPosition.current;
      list.scrollTop = top + list.scrollHeight - height;
      prependPosition.current = null;
    } else if (followBottom.current) list.scrollTop = list.scrollHeight;
  }, [messages, lastMessageId, loading, loadingOlder, messageBeingSent, streamingReply]);

  useLayoutEffect(() => {
    const list = messageList.current;
    if (!list) return;

    // Pages stay mounted while hidden, so history can arrive before chat has a height.
    let wasVisible = list.clientHeight > 0;
    const observer = new ResizeObserver(() => {
      const isVisible = list.clientHeight > 0;
      if (isVisible && !wasVisible && followBottom.current) list.scrollTop = list.scrollHeight;
      wasVisible = isVisible;
    });
    observer.observe(list);
    return () => observer.disconnect();
  }, []);

  const loadOlderMessages = async () => {
    if (!chatId || !messages.length || loadingOlder || sending.current) return;
    setLoadingOlder(true);
    setError(undefined);
    try {
      const older = await chatsApi.getMessages(chatId, {
        beforeMessageId: messages[0].id,
        limit: historyLimit,
      }, AbortSignal.any([lifetime.current.signal, AbortSignal.timeout(historyTimeoutMs)]));
      if (lifetime.current.signal.aborted) return;
      const list = messageList.current;
      if (list) prependPosition.current = { height: list.scrollHeight, top: list.scrollTop };
      setMessages((current) => [...older, ...current]);
      setHasOlderMessages(older.length === historyLimit);
    } catch (error) {
      setError(apiErrorText(error));
    } finally {
      setLoadingOlder(false);
    }
  };

  const sendMessage = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const content = prompt.trim();
    if (!content || sending.current || loading || loadingOlder || needsRefresh) return;
    sending.current = true;
    followBottom.current = true;
    const controller = new AbortController();
    sendController.current = controller;
    let timedOut = false;
    const timeout = window.setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, generationTimeoutMs);
    setMessageBeingSent(true);
    setSendingPrompt(content);
    setStreamingReply("");
    setUnconfirmedReply(undefined);
    setError(undefined);
    let activeChatId = chatId;
    let reply: ChatMessageResponse | undefined;

    try {
      if (!activeChatId) {
        const chat = await chatsApi.create({}, controller.signal);
        activeChatId = chat.id;
        if (lifetime.current.signal.aborted) return;
        setChatId(chat.id);
        selectedChatId.current = chat.id;
      }
      reply = await chatsApi.sendMessage(
        activeChatId,
        { prompt: content, useDocuments },
        controller.signal,
        (delta) => setStreamingReply((current) => current + delta),
      );
      if (lifetime.current.signal.aborted) return;
      setPrompt("");
    } catch (error) {
      if (lifetime.current.signal.aborted) return;
      setError(timedOut
        ? "Время ожидания ответа истекло. Проверьте историю перед повторной отправкой."
        : controller.signal.aborted
          ? "Запрос остановлен. Проверьте историю перед повторной отправкой."
          : apiErrorText(error));
    } finally {
      window.clearTimeout(timeout);
    }

    // Failed generation can still save a user message and a failed assistant reply.
    setRefreshingHistory(true);
    sendController.current = null;
    let historyRefreshed = false;
    try {
      if (activeChatId && !lifetime.current.signal.aborted) {
        const history = await chatsApi.getMessages(
          activeChatId,
          { limit: historyLimit },
          AbortSignal.any([lifetime.current.signal, AbortSignal.timeout(historyTimeoutMs)]),
        );
        if (lifetime.current.signal.aborted) return;
        historyRefreshed = true;
        setMessages((current) => {
          const merged = new Map(
            current.map((message) => [message.id, message]),
          );
          history.forEach((message) => merged.set(message.id, message));
          return [...merged.values()].sort((a, b) =>
            BigInt(a.id) < BigInt(b.id)
              ? -1
              : BigInt(a.id) > BigInt(b.id)
                ? 1
                : 0,
          );
        });
        if (messages.length === 0)
          setHasOlderMessages(history.length === historyLimit);
      }
    } catch (error) {
      if (lifetime.current.signal.aborted) return;
      setNeedsRefresh(true);
      // Keep a successful reply visible if refreshing history fails.
      if (reply) setUnconfirmedReply(reply);
      setError(`${apiErrorText(error)} Обновите историю кнопкой «Повторить» перед отправкой.`);
    } finally {
      sending.current = false;
      setMessageBeingSent(false);
      setRefreshingHistory(false);
      if (historyRefreshed || !activeChatId) setSendingPrompt("");
      setStreamingReply("");
      sendController.current = null;
    }
  };

  const busy = loading || loadingOlder || messageBeingSent;

  return (
    <section aria-labelledby="chat-title" className="chat-page page-text">
      <header className="workspace-header">
        <div>
          <span className="eyebrow">РАБОЧЕЕ ПРОСТРАНСТВО</span>
          <h2 id="chat-title">Ваш диалог</h2>
        </div>
        <button type="button" disabled={busy || needsRefresh}
          className="text-sm underline disabled:opacity-50"
          onClick={() => {
            setChatId(undefined);
            selectedChatId.current = undefined;
            setMessages([]);
            setPrompt("");
            setError(undefined);
            setHasOlderMessages(false);
            followBottom.current = true;
          }}>Новый диалог</button>
        <span className="mode-badge">
          <BookOpen size={14} aria-hidden="true" />
          {useDocuments ? "Поиск в библиотеке" : "Свободный диалог"}
        </span>
      </header>
      <div
        ref={messageList}
        onScroll={() => {
          const list = messageList.current;
          if (list) followBottom.current = list.scrollHeight - list.scrollTop - list.clientHeight < 64;
        }}
        aria-busy={loading || messageBeingSent}
        className="message-list"
      >
        {loading && <LoadingState>Загрузка сообщений…</LoadingState>}
        {hasOlderMessages && (
          <button
            type="button"
            onClick={loadOlderMessages}
            disabled={busy}
            className="self-center text-sm underline disabled:opacity-50"
          >
            {loadingOlder ? "Загрузка…" : "Загрузить предыдущие сообщения"}
          </button>
        )}
        {!loading && !error && !messageBeingSent && messages.length === 0 && (
          <div className="chat-welcome">
            <span className="eyebrow">МЕСТО ДЛЯ ХОРОШИХ ВОПРОСОВ</span>
            <h1>Что исследуем сегодня?</h1>
            <p>
              Разберитесь в сложном, найдите главное
              <br className="desktop-break" /> и посмотрите на ваши документы
              по-новому.
            </p>
            <div className="prompt-suggestions">
              {[
                [
                  "Найти главное",
                  "Помоги выделить ключевые идеи по интересующей меня теме.",
                ],
                [
                  "Объяснить проще",
                  "Помоги разобраться в сложной теме. С чего начать?",
                ],
                [
                  "Исследовать вопрос",
                  "Помоги рассмотреть мой вопрос с разных точек зрения.",
                ],
              ].map(([title, suggestion]) => (
                <button
                  key={title}
                  type="button"
                  disabled={busy}
                  onClick={() => setPrompt(suggestion)}
                >
                  <span>{title}</span>
                  <ArrowUpRight size={17} aria-hidden="true" />
                  <small>{suggestion}</small>
                </button>
              ))}
            </div>
          </div>
        )}
        {messages.map((message) => (
          <Message
            key={message.id}
            source={message.role === "assistant" ? "AI" : "user"}
            content={
              message.status === "failed"
                ? [
                    message.content,
                    message.error || "Не удалось получить ответ.",
                  ]
                    .filter(Boolean)
                    .join("\n\n")
                : message.status === "pending"
                  ? "Ответ готовится…"
                  : message.role === "assistant" && !message.content.trim()
                    ? "Модель вернула пустой ответ. Повторите запрос."
                    : message.content
            }
            usedDocuments={
              message.role === "assistant" && message.usedDocuments
            }
            sources={message.sources}
            documentsSearched={message.documentsSearched}
          />
        ))}
        {(messageBeingSent || (needsRefresh && sendingPrompt)) && (
          <Message
            source="user"
            content={sendingPrompt}
            usedDocuments={false}
            sources={[]}
            documentsSearched={0}
          />
        )}
        {unconfirmedReply && (
          <Message source="AI" content={unconfirmedReply.content}
            usedDocuments={unconfirmedReply.usedDocuments}
            sources={unconfirmedReply.sources}
            documentsSearched={unconfirmedReply.documentsSearched} />
        )}
        {streamingReply && (
          <Message
            source="AI"
            content={streamingReply}
            usedDocuments={false}
            sources={[]}
            documentsSearched={0}
            isStreaming={messageBeingSent}
          />
        )}
        {messageBeingSent && (
          <>
            <p role="status" className="stream-status text-sm">
              <Loader2 size={13} className="animate-spin" aria-hidden="true" />
              {refreshingHistory ? "Обновление истории…" : streamingReply ? "Бот пишет ответ…" : "Бот готовит ответ…"}
            </p>
          </>
        )}
      </div>
      {messageBeingSent && !refreshingHistory && <button type="button" className="self-center text-sm underline"
        onClick={() => sendController.current?.abort()}>Остановить запрос</button>}
      {error && (
        <ErrorState
          message={error}
          disabled={busy}
          onRetry={() => setLoadAttempt((attempt) => attempt + 1)}
        />
      )}
      {error && !needsRefresh && <p role="status" className="px-3 text-sm">
        Проверьте историю. Чтобы повторить запрос, отправьте сохранённый текст из поля ввода.
      </p>}
      <form onSubmit={sendMessage} className="chat-composer">
        <div className="flex flex-col p-2 flex-1 transition-all gap-1 w-full">
          <textarea
            aria-label="Сообщение"
            placeholder="О чём хотите узнать?"
            rows={2}
            value={prompt}
            onChange={(event) => setPrompt(event.target.value)}
            disabled={busy || needsRefresh}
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
              disabled={busy || needsRefresh || !prompt.trim()}
              type="submit"
              aria-label="Отправить сообщение"
              className="send-button group"
            >
              {messageBeingSent ? (
                <Loader2 className="size-6 animate-spin" />
              ) : (
                <ArrowUp className="size-5" />
              )}
            </button>
          </div>
        </div>
      </form>
      <p className="composer-note">
        Ответы ИИ могут быть неточными. Проверяйте важную информацию.
      </p>
    </section>
  );
};
