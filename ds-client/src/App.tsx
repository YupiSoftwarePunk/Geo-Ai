"use client";
import { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { Pan } from "./components/Pan";
import type { IPanButton } from "./components/PanButton";
import { BookOpen, MessageSquare, UserRound, Users } from "lucide-react";
import type { IPanPage } from "./components/PanPage";
import { ChatPage } from "./pages/ChatPage";
import { TutorialPage } from "./pages/TutorialPage";
import { LoginPage } from "./pages/LoginPage";
import { AccountsPage } from "./pages/AccountsPage";
import { AccountPage } from "./pages/AccountPage";
import { accountsApi, type Account } from "./api";

function App() {
  const [account, setAccount] = useState<Account | null>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const expired = () => setAccount(null);
    window.addEventListener("session-expired", expired);
    void accountsApi
      .me(controller.signal)
      .then(setAccount)
      .catch((error) => {
        if (controller.signal.aborted) return;
        if (isAxiosError(error) && error.response?.status === 401)
          setAccount(null);
        else setError("Не удалось подключиться к серверу.");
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
        <span className="eyebrow">DOC READER</span>
        <p role={error ? "alert" : "status"}>{error || "Проверка входа…"}</p>
        {error && (
          <button
            className="primary-button"
            onClick={() => {
              setError("");
              setAttempt((value) => value + 1);
            }}
          >
            Попробовать снова
          </button>
        )}
      </main>
    );
  if (!account) return <LoginPage onLogin={setAccount} />;
  return (
    <SignedInApp
      key={account.id}
      account={account}
      onLogout={() => setAccount(null)}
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
    ...(account.role === "admin"
      ? [
          {
            id: 2,
            title: "Аккаунты",
            icon: <Users className="size-10 p-1" strokeWidth="2px" />,
            isDetailed: false,
            onClick: () => {},
            isSelected: false,
            containedPage: (
              <AccountsPage
                currentAccountId={account.id}
              />
            ),
          },
        ]
      : []),
    {
      id: 3,
      title: "Мой аккаунт",
      icon: <UserRound className="size-10 p-1" strokeWidth="2px" />,
      isDetailed: false,
      onClick: () => {},
      isSelected: false,
      containedPage: <AccountPage account={account} onLogout={onLogout} />,
    },
  ]);
  const [SelectedPageId, setSelectedPageId] = useState<number | undefined>(
    PanPages.find((x) => x.isSelected)?.id,
  );

  return (
    <main className="flex h-dvh w-full min-w-0 flex-col overflow-hidden bg-(--paper)">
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
