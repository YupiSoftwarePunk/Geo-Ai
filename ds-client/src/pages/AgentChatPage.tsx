import { useEffect, useState } from "react";
import { agentsApi } from "../api/agents";
import { apiErrorText } from "../api";
import type { AgentChatResponse } from "../api/generated";
import { ErrorState, LoadingState } from "../components/AsyncState";
import { ChatConversation } from "./ChatPage";

export function AgentChatPage({ chatId }: { chatId: string }) {
  const [chat, setChat] = useState<AgentChatResponse>();
  const [samplingEnabled, setSamplingEnabled] = useState(false);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void agentsApi.getChat(chatId, signal).then(async result => {
      if (controller.signal.aborted) return;
      setChat(result);
      // The public agent DTO exposes the template's display name. Tool authorization stays on the server.
      const agent = await agentsApi.getAgent(result.agentId, signal).catch(() => undefined);
      if (!controller.signal.aborted) setSamplingEnabled(agent?.status === "active" && agent.name.trim() === "Геолог");
    }).catch(error => {
      if (!controller.signal.aborted) setError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [attempt, chatId]);

  if (chat) return <ChatConversation initialChat={chat} samplingEnabled={samplingEnabled} />;
  return <div className="p-5">
    {error ? <ErrorState message={error} onRetry={() => {
      setError("");
      setAttempt(value => value + 1);
    }} /> : <LoadingState>Загрузка диалога…</LoadingState>}
  </div>;
}
