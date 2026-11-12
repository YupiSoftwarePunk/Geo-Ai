"use client";
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Pan } from "./components/Pan";
import { Activity, BookOpen, Bot, ClipboardList, Files, MessageSquare, SlidersHorizontal, UserRound, Users } from "lucide-react";
import { ChatPage } from "./pages/ChatPage";
import { LoginPage } from "./pages/LoginPage";
import { AccountPage } from "./pages/AccountPage";
import { AgentsPage } from "./pages/AgentsPage";
import { AgentChatPage } from "./pages/AgentChatPage";
import { accountsApi, apiErrorText, type Account } from "./api";
import { resetApiSession } from "./api/client";
import { roleLabels } from "./api/roles";

import { ErrorState, LoadingState } from "./components/AsyncState";

const adminPath = "/admin/accounts";
const AccountsPage = lazy(async () => ({ default: (await import("./pages/AccountsPage")).AccountsPage }));
const AdminAgentsPage = lazy(async () => ({ default: (await import("./pages/AdminAgentsPage")).AdminAgentsPage }));
const adminAgentsPath = "/admin/agents";
const AdminDocumentsPage = lazy(async () => ({ default: (await import("./pages/AdminDocumentsPage")).AdminDocumentsPage }));
const adminDocumentsPath = "/admin/documents";
const AdminAuditPage = lazy(async () => ({ default: (await import("./pages/AdminAuditPage")).AdminAuditPage }));
const adminAuditPath = "/admin/audit-events";
const AdminStatusPage = lazy(async () => ({ default: (await import("./pages/AdminStatusPage")).AdminStatusPage }));
const adminStatusPath = "/admin/status";
const AdminSettingsPage = lazy(async () => ({ default: (await import("./pages/AdminSettingsPage")).AdminSettingsPage }));
const adminSettingsPath = "/admin/settings";
const agentsPath = "/agents";
const guidePath = "/guide";
const TutorialPage = lazy(async () => ({ default: (await import("./pages/TutorialPage")).TutorialPage }));
const chatRoles: readonly Account["role"][] = ["user", "department_head", "knowledge_admin", "admin"];

function App() {
  const [account, setAccount] = useState<Account | null>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [notice, setNotice] = useState("");
  const [checking, setChecking] = useState(true);
  const currentAccount = useRef<Account | null>(null);
  const sessionCheck = useRef<AbortController>(null);

  const endSession = useCallback((message: string) => {
    sessionCheck.current?.abort();
    resetApiSession();
    currentAccount.current = null;
    setAccount(null);
    setChecking(false);
    setError("");
    setNotice(message);
    window.history.replaceState(null, "", "/login");
  }, []);

  useEffect(() => {
    const expired = () => endSession("Сессия завершена. Войдите снова.");
    const checkSession = async () => {
      if (sessionCheck.current) return;
      const controller = new AbortController();
      sessionCheck.current = controller;
      setChecking(true);
      setError("");
      try {
        const next = await accountsApi.me(controller.signal);
        if (controller.signal.aborted) return;
        const previous = currentAccount.current;
        if (previous && (previous.id !== next.id || previous.role !== next.role)) {
          resetApiSession();
        }
        currentAccount.current = next;
        setAccount(next);
      } catch (error) {
        if (!controller.signal.aborted) setError(apiErrorText(error));
      } finally {
        if (sessionCheck.current === controller) {
          sessionCheck.current = null;
          if (!controller.signal.aborted) setChecking(false);
        }
      }
    };
    const checkSignedInSession = () => {
      if (currentAccount.current) void checkSession();
    };
    const onNavigation = () => {
      if ([adminPath, adminAgentsPath, adminDocumentsPath, adminAuditPath, adminStatusPath, adminSettingsPath].includes(window.location.pathname)) {
        checkSignedInSession();
      }
    };
    const onVisibility = () => {
      if (document.visibilityState === "visible") checkSignedInSession();
    };
    const onRestore = (event: PageTransitionEvent) => {
      if (event.persisted) checkSignedInSession();
    };
    window.addEventListener("session-expired", expired);
    window.addEventListener("popstate", onNavigation);
    window.addEventListener("pageshow", onRestore);
    document.addEventListener("visibilitychange", onVisibility);
    void checkSession();
    return () => {
      sessionCheck.current?.abort();
      sessionCheck.current = null;
      window.removeEventListener("session-expired", expired);
      window.removeEventListener("popstate", onNavigation);
      window.removeEventListener("pageshow", onRestore);
      document.removeEventListener("visibilitychange", onVisibility);
    };
  }, [attempt, endSession]);

  const sessionPending = checking || !!error;
  return (
    <>
      {sessionPending && (
        <main className="session-status flex h-dvh flex-col items-center justify-center gap-3 bg-(--paper) p-4">
          <BookOpen size={36} strokeWidth={1.5} aria-hidden="true" />
          <span className="eyebrow">ЧТЕНИЕ ДОКУМЕНТОВ</span>
          {error ? <ErrorState message={error} onRetry={() => setAttempt((value) => value + 1)} />
            : <LoadingState>Проверка входа…</LoadingState>}
        </main>
      )}
      {account && (
        <div className={sessionPending ? "hidden" : "contents"}>
          <SignedInApp
            key={`${account.id}:${account.role}`}
            account={account}
            sessionPending={sessionPending}
            onLogout={() => endSession("Вы вышли из аккаунта.")}
          />
        </div>
      )}
      {account === null && !sessionPending && <LoginPage notice={notice} onLogin={(nextAccount) => {
        resetApiSession();
        currentAccount.current = nextAccount;
        setNotice("");
        setAccount(nextAccount);
      }} />}
    </>
  );
}

