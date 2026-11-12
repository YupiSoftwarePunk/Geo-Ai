import { useEffect, useRef, useState, type FormEvent } from "react";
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
  const [error, setError] = useState<{ message: string; field?: "username" | "password" }>();
  const submitting = useRef(false);
  const usernameInput = useRef<HTMLInputElement>(null);
  const passwordInput = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!busy && error) (error.field === "username" ? usernameInput : passwordInput).current?.focus();
  }, [busy, error]);

  const login = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (submitting.current) return;
    if (!username.trim() || !password) {
      setError({ message: "Введите логин и пароль.", field: !username.trim() ? "username" : "password" });
      return;
    }
    submitting.current = true;
    setBusy(true);
    setError(undefined);
    const submittedPassword = password;
    setPassword("");
    try {
      const account = await accountsApi.login(username.trim(), submittedPassword);
      onLogin(account);
    } catch (failure) {
      const rejected = isAxiosError(failure) && failure.response?.status === 401;
      setError({ field: rejected ? "password" : undefined,
        message: rejected && !failure.response?.data?.title
          ? "Неверный логин или пароль. " + apiErrorText(failure) : apiErrorText(failure) });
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
        aria-busy={busy}
        aria-describedby={error && !error.field ? "login-error" : undefined}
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
            ref={usernameInput}
            autoFocus
            name="username"
            autoComplete="username"
            required
            maxLength={100}
            value={username}
            onChange={(event) => { setUsername(event.target.value); setError(undefined); }}
            aria-invalid={error?.field === "username" || undefined}
            aria-describedby={error?.field === "username" ? "login-error" : undefined}
            disabled={busy}
            className="rounded border border-(--input-border) p-2"
          />
        </label>
        <div className="grid gap-2">
          <label htmlFor="login-password">Пароль</label>
          <PasswordInput
            ref={passwordInput}
            id="login-password"
            name="password"
            autoComplete="current-password"
            required
            maxLength={128}
            value={password}
            onChange={(event) => { setPassword(event.target.value); setError(undefined); }}
            aria-invalid={error?.field === "password" || undefined}
            aria-describedby={error?.field === "password" ? "login-error" : undefined}
            disabled={busy}
            className="rounded border border-(--input-border) p-2"
          />
        </div>
        {error && <ErrorState id="login-error" message={error.message} />}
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
