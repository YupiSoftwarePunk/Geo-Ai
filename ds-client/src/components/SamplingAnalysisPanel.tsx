import { isAxiosError } from "axios";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { apiErrorText } from "../api";
import type { ApiErrorResponse, DocumentResponse } from "../api/generated";
import { listSamplingDocuments, runSamplingAnalysis, samplingSourceType, type SamplingRequest, type SamplingResult } from "../api/samplingAnalysis";
import { EmptyState, ErrorState, LoadingState } from "./AsyncState";
import { SamplingAnalysisResult } from "./SamplingAnalysisResult";

const int32Max = 2_147_483_647;
const columns = [
  ["startColumn", "Столбец начала интервала"], ["endColumn", "Столбец конца интервала"],
  ["valueColumn", "Столбец значения"], ["groupColumn", "Столбец группы (например, скважины)"],
] as const;

function readArguments(form: FormData, source: DocumentResponse): SamplingRequest | string {
  const field = (name: string) => String(form.get(name) ?? "").trim();
  const integer = (value: string) => /^\d+$/.test(value) && Number(value) > 0 && Number(value) <= int32Max ? Number(value) : NaN;
  const tableId = samplingSourceType(source) === "csv" ? "csv-1" : field("tableId");
  const rows = field("rows").split(/[,\s]+/).map(integer);
  const maxRows = integer(field("maxRows"));
  const [startColumn, endColumn, valueColumn, groupColumn] = columns.map(([name]) => integer(field(name)));
  const selectedColumns = [startColumn, endColumn, valueColumn, groupColumn];
  const numberFormat = field("numberFormat");
  const intervalUnit = field("intervalUnit");
  const valueUnit = field("valueUnit");
  if (!intervalUnit || !valueUnit) return "Уточните единицы интервалов и значений по исходной таблице.";
  if (!tableId || selectedColumns.some(Number.isNaN) || new Set(selectedColumns).size !== 4) {
    return "Укажите идентификатор таблицы и четыре разных номера столбцов.";
  }
  if (rows.some(Number.isNaN) || Number.isNaN(maxRows) || rows.length > maxRows || new Set(rows).size !== rows.length) {
    return "Укажите уникальные номера строк данных и лимит не меньше числа выбранных строк.";
  }
  if (numberFormat !== "invariant" && numberFormat !== "ru-RU") return "Выберите формат чисел исходной таблицы.";
  const bound = (name: string) => field(name).replace(",", ".").replace(/^\+/, "");
  const anomalyMinimum = bound("anomalyMinimum");
  const anomalyMaximum = bound("anomalyMaximum");
  if ((!anomalyMinimum && !anomalyMaximum) || [anomalyMinimum, anomalyMaximum].some(value => value && !/^-?\d+(?:\.\d+)?$/.test(value))) {
    return "Укажите хотя бы один числовой порог отклонения.";
  }

  const request: SamplingRequest = {
    documentId: source.id, contentHash: source.contentHash, tableId, rows, maxRows,
    startColumn, endColumn, valueColumn, groupColumn, intervalUnit, valueUnit, numberFormat,
    anomalyMinimum: anomalyMinimum || null, anomalyMaximum: anomalyMaximum || null,
  };
  const sequence = field("sequenceColumn");
  const step = field("expectedSequenceStep");
  if (sequence || step) {
    const sequenceColumn = integer(sequence);
    if (!sequenceColumn || selectedColumns.includes(sequenceColumn) || !/^\d+$/.test(step) || !/[1-9]/.test(step)) {
      return "Для проверки последовательности укажите отдельный столбец и положительный целый шаг.";
    }
    return { ...request, sequenceColumn, expectedSequenceStep: step };
  }
  return request;
}

