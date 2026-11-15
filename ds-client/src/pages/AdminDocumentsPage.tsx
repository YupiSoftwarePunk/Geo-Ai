import { useCallback, useEffect, useRef, useState } from "react";
import { isAxiosError } from "axios";
import { apiErrorText } from "../api";
import { documentAdministrationApi as api, type IndexingJob } from "../api/documentAdministration";
import type { DocumentAdministrationResponse, KnowledgeSourceResponse, ProcessingIssue } from "../api/generated";
import { EmptyState, ErrorState, LoadingState } from "../components/AsyncState";

const statusLabels: Record<IndexingJob["status"], string> = {
  queued: "В очереди",
  processing: "Обрабатывается",
  succeeded: "Успешно",
  succeeded_with_warnings: "Успешно с предупреждениями",
  failed: "Ошибка",
};
const stageLabels = { extracting: "Извлечение текста", chunking: "Разбиение", indexing: "Индексация" };
const isActive = (item: { status: IndexingJob["status"] | null }) => item.status === "queued" || item.status === "processing";
const date = (value: string) => new Date(value).toLocaleString("ru-RU");
const size = (value: number) => `${value.toLocaleString("ru-RU")} байт`;

function useCollection<T>(read: (signal: AbortSignal) => Promise<T[]>, revision = 0) {
  const [state, setState] = useState<{ items?: T[]; error?: string; revision?: number }>({});
  const [attempt, setAttempt] = useState(0);
  const reload = () => {
    setState({});
    setAttempt(value => value + 1);
  };
  const updateItems = useCallback((previous: T[] | undefined, items: T[]) => {
    setState(current => previous && current.items === previous ? { ...current, items } : current);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void read(signal).then(items => {
      if (!controller.signal.aborted) setState({ items, revision });
    }).catch(error => {
      if (!controller.signal.aborted) setState({ error: apiErrorText(error), revision });
    });
    return () => controller.abort();
  }, [read, attempt, revision]);

  return { ...state, reload, updateItems, settled: state.revision === revision };
}

async function refreshActiveItems<T>(items: T[], getId: (item: T) => string, isTracked: (item: T) => boolean,
  read: (id: string, signal: AbortSignal) => Promise<T>, signal: AbortSignal) {
  return (await Promise.all(items.map(async item => {
    if (!isTracked(item)) return item;
    try {
      return await read(getId(item), signal);
    } catch (error) {
      if (isAxiosError(error) && [403, 404].includes(error.response?.status ?? 0)) return undefined;
      return item;
    }
  }))).filter(item => item !== undefined);
}

function useAction(onChange: () => void) {
  const request = useRef<AbortController | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  useEffect(() => () => request.current?.abort(), []);

  const run = async (operation: (signal: AbortSignal) => Promise<string>) => {
    if (request.current) return;
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const message = await operation(controller.signal);
      if (controller.signal.aborted) return;
      setNotice(message);
      onChange();
    } catch (error) {
      if (!controller.signal.aborted) setError(apiErrorText(error));
    } finally {
      request.current = null;
      if (!controller.signal.aborted) setBusy(false);
    }
  };
  return { busy, run, feedback: <>
    {error && <ErrorState message={error} />}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {busy && <LoadingState>Выполнение запроса…</LoadingState>}
  </> };
}

