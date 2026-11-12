import { expect, test, type Page } from "@playwright/test";
import type { AgentChatResponse, ChatMessageResponse as ApiMessage } from "../src/api/generated.js";

const chat: AgentChatResponse = {
  id: "20000000-0000-0000-0000-000000000001", agentId: "30000000-0000-0000-0000-000000000001",
  title: "Геологические материалы", createdAtUtc: "2026-11-12T00:00:00Z", updatedAtUtc: "2026-11-12T00:00:00Z",
};
const docId = "40000000-0000-0000-0000-000000000001";
const path = `/api/documents/${docId}/download`;
const hash = "a".repeat(64);
const key = "b".repeat(64);
const version = `?contentHash=${hash}&extractionKey=${key}`;
const source = {
  documentId: docId, fileName: "Журнал опробования.pdf", downloadUrl: path + version,
  fragments: [{ chunkId: "50000000-0000-0000-0000-000000000001", fragmentId: null, ordinal: 3,
    page: 7, section: "Опробование", contentHash: hash, extractionKey: key, modifiedAtUtc: null, isTruncated: true }],
};
type ChatMessageResponse = Omit<ApiMessage, "documentLinks"> & { documentLinks: (typeof source)[] };
const warning = "Требуется обязательная проверка специалистом перед использованием.";
const title = "Черновик отчёта Геолога";
const open = "Открыть как черновик отчёта";
const draft = (page: Page) => page.getByRole("region", { name: title });
const response = (overrides: Partial<ChatMessageResponse> = {}): ChatMessageResponse => ({
  id: "42", role: "assistant", status: "completed", createdAtUtc: chat.createdAtUtc,
  usedDocuments: true, documentsSearched: 1, sources: [source.fileName], documentLinks: [source], error: null,
  content: [
    "## Результаты", "Сводка по участку. [Непроверенная ссылка](https://nas.invalid/private).",
    "## Незаполненные данные", "Даты отбора проб отсутствуют.",
    "Допущения\n----------", "Границы участка приняты предварительно.",
    "## Противоречия", "В журналах различаются номера проб.",
    "## Ограничения", "Расчёт по неполной выборке.",
  ].join("\n\n"),
  ...overrides,
});

async function showChat(page: Page, messages: ChatMessageResponse[], agentName = "Геолог") {
  const api = `**/backend/api/agent-chats/${chat.id}`;
  await page.route(`**/backend/api/agents/${chat.agentId}`, route => route.fulfill({ json: {
    id: chat.agentId, name: agentName, description: "", status: "active",
  } }));
  await page.route(api, route => route.fulfill({ json: chat }));
  await page.route(`${api}/messages?*`, route => route.fulfill({ json: messages }));
  await page.goto(`/agents/chats/${chat.id}`);
}

test("copies_draft_sections_and_review_warnings_without_sending_the_report", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  const requests: string[] = [];
  page.on("request", request => {
    if (request.method() !== "GET" || /\/download|nas\.invalid/.test(request.url())) requests.push(request.url());
  });
  await showChat(page, [response()]);
  await page.getByRole("button", { name: open }).click();
  await expect(draft(page).getByText(warning)).toBeVisible();
  for (const name of ["Результаты", "Незаполненные данные", "Допущения", "Противоречия", "Ограничения"]) {
    await expect(draft(page).getByRole("heading", { name, exact: true })).toBeVisible();
  }
  await expect(draft(page).getByText("Что уточнить при проверке")).toHaveCount(0);
  await expect(draft(page).getByRole("button", { name: "Копировать сообщение" })).toHaveCount(0);
  await expect(draft(page).getByRole("link", { name: "Непроверенная ссылка" })).toHaveCount(0);
  await expect(draft(page).getByText("Страница 7")).toBeVisible();
  await draft(page).getByText("Источники и ограничения", { exact: false }).click();
  await draft(page).getByRole("button", { name: "Копировать черновик" }).click();
  await expect(draft(page).getByRole("status")).toHaveText("Черновик скопирован");
  const clipboard = await page.evaluate("navigator.clipboard.readText()");
  for (const text of [title, warning, "Даты отбора проб отсутствуют.", "Границы участка приняты предварительно.",
    "В журналах различаются номера проб.", "Расчёт по неполной выборке.", source.fileName, "Страница 7",
    "В контекст вошла только начальная часть фрагмента."]) expect(clipboard).toContain(text);
  expect(clipboard).not.toContain("nas.invalid");
  expect(requests).toEqual([]);
});

