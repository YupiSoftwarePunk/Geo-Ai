import { useState, type FormEvent } from "react";
import { accountsApi, apiErrorText, type Account } from "../api";

import { ErrorState } from "../components/AsyncState";
import { BookSearch } from "lucide-react";
import { PasswordInput } from "../components/PasswordInput";

export const LoginPage = ({
  onLogin,
}: {
  onLogin: (account: Account) => void;
}) => {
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
      setError(apiErrorText(error));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="login-page page-text">
      <form
        onSubmit={login}
        aria-label="Вход в приложение"
        className="login-form"
      >
        <div className="login-heading flex gap-2 items-center">
          <BookSearch size={30} strokeWidth={1.5} aria-hidden="true" />
          <h1 className="self-center">Doc Reader</h1>
        </div>
        <label className="flex flex-col gap-1 text-sm">
          Логин
          <input
            name="username"
            autoComplete="username"
            required
            maxLength={100}
            value={username}
            onChange={(event) => setUsername(event.target.value)}
            disabled={busy}
            className="rounded border border-(--input-border) p-2"
          />
        </label>
        <label htmlFor="login-password" className="flex flex-col gap-1 text-sm">
          Пароль
          <PasswordInput
            id="login-password"
            name="password"
            autoComplete="current-password"
            required
            maxLength={128}
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            disabled={busy}
            className="rounded border border-(--input-border) p-2"
          />
        </label>
        {error && <ErrorState message={error} />}
        <button disabled={busy} type="submit" className="primary-button">
          {busy ? "Вход…" : "Войти"}
        </button>
        <p className="login-help">
          Нужен доступ?
          <br />
          Обратитесь к администратору, чтобы получить аккаунт.
        </p>
      </form>
    </main>
  );
};
