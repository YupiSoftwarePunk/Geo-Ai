import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import type { AgentChatResponse, DocumentResponse } from "../src/api/generated.js";

const chat: AgentChatResponse = {
  id: "20000000-0000-0000-0000-000000000001", agentId: "30000000-0000-0000-0000-000000000001",
  title: "Анализ опробования", createdAtUtc: "2026-11-12T00:00:00Z", updatedAtUtc: "2026-11-12T00:00:00Z",
};
const document: DocumentResponse = {
  id: "10000000-0000-0000-0000-000000000001", fileName: "samples.xlsx",
  mediaType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  sourceFileId: "fixture", sizeBytes: 100, modifiedAtUtc: null, ownerId: chat.agentId,
  version: "1", contentHash: "a".repeat(64), isEnabled: true, status: null, lastJobId: null, warnings: [], failure: null,
};
const base = `**/backend/api/agent-chats/${chat.id}`;
const tool = `${base}/tools/sampling_analysis`;
const toolLabel = "Анализ таблицы опробования";
const resultLabel = "Результат анализа таблицы";
const run = (page: Page) => page.getByRole("button", { name: "Подтвердить и выполнить анализ" });
const result = (page: Page) => page.getByRole("region", { name: resultLabel });
const assistant = {
  id: "42", role: "assistant", status: "completed", content: "Неподтверждённое значение 999 %",
  usedDocuments: true, documentsSearched: 1, sources: [], documentLinks: [],
};
// Captured from SamplingTableAnalyzer with the server's control snapshot and decimal JSON serialization.
const rawJSON = (JSON as typeof JSON & { rawJSON(source: string): unknown }).rawJSON;
const oracle = JSON.parse(readFileSync(new URL("./fixtures/sampling-analysis.json", import.meta.url), "utf8"),
  (_key, value: unknown, context?: { source?: string }) => typeof value === "number" && context?.source ? rawJSON(context.source) : value);

async function mockChat(page: Page, { name = "Геолог", documents = [document], history = () => [] as unknown[] } = {}) {
  await page.route(`**/backend/api/agents/${chat.agentId}`, route => route.fulfill({ json: {
    id: chat.agentId, name, description: "", status: "active",
  } }));
  await page.route(base, route => route.fulfill({ json: chat }));
  await page.route(`${base}/messages?*`, route => route.fulfill({ json: history() }));
  await page.route(/\/backend\/api\/documents(?:\?|$)/, route => route.fulfill({
    json: documents, headers: { "X-Has-More": "false" },
  }));
}

async function openAnalysis(page: Page) {
  await page.goto(`/agents/chats/${chat.id}`);
  await page.getByText(toolLabel, { exact: true }).click();
}

async function fillParameters(page: Page, rows = "3, 4, 5", valueUnit = "%") {
  await page.getByLabel("Табличный источник").selectOption(document.id);
  for (const [label, value] of [
    ["Идентификатор листа", "sheet-1"], ["Строки данных через запятую", rows],
    ["Столбец начала интервала", "1"], ["Столбец конца интервала", "2"], ["Столбец значения", "3"],
    ["Столбец группы (например, скважины)", "5"], ["Единица интервалов", "м"], ["Единица значений", valueUnit],
    ["Лимит строк", "3"], ["Нижний порог отклонения", "0"], ["Верхний порог отклонения", "8"],
    ["Столбец последовательности (необязательно)", "4"], ["Ожидаемый шаг (необязательно)", "1"],
  ]) await page.getByLabel(label, { exact: true }).fill(value);
  await page.getByLabel("Формат чисел источника").selectOption("invariant");
}

test("control_analysis_matches_backend_values_and_versioned_cell_sources", async ({ page }) => {
  let executed = false;
  await mockChat(page, { history: () => executed ? [assistant] : [] });
  const offsets: string[] = [];
  await page.route(/\/backend\/api\/documents(?:\?|$)/, route => {
    const offset = new URL(route.request().url()).searchParams.get("offset")!;
    offsets.push(offset);
    return route.fulfill(offset === "0" ? {
      json: [{ ...document, fileName: "ignore.pdf", mediaType: "application/pdf" }],
      headers: { "X-Has-More": "true", "X-Next-Offset": "1" },
    } : { json: [document], headers: { "X-Has-More": "false" } });
  });
  await page.route(tool, route => {
    expect(route.request().method()).toBe("POST");
    expect(route.request().headers()["x-csrf-token"]).toBe("fixture-csrf-token");
    expect(route.request().postDataJSON()).toEqual({ confirmed: true, arguments: {
      documentId: document.id, contentHash: document.contentHash, tableId: "sheet-1", rows: [3, 4, 5],
      startColumn: 1, endColumn: 2, valueColumn: 3, groupColumn: 5, intervalUnit: "м", valueUnit: "%",
      numberFormat: "invariant", maxRows: 3, anomalyMinimum: "0", anomalyMaximum: "8", sequenceColumn: 4, expectedSequenceStep: "1",
    } });
    executed = true;
    return route.fulfill({ json: { result: oracle.control, assistantMessage: assistant } });
  });
  await page.route(`**/backend/api/documents/${document.id}/download?*`, route => {
    const params = new URL(route.request().url()).searchParams;
    expect(params.get("contentHash")).toBe(document.contentHash);
    expect(params.get("extractionKey")).toBe("b".repeat(64));
    return route.fulfill({ body: "fixture spreadsheet", contentType: "application/octet-stream",
      headers: { "Content-Disposition": 'attachment; filename="samples.xlsx"' } });
  });

  await openAnalysis(page);
  await fillParameters(page);
  expect(offsets).toEqual(["0", "1"]);
  await expect(page.getByRole("option", { name: /ignore.pdf/ })).toHaveCount(0);
  expect(executed).toBe(false);
  await run(page).click();
  await expect(result(page)).toContainText("Разность 7 %");
  await expect(result(page)).toContainText("От 1 до 2 м, длина 1 м");
  await expect(result(page)).toContainText("9 % · выше верхнего порога");
  await expect(result(page)).toContainText("102 → 104, ожидаемый шаг 1");
  await expect(result(page)).toContainText("last - first in source-row order");
  await expect(result(page)).toContainText("Missing values are reported, never estimated.");
  const cell = result(page).getByRole("link", { name: "Лист «Керн», строка 5, столбец 3" });
  const target = (await cell.getAttribute("href"))!.slice(1);
  await expect(page.locator(`[id="${target}"]`)).toContainText("Нет значения");
  await expect(page.getByText("Результат программного анализа показан в панели таблицы.")).toBeVisible();
  await expect(page.getByText("Неподтверждённое значение 999 %")).toHaveCount(0);
  await result(page).getByText("Источники и ограничения", { exact: false }).click();
  const download = page.waitForEvent("download");
  await result(page).getByRole("button", { name: "Скачать источник «samples.xlsx»" }).click();
  expect((await download).suggestedFilename()).toBe("samples.xlsx");
});

