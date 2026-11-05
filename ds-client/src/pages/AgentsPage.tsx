import { useEffect, useRef, useState } from "react";
import { isAxiosError } from "axios";
import { agentsApi } from "../api/agents";
import { apiErrorText } from "../api";
import type { AgentResponse } from "../api/generated";
import { EmptyState, ErrorState, LoadingState } from "../components/AsyncState";

export function AgentsPage({ onOpenChat }: { onOpenChat: (id: string) => void }) {
  const [agents, setAgents] = useState<AgentResponse[]>();
  const [loadError, setLoadError] = useState("");
  const [createError, setCreateError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [creating, setCreating] = useState<string>();
  const creation = useRef<AbortController>(null);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void agentsApi.list(signal).then((items) => {
      if (!controller.signal.aborted) setAgents(items);
    }).catch(error => {
      if (!controller.signal.aborted) setLoadError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [attempt]);

  useEffect(() => () => creation.current?.abort(), []);

  const startChat = async (agentId: string) => {
    if (creation.current) return;
    const controller = new AbortController();
    creation.current = controller;
    setCreating(agentId);
    setCreateError("");
    try {
      const chat = await agentsApi.createChat({ agentId }, controller.signal);
      if (!controller.signal.aborted) onOpenChat(chat.id);
    } catch (error) {
      if (controller.signal.aborted) return;
      const status = isAxiosError(error) ? error.response?.status : undefined;
      if (status === 403) setAgents([]);
      if (status === 404) setAgents(items => items?.filter(agent => agent.id !== agentId));
      setCreateError(status === 403 || status === 404 ? "Агент больше недоступен." : apiErrorText(error));
    } finally {
      creation.current = null;
      if (!controller.signal.aborted) setCreating(undefined);
    }
  };

  return (
    <section aria-labelledby="agents-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
      <div className="settings-card mx-auto flex max-w-3xl flex-col gap-4">
        <h2 id="agents-title">Доступные агенты</h2>
        {loadError ? <ErrorState message={loadError} onRetry={() => {
          setLoadError("");
          setAttempt(value => value + 1);
        }} /> : !agents && <LoadingState>Загрузка агентов…</LoadingState>}
        {createError && <ErrorState message={createError} />}
        {agents?.length === 0 && <EmptyState>Доступных агентов нет.</EmptyState>}
        {agents && agents.length > 0 && (
          <ul className="flex flex-col gap-3">
            {agents.map(agent => (
              <li key={agent.id} className="rounded-lg border border-(--line) p-4">
                <h3 className="break-words font-semibold">{agent.name}</h3>
                <p className="mt-1 whitespace-pre-wrap break-words text-sm">{agent.description}</p>
                <button type="button" className="primary-button disabled:opacity-50" disabled={!!creating}
                  onClick={() => void startChat(agent.id)}>
                  {creating === agent.id ? "Создание диалога…" : "Начать диалог"}
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}
