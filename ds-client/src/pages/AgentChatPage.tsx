import { useEffect, useState } from "react";
import { agentsApi } from "../api/agents";
import { apiErrorText } from "../api";
import type { AgentChatResponse } from "../api/generated";
import { ErrorState, LoadingState } from "../components/AsyncState";
import { ChatConversation } from "../components/ChatConversation";

export function AgentChatPage({ chatId }: { chatId: string }) {
  const [chat, setChat] = useState<AgentChatResponse>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void agentsApi.getChat(chatId, signal).then(result => {
      if (!controller.signal.aborted) setChat(result);
    }).catch(error => {
      if (!controller.signal.aborted) setError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [attempt, chatId]);

  if (chat) return <ChatConversation initialChat={chat} />;
  return <div className="p-5">
    {error ? <ErrorState message={error} onRetry={() => {
      setError("");
      setAttempt(value => value + 1);
    }} /> : <LoadingState>Загрузка диалога…</LoadingState>}
  </div>;
}
