import { isAxiosError } from "axios";
import { useEffect, useState } from "react";
import { apiErrorText } from "../api";
import { readAuditEventsPage } from "../api/auditEvents";
import { EmptyState, ErrorState, LoadingState } from "../components/AsyncState";

type AuditPage = NonNullable<Awaited<ReturnType<typeof readAuditEventsPage>>>;
type PageState = { page: AuditPage } | { error: string; denied?: boolean };

export function AdminAuditPage() {
  const [offsets, setOffsets] = useState([0]);
  const offset = offsets[offsets.length - 1];

  return <section aria-labelledby="audit-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
    <div className="settings-card mx-auto flex max-w-6xl flex-col gap-4">
      <h2 id="audit-title">Журнал аудита</h2>
      <AuditPageContent key={offset} offset={offset} pageNumber={offsets.length}
        onPrevious={() => setOffsets(offsets.slice(0, -1))}
        onNext={next => setOffsets([...offsets, next])} />
    </div>
  </section>;
}

function AuditPageContent({ offset, pageNumber, onPrevious, onNext }: {
  offset: number; pageNumber: number; onPrevious: () => void; onNext: (offset: number) => void;
}) {
  const [state, setState] = useState<PageState>();
  const [attempt, setAttempt] = useState(0);
  const page = state && "page" in state ? state.page : undefined;
  const error = state && "error" in state ? state : undefined;

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void readAuditEventsPage(offset, signal).then(result => {
      if (controller.signal.aborted) return;
      setState(result ? { page: result } : { error: "Сервер вернул неполную или некорректную страницу журнала." });
    }).catch(error => {
      if (controller.signal.aborted) return;
      const denied = isAxiosError(error) && error.response?.status === 403;
      setState({
        error: denied ? "У вас нет доступа к журналу аудита." : apiErrorText(error, { includeResponseDetails: false }),
        denied,
      });
    });
    return () => controller.abort();
  }, [offset, attempt]);

  const nextOffset = page?.nextOffset;
  return <>
    {!state && <LoadingState>Загрузка журнала аудита…</LoadingState>}
    {error && <ErrorState message={error.error} onRetry={error.denied ? undefined : () => {
      setState(undefined);
      setAttempt(attempt + 1);
    }} />}
    {page && (page.items.length === 0
      ? <EmptyState>{offset === 0 ? "Нет назначенных вам событий аудита." : "На этой странице нет событий аудита."}</EmptyState>
      : <div className="overflow-x-auto">
        <table aria-label="Назначенные события аудита" className="w-full text-left text-sm">
          <thead className="border-b border-(--line)"><tr>
            <th scope="col" className="p-2">Время (UTC)</th>
            <th scope="col" className="p-2">Автор</th>
            <th scope="col" className="p-2">Тип события</th>
            <th scope="col" className="p-2">Объект изменения</th>
            <th scope="col" className="p-2">Request ID</th>
          </tr></thead>
          <tbody>{page.items.map(event => <tr key={event.id} className="border-b border-(--line)">
            <td className="p-2 align-top"><time dateTime={event.occurredAtUtc}>
              {new Date(event.occurredAtUtc).toLocaleString("ru-RU", { timeZone: "UTC" })}
            </time></td>
            <td className="p-2 align-top [overflow-wrap:anywhere]">{event.actorUserId ?? "Не указан"}</td>
            <td className="p-2 align-top [overflow-wrap:anywhere]">{event.action}</td>
            <td className="p-2 align-top [overflow-wrap:anywhere]"><div>{event.entityType}</div>{event.entityId}</td>
            <td className="p-2 align-top [overflow-wrap:anywhere]">{event.requestId ?? "Не указан"}</td>
          </tr>)}</tbody>
        </table>
      </div>)}
    {!error?.denied && (page || pageNumber > 1) &&
      <nav aria-label="Страницы журнала аудита" className="flex flex-wrap items-center gap-3 text-sm">
        <button type="button" className="underline disabled:opacity-50" disabled={pageNumber === 1} onClick={onPrevious}>Назад</button>
        <span>Страница {pageNumber}</span>
        <button type="button" className="underline disabled:opacity-50" disabled={nextOffset == null}
          onClick={() => { if (nextOffset != null) onNext(nextOffset); }}>Далее</button>
      </nav>}
  </>;
}