test("displays_decimal_digits_without_browser_rounding", async ({ page }) => {
  await mockChat(page);
  await page.route(tool, route => route.fulfill({ json: { result: oracle.precise } }));
  await openAnalysis(page);
  await fillParameters(page);
  await run(page).click();
  await expect(result(page)).toContainText("Первое значение 2.00000000000000000000000001 %");
  await expect(result(page)).toContainText("Разность 6.99999999999999999999999999 %");
});

test("missing_values_explain_why_comparison_is_unavailable", async ({ page }) => {
  await mockChat(page);
  await page.route(tool, route => route.fulfill({ json: { result: oracle.empty } }));
  await openAnalysis(page);
  await fillParameters(page, "5");
  await run(page).click();
  await expect(result(page)).toContainText("Недостаточно непустых значений для сравнения");
  await expect(result(page).getByRole("link", { name: "Лист «Керн», строка 5, столбец 3" })).toBeVisible();
  await expect(result(page)).not.toContainText("Разность");
});

test("missing_and_ambiguous_units_request_clarification_without_numeric_result", async ({ page }) => {
  await mockChat(page);
  const requests: string[] = [];
  await page.route(tool, route => {
    const unit = route.request().postDataJSON().arguments.valueUnit;
    requests.push(unit);
    return route.fulfill(unit === "%" ? { json: { result: oracle.control } }
      : { status: 400, json: { code: "sampling_validation_failed" } });
  });
  await openAnalysis(page);
  await fillParameters(page, "3, 4, 5", "");
  await run(page).click();
  await expect(page.getByRole("alert")).toContainText("Уточните единицы интервалов и значений");
  expect(requests).toEqual([]);
  await page.getByLabel("Единица значений").fill("%");
  await run(page).click();
  await expect(result(page)).toContainText("Разность 7 %");
  await page.getByLabel("Единица значений").fill("г/т");
  await run(page).click();
  await expect(page.getByRole("alert")).toContainText("Числовой результат не получен");
  await expect(result(page)).toHaveCount(0);
  expect(requests).toEqual(["%", "г/т"]);
});

test("empty_catalog_explains_why_there_is_no_source_to_analyze", async ({ page }) => {
  await mockChat(page, { documents: [] });
  await openAnalysis(page);
  await expect(page.getByText(/нет файлов XLSX или CSV/)).toBeVisible();
  await expect(run(page)).toHaveCount(0);
});

test("agent_source_denial_does_not_render_results", async ({ page }) => {
  await mockChat(page);
  await page.route(tool, route => route.fulfill({ status: 403, json: { code: "access_denied" } }));
  await openAnalysis(page);
  await fillParameters(page);
  await run(page).click();
  await expect(page.getByRole("alert")).toContainText("Выбранный источник или инструмент недоступен в этом диалоге.");
  await expect(result(page)).toHaveCount(0);
});

test("rejects_a_tool_response_for_different_source_rows", async ({ page }) => {
  await mockChat(page);
  await page.route(tool, route => route.fulfill({ json: { result: oracle.control } }));
  await openAnalysis(page);
  await fillParameters(page, "5");
  await run(page).click();
  await expect(page.getByRole("alert")).toContainText("Сервер не вернул полный результат");
  await expect(result(page)).toHaveCount(0);
});

test("other_agents_keep_their_normal_chat_without_a_sampling_picker", async ({ page }) => {
  await mockChat(page, { name: "Общий помощник" });
  await page.goto(`/agents/chats/${chat.id}`);
  await expect(page.getByRole("textbox", { name: "Сообщение" })).toBeEnabled();
  await expect(page.getByText(toolLabel, { exact: true })).toHaveCount(0);
});
