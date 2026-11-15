import {
  ArrowUp,
  ArrowUpRight,
  BookOpen,
  FileSearchCornerIcon,
  Loader2,
} from "lucide-react";
import {
  lazy,
  Suspense,
  useEffect,
  useCallback,
  useLayoutEffect,
  useRef,
  useState,
  type FormEvent,
} from "react";
import { isAxiosError } from "axios";
import { chatsApi, apiErrorText, type ChatMessageResponse, type ChatSummaryResponse } from "../api";
import { agentsApi } from "../api/agents";
import type { AgentChatResponse } from "../api/generated";
import { SwitchButton } from "../components/SwitchButton";
import { Message } from "../components/Message";
import { OwnChatHistory } from "../components/OwnChatHistory";

import { ErrorState, LoadingState } from "../components/AsyncState";

const historyLimit = 50;
const generationTimeoutMs = 120_000;
const historyTimeoutMs = 15_000;
const historyUnavailable = (error: unknown) => isAxiosError(error) && [403, 404].includes(error.response?.status ?? 0);
const SamplingAnalysisPanel = lazy(async () => ({ default: (await import("../components/SamplingAnalysisPanel")).SamplingAnalysisPanel }));

export const ChatPage = () => {
  const [selection, setSelection] = useState<{ chat?: ChatSummaryResponse | null; version: number }>({ version: 0 });
  const [activity, setActivity] = useState({ chatId: undefined as string | undefined, hasDraft: false, busy: false, unavailable: false });
  const [historyWidth, setHistoryWidth] = useState(280);
  const [minimumWidth, setMinimumWidth] = useState(220);
  const [maximumWidth, setMaximumWidth] = useState(480);
  const [confirming, setConfirming] = useState(false);
  const [historyRevision, setHistoryRevision] = useState(0);
  const [historyTitle, setHistoryTitle] = useState<{ id: string; title: string }>();
  const workspace = useRef<HTMLDivElement>(null);
  const drag = useRef<{ x: number; width: number } | null>(null);
  const reportActivity = useCallback((next: typeof activity) => setActivity(next), []);
  const refreshHistory = useCallback(() => setHistoryRevision(current => current + 1), []);
  const reportTitle = useCallback((chat: { id: string; title: string }) => setHistoryTitle(chat), []);
  useEffect(() => {
    const element = workspace.current;
    if (!element) return;
    const observer = new ResizeObserver(() => {
      if (!element.clientWidth) return;
      const minimum = element.clientWidth < 600 ? 120 : 220;
      const maximum = Math.max(minimum, Math.min(480, element.clientWidth - (element.clientWidth < 600 ? 188 : 328)));
      setMinimumWidth(minimum);
      setMaximumWidth(maximum);
      setHistoryWidth(current => Math.max(minimum, Math.min(current, maximum)));
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  const resize = (width: number) => setHistoryWidth(Math.max(minimumWidth, Math.min(maximumWidth, width)));
  const choose = (chat: ChatSummaryResponse | null) => {
    setActivity({ chatId: chat?.id, hasDraft: false, busy: false, unavailable: false });
    setSelection(current => ({ chat, version: current.version + 1 }));
  };
  return <div ref={workspace} className="chat-workspace">
      <div className="chat-history-sidebar" style={{ width: historyWidth }}>
        <OwnChatHistory revision={historyRevision} activeChatId={activity.chatId} hasDraft={activity.hasDraft} disabled={activity.busy}
          onNew={() => choose(null)} onConfirmingChange={setConfirming} onActiveChat={reportTitle}
          onOpen={chat => {
            if (chat.id !== activity.chatId || activity.unavailable) choose(chat);
          }}
          onDeleted={id => { if (id === activity.chatId) choose(null); }} />
      </div>
      <div role="separator" tabIndex={0} aria-label="Ширина истории диалогов" aria-orientation="vertical"
        aria-controls="own-chat-history"
        aria-valuemin={minimumWidth} aria-valuemax={maximumWidth} aria-valuenow={historyWidth}
        className="history-resize-handle"
        onPointerDown={event => {
          if (event.button !== 0) return;
          drag.current = { x: event.clientX, width: historyWidth };
          event.currentTarget.setPointerCapture(event.pointerId);
          event.preventDefault();
        }}
        onPointerMove={event => { if (drag.current) resize(drag.current.width + event.clientX - drag.current.x); }}
        onPointerUp={event => { drag.current = null; event.currentTarget.releasePointerCapture(event.pointerId); }}
        onPointerCancel={() => { drag.current = null; }}
        onLostPointerCapture={() => { drag.current = null; }}
        onKeyDown={event => {
          const widths: Record<string, number> = { ArrowLeft: historyWidth - 20, ArrowRight: historyWidth + 20, Home: minimumWidth, End: maximumWidth };
          if (event.key in widths) { event.preventDefault(); resize(widths[event.key]); }
        }} />
    <ChatConversation key={selection.version} initialChat={selection.chat}
      historyTitle={historyTitle}
      historyBusy={confirming} onActivity={reportActivity} onHistoryChanged={refreshHistory} />
  </div>;
};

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
        {messages.map((message) => (
          <Message
            key={message.id}
            source={message.role === "assistant" ? "AI" : "user"}
            content={
              message.role === "assistant" && message.id === analysisMessageId && message.status === "completed"
                ? "Результат программного анализа показан в панели таблицы."
                : message.status === "failed"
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
            documentLinks={message.documentLinks}
            showEvidence={message.status === "completed"}
            canReviewReport={supportsSamplingAnalysis && message.role === "assistant" && message.status === "completed"
              && message.id !== analysisMessageId && !!message.content.trim()}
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
