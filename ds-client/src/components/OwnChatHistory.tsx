import { useEffect, useEffectEvent, useRef, useState } from "react";
import {
  Ellipsis,
  MessageSquare,
  MessageSquarePlus,
  Pencil,
  Trash2,
  ChevronLeft,
  ChevronRight,
} from "lucide-react";
import { chatsApi, apiErrorText, type ChatSummaryResponse } from "../api";
import { EmptyState, ErrorState, LoadingState } from "./AsyncState";

const pageSize = 20;

function ChatActions({
  chat,
  disabled,
  onRename,
  onDelete,
}: {
  chat: ChatSummaryResponse;
  disabled: boolean;
  onRename: () => void;
  onDelete: () => void;
}) {
  const [open, setOpen] = useState(false);
  const container = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const renameButton = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!open) return;
    renameButton.current?.focus();
    const dismiss = (event: PointerEvent) => {
      if (!container.current?.contains(event.target as Node)) setOpen(false);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setOpen(false);
        trigger.current?.focus();
      }
    };
    document.addEventListener("pointerdown", dismiss);
    document.addEventListener("keydown", escape);
    return () => {
      document.removeEventListener("pointerdown", dismiss);
      document.removeEventListener("keydown", escape);
    };
  }, [open]);
  return (
    <div ref={container} className="chat-actions">
      <button
        ref={trigger}
        type="button"
        disabled={disabled}
        className="chat-actions-trigger"
        aria-label={`Действия диалога «${chat.title}»`}
        aria-haspopup="menu"
        aria-expanded={open && !disabled}
        onClick={() => setOpen((current) => !current)}
      >
        <Ellipsis size={18} aria-hidden="true" />
      </button>
      {open && !disabled && (
        <div
          role="menu"
          aria-label={`Действия диалога «${chat.title}»`}
          className="chat-actions-menu"
        >
          <button
            ref={renameButton}
            type="button"
            role="menuitem"
            aria-label={`Переименовать диалог «${chat.title}»`}
            onClick={onRename}
          >
            <Pencil size={15} aria-hidden="true" />
            Переименовать
          </button>
          <button
            type="button"
            role="menuitem"
            className="text-red-700"
            aria-label={`Удалить диалог «${chat.title}»`}
            onClick={onDelete}
          >
            <Trash2 size={15} aria-hidden="true" />
            Удалить
          </button>
        </div>
      )}
    </div>
  );
}

