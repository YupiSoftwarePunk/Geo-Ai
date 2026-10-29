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

export const ChatPage = () => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [chatId, setChatId] = useState<string>();
  const [prompt, setPrompt] = useState("");
  const [useDocuments, setUseDocuments] = useState(false);
  const [contextTokens, setContextTokens] = useState(1000000);
  const [messageBeingSent, setMessageBeingSent] = useState(false);
  const [streamingReply, setStreamingReply] = useState("");
  const [sendingPrompt, setSendingPrompt] = useState("");
  const [loading, setLoading] = useState(true);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [hasOlderMessages, setHasOlderMessages] = useState(false);
  const [error, setError] = useState<string>();
  const [loadAttempt, setLoadAttempt] = useState(0);
  const sending = useRef(false);
  const sendController = useRef<AbortController | null>(null);
  const messageList = useRef<HTMLDivElement>(null);
  const lastMessageId = messages.at(-1)?.id;

  useEffect(() => () => sendController.current?.abort(), []);

  useEffect(() => {
    const controller = new AbortController();
    const loadChat = async () => {
      setLoading(true);
      setError(undefined);
      try {
        const chats = await chatsApi.list(controller.signal);
        const latestChat = chats[0];
        const history = latestChat
          ? await chatsApi.getMessages(
              latestChat.id,
              { limit: historyLimit },
              controller.signal,
            )
          : [];
        if (controller.signal.aborted) return;
        setChatId(latestChat?.id);
        setMessages(history);
        setHasOlderMessages(history.length === historyLimit);
      } catch (error) {
        if (!controller.signal.aborted) setError(apiErrorText(error));
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    };
    void loadChat();
    return () => controller.abort();
  }, [loadAttempt]);

  useLayoutEffect(() => {
    const list = messageList.current;
    if (list) list.scrollTop = list.scrollHeight;
  }, [lastMessageId, loading, messageBeingSent, streamingReply]);

  useLayoutEffect(() => {
    const list = messageList.current;
    if (!list) return;

    // Pages stay mounted while hidden, so history can arrive before chat has a height.
    let wasVisible = list.clientHeight > 0;
    const observer = new ResizeObserver(() => {
      const isVisible = list.clientHeight > 0;
      if (isVisible && !wasVisible) list.scrollTop = list.scrollHeight;
      wasVisible = isVisible;
    });
    observer.observe(list);
    return () => observer.disconnect();
  }, []);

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
      setError(apiErrorText(error));
    } finally {
      setLoadingOlder(false);
    }
  };

  const sendMessage = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const content = prompt.trim();
    if (!content || sending.current || loading || loadingOlder) return;
    sending.current = true;
    const controller = new AbortController();
    sendController.current = controller;
    setMessageBeingSent(true);
    setSendingPrompt(content);
    setStreamingReply("");
    setError(undefined);
    let activeChatId = chatId;
    let reply: ChatMessageResponse | undefined;
    let historyRefreshed = false;

    try {
      if (!activeChatId) {
        const chat = await chatsApi.create({}, controller.signal);
        activeChatId = chat.id;
        setChatId(chat.id);
      }
      reply = await chatsApi.sendMessage(
        activeChatId,
        { prompt: content, useDocuments, contextTokens },
        controller.signal,
        (delta) => setStreamingReply((current) => current + delta),
      );
      setPrompt("");
    } catch (error) {
      setError(apiErrorText(error));
    }

    // Failed generation can still save a user message and a failed assistant reply.
    try {
      if (activeChatId && !controller.signal.aborted) {
        const history = await chatsApi.getMessages(
          activeChatId,
          { limit: historyLimit },
          controller.signal,
        );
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
      // Keep a successful reply visible if refreshing history fails.
      if (reply) {
        const receivedReply = reply;
        setMessages((current) => [...current, receivedReply]);
      }
      setError(apiErrorText(error));
    } finally {
      sending.current = false;
      setMessageBeingSent(false);
      setSendingPrompt("");
      if (historyRefreshed || reply) setStreamingReply("");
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
        <span className="mode-badge">
          <BookOpen size={14} aria-hidden="true" />
          {useDocuments ? "Поиск в библиотеке" : "Свободный диалог"}
        </span>
      </header>
      <div
        ref={messageList}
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
        {messageBeingSent && (
          <Message
            source="user"
            content={sendingPrompt}
            usedDocuments={false}
            sources={[]}
            documentsSearched={0}
          />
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
              {streamingReply ? "Бот пишет ответ…" : "Бот готовит ответ…"}
            </p>
          </>
        )}
      </div>
      {error && (
        <ErrorState
          message={error}
          disabled={busy}
          onRetry={() => setLoadAttempt((attempt) => attempt + 1)}
        />
      )}
      <form onSubmit={sendMessage} className="chat-composer">
        <div className="flex flex-col p-2 flex-1 transition-all gap-1 w-full">
          <textarea
            aria-label="Сообщение"
            placeholder="О чём хотите узнать?"
            rows={2}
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
              className="send-button group"
            >
              {messageBeingSent ? (
                <Loader2 className="size-6 animate-spin" />
              ) : (
                <ArrowUp className="size-5" />
              )}
            </button>
          </div>
          <div className="context-control" hidden>
            <label htmlFor="context-tokens">Контекст</label>
            <output htmlFor="context-tokens">
              {contextTokens.toLocaleString("ru-RU")} токенов
            </output>
            <input
              id="context-tokens"
              type="range"
              min={1000}
              max={1000000}
              step={1000}
              value={contextTokens}
              onChange={(event) => setContextTokens(Number(event.target.value))}
              disabled={busy}
              aria-describedby="context-tokens-help"
              aria-valuetext={`${contextTokens.toLocaleString("ru-RU")} токенов`}
            />
            <p id="context-tokens-help" className="sr-only">
              История, документы и ответ. Больше контекст — больше памяти
              видеокарты.
            </p>
          </div>
        </div>
      </form>
      <p className="composer-note">
        Ответы ИИ могут быть неточными. Проверяйте важную информацию.
      </p>
    </section>
  );
};
