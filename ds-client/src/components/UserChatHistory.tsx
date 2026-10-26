import { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { accountsApi, type Account, type ChatMessageResponse, type ChatSummaryResponse } from "../api";
import { Message } from "./Message";

const historyLimit = 50;

const ChatHistoryMessages = ({ account, chatId }: { account: Account; chatId: string }) => {
  const [messages, setMessages] = useState<ChatMessageResponse[]>([]);
  const [beforeMessageId, setBeforeMessageId] = useState<string>();
  const [hasOlder, setHasOlder] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.getChatMessages(account.id, chatId, {
      beforeMessageId, limit: historyLimit,
    }, controller.signal).then((history) => {
      if (controller.signal.aborted) return;
      setMessages((current) => beforeMessageId ? [...history, ...current] : history);
      setHasOlder(history.length === historyLimit);
    }).catch(() => {
      if (!controller.signal.aborted) setError(true);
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
      {loading && <p role="status">Загрузка сообщений…</p>}
      {error && <p role="alert">Не удалось загрузить сообщения. <button type="button" className="underline" onClick={() => { setLoading(true); setError(false); setAttempt((value) => value + 1); }}>Повторить</button></p>}
      {!loading && !error && messages.length === 0 && <p>В этом диалоге пока нет сообщений.</p>}
      {messages.map((message) => (
        <div key={message.id} className={`flex flex-col gap-1 ${message.role === "user" ? "items-end" : "items-start"}`}>
          <time dateTime={message.createdAtUtc} className="text-xs text-(--muted)">
            {new Date(message.createdAtUtc).toLocaleString("ru-RU")}
          </time>
          <Message source={message.role === "assistant" ? "AI" : "user"} userLabel={account.username}
            content={message.status === "failed" ? message.error || "Не удалось получить ответ."
              : message.status === "pending" ? "Ответ готовится…" : message.content}
            usedDocuments={message.usedDocuments} sources={message.sources} documentsSearched={message.documentsSearched} />
        </div>
      ))}
    </div>
  );
};

export const UserChatHistory = ({ account, onClose }: { account: Account; onClose: () => void }) => {
  const dialog = useRef<HTMLDialogElement>(null);
  const [chats, setChats] = useState<ChatSummaryResponse[]>([]);
  const [chatId, setChatId] = useState("");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const element = dialog.current;
    element?.showModal();
    return () => element?.close();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.getChats(account.id, controller.signal).then((history) => {
      if (controller.signal.aborted) return;
      setChats(history);
      setChatId(history[0]?.id ?? "");
    }).catch(() => {
      if (!controller.signal.aborted) setError(true);
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [account.id, attempt]);

  return (
    <dialog ref={dialog} className="user-chat-history page-text" aria-labelledby="user-chat-history-title"
      onCancel={onClose} onClick={(event) => { if (event.target === event.currentTarget) onClose(); }}>
      <div className="flex h-full min-h-0 flex-col">
        <header className="flex items-center justify-between gap-3 border-b border-(--input-border) p-5">
          <h2 id="user-chat-history-title" className="text-xl font-bold">История чатов: {account.username}</h2>
          <button type="button" autoFocus onClick={onClose} aria-label="Закрыть историю чатов" className="shrink-0 rounded p-2"><X aria-hidden="true" /></button>
        </header>
        {loading && <p role="status" className="p-5">Загрузка чатов…</p>}
        {error && <p role="alert" className="p-5">Не удалось загрузить чаты. <button type="button" className="underline" onClick={() => { setLoading(true); setError(false); setAttempt((value) => value + 1); }}>Повторить</button></p>}
        {!loading && !error && chats.length === 0 && <p className="p-5">У пользователя пока нет чатов.</p>}
        {!loading && !error && chats.length > 0 && (
          <>
            <label className="flex flex-col gap-2 border-b border-(--input-border) p-5 text-sm">Диалог
              <select value={chatId} onChange={(event) => setChatId(event.target.value)} className="min-w-0 rounded border border-(--input-border) p-2">
                {chats.map((chat) => <option key={chat.id} value={chat.id}>{chat.title} — {new Date(chat.updatedAtUtc).toLocaleString("ru-RU")} ({chat.messageCount})</option>)}
              </select>
            </label>
            <ChatHistoryMessages key={chatId} account={account} chatId={chatId} />
          </>
        )}
      </div>
    </dialog>
  );
};
