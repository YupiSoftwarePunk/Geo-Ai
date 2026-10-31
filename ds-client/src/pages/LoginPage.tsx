import { useRef, useState, type FormEvent } from "react";
import { isAxiosError } from "axios";
import { accountsApi, apiErrorText, type Account } from "../api";

import { ErrorState } from "../components/AsyncState";
import { BookSearch } from "lucide-react";
import { PasswordInput } from "../components/PasswordInput";

export const LoginPage = ({
  onLogin,
  notice,
}: {
  onLogin: (account: Account) => void;
  notice?: string;
}) => {
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const submitting = useRef(false);

  const login = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (submitting.current) return;
    if (!username.trim() || !password) {
      setError("Введите логин и пароль.");
      return;
    }
    submitting.current = true;
    setBusy(true);
    setError("");
    const submittedPassword = password;
    setPassword("");
    try {
      const account = await accountsApi.login(username.trim(), submittedPassword);
      onLogin(account);
    } catch (error) {
      setError(isAxiosError(error) && error.response?.status === 401 && !error.response.data?.title
        ? "Неверный логин или пароль. " + apiErrorText(error)
        : apiErrorText(error));
    } finally {
      submitting.current = false;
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
        {notice && <p role="status">{notice}</p>}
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