export function SamplingAnalysisPanel({ chatId, disabled, onBusyChange, onCompleted }: {
  chatId: string; disabled: boolean; onBusyChange: (busy: boolean) => void; onCompleted: (assistantId?: string) => void;
}) {
  const [started, setStarted] = useState(false);
  const [catalog, setCatalog] = useState<DocumentResponse[]>();
  const [catalogAttempt, setCatalogAttempt] = useState(0);
  const [catalogError, setCatalogError] = useState("");
  const [sourceId, setSourceId] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [analysis, setAnalysis] = useState<{ result: SamplingResult; fileName: string }>();
  const pending = useRef<AbortController | null>(null);
  const source = catalog?.find(document => document.id === sourceId);
  const sourceType = source && samplingSourceType(source);

  useEffect(() => {
    if (!started) return;
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]);
    void listSamplingDocuments(signal).then(documents => {
      if (!controller.signal.aborted) setCatalog(documents);
    }).catch(error => {
      if (!controller.signal.aborted) setCatalogError(apiErrorText(error));
    });
    return () => controller.abort();
  }, [started, catalogAttempt]);
  useEffect(() => () => pending.current?.abort(), []);

  const refreshCatalog = () => {
    setCatalog(undefined);
    setCatalogError("");
    setCatalogAttempt(value => value + 1);
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!source || disabled || pending.current) return;
    setError("");
    setAnalysis(undefined);
    const request = readArguments(new FormData(event.currentTarget), source);
    if (typeof request === "string") { setError(request); return; }

    const controller = new AbortController();
    pending.current = controller;
    setBusy(true);
    onBusyChange(true);
    try {
      const response = await runSamplingAnalysis(chatId, request, AbortSignal.any([controller.signal, AbortSignal.timeout(120_000)]));
      if (controller.signal.aborted) return;
      if (!response) {
        setError("Сервер не вернул полный результат с подтверждёнными координатами источника.");
        return;
      }
      setAnalysis({ result: response.result, fileName: source.fileName ?? source.id });
      onCompleted(response.assistantId);
    } catch (failure) {
      if (controller.signal.aborted) return;
      const response = isAxiosError<ApiErrorResponse>(failure) ? failure.response : undefined;
      if (response?.data?.code === "sampling_validation_failed") {
        setError("Уточните единицы интервалов и значений по исходной таблице. Проверьте версию файла, выбранные строки, столбцы и пороги. Числовой результат не получен.");
      } else if (response?.status === 403) {
        setError("Выбранный источник или инструмент недоступен в этом диалоге.");
      } else {
        setError(`${apiErrorText(failure, { includeResponseDetails: false })} Проверьте историю диалога перед повторным запуском.`);
      }
    } finally {
      pending.current = null;
      if (!controller.signal.aborted) {
        setBusy(false);
        onBusyChange(false);
      }
    }
  };

  return <section aria-label="Анализ таблицы опробования" className="grid gap-3">
    <details className="rounded-lg border border-(--input-border) p-3" onToggle={event => {
      if (event.currentTarget.open) setStarted(true);
    }}>
      <summary className="cursor-pointer font-semibold">Анализ таблицы опробования</summary>
      {started && <div className="mt-3 grid gap-3 text-sm">
        {catalogError ? <ErrorState message={catalogError} onRetry={refreshCatalog} />
          : !catalog ? <LoadingState>Загрузка доступных таблиц…</LoadingState>
            : catalog.length === 0 ? <><EmptyState>Среди доступных документов нет файлов XLSX или CSV с версией содержимого.</EmptyState>
              <button type="button" className="justify-self-start underline" onClick={refreshCatalog}>Обновить список</button></>
              : <form aria-label="Параметры анализа таблицы" onSubmit={submit} noValidate>
                <fieldset disabled={disabled || busy} className="grid gap-3">
                  <div className="flex flex-wrap items-end gap-3">
                    <label className="grid min-w-0 flex-1 gap-1">Табличный источник
                      <select value={source?.id ?? ""} onChange={event => {
                        setSourceId(event.target.value);
                        setAnalysis(undefined);
                        setError("");
                      }}>
                        <option value="">Выберите XLSX или CSV</option>
                        {catalog.map(document => <option key={document.id} value={document.id}>
                          {document.fileName ?? document.id}{document.version ? ` · ${document.version}` : ""}
                        </option>)}
                      </select>
                    </label>
                    <button type="button" className="mb-2 underline" onClick={refreshCatalog}>Обновить список</button>
                  </div>
                  <p>Показаны доступные вам документы. Сервер проверит назначение источника этому агенту.</p>
                  {source && <div key={source.id} className="grid gap-3 sm:grid-cols-2">
                    {sourceType === "csv" ? <p>Таблица <code>csv-1</code></p> : <div className="grid gap-1">
                      <label htmlFor="sampling-table-id">Идентификатор листа</label>
                      <input id="sampling-table-id" name="tableId" placeholder="sheet-1" aria-describedby="sampling-table-id-help" />
                      <small id="sampling-table-id-help">Например, sheet-1 для первого листа.</small>
                    </div>}
                    <label className="grid gap-1">Строки данных через запятую<input name="rows" placeholder="3, 4, 5" /></label>
                    {columns.map(([name, label]) => <label key={name} className="grid gap-1">{label}<input name={name} inputMode="numeric" /></label>)}
                    <label className="grid gap-1">Единица интервалов<input name="intervalUnit" /></label>
                    <label className="grid gap-1">Единица значений<input name="valueUnit" /></label>
                    <label className="grid gap-1">Формат чисел источника<select name="numberFormat" defaultValue="">
                      <option value="">Выберите формат</option><option value="invariant">Десятичная точка</option><option value="ru-RU">Десятичная запятая</option>
                    </select></label>
                    <label className="grid gap-1">Лимит строк<input name="maxRows" inputMode="numeric" /></label>
                    <label className="grid gap-1">Нижний порог отклонения<input name="anomalyMinimum" inputMode="decimal" /></label>
                    <label className="grid gap-1">Верхний порог отклонения<input name="anomalyMaximum" inputMode="decimal" /></label>
                    <label className="grid gap-1">Столбец последовательности (необязательно)<input name="sequenceColumn" inputMode="numeric" /></label>
                    <label className="grid gap-1">Ожидаемый шаг (необязательно)<input name="expectedSequenceStep" inputMode="numeric" /></label>
                  </div>}
                  {source && <>
                    <p>Выберите строки одной группы. Сверьте единицы с исходной таблицей. Преобразование единиц и расчёт формул не выполняются.</p>
                    <button type="submit" className="primary-button justify-self-start disabled:opacity-50">Подтвердить и выполнить анализ</button>
                  </>}
                </fieldset>
              </form>}
      </div>}
    </details>
    {busy && <LoadingState>Программный инструмент выполняет анализ…</LoadingState>}
    {error && <ErrorState message={error} />}
    {analysis && <SamplingAnalysisResult result={analysis.result} fileName={analysis.fileName} />}
  </section>;
}