export function AdminDocumentsPage({ canRegister }: { canRegister: boolean }) {
  const [tab, setTab] = useState<"documents" | "jobs">("documents");
  const [revision, setRevision] = useState(0);
  const [selectedId, setSelectedId] = useState("");
  const [registering, setRegistering] = useState(false);
  const documents = useCollection(api.documents, revision);
  const jobs = useCollection(api.jobs, revision);
  const sources = useCollection(api.sources);
  const refresh = () => setRevision(value => value + 1);
  const selected = documents.items?.find(item => item.document.id === selectedId);
  const { items: currentJobs, settled: jobsSettled, updateItems: updateJobs } = jobs;
  const { items: currentDocuments, settled: documentsSettled, updateItems: updateDocuments } = documents;

  useEffect(() => {
    if (!documentsSettled || !jobsSettled) return;
    const activeDocuments = new Set(currentJobs?.filter(isActive).map(job => job.documentId));
    const tracksDocument = ({ document }: DocumentAdministrationResponse) =>
      isActive(document) || activeDocuments.has(document.id);
    if (!activeDocuments.size && !currentDocuments?.some(tracksDocument)) return;

    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
      const [nextJobs, nextDocuments] = await Promise.all([
        refreshActiveItems(currentJobs ?? [], job => job.id, isActive, api.getJob, signal),
        refreshActiveItems(currentDocuments ?? [], item => item.document.id, tracksDocument, api.getDocument, signal),
      ]);
      if (controller.signal.aborted) return;
      updateJobs(currentJobs, nextJobs);
      updateDocuments(currentDocuments, nextDocuments);
    }, 5_000);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [currentJobs, currentDocuments, jobsSettled, documentsSettled, updateJobs, updateDocuments]);

  return <section aria-labelledby="documents-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
    <div className="settings-card mx-auto flex max-w-5xl flex-col gap-4">
      <h2 id="documents-title">Документы и индексация</h2>
      <div className="flex flex-wrap items-center gap-4">
        <button type="button" className="aria-pressed:font-bold aria-pressed:underline" aria-pressed={tab === "documents"}
          onClick={() => setTab("documents")}>Документы</button>
        <button type="button" className="aria-pressed:font-bold aria-pressed:underline" aria-pressed={tab === "jobs"}
          onClick={() => setTab("jobs")}>Очередь индексации</button>
        <button type="button" className="ml-auto underline" onClick={() => { refresh(); sources.reload(); }}>Обновить данные</button>
      </div>
      {tab === "documents" && <section aria-label="Каталог документов" className="flex min-w-0 flex-col gap-3">
        {canRegister && documents.items && <button type="button" className="primary-button self-start"
          aria-expanded={registering} onClick={() => setRegistering(value => !value)}>
          {registering ? "Закрыть регистрацию" : "Зарегистрировать файл с NAS"}
        </button>}
        {canRegister && registering && documents.items && <Registration sources={sources} onChange={refresh} />}
        {documents.error ? <ErrorState message={documents.error} onRetry={documents.reload} />
          : !documents.items ? <LoadingState>Загрузка документов…</LoadingState>
          : documents.items.length === 0 ? <EmptyState>Доступных документов нет.</EmptyState>
          : <label className="flex flex-col gap-1 text-sm">Документ
            <select value={selected?.document.id ?? ""} onChange={event => setSelectedId(event.target.value)}>
              <option value="">Выберите документ</option>
              {documents.items.map(({ document }) => <option key={document.id} value={document.id}>
                {document.fileName ?? document.id} · {document.status ? statusLabels[document.status] : "Без задания"}
              </option>)}
            </select>
          </label>}
        {selected && <DocumentDetails key={selected.document.id} item={selected} sources={sources}
          job={jobs.items?.find(job => job.id === selected.document.lastJobId)} onChange={refresh} />}
      </section>}
      {tab === "jobs" && <section aria-label="Очередь индексации" className="min-w-0">
        {jobs.error ? <ErrorState message={jobs.error} onRetry={jobs.reload} />
          : !jobs.items ? <LoadingState>Загрузка очереди…</LoadingState>
          : jobs.items.length === 0 ? <EmptyState>Доступных заданий нет.</EmptyState>
          : <ul aria-label="Задания индексации" className="grid gap-3">
            {jobs.items.map(job => <JobCard key={job.id} job={job}
              document={documents.items?.find(item => item.document.id === job.documentId)?.document} onChange={refresh} />)}
          </ul>}
      </section>}
    </div>
  </section>;
}

type Sources = ReturnType<typeof useCollection<KnowledgeSourceResponse>>;

