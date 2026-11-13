import { Fragment, lazy, Suspense, useEffect, useRef, useState, type FormEvent } from "react";
import { MessagesSquare, Trash2, X } from "lucide-react";
import { accountsApi, apiErrorText, type Account } from "../api";
import { UserChatHistory } from "../components/UserChatHistory";
import { PasswordInput } from "../components/PasswordInput";

import { EmptyState, ErrorState, LoadingState } from "../components/AsyncState";
import { roleLabels } from "../api/roles";
import { accessAdministrationApi } from "../api/accessAdministration";
import { AccessData, AccessForm, DirectorySearch } from "../components/AccessForm";
import { useAccessData } from "../hooks/useAccessData";

const GroupsPanel = lazy(async () => ({ default: (await import("./AccessAssignments")).GroupsPanel }));
const AssignmentsPanel = lazy(async () => ({ default: (await import("./AccessAssignments")).AssignmentsPanel }));
const tabs = { users: "Пользователи", groups: "Группы", assignments: "Назначения доступа" } as const;

export function AccountsPage({ currentAccountId }: { currentAccountId: string }) {
  const [tab, setTab] = useState<keyof typeof tabs>("users");
  return <section className="accounts-page settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
    <div className="settings-card mx-auto flex max-w-3xl flex-col gap-4">
      <h2 className="text-2xl font-bold">Аккаунты</h2>
      <div className="flex flex-wrap gap-4">
        {(Object.keys(tabs) as (keyof typeof tabs)[]).map(key => <button key={key} type="button"
          className="aria-pressed:font-bold aria-pressed:underline" aria-pressed={tab === key}
          onClick={() => setTab(key)}>{tabs[key]}</button>)}
      </div>
      {tab === "users" && <UserAccounts currentAccountId={currentAccountId} />}
      <Suspense fallback={<LoadingState />}>
        {tab === "groups" && <GroupsPanel />}
        {tab === "assignments" && <AssignmentsPanel />}
      </Suspense>
    </div>
  </section>;
}