function SignedInApp({
  account,
  sessionPending,
  onLogout,
}: {
  account: Account;
  sessionPending: boolean;
  onLogout: () => void;
}) {
  const [path, setPath] = useState(window.location.pathname);
  const [visited, setVisited] = useState<Set<string>>(() => new Set([window.location.pathname]));
  const navigationGuard = useRef<() => boolean>(() => true);
  const navigationProtection = useMemo(() => ({
    canLeave: () => navigationGuard.current(),
    register: (guard: () => boolean) => {
      navigationGuard.current = guard;
      return () => { navigationGuard.current = () => true; };
    },
  }), []);
  const navigationIndex = useRef(0);
  const navigationPath = useRef(path);
  const skipNavigationGuard = useRef(false);
  useEffect(() => {
    window.history.replaceState({ ...window.history.state, docReaderIndex: 0 }, "");
    const update = () => {
      const nextIndex = window.history.state?.docReaderIndex;
      if (skipNavigationGuard.current) skipNavigationGuard.current = false;
      else if (!navigationGuard.current()) {
        if (typeof nextIndex === "number" && nextIndex !== navigationIndex.current) {
          skipNavigationGuard.current = true;
          window.history.go(navigationIndex.current - nextIndex);
        } else window.history.replaceState({ ...window.history.state, docReaderIndex: navigationIndex.current }, "", navigationPath.current);
        return;
      }
      if (typeof nextIndex === "number") navigationIndex.current = nextIndex;
      navigationPath.current = window.location.pathname;
      setPath(window.location.pathname);
      setVisited((current) => new Set([...current, window.location.pathname]));
    };
    window.addEventListener("popstate", update);
    if (window.location.pathname === "/" || window.location.pathname === "/login") {
      window.history.replaceState(null, "", guidePath);
      update();
    }
    return () => window.removeEventListener("popstate", update);
  }, []);
  const navigate = (next: string) => {
    if (next === path || !navigationGuard.current()) return;
    skipNavigationGuard.current = true;
    window.history.pushState({ docReaderIndex: navigationIndex.current + 1 }, "", next);
    window.dispatchEvent(new PopStateEvent("popstate"));
  };
  const canUseChats = chatRoles.includes(account.role);
  const agentChatId = /^\/agents\/chats\/([0-9a-f-]{36})$/i.exec(path)?.[1];
  const agentsDenied = canUseChats ? undefined : "У вашей роли нет доступа к агентам.";
  const routes = [
    { path: "/chat", title: "Чат", icon: <MessageSquare className="size-10 p-1" />,
      page: <ChatPage />, denied: canUseChats ? undefined : "У вашей роли нет доступа к чату." },
    { path: agentsPath, title: "Агенты", icon: <Bot className="size-10 p-1" />,
      page: <AgentsPage onOpenChat={id => navigate(`${agentsPath}/chats/${encodeURIComponent(id)}`)} />,
      denied: agentsDenied },
    { path: guidePath, title: "Руководство", icon: <BookOpen className="size-10 p-1" />, page: null },
    { path: adminPath, title: "Аккаунты", icon: <Users className="size-10 p-1" />,
      page: <Suspense fallback={<LoadingState>Загрузка аккаунтов…</LoadingState>}>
        <AccountsPage currentAccountId={account.id} />
      </Suspense>,
      denied: account.role === "admin" ? undefined : "Доступ разрешён только администратору." },
    { path: adminAgentsPath, title: "Управление агентами", icon: <Bot className="size-10 p-1" />,
      page: <AdminSessionGate pending={sessionPending}><Suspense fallback={<LoadingState>Загрузка редактора…</LoadingState>}>
        <AdminAgentsPage navigationGuard={navigationProtection} />
      </Suspense></AdminSessionGate>,
      denied: account.role === "admin" ? undefined : "Доступ разрешён только администратору." },
    { path: adminDocumentsPath, title: "Документы и индексация", icon: <Files className="size-10 p-1" />,
      page: <AdminSessionGate pending={sessionPending}><Suspense fallback={<LoadingState>Загрузка документов…</LoadingState>}>
        <AdminDocumentsPage canRegister={account.role === "admin"} />
      </Suspense></AdminSessionGate>,
      denied: ["admin", "knowledge_admin"].includes(account.role) ? undefined : "У вашей роли нет доступа к управлению документами." },
    { path: adminAuditPath, title: "Журнал аудита", icon: <ClipboardList className="size-10 p-1" />,
      page: <Suspense fallback={<LoadingState>Загрузка журнала аудита…</LoadingState>}>
        <AdminAuditPage />
      </Suspense>,
      denied: ["admin", "auditor"].includes(account.role) ? undefined : "У вашей роли нет доступа к журналу аудита." },
    { path: adminStatusPath, title: "Состояние сервисов", icon: <Activity className="size-10 p-1" />,
      page: <Suspense fallback={<LoadingState>Загрузка панели состояния…</LoadingState>}>
        <AdminStatusPage />
      </Suspense>,
      denied: account.role === "admin" ? undefined : "Доступ разрешён только администратору." },
    { path: adminSettingsPath, title: "Эксплуатационные лимиты", icon: <SlidersHorizontal className="size-10 p-1" />,
      page: <AdminSessionGate pending={sessionPending}><Suspense fallback={<LoadingState>Загрузка настроек…</LoadingState>}>
        <AdminSettingsPage />
      </Suspense></AdminSessionGate>,
      denied: account.role === "admin" ? undefined : "Доступ разрешён только администратору." },
    { path: "/account", title: "Мой аккаунт", icon: <UserRound className="size-10 p-1" />,
      page: <AccountPage account={account} onLogout={onLogout} /> },
  ];
  const allowedRoutes = routes.filter((route) => !route.denied);
  const guide = <Suspense fallback={<LoadingState>Загрузка руководства…</LoadingState>}>
    <TutorialPage role={account.role} screens={allowedRoutes} onNavigate={navigate} />
  </Suspense>;
  const pages = allowedRoutes.map((route, id) => ({
    id, title: route.title, icon: route.icon, isDetailed: false,
    isSelected: route.path === path || (route.path === agentsPath && !!agentChatId), onClick: () => navigate(route.path),
    containedPage: route.path === guidePath ? guide : route.page,
  }));
  const activeRoute = routes.find((route) => route.path === path);
  const routeError = agentChatId ? agentsDenied : activeRoute?.denied ?? (activeRoute ? undefined : "Страница не найдена.");
  return (
    <main className="app-shell flex h-dvh w-full min-w-0 flex-col overflow-hidden">
      <div className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
        <Pan pages={pages.slice(0, -1)} footerPage={pages.at(-1)} accountName={account.username} accountRole={roleLabels[account.role]} />
        <div className="workspace-panel flex min-h-0 min-w-0 flex-1 overflow-hidden">
        {routeError && <section className="p-5">
          <ErrorState message={routeError} />
          <button type="button" className="primary-button" onClick={() => navigate(guidePath)}>На главную</button>
        </section>}
        {agentChatId && !agentsDenied && !sessionPending && <AgentChatPage key={agentChatId} chatId={agentChatId} />}
        {allowedRoutes.filter((route) => [adminAgentsPath, adminDocumentsPath, adminSettingsPath].includes(route.path) ? path === route.path : [adminPath, adminAuditPath, adminStatusPath, agentsPath].includes(route.path)
          ? path === route.path && !sessionPending
          : visited.has(route.path) || route.path === path).map((route) => (
          <div key={route.path} className={"flex min-h-0 min-w-0 flex-1 " + (path !== route.path ? "hidden" : "")}>
            {route.path === guidePath ? guide : route.page}
          </div>
        ))}
        </div>
      </div>
    </main>
  );
}

export default App;

// Keep an already-open draft during temporary session revalidation. Identity or
// role changes remount SignedInApp and remove it; first access still waits.
function AdminSessionGate({ pending, children }: { pending: boolean; children: React.ReactNode }) {
  const [opened, setOpened] = useState(!pending);
  if (!pending && !opened) setOpened(true);
  return !pending || opened ? children : null;
}
