import { useEffect, useRef, useState, type ReactNode } from "react";
import { isAxiosError } from "axios";
import { accessAdministrationApi } from "../api/accessAdministration";
import { adminAgentsApi } from "../api/adminAgents";
import { documentAdministrationApi } from "../api/documentAdministration";
import { accountsApi, apiErrorText } from "../api";
import type { AgentConfigurationResponse, AgentStatus, ApiErrorResponse, SaveAgentRequest } from "../api/generated";
import { AccessChoices, AccessData } from "../components/AccessForm";
import { ErrorState } from "../components/AsyncState";
import { useAccessData } from "../hooks/useAccessData";

type Draft = {
  name: string; description: string; status: AgentStatus; systemInstructions: string;
  model: string; contextTokens: string; temperature: string; maxOutputTokens: string;
  knowledgeSourceIds: string; allowedTools: string; userIds: string; groupIds: string; responseFormat: string;
};
export type NavigationProtection = { canLeave: () => boolean; register: (guard: () => boolean) => () => void };
const draftOf = (c?: AgentConfigurationResponse): Draft => ({
  name: c?.name ?? "", description: c?.description ?? "", status: c?.status ?? "draft",
  systemInstructions: c?.systemInstructions ?? "", model: c?.model.model ?? "",
  contextTokens: String(c?.model.contextTokens ?? ""), temperature: String(c?.model.temperature ?? ""),
  maxOutputTokens: String(c?.model.maxOutputTokens ?? ""), knowledgeSourceIds: c?.knowledgeSourceIds.join("\n") ?? "",
  allowedTools: c?.allowedTools.join("\n") ?? "", userIds: c?.access.userIds.join("\n") ?? "",
  groupIds: c?.access.groupIds.join("\n") ?? "", responseFormat: c?.responseFormat ?? "markdown",
});
const ids = (value: string) => value.split(/[\s,;]+/).filter(Boolean);
const tools = (value: string) => value.split(/\r?\n/).map(item => item.trim()).filter(Boolean);
const guid = /^(?!00000000-0000-0000-0000-000000000000$)[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const advancedFields = ["description", "contextTokens", "temperature", "maxOutputTokens", "allowedTools", "responseFormat"];
const errorField = (path: string) => path.split(".").at(-1)?.toLowerCase();

export function AgentEditor({ configuration, modelSuggestions, navigationGuard, onCancel, onSaved, onForbidden }: {
  configuration?: AgentConfigurationResponse;
  modelSuggestions?: string[];
  navigationGuard: NavigationProtection;
  onCancel: () => void;
  onSaved: (configuration: AgentConfigurationResponse) => void;
  onForbidden: () => void;
}) {
  const [draft, setDraft] = useState(() => draftOf(configuration));
  const [baseline, setBaseline] = useState(configuration);
  const [error, setError] = useState("");
  const [validation, setValidation] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);
  const [reconcileId, setReconcileId] = useState<string>();
  const [conflict, setConflict] = useState(false);
  const operation = useRef<AbortController>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const advanced = useRef<HTMLDetailsElement>(null);
  const access = useRef<HTMLDetailsElement>(null);
  const sources = useRef<HTMLDetailsElement>(null);
  const dirty = JSON.stringify(draft) !== JSON.stringify(draftOf(configuration));

  useEffect(() => {
    const unregister = navigationGuard.register(() => {
      if (operation.current) { window.alert("Дождитесь завершения запроса сохранения."); return false; }
      return !(dirty || reconcileId) || window.confirm("Есть несохранённые изменения или неподтверждённое сохранение. Покинуть редактор и потерять ввод?");
    });
    const beforeUnload = (event: BeforeUnloadEvent) => {
      if (dirty || reconcileId || operation.current) { event.preventDefault(); event.returnValue = ""; }
    };
    window.addEventListener("beforeunload", beforeUnload);
    return () => { unregister(); window.removeEventListener("beforeunload", beforeUnload); };
  }, [dirty, reconcileId, navigationGuard]);
  useEffect(() => () => operation.current?.abort(), []);
  useEffect(() => { heading.current?.focus(); }, []);
  useEffect(() => {
    const fields = Object.keys(validation).map(errorField);
    if (advanced.current && advancedFields.some(key => fields.includes(key.toLowerCase()))) advanced.current.open = true;
    if (access.current && (fields.includes("userids") || fields.includes("groupids"))) access.current.open = true;
    if (sources.current && fields.includes("knowledgesourceids")) sources.current.open = true;
  }, [validation]);

  const request = (status: AgentStatus): SaveAgentRequest | undefined => {
    const errors: Record<string, string[]> = {};
    for (const key of ["name", "model", "responseFormat"] as const) {
      if (!draft[key].trim()) errors[key] = ["Заполните поле."];
    }
    const number = (key: "contextTokens" | "temperature" | "maxOutputTokens") => {
      if (!draft[key].trim()) return null;
      const value = Number(draft[key]);
      if (!Number.isFinite(value) || value < (key === "temperature" ? 0 : 1)
        || (key !== "temperature" && (!Number.isInteger(value) || value > 2147483647))) {
        errors[key] = [key === "temperature" ? "Введите конечное число не меньше 0." : "Введите целое число от 1 до 2147483647."];
      }
      return value;
    };
    const model = { model: draft.model, contextTokens: number("contextTokens"), temperature: number("temperature"), maxOutputTokens: number("maxOutputTokens") };
    for (const key of ["knowledgeSourceIds", "userIds", "groupIds"] as const) {
      if (ids(draft[key]).some(id => !guid.test(id))) errors[key] = ["Введите непустые UUID, по одному на строку."];
    }
    setValidation(errors);
    if (Object.keys(errors).length) { setError("Проверьте параметры. Введённые данные сохранены в форме."); return; }
    return { name: draft.name, description: draft.description, status, systemInstructions: draft.systemInstructions,
      model, knowledgeSourceIds: ids(draft.knowledgeSourceIds), allowedTools: tools(draft.allowedTools),
      access: { userIds: ids(draft.userIds), groupIds: ids(draft.groupIds) }, responseFormat: draft.responseFormat };
  };

  const perform = async (action: "save" | "draft" | "active" | "read") => {
    const readOnly = action === "read";
    if (operation.current || (!readOnly && (reconcileId || conflict))) return;
    const payload = readOnly ? undefined : request(action === "save" ? draft.status : action);
    if (!readOnly && !payload) return;
    const controller = new AbortController();
    operation.current = controller; setBusy(true); setError("");
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(30_000)]);
    let savedId = reconcileId;
    try {
      if (!readOnly) {
        if (baseline) {
          const current = await adminAgentsApi.get(baseline.id, signal);
          if (JSON.stringify(current) !== JSON.stringify(baseline)) {
            setConflict(true); setLatest(undefined);
            setError("Конфигурация изменена другим администратором. Сохранение остановлено; ваш ввод сохранён. Сравните текущую версию перед повторным сохранением.");
            return;
          }
        }
        const saved = await adminAgentsApi.save(baseline?.id, payload!, signal);
        savedId = saved.id;
        setReconcileId(saved.id);
      }
      if (!savedId) return;
      const confirmed = await adminAgentsApi.get(savedId, signal);
      if (!controller.signal.aborted) onSaved(confirmed);
    } catch (error) {
      if (controller.signal.aborted) return;
      if (isAxiosError(error) && error.response?.status === 403) { onForbidden(); return; }
      const status = isAxiosError(error) ? error.response?.status : undefined;
      const body = isAxiosError<ApiErrorResponse>(error) ? error.response?.data : undefined;
      const fields: Record<string, string[]> = {};
      if (body?.errors && typeof body.errors === "object") {
        for (const [key, messages] of Object.entries(body.errors)) {
          if (Array.isArray(messages)) fields[key] = messages.filter((message): message is string => typeof message === "string");
        }
      }
      setValidation(fields);
      setError(`${savedId ? "Сохранение выполнено, но повторное чтение не удалось. Не сохраняйте повторно; прочитайте результат. "
        : status === 409 ? "Конфликт сохранения. Ваш ввод сохранён; проверьте текущую конфигурацию. "
        : !status || status >= 500 ? "Результат сохранения не подтверждён. Ваш ввод сохранён. Перед повторной попыткой проверьте список/текущую версию. "
        : "Не удалось сохранить. Ваш ввод сохранён. "}${apiErrorText(error)}`);
      if (status === 409 && baseline) { setConflict(true); setLatest(undefined); }
    } finally {
      operation.current = null;
      if (!controller.signal.aborted) setBusy(false);
    }
  };

  const reviewCurrent = async () => {
    if (!baseline || operation.current) return;
    const controller = new AbortController(); operation.current = controller; setBusy(true);
    try {
      const current = await adminAgentsApi.get(baseline.id, AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]));
      if (controller.signal.aborted) return;
      setLatest(current);
    } catch (error) {
      if (controller.signal.aborted) return;
      if (isAxiosError(error) && error.response?.status === 403) onForbidden();
      else setError(apiErrorText(error));
    } finally { operation.current = null; if (!controller.signal.aborted) setBusy(false); }
  };
  const [latest, setLatest] = useState<AgentConfigurationResponse>();
  const field = (key: Exclude<keyof Draft, "status">, label: string, multiline = false, numeric = false) => {
    const normalize = (value: string) => value.replace(/^\$\./, "").toLowerCase();
    const path = ["contextTokens", "temperature", "maxOutputTokens"].includes(key) ? `model.${key}`
      : key === "model" ? "model.model" : key === "userIds" || key === "groupIds" ? `access.${key}` : key;
    const messages = Object.entries(validation).filter(([name]) => normalize(name) === normalize(path) || normalize(name) === key.toLowerCase()).flatMap(([, values]) => values);
    const modelList = key === "model" && !!modelSuggestions?.length ? "agent-model-suggestions" : undefined;
    const props = { id: `agent-${key}`, value: draft[key], "aria-invalid": messages.length > 0,
      "aria-required": ["name", "model", "responseFormat"].includes(key) || undefined,
      "aria-describedby": messages.length ? `agent-${key}-errors` : undefined,
      onChange: (event: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) => setDraft(current => ({ ...current, [key]: event.target.value })),
      className: "w-full min-w-0 rounded-lg border border-(--input-border) bg-(--surface) p-3" };
    return <div key={key} className="min-w-0"><label htmlFor={props.id} className="mb-1 block text-sm">{label}</label>
      {multiline ? <textarea {...props} rows={key === "systemInstructions" ? (configuration ? 8 : 4) : 3} />
        : <input {...props} list={modelList} inputMode={numeric ? "decimal" : undefined} autoComplete="off" />}
      {modelList && <datalist id={modelList}>{modelSuggestions?.map(name => <option key={name} value={name} />)}</datalist>}
      {messages.length > 0 && <p id={`agent-${key}-errors`} className="text-sm text-red-700">{messages.join(" ")}</p>}
    </div>;
  };
  const updateIds = (key: "userIds" | "groupIds" | "knowledgeSourceIds", values: string[]) =>
    setDraft(current => ({ ...current, [key]: values.join("\n") }));
  const saveDisabled = busy || !!reconcileId || conflict;
  const assignmentCount = ids(draft.userIds).length + ids(draft.groupIds).length;
  return <section aria-labelledby="agent-editor-title" className={configuration
    ? "min-w-0 border-t border-(--line) pt-4"
    : "@container min-w-0 rounded-xl border border-(--line) bg-(--surface) px-4 pt-4 sm:px-6"}>
    <h3 id="agent-editor-title" ref={heading} tabIndex={-1} className="text-xl font-semibold">{configuration ? "Редактирование агента" : "Новый агент"}</h3>
    {configuration && <p className="text-sm">{dirty ? "Есть несохранённые изменения." : "Изменений нет."} Пустые числовые поля используют настройки сервера.</p>}
    <form aria-label="Конфигурация агента" aria-busy={busy} onSubmit={event => {
      event.preventDefault();
      const submitter = (event.nativeEvent as SubmitEvent).submitter;
      void perform(configuration ? "save" : submitter?.getAttribute("value") === "active" ? "active" : "draft");
    }} className="flex min-w-0 flex-col gap-3">
      <fieldset disabled={busy || !!reconcileId} className="flex min-w-0 flex-col gap-3">
        {configuration ? <>
          {field("name", "Имя агента")}{field("description", "Описание агента", true)}
          <label className="flex flex-col gap-1 text-sm">Статус агента<select value={draft.status} onChange={event => setDraft(current => ({ ...current, status: event.target.value as AgentStatus }))}>
            <option value="draft">Черновик</option><option value="active">Активен</option><option value="disabled">Отключён</option>
          </select></label>
          {field("systemInstructions", "Системные инструкции", true)}{field("model", "Модель")}
          {field("contextTokens", "Контекст (токены)", false, true)}{field("temperature", "Температура", false, true)}{field("maxOutputTokens", "Максимум токенов ответа", false, true)}
          {field("knowledgeSourceIds", "Источники знаний (UUID, по одному на строку)", true)}
          {field("allowedTools", "Разрешённые инструменты (по одному на строку)", true)}
          <fieldset className="grid gap-3 rounded-lg border border-(--line) p-3">
            <legend className="text-sm font-semibold">Доступ к агенту</legend>
            <p className="text-sm">Эти назначения действуют только для агента. Для документов и источников знаний нужны отдельные разрешения.</p>
            {field("userIds", "Назначенные пользователи (UUID, по одному на строку)", true)}
            {field("groupIds", "Назначенные группы (UUID, по одному на строку)", true)}
          </fieldset>
          {field("responseFormat", "Формат ответа")}
          <p className="text-sm">Активный агент без назначений недоступен обычным пользователям. Отключение ограничивает использование агента; история сохраняется.</p>
        </> : <>
          <div className="grid gap-3 @lg:grid-cols-2">
            {field("name", "Имя агента")}
            <div className="min-w-0">
              {field("model", "Модель")}
              <p className="mt-1 text-xs text-(--muted)">{modelSuggestions?.length
                ? "Выберите модель из существующих агентов или введите имя модели на сервере."
                : "Введите точное имя модели на сервере."}</p>
            </div>
          </div>
          {field("systemInstructions", "Системные инструкции", true)}
          <div className="grid items-start gap-3 @lg:grid-cols-2">
            <details ref={access} className="min-w-0 rounded-lg border border-(--line) p-3">
              <summary className="cursor-pointer text-sm font-semibold">Доступ к агенту · {assignmentCount || "никому"}</summary>
              <div className="mt-3 grid gap-3">
                <p className="text-sm text-(--muted)">Для чтения документов нужны отдельные разрешения.</p>
                <CatalogChoices title="Пользователи" read={readUsers} value={draft.userIds}
                  onChange={values => updateIds("userIds", values)} fallback={field("userIds", "Назначенные пользователи (UUID, по одному на строку)", true)} />
                <CatalogChoices title="Группы" read={accessAdministrationApi.groups} value={draft.groupIds}
                  onChange={values => updateIds("groupIds", values)} fallback={field("groupIds", "Назначенные группы (UUID, по одному на строку)", true)} />
              </div>
            </details>
            <details ref={sources} className="min-w-0 rounded-lg border border-(--line) p-3">
              <summary className="cursor-pointer text-sm font-semibold">Источники знаний · {ids(draft.knowledgeSourceIds).length || "без источников"}</summary>
              <div className="mt-3">
                <CatalogChoices title="Источники знаний" read={documentAdministrationApi.sources} value={draft.knowledgeSourceIds}
                  onChange={values => updateIds("knowledgeSourceIds", values)}
                  fallback={field("knowledgeSourceIds", "Источники знаний (UUID, по одному на строку)", true)} />
              </div>
            </details>
          </div>
          <details ref={advanced} className="border-t border-(--line) pt-3">
            <summary className="cursor-pointer text-sm font-semibold">Дополнительные настройки</summary>
            <p className="my-2 text-sm text-(--muted)">Пустые числовые поля используют настройки сервера.</p>
            <div className="grid items-start gap-3 @lg:grid-cols-2">
              {field("description", "Описание агента", true)}
              {field("allowedTools", "Разрешённые инструменты (по одному на строку)", true)}
              {field("contextTokens", "Контекст (токены)", false, true)}
              {field("maxOutputTokens", "Максимум токенов ответа", false, true)}
              {field("temperature", "Температура", false, true)}
              {field("responseFormat", "Формат ответа")}
            </div>
          </details>
        </>}
      </fieldset>
      {error && <ErrorState message={error} />}
      {Object.keys(validation).length > 0 && <ul aria-label="Ошибки параметров" className="text-sm text-red-700 [overflow-wrap:anywhere]">
        {Object.entries(validation).map(([name, messages]) => <li key={name}>{name}: {messages.join(" ")}</li>)}
      </ul>}
      {busy && <p role="status">Сохранение или проверка конфигурации…</p>}
      {reconcileId && <button type="button" disabled={busy} className="primary-button self-start" onClick={() => void perform("read")}>Прочитать результат сохранения</button>}
      {conflict && baseline && <div className="flex flex-col gap-2">
        <button type="button" disabled={busy} className="underline self-start" onClick={() => void reviewCurrent()}>Сравнить с текущей конфигурацией</button>
        {latest && <div className="min-w-0 rounded border border-(--line) p-3">
          <h4 className="font-semibold">Текущая серверная версия {latest.instructionsVersion}</h4>
          <dl className="grid max-h-80 gap-2 overflow-auto whitespace-pre-wrap [overflow-wrap:anywhere] text-sm">
            {Object.entries(draftOf(latest)).map(([key, value]) => <div key={key}>
              <dt className="font-semibold">{({ name: "Имя", description: "Описание", status: "Статус", systemInstructions: "Инструкции", model: "Модель",
                contextTokens: "Контекст", temperature: "Температура", maxOutputTokens: "Токены ответа", knowledgeSourceIds: "Источники (UUID)",
                allowedTools: "Инструменты", userIds: "Пользователи (UUID)", groupIds: "Группы (UUID)", responseFormat: "Формат ответа" } as Record<string, string>)[key]}</dt>
              <dd>{key === "status" ? ({ draft: "Черновик", active: "Активен", disabled: "Отключён" })[value as AgentStatus] : value || "—"}</dd>
            </div>)}
          </dl>
          <button type="button" disabled={busy} className="underline" onClick={() => {
            if (!window.confirm("Сохранение заменит текущую конфигурацию вашим вводом, включая назначения. Использовать просмотренную версию как основу?")) return;
            setBaseline(latest); setLatest(undefined); setConflict(false); setError("");
          }}>Использовать просмотренную версию как основу</button>
        </div>}
      </div>}
      {!configuration && assignmentCount === 0 && <p className="text-sm">Активный агент появится в разделе «Агенты» после назначения доступа.</p>}
      <div className={`flex flex-wrap items-center gap-3 ${configuration ? "" : "border-t border-(--line) pt-3"}`}>
        {configuration ? <button type="submit" disabled={saveDisabled} className="primary-button">Сохранить агента</button> : <>
          <button type="submit" value="draft" disabled={saveDisabled} className="rounded-lg border border-(--line) px-4 py-3 text-sm font-semibold">Сохранить черновик</button>
          <button type="submit" value="active" disabled={saveDisabled} className="primary-button mt-0">Создать и активировать</button>
        </>}
        <button type="button" disabled={busy} className="text-sm underline" onClick={() => { if (navigationGuard.canLeave()) onCancel(); }}>Закрыть редактор</button>
      </div>
    </form>
  </section>;
}

async function readUsers(signal: AbortSignal) {
  return (await accountsApi.list(signal)).map(user => ({ id: user.id, name: user.username }));
}

function CatalogChoices({ title, read, value, onChange, fallback }: {
  title: string;
  read: (signal: AbortSignal) => Promise<{ id: string; name: string }[]>;
  value: string;
  onChange: (ids: string[]) => void;
  fallback: ReactNode;
}) {
  const catalog = useAccessData(read);
  return <>
    <AccessData state={catalog}>{options => <AccessChoices title={title} options={options} value={ids(value)} onChange={onChange} />}</AccessData>
    {catalog.error && fallback}
  </>;
}
