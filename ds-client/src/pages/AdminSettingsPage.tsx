import { isAxiosError } from "axios";
import { useEffect, useState, type FormEvent } from "react";
import { apiErrorText } from "../api";
import type { ApiErrorResponse } from "../api/generated";
import { normalizeSetting, readSystemSettings, saveSystemSettings, settingLimits,
  type SettingField, type SettingsValues } from "../api/systemSettings";
import { ErrorState, LoadingState } from "../components/AsyncState";

const fields = [
  ["maxFileSizeBytes", "Максимальный размер файла (байты)"],
  ["modelTimeoutSeconds", "Тайм-аут запроса к модели (секунды)"],
  ["maxConcurrentJobs", "Максимум параллельных задач (задания)"],
] as const;

type Operation = { kind: "read"; confirm?: SettingsValues } | { kind: "save"; values: SettingsValues };
type FieldErrors = Partial<Record<SettingField, string>>;

export function AdminSettingsPage() {
  const [operation, setOperation] = useState<Operation | undefined>({ kind: "read" });
  const [draft, setDraft] = useState<SettingsValues>();
  const [confirm, setConfirm] = useState<SettingsValues>();
  const [denied, setDenied] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});

  useEffect(() => {
    if (!operation) return;
    const controller = new AbortController();
    const signal = () => AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    const expected = operation.kind === "save" ? operation.values : operation.confirm;
    let reading = operation.kind === "read";

    const run = async () => {
      try {
        if (operation.kind === "save") {
          await saveSystemSettings(operation.values, signal());
          if (controller.signal.aborted) return;
          reading = true;
        }
        const saved = await readSystemSettings(signal());
        if (controller.signal.aborted) return;
        if (!saved) throw new Error("Invalid system settings response");
        setDraft(saved);
        setConfirm(undefined);
        if (expected) {
          if (fields.every(([field]) => saved[field] === expected[field])) {
            setNotice("Введённые настройки подтверждены сервером.");
          } else {
            setError("Сервер вернул другие значения. Показаны текущие настройки.");
          }
        }
      } catch (failure) {
        if (controller.signal.aborted) return;
        const response = isAxiosError<ApiErrorResponse>(failure) ? failure.response : undefined;
        const status = response?.status;
        if (status === 403) {
          setDraft(undefined);
          setConfirm(undefined);
          setDenied(true);
          setError("Доступ к эксплуатационным лимитам запрещён.");
          return;
        }

        if (!reading && status && status >= 400 && status < 500 && status !== 408) {
          const validation = status === 400 && response?.data?.code === "validation_failed";
          const serverErrors = validation ? response?.data.errors : undefined;
          const messages: FieldErrors = {};
          for (const [field] of fields) {
            const values = serverErrors?.[field];
            if (Array.isArray(values)) messages[field] = values.filter(value => typeof value === "string").join(" ");
          }
          setFieldErrors(messages);
          const general = [serverErrors?.body, serverErrors?.request].flatMap(values =>
            Array.isArray(values) ? values.filter(value => typeof value === "string") : []);
          setError(["Не удалось сохранить настройки.", apiErrorText(failure, { includeResponseDetails: validation }),
            ...new Set(general)].join(" "));
        } else if (expected) {
          setConfirm(expected);
          setError("Результат сохранения не подтверждён. Перечитайте настройки, чтобы проверить текущие значения.");
        } else {
          setError(`Не удалось загрузить настройки. ${apiErrorText(failure, { includeResponseDetails: false })}`);
        }
      } finally {
        if (!controller.signal.aborted) setOperation(undefined);
      }
    };
    void run();
    return () => controller.abort();
  }, [operation]);

  const reload = () => {
    setError("");
    setNotice("");
    setOperation({ kind: "read", confirm });
  };

  const submit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!draft || operation || confirm) return;
    setNotice("");
    const values = { ...draft };
    const messages: FieldErrors = {};
    for (const [field] of fields) {
      const value = normalizeSetting(field, draft[field]);
      if (value === undefined) messages[field] = `Введите целое число от 1 до ${settingLimits[field]} или оставьте поле пустым.`;
      else values[field] = value;
    }
    setFieldErrors(messages);
    if (Object.keys(messages).length > 0) {
      setError("Проверьте значения полей.");
      const firstInvalid = fields.find(([field]) => messages[field])?.[0];
      if (firstInvalid) {
        const input = event.currentTarget.elements.namedItem(firstInvalid);
        if (input instanceof HTMLInputElement) input.focus();
      }
      return;
    }
    setError("");
    setOperation({ kind: "save", values });
  };

  return <section aria-labelledby="settings-title" className="settings-page min-h-0 min-w-0 flex-1 overflow-y-auto page-text">
    <div className="settings-card mx-auto grid max-w-3xl gap-4">
      <h2 id="settings-title">Эксплуатационные лимиты</h2>
      {error && <ErrorState message={error} onRetry={!draft && !denied && !operation ? reload : undefined} />}
      {notice && <p role="status" className="text-sm text-green-800">{notice}</p>}
      {operation && <LoadingState>{operation.kind === "save" ? "Сохранение и проверка настроек…" : "Загрузка настроек…"}</LoadingState>}

      {draft && <form aria-labelledby="settings-title" aria-busy={!!operation} className="grid gap-4" onSubmit={submit}>
        <p className="text-sm">Пустое поле снимает переопределение и возвращает настройку по умолчанию.</p>
        <fieldset disabled={!!operation || !!confirm} className="grid min-w-0 gap-4">
          {fields.map(([field, label]) => {
            const id = `runtime-${field}`;
            const message = fieldErrors[field];
            return <div key={field} className="grid gap-1">
              <label htmlFor={id} className="text-sm font-semibold">{label}</label>
              <input id={id} name={field} value={draft[field]} inputMode="numeric" autoComplete="off"
                placeholder="По умолчанию" aria-invalid={!!message}
                aria-describedby={message ? `${id}-range ${id}-error` : `${id}-range`}
                className="w-full max-w-sm"
                onChange={event => {
                  setDraft({ ...draft, [field]: event.target.value });
                  setFieldErrors({ ...fieldErrors, [field]: undefined });
                  setError("");
                  setNotice("");
                }} />
              <p id={`${id}-range`} className="text-sm text-(--muted)">Целое число от 1 до {settingLimits[field]}</p>
              {message && <p id={`${id}-error`} className="text-sm text-red-700">{message}</p>}
            </div>;
          })}
          <button type="submit" className="primary-button justify-self-start disabled:opacity-50">Сохранить настройки</button>
        </fieldset>
        {confirm && <button type="button" disabled={!!operation} className="primary-button justify-self-start disabled:opacity-50"
          onClick={reload}>Перечитать настройки</button>}
      </form>}
    </div>
  </section>;
}
