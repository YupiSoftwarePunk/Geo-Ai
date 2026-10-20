import { useEffect, useState, type FormEvent } from "react";
import { isAxiosError } from "axios";
import { Trash2 } from "lucide-react";
import { accountsApi, type Account, type ApiErrorResponse } from "../api";

export const AccountsPage = ({ currentAccountId }: { currentAccountId: string }) => {
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [role, setRole] = useState<Account["role"]>("user");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [success, setSuccess] = useState("");
  const [reload, setReload] = useState(0);
  const [deleting, setDeleting] = useState<string>();
  const [confirmDelete, setConfirmDelete] = useState<string>();

  useEffect(() => {
    const controller = new AbortController();
    void accountsApi.list(controller.signal).then(setAccounts).catch(() => {
      if (!controller.signal.aborted) setError("Не удалось загрузить аккаунты.");
    });
    return () => controller.abort();
  }, [reload]);

  const create = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (busy || deleting) return;
    setBusy(true);
    setError("");
    setSuccess("");
    try {
      const account = await accountsApi.create({ username, password, role });
      setAccounts((current) => [...current, account]);
      setPassword("");
      setUsername("");
      setRole("user");
      setSuccess(`Аккаунт «${account.username}» создан.`);
    } catch (error) {
      setError(isAxiosError<ApiErrorResponse>(error)
        ? error.response?.data?.error || "Не удалось создать аккаунт. Проверьте данные и попробуйте снова."
        : "Не удалось создать аккаунт.");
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
      setError(isAxiosError<ApiErrorResponse>(error)
        ? error.response?.data?.error || "Не удалось удалить аккаунт. Обновите список и попробуйте снова."
        : "Не удалось удалить аккаунт.");
    } finally { setDeleting(undefined); }
  };

  return (
    <section className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
      <div className="settings-card mx-auto flex max-w-2xl flex-col gap-4">
        <span className="eyebrow">УПРАВЛЕНИЕ ДОСТУПОМ</span>
        <h2 className="text-2xl font-bold">Аккаунты</h2>
        <p className="text-sm">Пользователи могут общаться с ботом. Администраторы также могут создавать и удалять аккаунты. Последнего администратора удалить нельзя.</p>
        <form onSubmit={create} className="flex flex-col gap-3">
          <label className="flex flex-col gap-1 text-sm">Логин
            <input required minLength={3} maxLength={100} pattern="[a-zA-Z0-9_.\-]{3,100}" autoComplete="off" value={username} onChange={(event) => setUsername(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
          </label>
          <p className="text-xs">От 3 до 100 символов: латинские буквы, цифры, точка, дефис и подчёркивание.</p>
          <label className="flex flex-col gap-1 text-sm">Пароль
            <input type="password" required minLength={12} maxLength={128} autoComplete="new-password" value={password} onChange={(event) => setPassword(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
          </label>
          <p className="text-xs">От 12 до 128 символов. Передайте пароль владельцу аккаунта лично.</p>
          <label className="flex flex-col gap-1 text-sm">Роль
            <select value={role} onChange={(event) => setRole(event.target.value as Account["role"])} disabled={busy} className="rounded border border-(--input-border) p-2">
              <option value="user">Пользователь (user)</option>
              <option value="admin">Администратор (admin)</option>
            </select>
          </label>
          <button type="submit" disabled={busy || !!deleting} className="self-start rounded bg-(--pan-surface) px-4 py-2 button-contrast">{busy ? "Создание…" : "Создать аккаунт"}</button>
        </form>
        {error && <p role="alert" className="text-sm text-red-700">{error} <button type="button" onClick={() => { setError(""); setReload((value) => value + 1); }} className="underline">Обновить список</button></p>}
        {success && <p role="status" className="text-sm">{success}</p>}
        <ul className="divide-y divide-(--input-border)">
          {accounts.map((account) => (
            <li key={account.id} className="flex flex-col gap-2 py-3 [overflow-wrap:anywhere]">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span>{account.username}{account.id === currentAccountId ? " (вы)" : ""}</span>
                <span className="text-sm">{account.role === "admin" ? "Администратор" : "Пользователь"}</span>
                <button type="button" disabled={busy || !!deleting || account.id === currentAccountId} title={account.id === currentAccountId ? "Нельзя удалить собственный аккаунт" : undefined} onClick={() => setConfirmDelete(account.id)} aria-label={`Удалить аккаунт ${account.username}`} className="flex items-center gap-1 rounded border border-red-700 px-2 py-1 text-sm text-red-700"><Trash2 className="size-4" aria-hidden="true" />Удалить</button>
              </div>
              {confirmDelete === account.id && account.id !== currentAccountId && (
                <div className="rounded border border-red-700 p-3 text-sm">
                  <p>Удалить аккаунт «{account.username}»? Все его чаты и сообщения будут удалены без возможности восстановления, а сеансы завершатся.</p>
                  <div className="mt-2 flex flex-wrap gap-3">
                    <button type="button" disabled={busy || !!deleting} onClick={() => deleteAccount(account)} className="rounded bg-red-700 px-3 py-1 button-contrast">{deleting === account.id ? "Удаление…" : "Да, удалить аккаунт"}</button>
                    <button type="button" disabled={!!deleting} onClick={() => setConfirmDelete(undefined)}>Отмена</button>
                  </div>
                </div>
              )}
            </li>
          ))}
        </ul>
      </div>
    </section>
  );
};
