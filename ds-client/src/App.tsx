"use client";
import { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { Pan } from "./components/Pan";
import { BookOpen, MessageSquare, UserRound, Users } from "lucide-react";
import { ChatPage } from "./pages/ChatPage";
import { TutorialPage } from "./pages/TutorialPage";
import { LoginPage } from "./pages/LoginPage";
import { AccountsPage } from "./pages/AccountsPage";
import { AccountPage } from "./pages/AccountPage";
import { accountsApi, apiErrorText, type Account } from "./api";
import { resetApiSession } from "./api/client";
import { roleLabels } from "./api/roles";

import { EmptyState, ErrorState, LoadingState } from "./components/AsyncState";

function App() {
  const [account, setAccount] = useState<Account | null>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [notice, setNotice] = useState("");

  const endSession = (message: string) => {
    resetApiSession();
    setAccount(null);
    setNotice(message);
    window.history.replaceState(null, "", "/login");
  };

  useEffect(() => {
    const controller = new AbortController();
    const expired = () => endSession("Сессия завершена. Войдите снова.");
    window.addEventListener("session-expired", expired);
    void accountsApi
      .me(controller.signal)
      .then(setAccount)
      .catch((error) => {
        if (controller.signal.aborted) return;
        if (isAxiosError(error) && error.response?.status === 401)
          setAccount(null);
        else setError(apiErrorText(error));
      });
    return () => {
      controller.abort();
      window.removeEventListener("session-expired", expired);
    };
  }, [attempt]);

  if (account === undefined)
    return (
      <main className="session-status flex h-dvh flex-col items-center justify-center gap-3 bg-(--paper) p-4">
        <BookOpen size={36} strokeWidth={1.5} aria-hidden="true" />
        <span className="eyebrow">ЧТЕНИЕ ДОКУМЕНТОВ</span>
        {error ? <ErrorState message={error} onRetry={() => {
          setError(""); setAttempt((value) => value + 1);
        }} /> : <LoadingState>Проверка входа…</LoadingState>}
      </main>
    );
  if (!account) return <LoginPage notice={notice} onLogin={(nextAccount) => {
    resetApiSession();
    setNotice("");
    setAccount(nextAccount);
  }} />;
  return (
    <SignedInApp
      key={account.id}
      account={account}
      onLogout={() => endSession("Вы вышли из аккаунта.")}
    />
  );
}

function SignedInApp({
  account,
  onLogout,
}: {
  account: Account;
  onLogout: () => void;
}) {
  const [path, setPath] = useState(window.location.pathname);
  const [visited, setVisited] = useState<Set<string>>(() => new Set([window.location.pathname]));
  useEffect(() => {
    const update = () => {
      setPath(window.location.pathname);
      setVisited((current) => new Set([...current, window.location.pathname]));
    };
    window.addEventListener("popstate", update);
    if (window.location.pathname === "/" || window.location.pathname === "/login") {
      window.history.replaceState(null, "", "/guide");
      update();
    }
    return () => window.removeEventListener("popstate", update);
  }, []);
  const navigate = (next: string) => {
    window.history.pushState(null, "", next);
    window.dispatchEvent(new PopStateEvent("popstate"));
  };
  const routes = [
    ...(account.role !== "auditor" ? [{ path: "/chat", title: "Чат", icon: <MessageSquare className="size-10 p-1" />, page: <ChatPage /> }] : []),
    { path: "/guide", title: "Руководство", icon: <BookOpen className="size-10 p-1" />, page: <TutorialPage /> },
    ...(account.role === "admin" ? [{ path: "/admin/accounts", title: "Аккаунты", icon: <Users className="size-10 p-1" />,
      page: <AccountsPage currentAccountId={account.id} /> }] : []),
    { path: "/account", title: "Мой аккаунт", icon: <UserRound className="size-10 p-1" />,
      page: <AccountPage account={account} onLogout={onLogout} /> },
  ];
  const pages = routes.map((route, id) => ({
    id, title: route.title, icon: route.icon, isDetailed: false,
    isSelected: route.path === path, onClick: () => navigate(route.path),
    containedPage: route.page,
  }));
  const known = routes.some((route) => route.path === path);
  return (
    <main className="app-shell flex h-dvh w-full min-w-0 flex-col overflow-hidden">
      <div className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
        <Pan pages={pages.slice(0, -1)} footerPage={pages.at(-1)} accountName={account.username} accountRole={roleLabels[account.role]} />
        <div className="workspace-panel flex min-h-0 min-w-0 flex-1 overflow-hidden">
        {!known && <section className="p-5">
          <EmptyState>{path.startsWith("/admin") ? "Доступ разрешён только администратору." : "Страница не найдена."}</EmptyState>
          <button type="button" className="primary-button" onClick={() => navigate("/guide")}>На главную</button>
        </section>}
        {routes.filter((route) => visited.has(route.path) || route.path === path).map((route) => (
          <div key={route.path} className={"flex min-h-0 min-w-0 flex-1 " + (path !== route.path ? "hidden" : "")}>
            {route.page}
          </div>
        ))}
        </div>
      </div>
    </main>
  );
}

export default App;