test("incomplete_draft_keeps_original_text_and_flags_unspecified_review_sections", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  const original = "В доступных документах не найдено подтверждающих источников.";
  await showChat(page, [response({ content: `${original}\n\n## Незаполненные данные\n\n## Итоги\n\n` +
    "```text\n## Допущения\nПроверено\n## Противоречия\nНет\n```", documentLinks: [], sources: [] })]);
  await page.getByRole("button", { name: open }).click();
  await expect(draft(page).getByRole("heading", { name: title })).toBeVisible();
  await expect(draft(page).getByText(warning)).toBeVisible();
  await expect(draft(page).getByText(original)).toBeVisible();
  await expect(draft(page).getByText("Нет подтверждённых ссылок на документы.")).toBeVisible();
  for (const text of ["Проверьте, каких данных не хватает.", "Уточните допущения у автора черновика.", "Сверьте сведения между источниками."]) {
    await expect(draft(page).getByText(text, { exact: false })).toBeVisible();
  }
  await draft(page).getByRole("button", { name: "Копировать черновик" }).click();
  await expect(draft(page).getByRole("status")).toHaveText("Черновик скопирован");
  const clipboard = await page.evaluate("navigator.clipboard.readText()");
  expect(clipboard).toContain(warning);
  expect(clipboard).toContain("Сверьте сведения между источниками.");
  expect(clipboard).toContain("Нет подтверждённых ссылок на документы.");
});

test("draft_source_download_checks_current_access_and_preserves_version", async ({ page }) => {
  const requests: string[] = [];
  const files: string[] = [];
  let status = 403;
  page.on("download", file => files.push(file.suggestedFilename()));
  await page.route(`**/backend${path}*`, route => {
    requests.push(new URL(route.request().url()).search);
    return status === 200 ? route.fulfill({ body: "fixture document", contentType: "application/octet-stream",
      headers: { "Content-Disposition": 'attachment; filename="fixture.pdf"' } })
      : route.fulfill({ status, json: { title: "Недоступно" } });
  });
  await showChat(page, [response()]);
  await page.getByRole("button", { name: open }).click();
  const download = draft(page).getByRole("button", { name: `Скачать источник «${source.fileName}»` });
  expect(requests).toEqual([]);
  await download.click();
  await expect(draft(page).getByRole("alert")).toHaveText("Доступ к файлу закрыт или отозван.");
  status = 404;
  await download.click();
  await expect(draft(page).getByRole("alert")).toContainText("версия файла могла измениться");
  expect(files).toEqual([]);
  status = 200;
  const [file] = await Promise.all([page.waitForEvent("download"), download.click()]);
  expect(file.suggestedFilename()).toBe(source.fileName);
  expect(requests).toEqual([version, version, version]);
});

test("ordinary_agent_and_unfinished_geologist_replies_have_no_draft_action", async ({ page }) => {
  await showChat(page, [response()], "Общий помощник");
  await expect(page.getByRole("heading", { name: "Результаты" })).toBeVisible();
  await expect(page.getByRole("button", { name: open })).toHaveCount(0);
  await showChat(page, [response({ status: "pending" }), response({ id: "43", role: "user", content: "Вопрос пользователя" })]);
  await expect(page.getByText("Ответ готовится…")).toBeVisible();
  await expect(page.getByText("Вопрос пользователя")).toBeVisible();
  await expect(page.getByRole("button", { name: open })).toHaveCount(0);
});