function UserAccounts({ currentAccountId }: { currentAccountId: string }) {
  const [loading, setLoading] = useState(true);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [role, setRole] = useState<Account["role"]>("user");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [success, setSuccess] = useState("");
  const [reload, setReload] = useState(0);
  const [search, setSearch] = useState("");
  const [roleAccountId, setRoleAccountId] = useState<string>();
  const [deleting, setDeleting] = useState<string>();
  const [confirmDelete, setConfirmDelete] = useState<string>();
  const [historyAccount, setHistoryAccount] = useState<Account>();
  const createDialog = useRef<HTMLDialogElement>(null);
  const createTrigger = useRef<HTMLButtonElement>(null);
  const createLogin = useRef<HTMLInputElement>(null);
  const createErrorNotice = useRef<HTMLParagraphElement>(null);
  const [createError, setCreateError] = useState("");

  useEffect(() => {
    if (createError && !busy) createErrorNotice.current?.focus();
  }, [createError, busy]);
  const refresh = () => {
    setAccounts([]);
    setError("");
    setLoading(true);
    setConfirmDelete(undefined);
    setRoleAccountId(undefined);
    setReload(value => value + 1);
  };

  const resetCreateForm = () => {
    setUsername("");
    setPassword("");
    setRole("user");
    setCreateError("");
  };

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.list(controller.signal, search).then(setAccounts).catch((error) => {
      if (!controller.signal.aborted) setError(apiErrorText(error));
    }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [reload, search]);

  const create = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (busy || deleting) return;
    setBusy(true);
    setCreateError("");
    setSuccess("");
    try {
      const account = await accountsApi.create({ username, password, role });
      if (search) refresh();
      else setAccounts((current) => [...current, account]);
      setPassword("");
      setUsername("");
      setRole("user");
      setSuccess(`Аккаунт «${account.username}» создан.`);
      createDialog.current?.close();
    } catch (error) {
      setCreateError(apiErrorText(error));
    } finally { setBusy(false); }
  };

  const deleteAccount = async (account: Account) => {
    if (busy || deleting || account.id === currentAccountId) return;
    setDeleting(account.id);
    setError("");
    setSuccess("");
    try {
      await accountsApi.delete(account.id);
      setAccounts((current) => current.filter((item) => item.id !== account.id));
      setConfirmDelete(undefined);
      setSuccess(`Аккаунт «${account.username}» удалён.`);
    } catch (error) {
      setError(apiErrorText(error));
    } finally { setDeleting(undefined); }
  };

  return (
    <>
        <p className="text-sm">Администраторы могут создавать и удалять аккаунты. История чатов доступна только владельцу аккаунта. Последнего администратора удалить нельзя.</p>
        <DirectorySearch label="Поиск пользователей по логину" onSearch={value => { setSearch(value); refresh(); }} />
        <button ref={createTrigger} type="button" disabled={!!deleting} onClick={() => {
          createDialog.current?.showModal();
          createLogin.current?.focus();
        }} className="self-start rounded-md bg-(--pan-surface) px-4 py-2 button-contrast">Создать аккаунт</button>
        <dialog ref={createDialog} className="create-account-dialog page-text" aria-labelledby="create-account-title"
          onClose={() => { resetCreateForm(); createTrigger.current?.focus(); }}
          onCancel={(event) => { if (busy) event.preventDefault(); }}>
          <header className="flex items-center justify-between gap-3 border-b border-(--input-border) p-5">
            <h2 id="create-account-title" className="text-xl font-bold">Новый аккаунт</h2>
            <button type="button" disabled={busy} onClick={() => createDialog.current?.close()} aria-label="Закрыть создание аккаунта" className="shrink-0 rounded-md p-2"><X aria-hidden="true" /></button>
          </header>
        <form onSubmit={create} className="flex flex-col gap-3 p-5" aria-busy={busy}>
          <label className="flex flex-col gap-1 text-sm">Логин
            <input ref={createLogin} aria-describedby="create-account-login-hint" required minLength={3} maxLength={100} pattern="[a-zA-Z0-9_.\-]{3,100}" autoComplete="off" value={username} onChange={(event) => setUsername(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
          </label>
          <p id="create-account-login-hint" className="text-xs">От 3 до 100 символов: латинские буквы, цифры, точка, дефис и подчёркивание.</p>
          <div className="grid gap-1">
            <label htmlFor="create-account-password" className="text-sm">Пароль</label>
            <PasswordInput id="create-account-password" aria-describedby="create-account-password-hint" required minLength={12} maxLength={128} autoComplete="new-password" value={password} onChange={(event) => setPassword(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
          </div>
          <p id="create-account-password-hint" className="text-xs">От 12 до 128 символов. Передайте пароль владельцу аккаунта лично.</p>
          <label className="flex flex-col gap-1 text-sm">Роль
            <select value={role} onChange={(event) => setRole(event.target.value as Account["role"])} disabled={busy} className="app-select">
              {Object.entries(roleLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
            </select>
          </label>
          {createError && <p ref={createErrorNotice} tabIndex={-1} role="alert" className="min-w-0 text-sm text-red-700 [overflow-wrap:anywhere]">{createError}</p>}
          <div className="mt-2 flex flex-wrap justify-end gap-3">
            <button type="button" disabled={busy} onClick={() => createDialog.current?.close()} className="rounded-md border border-(--input-border) px-4 py-2">Отмена</button>
            <button type="submit" disabled={busy || !!deleting} className="rounded-md bg-(--pan-surface) px-4 py-2 button-contrast">{busy ? "Создание…" : "Создать аккаунт"}</button>
          </div>
        </form>
        </dialog>
        {error && <ErrorState message={error} onRetry={refresh} />}
        {loading && <LoadingState>Загрузка аккаунтов…</LoadingState>}
        {!loading && !error && accounts.length === 0 && <EmptyState>Аккаунты не найдены.</EmptyState>}
        {success && <p role="status" className="text-sm">{success}</p>}
        <div className="overflow-x-auto rounded-lg border border-(--input-border)">
          <table className="accounts-table w-full min-w-[560px] border-collapse text-left text-sm">
            <caption className="sr-only">Список аккаунтов</caption>
            <thead>
              <tr>
                <th scope="col">Логин</th>
                <th scope="col">Роль</th>
                <th scope="col">Действия</th>
              </tr>
            </thead>
            <tbody>
          {accounts.map((account) => (
            <Fragment key={account.id}>
              <tr>
                <th scope="row" className="max-w-48 font-medium [overflow-wrap:anywhere]">{account.username}{account.id === currentAccountId ? " (вы)" : ""}</th>
                <td className="text-(--muted)">{roleLabels[account.role]}</td>
                <td><div className="flex flex-wrap items-center gap-2">
                {account.id === currentAccountId && <button type="button" onClick={() => setHistoryAccount(account)} aria-label={`История чатов ${account.username}`} className="flex items-center gap-1 rounded-md border border-(--input-border) px-2 py-1 text-sm"><MessagesSquare className="size-4" aria-hidden="true" />История чатов</button>}
                <button type="button" className="underline" aria-expanded={roleAccountId === account.id}
                  onClick={() => {
                    setConfirmDelete(undefined);
                    setRoleAccountId(value => value === account.id ? undefined : account.id);
                  }}>Изменить роль<span className="sr-only"> {account.username}</span></button>
                <button type="button" disabled={busy || !!deleting || account.id === currentAccountId} title={account.id === currentAccountId ? "Нельзя удалить собственный аккаунт" : undefined} onClick={() => setConfirmDelete(account.id)} aria-label={`Удалить аккаунт ${account.username}`} className="admin-button-danger flex items-center gap-1 rounded-md border border-red-700 px-2 py-1 text-sm text-red-700"><Trash2 className="size-4" aria-hidden="true" />Удалить</button>
                </div></td>
              </tr>
              {roleAccountId === account.id && <tr><td colSpan={3}>
                <RoleEditor account={account} reload={refresh}
                  onSaved={saved => {
                    setAccounts(items => items.map(item => item.id === saved.id ? saved : item));
                    if (saved.id === currentAccountId && saved.role !== account.role) window.dispatchEvent(new Event("session-expired"));
                  }} />
              </td></tr>}
              {confirmDelete === account.id && account.id !== currentAccountId && (
                <tr><td colSpan={3}>
                <div className="rounded border border-red-700 p-3 text-sm">
                  <p>Удалить аккаунт «{account.username}»? Все его чаты и сообщения будут удалены без возможности восстановления, а сеансы завершатся.</p>
                  <div className="mt-2 flex flex-wrap gap-3">
                    <button type="button" disabled={busy || !!deleting} onClick={() => deleteAccount(account)} className="admin-button-danger rounded-md bg-red-700 px-3 py-1 button-contrast">{deleting === account.id ? "Удаление…" : "Да, удалить аккаунт"}</button>
                    <button type="button" disabled={!!deleting} onClick={() => setConfirmDelete(undefined)}>Отмена</button>
                  </div>
                </div>
                </td></tr>
              )}
            </Fragment>
          ))}
            </tbody>
          </table>
        </div>
      {historyAccount?.id === currentAccountId && <UserChatHistory key={historyAccount.id} account={historyAccount} onClose={() => setHistoryAccount(undefined)} />}
    </>
  );
}

function RoleEditor({ account, reload, onSaved }: { account: Account; reload: () => void; onSaved: (account: Account) => void }) {
  const roles = useAccessData(accessAdministrationApi.roles);
  return <section className="p-3" aria-label={`Роль пользователя ${account.username}`}>
    <AccessData state={roles}>{options => <AccessForm initial={account} toDraft={user => user.role as string}
      reload={reload} onSaved={onSaved}
      save={(roleId, saved, signal) => accessAdministrationApi.setRole(saved.id, { roleId, expectedRoleId: saved.role }, signal)}>
      {(draft, setDraft, saved) => <>
        <p>Сохранённая роль: {roleLabels[saved.role]}</p>
        <label className="grid gap-1">Новая роль
          <select value={draft} onChange={event => setDraft(event.target.value)}>
            {!options.some(role => role.id === draft) && <option value={draft} disabled>{roleLabels[saved.role]}</option>}
            {options.map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
          </select>
        </label>
        <p className="text-sm">Изменение роли завершит активные сессии пользователя. Назначения на отдельные ресурсы проверяются отдельно.</p>
      </>}
    </AccessForm>}</AccessData>
  </section>;
}
