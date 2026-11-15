import { useCallback, useEffect, useRef, useState } from "react";
import type { ChatSummaryResponse } from "../api";
import { ChatConversation } from "../components/ChatConversation";
import { OwnChatHistory } from "../components/OwnChatHistory";

export const ChatPage = () => {
  const [selection, setSelection] = useState<{ chat?: ChatSummaryResponse | null; version: number }>({ version: 0 });
  const [activity, setActivity] = useState({ chatId: undefined as string | undefined, hasDraft: false, busy: false, unavailable: false });
  const [historyWidth, setHistoryWidth] = useState(280);
  const [minimumWidth, setMinimumWidth] = useState(220);
  const [maximumWidth, setMaximumWidth] = useState(480);
  const [confirming, setConfirming] = useState(false);
  const [historyRevision, setHistoryRevision] = useState(0);
  const [historyTitle, setHistoryTitle] = useState<{ id: string; title: string }>();
  const workspace = useRef<HTMLDivElement>(null);
  const drag = useRef<{ x: number; width: number } | null>(null);
  const reportActivity = useCallback((next: typeof activity) => setActivity(next), []);
  const refreshHistory = useCallback(() => setHistoryRevision(current => current + 1), []);
  const reportTitle = useCallback((chat: { id: string; title: string }) => setHistoryTitle(chat), []);
  useEffect(() => {
    const element = workspace.current;
    if (!element) return;
    const observer = new ResizeObserver(() => {
      if (!element.clientWidth) return;
      const minimum = element.clientWidth < 600 ? 120 : 220;
      const maximum = Math.max(minimum, Math.min(480, element.clientWidth - (element.clientWidth < 600 ? 188 : 328)));
      setMinimumWidth(minimum);
      setMaximumWidth(maximum);
      setHistoryWidth(current => Math.max(minimum, Math.min(current, maximum)));
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  const resize = (width: number) => setHistoryWidth(Math.max(minimumWidth, Math.min(maximumWidth, width)));
  const choose = (chat: ChatSummaryResponse | null) => {
    setActivity({ chatId: chat?.id, hasDraft: false, busy: false, unavailable: false });
    setSelection(current => ({ chat, version: current.version + 1 }));
  };
  return <div ref={workspace} className="chat-workspace">
      <div className="chat-history-sidebar" style={{ width: historyWidth }}>
        <OwnChatHistory revision={historyRevision} activeChatId={activity.chatId} hasDraft={activity.hasDraft} disabled={activity.busy}
          onNew={() => choose(null)} onConfirmingChange={setConfirming} onActiveChat={reportTitle}
          onOpen={chat => {
            if (chat.id !== activity.chatId || activity.unavailable) choose(chat);
          }}
          onDeleted={id => { if (id === activity.chatId) choose(null); }} />
      </div>
      <div role="separator" tabIndex={0} aria-label="Ширина истории диалогов" aria-orientation="vertical"
        aria-controls="own-chat-history"
        aria-valuemin={minimumWidth} aria-valuemax={maximumWidth} aria-valuenow={historyWidth}
        className="history-resize-handle"
        onPointerDown={event => {
          if (event.button !== 0) return;
          drag.current = { x: event.clientX, width: historyWidth };
          event.currentTarget.setPointerCapture(event.pointerId);
          event.preventDefault();
        }}
        onPointerMove={event => { if (drag.current) resize(drag.current.width + event.clientX - drag.current.x); }}
        onPointerUp={event => { drag.current = null; event.currentTarget.releasePointerCapture(event.pointerId); }}
        onPointerCancel={() => { drag.current = null; }}
        onLostPointerCapture={() => { drag.current = null; }}
        onKeyDown={event => {
          const widths: Record<string, number> = { ArrowLeft: historyWidth - 20, ArrowRight: historyWidth + 20, Home: minimumWidth, End: maximumWidth };
          if (event.key in widths) { event.preventDefault(); resize(widths[event.key]); }
        }} />
    <ChatConversation key={selection.version} initialChat={selection.chat}
      historyTitle={historyTitle}
      historyBusy={confirming} onActivity={reportActivity} onHistoryChanged={refreshHistory} />
  </div>;
};
