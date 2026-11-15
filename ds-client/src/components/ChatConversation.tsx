import { ArrowUpRight, BookOpen, Loader2 } from "lucide-react";
import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { isAxiosError } from "axios";
import { chatsApi, apiErrorText, type ChatMessageResponse, type ChatSummaryResponse } from "../api";
import { agentsApi } from "../api/agents";
import type { AgentChatResponse } from "../api/generated";
import { ErrorState, LoadingState } from "./AsyncState";
import { ChatComposer } from "./ChatComposer";
import { ChatTranscript } from "./ChatTranscript";
import { Message } from "./Message";

const historyLimit = 50;
const generationTimeoutMs = 120_000;
const historyTimeoutMs = 15_000;
const historyUnavailable = (error: unknown) => isAxiosError(error) && [403, 404].includes(error.response?.status ?? 0);
const SamplingAnalysisPanel = lazy(async () => ({ default: (await import("./SamplingAnalysisPanel")).SamplingAnalysisPanel }));

export const ChatConversation = ({ initialChat, historyTitle, historyBusy = false, onActivity, onHistoryChanged }: {
  initialChat?: ChatSummaryResponse | AgentChatResponse | null;
  historyTitle?: { id: string; title: string };
  historyBusy?: boolean;
  onActivity?: (activity: { chatId: string | undefined; hasDraft: boolean; busy: boolean; unavailable: boolean }) => void;
  onHistoryChanged?: () => void;
}) => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [chatId, setChatId] = useState<string | undefined>(initialChat?.id);
  const selectedChatId = useRef<string | undefined>(initialChat?.id);
  const [chatTitle, setChatTitle] = useState(initialChat?.title ?? "");
  const [unavailable, setUnavailable] = useState(false);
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
  const [runningAnalysis, setRunningAnalysis] = useState(false);
  const [analysisMessageId, setAnalysisMessageId] = useState<string>();
  const lifetime = useRef(new AbortController());
  const followBottom = useRef(true);
  const scrollSnapshot = useRef({ top: 0, height: 0 });
  const prependPosition = useRef<{ height: number; top: number } | null>(null);
  const sending = useRef(false);
  const sendController = useRef<AbortController | null>(null);
  const messageList = useRef<HTMLDivElement>(null);
  const lastMessageId = messages.at(-1)?.id;
  const isAgentChat = !!initialChat && "agentId" in initialChat;
  const supportsSamplingAnalysis = isAgentChat && initialChat.supportsSamplingAnalysis === true;
  const clearUnavailableHistory = useCallback(() => {
    setMessages([]);
    setUnconfirmedReply(undefined);
    setHasOlderMessages(false);
    setUnavailable(true);
    setNeedsRefresh(true);
  }, []);
  const getMessages = isAgentChat ? agentsApi.getMessages : chatsApi.getMessages;

  useEffect(() => {
    onActivity?.({ chatId, hasDraft: !!prompt.trim(), busy: messageBeingSent, unavailable });
  }, [chatId, prompt, messageBeingSent, unavailable, onActivity]);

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
        const currentChatId = selectedChatId.current;
        const chats = currentChatId || initialChat === null ? [] : await chatsApi.list(signal);
        const latestChat = currentChatId ? { id: currentChatId, title: initialChat?.title } : chats[0];
        const history = latestChat
          ? await getMessages(
              latestChat.id,
              { limit: historyLimit },
              signal,
            )
          : [];
        if (controller.signal.aborted) return;
        setNeedsRefresh(false);
        setUnavailable(false);
        if (latestChat?.title) setChatTitle(latestChat.title);
        setSendingPrompt("");
        setUnconfirmedReply(undefined);
        setChatId(latestChat?.id);
        selectedChatId.current = latestChat?.id;
        setMessages(history);
        setHasOlderMessages(history.length === historyLimit);
      } catch (error) {
        if (!controller.signal.aborted) {
          if (historyUnavailable(error)) clearUnavailableHistory();
          setNeedsRefresh(true);
          setError(apiErrorText(error));
        }
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    };
    void loadChat();
    return () => controller.abort();
  }, [loadAttempt, initialChat, getMessages, clearUnavailableHistory]);

  useLayoutEffect(() => {
    const list = messageList.current;
    if (!list) return;
    // A response may arrive before the browser dispatches the user's scroll event.
    // Compare the actual position as well, accounting for a shorter message list.
    const previous = scrollSnapshot.current;
    const clampedTop = Math.min(previous.top, Math.max(0, list.scrollHeight - list.clientHeight));
    if (previous.height > 0 && list.scrollTop < clampedTop - 1) followBottom.current = false;
    if (prependPosition.current) {
      const { height, top } = prependPosition.current;
      list.scrollTop = top + list.scrollHeight - height;
      prependPosition.current = null;
    } else if (followBottom.current) list.scrollTop = list.scrollHeight;
    scrollSnapshot.current = { top: list.scrollTop, height: list.scrollHeight };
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
      const older = await getMessages(chatId, {
        beforeMessageId: messages[0].id,
        limit: historyLimit,
      }, AbortSignal.any([lifetime.current.signal, AbortSignal.timeout(historyTimeoutMs)]));
      if (lifetime.current.signal.aborted) return;
      const list = messageList.current;
      if (list) prependPosition.current = { height: list.scrollHeight, top: list.scrollTop };
      setMessages((current) => [...older, ...current]);
      setHasOlderMessages(older.length === historyLimit);
    } catch (error) {
      if (lifetime.current.signal.aborted) return;
      if (historyUnavailable(error)) clearUnavailableHistory();
      setError(apiErrorText(error));
    } finally {
      setLoadingOlder(false);
    }
  };

  const sendMessage = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const content = prompt.trim();
    if (!content || sending.current || loading || loadingOlder || needsRefresh || historyBusy || runningAnalysis) return;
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
        setChatTitle(chat.title);
        selectedChatId.current = chat.id;
      }
      const request = { prompt: content, useDocuments };
      reply = isAgentChat ? await agentsApi.sendMessage(activeChatId, request, controller.signal) : await chatsApi.sendMessage(
        activeChatId,
        request,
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
        const history = await getMessages(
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
      if (historyUnavailable(error)) clearUnavailableHistory();
      // Keep a successful reply visible on a transient read failure.
      else if (reply) setUnconfirmedReply(reply);
      setError(`${apiErrorText(error)} Обновите историю кнопкой «Повторить» перед отправкой.`);
    } finally {
      sending.current = false;
      setMessageBeingSent(false);
      setRefreshingHistory(false);
      if (historyRefreshed || !activeChatId) setSendingPrompt("");
      setStreamingReply("");
      sendController.current = null;
      onHistoryChanged?.();
    }
  };

  const busy = loading || loadingOlder || messageBeingSent || historyBusy || runningAnalysis;

  return (
    <section aria-labelledby="chat-title" className="chat-page page-text">
      <header className="workspace-header">
        <div>
          <span className="eyebrow">РАБОЧЕЕ ПРОСТРАНСТВО</span>
          <h2 id="chat-title">Ваш диалог</h2>
          {(chatTitle || (historyTitle?.id === chatId && historyTitle?.title)) && <p className="max-w-72 truncate text-sm"
            title={historyTitle?.id === chatId ? historyTitle?.title : chatTitle}>
            {historyTitle?.id === chatId ? historyTitle?.title : chatTitle}</p>}
        </div>
        <span className="mode-badge">
          <BookOpen size={14} aria-hidden="true" />
          {useDocuments ? "Поиск в библиотеке" : "Свободный диалог"}
        </span>
      </header>
      <div
        ref={messageList}
        onScroll={() => {
          const list = messageList.current;
          if (list) {
            followBottom.current = list.scrollHeight - list.scrollTop - list.clientHeight < 64;
            scrollSnapshot.current = { top: list.scrollTop, height: list.scrollHeight };
          }
        }}
        aria-busy={loading || messageBeingSent}
        className="message-list"
      >
        {loading && <LoadingState>Загрузка сообщений…</LoadingState>}
        {unavailable && <p role="status">Диалог удалён или недоступен. Выберите другой диалог в истории.</p>}
        {supportsSamplingAnalysis && chatId && !unavailable && <Suspense fallback={<LoadingState>Загрузка анализа таблиц…</LoadingState>}>
          <SamplingAnalysisPanel chatId={chatId}
          disabled={loading || loadingOlder || messageBeingSent || needsRefresh} onBusyChange={setRunningAnalysis}
          onCompleted={assistantId => {
            setAnalysisMessageId(assistantId);
            setLoadAttempt(attempt => attempt + 1);
          }} />
        </Suspense>}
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
        <ChatTranscript messages={messages} analysisMessageId={analysisMessageId}
          supportsSamplingAnalysis={supportsSamplingAnalysis} />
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
            documentsSearched={unconfirmedReply.documentsSearched}
            documentLinks={unconfirmedReply.documentLinks} showEvidence={unconfirmedReply.status === "completed"}
            canReviewReport={supportsSamplingAnalysis && unconfirmedReply.status === "completed" && !!unconfirmedReply.content.trim()} />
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
      <ChatComposer prompt={prompt} onPromptChange={setPrompt} onSubmit={sendMessage}
        busy={busy} needsRefresh={needsRefresh} messageBeingSent={messageBeingSent} onUseDocuments={setUseDocuments} />
      <p className="composer-note">
        Ответы ИИ могут быть неточными. Проверяйте важную информацию.
      </p>
    </section>
  );
};