function Registration({ sources, onChange }: { sources: Sources; onChange: () => void }) {
  const files = useCollection(api.files);
  const [fileId, setFileId] = useState("");
  const [sourceIds, setSourceIds] = useState<string[]>([]);
  const action = useAction(onChange);
  const file = files.items?.find(item => item.sourceFileId === fileId);
  const selectedSources = sourceIds.filter(id => sources.items?.some(source => source.id === id));

  return <form aria-label="Регистрация файла" className="grid gap-3 border-y border-(--line)"
    onSubmit={event => {
      event.preventDefault();
      if (!file || selectedSources.length !== sourceIds.length) return;
      void action.run(async signal => {
        await api.register({ sourceFileId: file.sourceFileId, knowledgeSourceIds: selectedSources, access: { userIds: [], groupIds: [] } }, signal);
        setFileId("");
        setSourceIds([]);
        return "Файл зарегистрирован. Индексацию можно запустить в карточке документа.";
      });
    }}>
    <button type="button" className="justify-self-start underline" disabled={action.busy}
      onClick={() => { setFileId(""); files.reload(); }}>Обновить список файлов NAS</button>
    {files.error ? <ErrorState message={files.error} onRetry={files.reload} />
      : !files.items ? <LoadingState>Чтение списка файлов NAS…</LoadingState>
      : files.items.length === 0 ? <EmptyState>Поддерживаемых файлов на NAS нет.</EmptyState>
      : <label className="grid gap-1 text-sm">Файл на NAS
        <select required value={file?.sourceFileId ?? ""} disabled={action.busy} onChange={event => setFileId(event.target.value)}>
          <option value="">Выберите файл</option>
          {files.items.map(item => <option key={item.sourceFileId} value={item.sourceFileId}>
            {item.fileName} · {size(item.sizeBytes)} · {date(item.modifiedAtUtc)}
          </option>)}
        </select>
      </label>}
    {sources.error ? <ErrorState message={sources.error} onRetry={sources.reload} />
      : !sources.items ? <LoadingState>Загрузка источников…</LoadingState>
      : sources.items.length > 0 && <fieldset className="grid gap-2" disabled={action.busy}>
        <legend className="text-sm font-semibold">Источники знаний</legend>
        {sources.items.map(source => <label key={source.id} className="flex gap-2 text-sm">
          <input type="checkbox" checked={sourceIds.includes(source.id)}
            onChange={event => {
              const checked = event.target.checked;
              setSourceIds(ids => checked ? [...ids, source.id] : ids.filter(id => id !== source.id));
            }} />{source.name}{!source.isEnabled && " (отключён)"}
        </label>)}
      </fieldset>}
    {sources.items && selectedSources.length !== sourceIds.length && <ErrorState
      message="Назначения источников изменились. Очистите выбор и укажите доступные источники."
      onRetry={() => setSourceIds([])} />}
    <button type="submit" className="primary-button justify-self-start disabled:opacity-50"
      disabled={action.busy || !file || selectedSources.length !== sourceIds.length}>Зарегистрировать</button>
    {action.feedback}
  </form>;
}

