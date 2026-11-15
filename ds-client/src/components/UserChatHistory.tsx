import { useEffect, useRef, useState } from "react";
import { isAxiosError } from "axios";
import { X } from "lucide-react";
import { accountsApi, apiErrorText, type Account, type ChatMessageResponse, type ChatSummaryResponse } from "../api";
import { Message } from "./Message";

import { EmptyState, ErrorState, LoadingState } from "./AsyncState";

const historyLimit = 50;
const chatPageSize = 20;

const ChatHistoryMessages = ({ account, chatId }: { account: Account; chatId: string }) => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [beforeMessageId, setBeforeMessageId] = useState<string>();
  const [hasOlder, setHasOlder] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.getChatMessages(account.id, chatId, {
      beforeMessageId, limit: historyLimit,
    }, controller.signal).then((history) => {
      if (controller.signal.aborted) return;
      setMessages((current) => beforeMessageId ? [...history, ...current] : history);
      setHasOlder(history.length === historyLimit);
    }).catch((error) => {
      if (controller.signal.aborted) return;
      if (isAxiosError(error) && [403, 404].includes(error.response?.status ?? 0)) {
        setMessages([]);
        setHasOlder(false);
      }
      setError(apiErrorText(error));
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [account.id, chatId, beforeMessageId, attempt]);

  return (
    <div className="message-list" aria-busy={loading} aria-label="Сообщения диалога">
      {hasOlder && !error && (
        <button type="button" disabled={loading} className="self-center text-sm underline disabled:opacity-50"
          onClick={() => { setLoading(true); setBeforeMessageId(messages[0]?.id); }}>
          Загрузить предыдущие сообщения
        </button>
      )}
      {loading && <LoadingState>Загрузка сообщений…</LoadingState>}
      {error && <ErrorState message={error} onRetry={() => {
        if (messages.length === 0) setBeforeMessageId(undefined);
        setLoading(true);
        setError("");
        setAttempt(value => value + 1);
      }} />}
      {!loading && !error && messages.length === 0 && <EmptyState>В этом диалоге пока нет сообщений.</EmptyState>}
      {messages.map((message) => (
        <div key={message.id} className={`flex flex-col gap-1 ${message.role === "user" ? "items-end" : "items-start"}`}>
          <time dateTime={message.createdAtUtc} className="text-xs text-(--muted)">
            {new Date(message.createdAtUtc).toLocaleString("ru-RU")}
          </time>
          <Message source={message.role === "assistant" ? "AI" : "user"} userLabel={account.username}
            content={message.status === "failed" ? message.error || "Не удалось получить ответ."
              : message.status === "pending" ? "Ответ готовится…" : message.content}
            usedDocuments={message.usedDocuments} sources={message.sources} documentsSearched={message.documentsSearched}
            documentLinks={message.documentLinks} showEvidence={message.status === "completed"} />
        </div>
      ))}
    </div>
  );
};

export const UserChatHistory = ({ account, onClose }: { account: Account; onClose: () => void }) => {
  const dialog = useRef<HTMLDialogElement>(null);
  const [chats, setChats] = useState<ChatSummaryResponse[]>([]);
  const [chatId, setChatId] = useState("");
  const [offset, setOffset] = useState(0);
  const [nextOffset, setNextOffset] = useState<number>();
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const element = dialog.current;
    element?.showModal();
    return () => element?.close();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.getChatsPage(account.id, { offset, limit: chatPageSize }, controller.signal).then((page) => {
      if (controller.signal.aborted) return;
      setChats(current => offset === 0 ? page.items : [
        ...new Map([...current, ...page.items].map(chat => [chat.id, chat])).values(),
      ]);
      if (offset === 0) setChatId(page.items[0]?.id ?? "");
      setNextOffset(page.hasMore && page.nextOffset > offset ? page.nextOffset : undefined);
    }).catch((error) => {
      if (controller.signal.aborted) return;
      if (isAxiosError(error) && [403, 404].includes(error.response?.status ?? 0)) {
        setChats([]);
        setChatId("");
        setNextOffset(undefined);
      }
      setError(apiErrorText(error));
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [account.id, attempt, offset]);

  return (
    <dialog ref={dialog} className="user-chat-history page-text" aria-labelledby="user-chat-history-title"
      onCancel={onClose} onClick={(event) => { if (event.target === event.currentTarget) onClose(); }}>
      <div className="flex h-full min-h-0 flex-col">
        <header className="flex items-center justify-between gap-3 border-b border-(--input-border) p-5">
          <h2 id="user-chat-history-title" className="text-xl font-bold">История чатов: {account.username}</h2>
          <button type="button" autoFocus onClick={onClose} aria-label="Закрыть историю чатов" className="shrink-0 rounded-md p-2"><X aria-hidden="true" /></button>
        </header>
        {loading && <LoadingState>Загрузка чатов…</LoadingState>}
        {error && <ErrorState message={error} onRetry={() => {
          if (chats.length === 0) setOffset(0);
          setLoading(true);
          setError("");
          setAttempt(value => value + 1);
        }} />}
        {!loading && !error && chats.length === 0 && <EmptyState>У пользователя пока нет чатов.</EmptyState>}
        {chats.length > 0 && (
          <>
            <div className="flex flex-col gap-2 border-b border-(--input-border) p-5 text-sm">
              <label className="flex flex-col gap-2">Диалог
                <select value={chatId} onChange={(event) => setChatId(event.target.value)} className="app-select">
                  {chats.map((chat) => <option key={chat.id} value={chat.id}>{chat.title} — {new Date(chat.updatedAtUtc).toLocaleString("ru-RU")} ({chat.messageCount})</option>)}
                </select>
              </label>
              {nextOffset !== undefined && !error && (
                <button type="button" disabled={loading} className="self-start underline disabled:opacity-50"
                  onClick={() => { setLoading(true); setOffset(nextOffset); }}>
                  Загрузить ещё диалоги
                </button>
              )}
            </div>
            <ChatHistoryMessages key={chatId} account={account} chatId={chatId} />
          </>
        )}
      </div>
    </dialog>
  );
};
