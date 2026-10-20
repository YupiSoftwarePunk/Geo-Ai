"use client";
import { useState } from "react";
import { Pan } from "./components/Pan";
import type { IPanButton } from "./components/PanButton";
import { BookOpen, MessageSquare } from "lucide-react";
import type { IPanPage } from "./components/PanPage";
import { ChatPage } from "./pages/ChatPage";
import { TutorialPage } from "./pages/TutorialPage";

function App() {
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
  ]);
  const [SelectedPageId, setSelectedPageId] = useState<number | undefined>(
    PanPages.find((x) => x.isSelected)?.id,
  );

  return (
    <main className="flex h-dvh w-full min-w-0 overflow-hidden bg-(--paper)">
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
    </main>
  );
}

export default App;
