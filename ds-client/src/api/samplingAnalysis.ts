import { apiClient } from "./client";
import { collection } from "./collection";
import type { DocumentResponse } from "./generated";

const hash = /^[0-9a-f]{64}$/i;
const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const decimal = /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:e[+-]?\d+)?$/i;
const decimalFields = new Set([
  "from", "to", "length", "value", "previous", "next", "expectedStep", "first", "last", "difference",
  "anomalyMinimum", "anomalyMaximum", "expectedSequenceStep",
]);

export type SamplingRequest = {
  documentId: string; contentHash: string; tableId: string;
  startColumn: number; endColumn: number; valueColumn: number; groupColumn: number; rows: number[];
  intervalUnit: string; valueUnit: string; numberFormat: "invariant" | "ru-RU"; maxRows: number;
  anomalyMinimum: string | null; anomalyMaximum: string | null;
  sequenceColumn?: number; expectedSequenceStep?: string;
};

export type SamplingCell = {
  documentId: string; contentHash: string; tableId: string; sheet: string | null;
  row: number; column: number; rawValue: string | null;
};

export type SamplingResult = {
  method: string; constraints: string[]; groupValue: string; groupCells: SamplingCell[];
  intervalUnit: string; valueUnit: string; extractionKey: string | null;
  anomalyMinimum: string | null; anomalyMaximum: string | null;
  gaps: { from: string; to: string; length: string; previousEnd: SamplingCell; nextStart: SamplingCell }[];
  missingValues: { cell: SamplingCell }[];
  anomalies: { value: string; cell: SamplingCell; criterion: "below_minimum" | "above_maximum" }[];
  sequenceBreaks: { previous: string; next: string; expectedStep: string; previousCell: SamplingCell; nextCell: SamplingCell }[];
  comparison: { first: string; last: string; difference: string; firstCell: SamplingCell; lastCell: SamplingCell } | null;
};

export function samplingSourceType(document: DocumentResponse) {
  if (document.mediaType === "text/csv" || /\.csv$/i.test(document.fileName ?? "")) return "csv";
  if (document.mediaType === "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" || /\.xlsx$/i.test(document.fileName ?? "")) return "xlsx";
}

export async function listSamplingDocuments(signal: AbortSignal) {
  const documents = await collection<DocumentResponse>("/api/documents", signal);
  return documents.filter(document => document.isEnabled && guid.test(document.id) && hash.test(document.contentHash) && samplingSourceType(document));
}

const object = (value: unknown): value is Record<string, unknown> => !!value && typeof value === "object" && !Array.isArray(value);
const text = (value: unknown): value is string => typeof value === "string" && value.trim() !== "";
const number = (value: unknown): value is string => typeof value === "string" && decimal.test(value);
const coordinate = (value: unknown): value is number => typeof value === "number" && Number.isSafeInteger(value) && value > 0;

function readResult(value: unknown, request: SamplingRequest): SamplingResult | null {
  if (!object(value) || !object(value.criteria)) return null;
  const { criteria } = value;
  const selectedRows = new Set(request.rows);
  const boundFields = ["documentId", "contentHash", "tableId", "startColumn", "endColumn", "valueColumn", "groupColumn",
    "intervalUnit", "valueUnit", "numberFormat", "maxRows"] as const;
  if (boundFields.some(field => criteria[field] !== request[field])
    || !Array.isArray(criteria.rows) || criteria.rows.length !== selectedRows.size || new Set(criteria.rows).size !== selectedRows.size
    || !criteria.rows.every(row => selectedRows.has(row))
    || (criteria.sequenceColumn ?? undefined) !== request.sequenceColumn) return null;
  const cell = (item: unknown): item is SamplingCell => object(item) && item.documentId === request.documentId
    && item.contentHash === request.contentHash && item.tableId === request.tableId
    && (item.sheet === null || text(item.sheet)) && coordinate(item.row) && selectedRows.has(item.row) && coordinate(item.column)
    && (item.rawValue === null || typeof item.rawValue === "string");
  const entries = (items: unknown, check: (item: Record<string, unknown>) => boolean) =>
    Array.isArray(items) && items.every(item => object(item) && check(item));

  if (!text(value.method) || !text(value.groupValue) || value.intervalUnit !== request.intervalUnit || value.valueUnit !== request.valueUnit
    || (value.extractionKey !== null && !(typeof value.extractionKey === "string" && hash.test(value.extractionKey)))
    || (value.anomalyMinimum !== null && !number(value.anomalyMinimum))
    || (value.anomalyMaximum !== null && !number(value.anomalyMaximum))
    || !Array.isArray(value.constraints) || !value.constraints.every(text)
    || !Array.isArray(value.groupCells) || value.groupCells.length !== selectedRows.size
    || !value.groupCells.every(item => cell(item) && item.column === request.groupColumn)
    || !entries(value.gaps, item => number(item.from) && number(item.to) && number(item.length) && cell(item.previousEnd) && cell(item.nextStart))
    || !entries(value.missingValues, item => cell(item.cell))
    || !entries(value.anomalies, item => number(item.value) && cell(item.cell) && ["below_minimum", "above_maximum"].includes(String(item.criterion)))
    || !entries(value.sequenceBreaks, item => number(item.previous) && number(item.next) && number(item.expectedStep) && cell(item.previousCell) && cell(item.nextCell))) return null;

  const comparison = value.comparison;
  if (comparison !== null && (!object(comparison) || !number(comparison.first) || !number(comparison.last)
    || !number(comparison.difference) || !cell(comparison.firstCell) || !cell(comparison.lastCell))) return null;
  return value as unknown as SamplingResult;
}

export async function runSamplingAnalysis(chatId: string, request: SamplingRequest, signal: AbortSignal) {
  const { data, status } = await apiClient.post<unknown>(`/api/agent-chats/${encodeURIComponent(chatId)}/tools/sampling_analysis`,
    { confirmed: true, arguments: request }, {
      signal,
      // Preserve decimal tokens before JSON parsing can round the tool's output.
      parseReviver: (key, value: unknown, context) => decimalFields.has(key) && typeof value === "number"
        ? context?.source ?? (Number.isSafeInteger(value) ? String(value) : undefined) : value,
    });
  if (status !== 200 || !object(data)) return null;
  const result = readResult(data.result, request);
  const assistantId = object(data.assistantMessage) && typeof data.assistantMessage.id === "string" ? data.assistantMessage.id : undefined;
  return result ? { result, assistantId } : null;
}
