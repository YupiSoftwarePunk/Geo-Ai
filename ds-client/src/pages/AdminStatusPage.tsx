import { isAxiosError } from "axios";
import { useEffect, useState } from "react";
import { apiErrorText } from "../api";
import { readSystemStatus, type ServiceHealth } from "../api/systemStatus";
import { ErrorState, LoadingState } from "../components/AsyncState";

const services = [
  ["backend", "Backend"], ["model", "Модель"], ["postgres", "PostgreSQL"], ["qdrant", "Qdrant"],
] as const;
const serviceLabels: Record<ServiceHealth | "checking", { text: string; color: string }> = {
  checking: { text: "Проверяется", color: "text-(--muted)" },
  healthy: { text: "Доступен", color: "text-green-800" },
  degraded: { text: "Работает с ограничениями", color: "text-amber-800" },
  unhealthy: { text: "Недоступен", color: "text-red-700" },
  unknown: { text: "Неизвестно", color: "text-(--muted)" },
};

type Snapshot = NonNullable<Awaited<ReturnType<typeof readSystemStatus>>>;
type StatusResult = { snapshot: Snapshot } | { error: string };

export function AdminStatusPage() {
  const [attempt, setAttempt] = useState(0);
  const [result, setResult] = useState<StatusResult>();
  const [lastUpdated, setLastUpdated] = useState<Date>();
  const snapshot = result && "snapshot" in result ? result.snapshot : undefined;
  const checking = !result;

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void readSystemStatus(signal).then(snapshot => {
      if (controller.signal.aborted) return;
      if (!snapshot) {
        setResult({ error: "API состояния недоступен. Сервер вернул некорректный ответ." });
        return;
      }
      setLastUpdated(new Date());
      setResult({ snapshot });
    }).catch(error => {
      if (controller.signal.aborted) return;
      const denied = isAxiosError(error) && error.response?.status === 403;
      setResult({ error: denied ? "Доступ к API состояния запрещён."
        : `API состояния недоступен. ${apiErrorText(error, { includeResponseDetails: false })}` });
    });
    return () => controller.abort();
  }, [attempt]);

  const countText = (count: number | null | undefined) => checking ? "Проверяется" : count?.toLocaleString("ru-RU") ?? "Неизвестно";

  return <section aria-labelledby="status-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
    <div className="settings-card mx-auto grid max-w-4xl gap-5">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="grid gap-1">
          <h2 id="status-title">Состояние сервисов</h2>
          <p className="text-sm text-(--muted)">Последняя успешная проверка: {lastUpdated
            ? <time dateTime={lastUpdated.toISOString()}>{lastUpdated.toLocaleString("ru-RU")}</time>
            : "—"}</p>
        </div>
        <button type="button" className="primary-button disabled:opacity-50" disabled={checking} onClick={() => {
          setResult(undefined);
          setAttempt(value => value + 1);
        }}>Обновить состояние</button>
      </div>

      {checking && <LoadingState>Проверяем состояние сервисов и очереди…</LoadingState>}
      {result && "error" in result && <ErrorState message={result.error} />}

      <ul aria-label="Сервисы" className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {services.map(([key, label]) => {
          const health = serviceLabels[checking ? "checking" : snapshot?.[key] ?? "unknown"];
          return <li key={key} className="flex min-w-0 flex-wrap items-baseline justify-between gap-2 rounded-lg border border-(--line) p-4">
            <span className="font-semibold">{label}</span>
            <span className={`text-sm font-medium ${health.color}`}>{health.text}</span>
          </li>;
        })}
      </ul>

      <section aria-labelledby="processing-title" className="grid gap-2">
        <h3 id="processing-title" className="text-lg font-semibold">Обработка документов</h3>
        <dl className="grid gap-3 sm:grid-cols-2">
          <div><dt>В очереди</dt><dd>{countText(snapshot?.queuedJobs)}</dd></div>
          <div><dt>В обработке</dt><dd>{countText(snapshot?.processingJobs)}</dd></div>
        </dl>
      </section>
    </div>
  </section>;
}