export function OwnChatHistory({
  revision,
  activeChatId,
  hasDraft,
  disabled,
  onOpen,
  onDeleted,
  onNew,
  onConfirmingChange,
  onActiveChat,
}: {
  revision: number;
  activeChatId?: string;
  hasDraft: boolean;
  disabled: boolean;
  onOpen: (chat: ChatSummaryResponse) => void;
  onDeleted: (chatId: string) => void;
  onNew: () => void;
  onConfirmingChange: (confirming: boolean) => void;
  onActiveChat: (chat: { id: string; title: string }) => void;
}) {
  const mutation = useRef(false);
  const [chats, setChats] = useState<ChatSummaryResponse[]>([]);
  const [offsets, setOffsets] = useState([0]);
  const [nextOffset, setNextOffset] = useState(0);
  const [hasMore, setHasMore] = useState(false);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [actionError, setActionError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [pendingDelete, setPendingDelete] = useState<ChatSummaryResponse>();
  const [pendingRename, setPendingRename] = useState<ChatSummaryResponse>();
  const [renameTitle, setRenameTitle] = useState("");
  const [renaming, setRenaming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const lifetime = useRef(new AbortController());
  const offset = offsets.at(-1)!;

  const refreshActiveTitle = useEffectEvent(async (signal: AbortSignal) => {
    // Sending can move the active chat to the first page while the sidebar stays on a later page.
    if (offset === 0 || !activeChatId) return;
    try {
      const chat = await chatsApi.get(activeChatId, signal);
      if (!signal.aborted) onActiveChat(chat);
    } catch {
      // The conversation and the sidebar handle their own refresh failures.
    }
  });

  useEffect(() => {
    if (revision === 0) return;
    const controller = new AbortController();
    void refreshActiveTitle(AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]));
    return () => controller.abort();
  }, [revision]);

  useEffect(() => {
    const active = chats.find((chat) => chat.id === activeChatId);
    if (active) onActiveChat(active);
  }, [chats, activeChatId, onActiveChat]);

  useEffect(() => {
    lifetime.current = new AbortController();
    return () => {
      lifetime.current.abort();
    };
  }, []);

  useEffect(() => {
    onConfirmingChange(!!pendingDelete || !!pendingRename);
    return () => onConfirmingChange(false);
  }, [pendingDelete, pendingRename, onConfirmingChange]);

  useEffect(() => {
    const controller = new AbortController();
    void chatsApi
      .listPage(
        { offset, limit: pageSize },
        AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]),
      )
      .then((page) => {
        if (controller.signal.aborted) return;
        // Deleting the only entry on a later page returns to the preceding page.
        if (!page.items.length && offset > 0) {
          setOffsets((current) => current.slice(0, -1));
          return;
        }
        setChats(page.items);
        setLoadError("");
        setHasMore(page.hasMore);
        setNextOffset(page.nextOffset);
      })
      .catch((error) => {
        if (!controller.signal.aborted) setLoadError(apiErrorText(error));
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [offset, attempt, revision]);

  const deleteChat = async () => {
    if (!pendingDelete || mutation.current || disabled) return;
    mutation.current = true;
    setDeleting(true);
    setActionError("");
    try {
      await chatsApi.delete(
        pendingDelete.id,
        AbortSignal.any([lifetime.current.signal, AbortSignal.timeout(15_000)]),
      );
      if (lifetime.current.signal.aborted) return;
      // Only a successful response removes the entry; errors retain it and the selection.
      setChats((current) =>
        current.filter((chat) => chat.id !== pendingDelete.id),
      );
      setPendingDelete(undefined);
      onDeleted(pendingDelete.id);
      setLoading(true);
      setAttempt((current) => current + 1);
    } catch (error) {
      if (!lifetime.current.signal.aborted) setActionError(apiErrorText(error));
    } finally {
      mutation.current = false;
      setDeleting(false);
    }
  };

  const renameChat = async () => {
    const title = renameTitle.trim();
    if (!pendingRename || !title || renameTitle.length > 200 || mutation.current || disabled) return;
    mutation.current = true;
    setRenaming(true);
    setActionError("");
    try {
      const saved = await chatsApi.rename(pendingRename.id, { title },
        AbortSignal.any([lifetime.current.signal, AbortSignal.timeout(15_000)]));
      if (lifetime.current.signal.aborted) return;
      setChats(current => current.map(chat => chat.id === saved.id ? { ...chat, ...saved } : chat));
      if (saved.id === activeChatId) onActiveChat(saved);
      setPendingRename(undefined);
      // Renaming updates updatedAtUtc, so reload the first page in server order.
      setLoading(true);
      setOffsets([0]);
      setAttempt(current => current + 1);
    } catch (error) {
      if (!lifetime.current.signal.aborted) setActionError(apiErrorText(error));
    } finally {
      mutation.current = false;
      setRenaming(false);
    }
  };

  return (
    <aside
      id="own-chat-history"
      className="own-chat-history page-text"
      aria-labelledby="own-history-title"
    >
      <div className="flex h-full min-h-0 flex-col">
        <header className="flex items-center justify-between gap-3 border-b border-(--input-border) p-5">
          <h2 id="own-history-title" className="text-sm font-bold">
            История диалогов
          </h2>
        </header>
        <div className="new-chat-row">
          <button
            type="button"
            disabled={disabled || !!pendingDelete || !!pendingRename}
            aria-current={!activeChatId ? "true" : undefined}
            onClick={onNew}
          >
            <MessageSquarePlus size={18} aria-hidden="true" />
            <span>Новый диалог</span>
          </button>
        </div>
        {pendingRename ? (
          <form aria-labelledby="rename-chat-title" className="flex min-h-0 min-w-0 flex-col gap-4 overflow-y-auto p-5 [overflow-wrap:anywhere]"
            onSubmit={event => { event.preventDefault(); void renameChat(); }}>
            <h3 id="rename-chat-title" className="font-bold">Переименовать диалог</h3>
            <label className="flex min-w-0 flex-col gap-2 text-sm">Название диалога
              <input autoFocus required maxLength={200} value={renameTitle} disabled={renaming}
                onChange={event => setRenameTitle(event.target.value)} className="app-select min-w-0 w-full" />
            </label>
            <p className="text-xs text-(--muted)">До 200 символов.</p>
            {actionError && <ErrorState message={actionError} />}
            <div className="flex flex-wrap gap-3">
              <button type="submit" disabled={renaming || disabled || !renameTitle.trim() || renameTitle.length > 200}
                className="primary-button min-w-0 max-w-full">{renaming ? "Сохранение…" : "Сохранить название"}</button>
              <button type="button" disabled={renaming} className="text-sm underline"
                onClick={() => { setPendingRename(undefined); setActionError(""); }}>Отмена</button>
            </div>
          </form>
        ) : pendingDelete ? (
          <section
            aria-labelledby="delete-chat-title"
            className="flex flex-col gap-4 p-5 "
          >
            <h3 id="delete-chat-title" className="font-bold">
              Удалить диалог «{pendingDelete.title}»?
            </h3>
            <p className="text-justify">
              Диалог и его сообщения будут удалены из вашей истории.
              Восстановление через интерфейс недоступно.
            </p>
            <p className="text-justify">
              Удаление из истории не подтверждает очистку резервных копий. Сроки
              их хранения уточняйте у администратора.
            </p>
            {actionError && <ErrorState message={actionError} />}
            <div className="flex flex-wrap content-center items-center justify-items-center">
              <button
                type="button"
                disabled={deleting || disabled}
                className="flex text-nowrap primary-button self-center justify-center"
                onClick={() => void deleteChat()}
              >
                {deleting ? "Удаление…" : "Да, удалить диалог"}
              </button>
              <button
                type="button"
                disabled={deleting}
                className="flex text-sm underline p-4 self-center justify-center"
                onClick={() => {
                  setPendingDelete(undefined);
                  setActionError("");
                }}
              >
                Отмена
              </button>
            </div>
          </section>
        ) : (
          <>
            {hasDraft && (
              <p className="px-4 py-2 text-xs hidden">
                При открытии другого диалога неотправленный текст будет очищен.
              </p>
            )}
            {loading && <LoadingState>Загрузка диалогов…</LoadingState>}
            {loadError && (
              <ErrorState
                message={loadError}
                onRetry={() => {
                  setLoading(true);
                  setLoadError("");
                  setAttempt((current) => current + 1);
                }}
              />
            )}
            {!loading && !loadError && chats.length === 0 && (
              <EmptyState>У вас пока нет диалогов.</EmptyState>
            )}
            <ul
              aria-label="Ваши диалоги"
              aria-busy={loading}
              className="min-h-0 flex-1 overflow-y-auto p-5"
            >
              {!loading &&
                chats.map((chat) => (
                  <li key={chat.id} className="chat-history-entry">
                    <button
                      type="button"
                      aria-current={
                        chat.id === activeChatId ? "true" : undefined
                      }
                      className="min-w-0 flex-1 text-left [overflow-wrap:anywhere]"
                      disabled={disabled}
                      onClick={() => onOpen(chat)}
                      aria-label={`Открыть диалог «${chat.title}»`}
                    >
                      <MessageSquare size={16} aria-hidden="true" />
                      <span className="min-w-0 truncate" title={chat.title}>
                        {chat.title}
                      </span>
                    </button>
                    <ChatActions
                      chat={chat}
                      disabled={disabled}
                      onRename={() => {
                        setPendingRename(chat);
                        setRenameTitle(chat.title);
                        setActionError("");
                      }}
                      onDelete={() => {
                        setPendingDelete(chat);
                        setActionError("");
                      }}
                    />
                  </li>
                ))}
            </ul>
            <nav
              aria-label="Страницы истории"
              className="flex items-center justify-between gap-3 border-t border-(--input-border) p-5 text-sm"
            >
              <button
                type="button"
                disabled={loading || offsets.length === 1}
                className="underline disabled:opacity-50"
                aria-label="Предыдущая страница"
                onClick={() => {
                  setLoading(true);
                  setLoadError("");
                  setOffsets((current) => current.slice(0, -1));
                }}
              >
                <ChevronLeft size={16} aria-hidden="true" />
              </button>
              <span>Страница {offsets.length}</span>
              <button
                type="button"
                disabled={
                  loading || !!loadError || !hasMore || nextOffset <= offset
                }
                className="underline disabled:opacity-50"
                aria-label="Следующая страница"
                onClick={() => {
                  setLoading(true);
                  setLoadError("");
                  setOffsets((current) => [...current, nextOffset]);
                }}
              >
                <ChevronRight size={16} aria-hidden="true" />
              </button>
            </nav>
          </>
        )}
      </div>
    </aside>
  );
}
