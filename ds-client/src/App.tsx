"use client";
import { useState, type ReactNode } from "react";
import { Pan } from "./components/Pan";
import type { IPanButton } from "./components/PanButton";
import { Cog, MessageSquare } from "lucide-react";
import type { IPanPage } from "./components/PanPage";
import { ChatPage } from "./pages/ChatPage";

function App() {
  const [PanButtons, setPanButtons] = useState<IPanButton[]>([]);
  const [PanPages, setPanPages] = useState<IPanPage[]>([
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
      title: "Параметры",
      icon: <Cog className="size-10 p-1" strokeWidth={"2px"} />,
      isDetailed: false,
      onClick: function (): void {},
      isSelected: false,
      containedPage: undefined,
    },
  ]);
  const [SelectedPageId, setSelectedPageId] = useState<number | undefined>(
    PanPages.find((x) => x.isSelected)?.id,
  );

  return (
    <main className="flex h-dvh overflow-hidden bg-(--paper)">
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
