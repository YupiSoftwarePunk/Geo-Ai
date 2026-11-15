import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { isAxiosError } from "axios";
import { adminAgentsApi } from "../api/adminAgents";
import { apiErrorText } from "../api";
import type { AgentConfigurationResponse, AgentStatus, AgentVersionResponse } from "../api/generated";
import { EmptyState, ErrorState, LoadingState } from "../components/AsyncState";
import { AgentEditor, type NavigationProtection } from "./AgentEditor";

const statusLabels: Record<AgentStatus, string> = { draft: "Черновик", active: "Активен", disabled: "Отключён" };
const date = (value: string) => new Date(value).toLocaleString("ru-RU");
const denied = (error: unknown) => isAxiosError(error) && error.response?.status === 403;

export function AdminAgentsPage({ navigationGuard }: { navigationGuard: NavigationProtection }) {
  const [agents, setAgents] = useState<AgentConfigurationResponse[]>();
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [selected, setSelected] = useState<string>();
  const [forbidden, setForbidden] = useState(false);
  const [creating, setCreating] = useState(false);
  const [creationAttempt, setCreationAttempt] = useState(0);
  const onForbidden = useCallback(() => { setAgents(undefined); setSelected(undefined); setForbidden(true); }, []);

  useEffect(() => {
    if (forbidden) return;
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void adminAgentsApi.list(signal).then(items => {
      if (!controller.signal.aborted) {
        setAgents(current => current ? [...current, ...items.filter(item => !current.some(agent => agent.id === item.id))] : items);
      }
    }).catch(error => {
      if (controller.signal.aborted) return;
      if (denied(error)) onForbidden();
      else setError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [attempt, forbidden, onForbidden]);

  const refresh = () => {
    if (!navigationGuard.canLeave()) return;
    setAgents(undefined); setSelected(undefined); setCreating(false); setError(""); setAttempt(value => value + 1);
  };
  const onSaved = useCallback((saved: AgentConfigurationResponse) => {
    setAgents(items => [saved, ...(items ?? []).filter(item => item.id !== saved.id)]);
    setCreating(false); setSelected(saved.id);
  }, []);
  return (
    <section aria-labelledby="admin-agents-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
      <div className="settings-card mx-auto flex max-w-5xl flex-col gap-4">
        <h2 id="admin-agents-title" className="text-2xl font-bold">Управление агентами</h2>
        {forbidden ? <ErrorState message="Доступ к управлению агентами запрещён сервером." /> : <>
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <button type="button" className="primary-button" onClick={() => {
              if (!navigationGuard.canLeave()) return;
              setSelected(undefined); setCreating(true); setCreationAttempt(value => value + 1);
            }}>Создать агента</button>
            <button type="button" className="text-sm underline" onClick={refresh}>Обновить список</button>
          </div>
          {creating && <AgentEditor key={creationAttempt} modelSuggestions={[...new Set(agents?.map(agent => agent.model.model))]}
            navigationGuard={navigationGuard} onCancel={() => setCreating(false)} onSaved={onSaved} onForbidden={onForbidden} />}
          {error ? <ErrorState message={error} onRetry={refresh} /> : !agents && <LoadingState>Загрузка конфигураций…</LoadingState>}
          {agents?.length === 0 && <EmptyState>Агенты ещё не созданы.</EmptyState>}
          {agents && agents.length > 0 && <ul aria-label="Конфигурации агентов" className="flex flex-col gap-3">
            {agents.map(agent => <li key={agent.id} className="min-w-0 rounded-lg border border-(--line) p-4">
              <h3 className="break-words font-semibold">{agent.name}</h3>
              <p className="whitespace-pre-wrap break-words text-sm">{agent.description}</p>
              <p className="text-sm">{statusLabels[agent.status]} · Версия {agent.instructionsVersion}</p>
              <p className="break-words text-xs">Автор: {agent.updatedByUserId} · <time dateTime={agent.updatedAtUtc}>{date(agent.updatedAtUtc)}</time></p>
              <button type="button" className="mt-2 underline" aria-pressed={selected === agent.id}
                onClick={() => {
                  if (selected === agent.id && !creating) return;
                  if (!navigationGuard.canLeave()) return;
                  setCreating(false); setSelected(agent.id);
                }}>Просмотреть «{agent.name}»</button>
            </li>)}
          </ul>}
          {selected && <AgentDetails key={`${attempt}:${selected}`} agentId={selected} onForbidden={onForbidden} navigationGuard={navigationGuard} onSaved={onSaved} />}
        </>}
      </div>
    </section>
  );
}

function AgentDetails({ agentId, onForbidden, navigationGuard, onSaved }: {
  agentId: string; onForbidden: () => void; navigationGuard: NavigationProtection; onSaved: (saved: AgentConfigurationResponse) => void;
}) {
  const [configuration, setConfiguration] = useState<AgentConfigurationResponse>();
  const [versions, setVersions] = useState<AgentVersionResponse[]>();
  const [attempt, setAttempt] = useState(0);
  const [error, setError] = useState("");
  const [versionId, setVersionId] = useState("");
  const [snapshot, setSnapshot] = useState<AgentConfigurationResponse>();
  const [versionError, setVersionError] = useState("");
  const [versionAttempt, setVersionAttempt] = useState(0);
  const [editing, setEditing] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => { heading.current?.focus(); }, []);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void Promise.all([adminAgentsApi.get(agentId, signal), adminAgentsApi.versions(agentId, signal)])
      .then(([current, history]) => {
        if (controller.signal.aborted) return;
        setConfiguration(current); setVersions(history);
      }).catch(error => {
        if (controller.signal.aborted) return;
        if (denied(error)) onForbidden();
        else setError(apiErrorText(error));
      });
    return () => controller.abort();
  }, [agentId, attempt, onForbidden]);

  useEffect(() => {
    if (!versionId) return;
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void adminAgentsApi.getVersion(agentId, versionId, signal).then(version => {
      if (!controller.signal.aborted) setSnapshot(version.configuration);
    }).catch(error => {
      if (controller.signal.aborted) return;
      if (denied(error)) onForbidden();
      else setVersionError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [agentId, versionId, versionAttempt, onForbidden]);

  const reload = () => {
    if (!navigationGuard.canLeave()) return;
    setEditing(false);
    setConfiguration(undefined); setVersions(undefined); setError("");
    setVersionId(""); setSnapshot(undefined); setVersionError(""); setAttempt(value => value + 1);
  };
  return <section aria-labelledby="agent-details-title" className="min-w-0 border-t border-(--line) pt-4">
    <h3 id="agent-details-title" ref={heading} tabIndex={-1} className="text-xl font-semibold">Конфигурация и версии</h3>
    {error ? <ErrorState message={error} onRetry={reload} /> : !configuration || !versions
      ? <LoadingState>Загрузка конфигурации и версий…</LoadingState> : <>
        <button type="button" className="my-3 underline" onClick={reload}>Прочитать текущую конфигурацию</button>
        {!editing && !versionId && <button type="button" className="primary-button my-3 block" onClick={() => setEditing(true)}>Редактировать агента</button>}
        <label className="flex flex-col gap-1 text-sm">Версия для просмотра
          <select value={versionId} onChange={event => {
            if (!navigationGuard.canLeave()) return;
            setEditing(false); setSnapshot(undefined); setVersionError(""); setVersionId(event.target.value);
          }}>
            <option value="">Текущая конфигурация</option>
            {versions.map(version => <option key={version.id} value={version.id}>
              {version.configuration.instructionsVersion} · {statusLabels[version.configuration.status]} · {date(version.configuration.updatedAtUtc)}
            </option>)}
          </select>
        </label>
        {versions.length === 0 && <EmptyState>История версий пуста.</EmptyState>}
        {editing && <AgentEditor configuration={configuration} navigationGuard={navigationGuard}
          onCancel={() => setEditing(false)} onForbidden={onForbidden} onSaved={saved => {
            setEditing(false); setConfiguration(saved); setVersions(undefined); setAttempt(value => value + 1); onSaved(saved);
          }} />}
        {!editing && (versionId ? versionError
          ? <ErrorState message={versionError} onRetry={() => { setVersionError(""); setVersionAttempt(value => value + 1); }} />
          : snapshot ? <Configuration configuration={snapshot} historical /> : <LoadingState>Загрузка версии…</LoadingState>
          : <Configuration configuration={configuration} />)}
      </>}
  </section>;
}

function Field({ title, children }: { title: string; children: ReactNode }) {
  return <div className="min-w-0"><dt className="text-sm text-(--muted)">{title}</dt>
    <dd className="whitespace-pre-wrap [overflow-wrap:anywhere]">{children}</dd></div>;
}

function Configuration({ configuration: c, historical = false }: { configuration: AgentConfigurationResponse; historical?: boolean }) {
  return <div className="mt-4 min-w-0">
    <h4 className="font-semibold">{historical ? "Сохранённая версия (только просмотр)" : "Текущая конфигурация (только просмотр)"}</h4>
    <dl className="mt-3 grid min-w-0 gap-3">
      <Field title="Имя">{c.name}</Field>
      <Field title="Описание">{c.description || "—"}</Field>
      <Field title="Статус">{statusLabels[c.status]}</Field>
      <Field title="Версия инструкций">{c.instructionsVersion}</Field>
      <Field title="Автор">{c.updatedByUserId}</Field>
      <Field title="Дата изменения"><time dateTime={c.updatedAtUtc}>{date(c.updatedAtUtc)}</time></Field>
      <Field title="Системные инструкции">{c.systemInstructions || "—"}</Field>
      <Field title="Модель">{c.model.model}</Field>
      <Field title="Контекст (токены)">{c.model.contextTokens ?? "По настройкам сервера"}</Field>
      <Field title="Температура">{c.model.temperature ?? "По настройкам сервера"}</Field>
      <Field title="Максимум токенов ответа">{c.model.maxOutputTokens ?? "По настройкам сервера"}</Field>
      <Field title="Источники знаний (ID)">{c.knowledgeSourceIds.join("\n") || "Не выбраны"}</Field>
      <Field title="Разрешённые инструменты">{c.allowedTools.join("\n") || "Не выбраны"}</Field>
      <Field title="Формат ответа">{c.responseFormat}</Field>
      <Field title="Назначенные пользователи (ID)">{c.access.userIds.join("\n") || "Не назначены"}</Field>
      <Field title="Назначенные группы (ID)">{c.access.groupIds.join("\n") || "Не назначены"}</Field>
    </dl>
  </div>;
}
