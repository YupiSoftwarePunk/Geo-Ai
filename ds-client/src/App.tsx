"use client";
import { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { Pan } from "./components/Pan";
import type { IPanButton } from "./components/PanButton";
import { BookOpen, LogOut, MessageSquare, Users } from "lucide-react";
import type { IPanPage } from "./components/PanPage";
import { ChatPage } from "./pages/ChatPage";
import { TutorialPage } from "./pages/TutorialPage";
import { LoginPage } from "./pages/LoginPage";
import { AccountsPage } from "./pages/AccountsPage";
import { accountsApi, type Account } from "./api";

function App() {
  const [account, setAccount] = useState<Account | null>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const expired = () => setAccount(null);
    window.addEventListener("session-expired", expired);
    void accountsApi.me(controller.signal).then(setAccount).catch((error) => {
      if (controller.signal.aborted) return;
      if (isAxiosError(error) && error.response?.status === 401) setAccount(null);
      else setError("Не удалось подключиться к серверу.");
    });
    return () => {
      controller.abort();
      window.removeEventListener("session-expired", expired);
    };
  }, [attempt]);

  if (account === undefined) return (
    <main className="flex h-dvh flex-col items-center justify-center gap-3 bg-(--paper) p-4">
      <p role={error ? "alert" : "status"}>{error || "Проверка входа…"}</p>
      {error && <button onClick={() => { setError(""); setAttempt((value) => value + 1); }}>Попробовать снова</button>}
    </main>
  );
  if (!account) return <LoginPage onLogin={setAccount} />;
  return <SignedInApp key={account.id} account={account} onLogout={() => setAccount(null)} />;
}

function SignedInApp({ account, onLogout }: { account: Account; onLogout: () => void }) {
  const [logoutError, setLogoutError] = useState("");
  const [loggingOut, setLoggingOut] = useState(false);
  const [PanButtons] = useState<IPanButton[]>([]);
  const [PanPages] = useState<IPanPage[]>([
    {
      id: 0,
      title: "Чат",
      icon: <MessageSquare className="size-10 p-1" strokeWidth={"2px"} />,
      isDetailed: false,
      onClick: function (): void {},
      isSelected: true,
      containedPage: <ChatPage></ChatPage>,
    },
    {
      id: 1,
      title: "Как пользоваться",
      icon: <BookOpen className="size-10 p-1" strokeWidth={"2px"} />,
      isDetailed: false,
      onClick: function (): void {},
      isSelected: false,
      containedPage: <TutorialPage />,
    },
    ...(account.role === "admin" ? [{
      id: 2,
      title: "Аккаунты",
      icon: <Users className="size-10 p-1" strokeWidth="2px" />,
      isDetailed: false,
      onClick: () => {},
      isSelected: false,
      containedPage: <AccountsPage />,
    }] : []),
  ]);
  const [SelectedPageId, setSelectedPageId] = useState<number | undefined>(
    PanPages.find((x) => x.isSelected)?.id,
  );

  return (
    <main className="flex h-dvh w-full min-w-0 flex-col overflow-hidden bg-(--paper)">
      <header className="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-(--input-border) bg-(--panel-surface) px-3 py-2 text-sm">
        <span className="min-w-0 [overflow-wrap:anywhere]">{account.username} · {account.role === "admin" ? "Администратор" : "Пользователь"}</span>
        <button type="button" disabled={loggingOut} className="flex items-center gap-1" onClick={async () => {
          setLoggingOut(true);
          setLogoutError("");
          try { await accountsApi.logout(); onLogout(); }
          catch { setLogoutError("Не удалось выйти. Попробуйте снова."); }
          finally { setLoggingOut(false); }
        }}><LogOut className="size-4" />{loggingOut ? "Выход…" : "Выйти"}</button>
        {logoutError && <p role="alert">{logoutError}</p>}
      </header>
      <div className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
      <Pan
        selectedPage={(id) => {
          setSelectedPageId(id);
        }}
        buttons={PanButtons}
        pages={PanPages}
      ></Pan>
      {PanPages.map((i) => (
        <div
          key={i.id}
          className={`flex min-h-0 min-w-0 flex-1 ${SelectedPageId !== i.id ? "hidden" : ""}`}
        >
          {i.containedPage}
        </div>
      ))}
      </div>
    </main>
  );
}

export default App;
