import { useState, type FormEvent } from "react";
import { isAxiosError } from "axios";
import { accountsApi, type Account } from "../api";

export const LoginPage = ({ onLogin }: { onLogin: (account: Account) => void }) => {
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const login = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError("");
    try {
      const account = await accountsApi.login(username, password);
      setPassword("");
      onLogin(account);
    } catch (error) {
      setError(isAxiosError(error) && error.response?.status === 401
        ? "Неверный логин или пароль, либо вход временно заблокирован."
        : isAxiosError(error) && error.response?.status === 429
          ? "Слишком много попыток. Подождите минуту и попробуйте снова."
          : "Не удалось войти. Проверьте соединение и попробуйте снова.");
    } finally { setBusy(false); }
  };

  return (
    <main className="flex h-dvh items-center justify-center overflow-y-auto bg-(--terracotta-soft) p-4 page-text">
      <form onSubmit={login} aria-labelledby="login-title" className="flex w-full max-w-sm flex-col gap-4 rounded-lg bg-(--panel-surface) p-6 shadow-md">
        <h2 id="login-title" className="text-2xl font-bold">Вход в Doc Reader</h2>
        <p className="text-sm">Для общения с ботом войдите в свой аккаунт.</p>
        <label className="flex flex-col gap-1 text-sm">Логин
          <input name="username" autoComplete="username" required maxLength={100} value={username} onChange={(event) => setUsername(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
        </label>
        <label className="flex flex-col gap-1 text-sm">Пароль
          <input name="password" type="password" autoComplete="current-password" required maxLength={128} value={password} onChange={(event) => setPassword(event.target.value)} disabled={busy} className="rounded border border-(--input-border) p-2" />
        </label>
        {error && <p role="alert" className="text-sm text-red-700">{error}</p>}
        <button disabled={busy} type="submit" className="rounded bg-(--pan-surface) p-2 button-contrast">{busy ? "Вход…" : "Войти"}</button>
        <p className="text-xs">Аккаунты создаёт администратор. Обратитесь к нему, чтобы получить доступ.</p>
      </form>
    </main>
  );
};