function DocumentDetails({ item, sources, job, onChange }: {
  item: DocumentAdministrationResponse;
  sources: Sources;
  job?: IndexingJob;
  onChange: () => void;
}) {
  const { document, knowledgeSourceIds } = item;
  const action = useAction(onChange);
  const [sourceId, setSourceId] = useState("");
  const eligible = sources.items?.filter(source => source.isEnabled && knowledgeSourceIds.includes(source.id)) ?? [];
  const chosenSource = eligible.length === 1 ? eligible[0].id : eligible.find(source => source.id === sourceId)?.id;
  const name = document.fileName ?? document.id;

  return <article className="grid min-w-0 gap-3 [overflow-wrap:anywhere]">
    <h3 className="text-lg font-semibold">{name}</h3>
    <dl className="grid gap-3 sm:grid-cols-2">
      <div><dt>Текущая версия</dt><dd>{document.version ?? "Не указана"}</dd></div>
      <div><dt>Доступность</dt><dd>{document.isEnabled ? "Включён" : "Отключён"}</dd></div>
      <div><dt>Тип файла</dt><dd>{document.mediaType ?? "—"}</dd></div>
      <div><dt>Размер</dt><dd>{document.sizeBytes === null ? "—" : size(document.sizeBytes)}</dd></div>
      <div><dt>Дата изменения</dt><dd>{document.modifiedAtUtc ? date(document.modifiedAtUtc) : "—"}</dd></div>
      <div><dt>Владелец</dt><dd>{document.ownerId}</dd></div>
      <div className="sm:col-span-2"><dt>Хэш содержимого</dt><dd>{document.contentHash}</dd></div>
      <div className="sm:col-span-2"><dt>Источники знаний</dt><dd>{knowledgeSourceIds.map(id =>
        sources.items?.find(source => source.id === id)?.name ?? id).join(", ") || "Не назначены"}</dd></div>
    </dl>
    <div>
      <p>Последнее задание · {document.status ? statusLabels[document.status] : "Без задания"}</p>
      {job?.stage && <p>Стадия · {stageLabels[job.stage]}</p>}
      <Issues warnings={document.warnings} failure={document.failure} />
    </div>
    {sources.error && <ErrorState message={sources.error} onRetry={sources.reload} />}
    {document.isEnabled && sources.items && eligible.length === 0 &&
      <p className="text-sm">Для индексации нужен назначенный вам включённый источник этого документа.</p>}
    {document.isEnabled && eligible.length > 1 && <label className="grid gap-1 text-sm">Источник для индексации
      <select value={chosenSource ?? ""} disabled={action.busy} onChange={event => setSourceId(event.target.value)}>
        <option value="">Выберите источник</option>
        {eligible.map(source => <option key={source.id} value={source.id}>{source.name}</option>)}
      </select>
    </label>}
    <div className="flex flex-wrap gap-2">
      <button type="button" className="primary-button disabled:opacity-50"
        disabled={action.busy || !document.isEnabled || !chosenSource}
        onClick={() => {
          if (chosenSource) void action.run(async signal => {
            const job = await api.refresh(document.id, chosenSource, signal);
            return `Задание поставлено в очередь. Номер попытки: ${job.attempt}.`;
          });
        }}>Запустить индексацию</button>
      <button type="button" className="primary-button disabled:opacity-50" disabled={action.busy}
        onClick={() => void action.run(async signal => {
          const saved = await api.setEnabled(document.id, { isEnabled: !document.isEnabled }, signal);
          return saved.document.isEnabled ? "Документ включён." : "Документ отключён.";
        })}>{document.isEnabled ? "Отключить документ" : "Включить документ"}</button>
    </div>
    <section aria-label="Удаление" className="grid gap-2 border-t border-(--line) pt-3 text-sm">
      <div className="flex flex-wrap gap-4">
        <button type="button" className="underline disabled:opacity-50" disabled={action.busy} onClick={() => {
          if (!window.confirm(`Удалить поисковый индекс документа «${name}»? Исходный файл и запись документа сохранятся.`)) return;
          void action.run(async signal => {
            await api.removeIndex(document.id, signal);
            return "Поисковый индекс удалён.";
          });
        }}>Удалить индекс</button>
        <button type="button" className="disabled:opacity-50" disabled aria-describedby="original-deletion-note">Удалить исходный файл</button>
      </div>
      <p id="original-deletion-note" className="text-(--muted)">Удаление исходного файла на NAS недоступно через API.</p>
    </section>
    {action.feedback}
  </article>;
}

function JobCard({ job, document, onChange }: {
  job: IndexingJob;
  document?: DocumentAdministrationResponse["document"];
  onChange: () => void;
}) {
  const action = useAction(onChange);
  const [retried, setRetried] = useState(false);
  return <li className="grid min-w-0 gap-2 rounded-lg border border-(--line) p-4 [overflow-wrap:anywhere]">
    <h3 className="font-semibold">{document?.fileName ?? job.documentId}</h3>
    <p className="text-sm">{statusLabels[job.status]} · Попытка {job.attempt} · <time dateTime={job.createdAtUtc}>{date(job.createdAtUtc)}</time></p>
    {job.stage && <p className="text-sm">Стадия · {stageLabels[job.stage]}</p>}
    <Issues warnings={job.warnings} failure={job.failure} />
    {job.status === "failed" && <button type="button" className="justify-self-start underline disabled:opacity-50"
      disabled={action.busy || retried || document?.isEnabled === false}
      onClick={() => void action.run(async signal => {
        const next = await api.retry({ jobId: job.id }, signal);
        setRetried(true);
        return `Повтор поставлен в очередь. Номер попытки: ${next.attempt}.`;
      })}>Повторить обработку</button>}
    {action.feedback}
  </li>;
}

function Issues({ warnings, failure }: { warnings: ProcessingIssue[]; failure: ProcessingIssue | null }) {
  return <>
    {failure && <p className="text-sm text-red-700">{failure.message}</p>}
    {warnings.length > 0 && <ul aria-label="Предупреждения" className="list-disc pl-5 text-sm">
      {warnings.map(warning => <li key={warning.code}>{warning.message}</li>)}
    </ul>}
  </>;
}
