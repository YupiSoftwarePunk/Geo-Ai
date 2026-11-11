import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";

const fixtures = JSON.parse(readFileSync(new URL("../../doc-reader.Tests/Fixtures/HTTP/current-api.json", import.meta.url), "utf8"));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;
const id = "40000000-0000-0000-0000-000000000001";
const secondId = "40000000-0000-0000-0000-000000000002";
const path = `/api/documents/${id}/download`;
const hash = "a".repeat(64);
const extractionKey = "b".repeat(64);
const timestamp = "2026-11-01T10:00:00Z";
const query = `?contentHash=${hash}&extractionKey=${extractionKey}`;
const fragment = {
  chunkId: "50000000-0000-0000-0000-000000000001", fragmentId: null, ordinal: 34, page: 7,
  section: "Сводка", contentHash: hash, extractionKey, modifiedAtUtc: timestamp, isTruncated: true,
};
const source = { documentId: id, fileName: "report.pdf", downloadUrl: path + query, fragments: [fragment] };
const answer = (overrides = {}) => ({
  ...body("messages.completed"), usedDocuments: true, documentsSearched: 2,
  content: "### Вывод\nРезультат ответа.\n\n### Обоснование\nСведения из отчёта.\n\n### Ограничения\nДанные за октябрь.\n\n### Дальнейшие действия\nСверить показатели.",
  sources: ["legacy-name.txt"], documentLinks: [source], ...overrides,
});

async function history(page: Page, messages: unknown[]) {
  await page.route("**/backend/api/chats/*/messages?*", route => route.fulfill({ json: messages }));
  await page.goto("/chat");
}

const openSources = (page: Page) => page.getByText(/^Источники и ограничения/).click();
const download = (page: Page) => page.getByRole("button", { name: "Скачать источник «report.pdf»", exact: true });
const denied = (status: number) => ({ status, json: { status, code: "not_found", title: "Ресурс недоступен." } });

test("answer_renders_only_supplied_source_coordinates_and_downloads_the_bound_version", async ({ page }) => {
  const second = {
    documentId: secondId, fileName: source.fileName, downloadUrl: `/api/documents/${secondId}/download`,
    fragments: [],
  };
  await history(page, [answer({ documentLinks: [{ ...source, downloadUrl: "/backend" + source.downloadUrl }, second] })]);
  for (const name of ["Вывод", "Обоснование", "Ограничения", "Дальнейшие действия"]) {
    await expect(page.getByRole("heading", { name, exact: true })).toBeVisible();
  }
  await openSources(page);
  const cards = page.getByRole("list", { name: "Документы из ответа" }).getByRole("listitem");
  await expect(cards).toHaveCount(2);
  await expect(cards.nth(0)).toContainText("Страница 7");
  await expect(cards.nth(0)).toContainText("Раздел Сводка");
  await expect(cards.nth(0)).toContainText(hash);
  await expect(cards.nth(0)).toContainText(extractionKey);
  await expect(cards.nth(0).locator("time")).toHaveAttribute("datetime", timestamp);
  await expect(cards.nth(0)).toContainText("только начальная часть фрагмента");
  await expect(cards.nth(1)).toContainText("Версия источника в ответе не подтверждена");
  await expect(cards.nth(1)).not.toContainText(/Страница|Раздел|Дата изменения/);
  await expect(cards.nth(1).getByRole("button", { name: /Скачать текущий файл/ })).toBeEnabled();
  await expect(page.getByText("legacy-name.txt")).toHaveCount(0);
  await expect(page.getByText("Страница 34")).toHaveCount(0);
  await page.route(`**/backend${path}?*`, route => {
    expect(new URL(route.request().url()).search).toBe(query);
    expect(route.request().headers()["x-request-id"]).toBeTruthy();
    return route.fulfill({
      body: "fixture file content",
      contentType: "application/octet-stream",
      headers: { "Content-Disposition": 'attachment; filename="report.pdf"', "Cache-Control": "no-store" },
    });
  });
  const [file] = await Promise.all([page.waitForEvent("download"), download(page).click()]);
  expect(file.suggestedFilename()).toBe("report.pdf");
  expect(await file.failure()).toBeNull();
});

test("no_evidence_is_explicit_and_model_links_stay_text", async ({ page }) => {
  await history(page, [answer({
    usedDocuments: false, documentsSearched: 0, documentLinks: [],
    content: "Модель предложила [прямой файл](http://nas.invalid/report.pdf).",
    sources: ["legacy-name.txt"],
  })]);
  await expect(page.getByText("Нет подтверждённых ссылок на документы.")).toBeVisible();
  await expect(page.getByText("прямой файл")).toBeVisible();
  await expect(page.getByRole("link", { name: "прямой файл" })).toHaveCount(0);
  await openSources(page);
  await expect(page.getByText("legacy-name.txt")).toBeVisible();
  await expect(page.getByRole("button", { name: /Скачать/ })).toHaveCount(0);
});

test("version_conflict_and_untrusted_source_routes_disable_download", async ({ page }) => {
  const attempted: string[] = [];
  page.on("request", request => {
    if (/nas\.invalid|\/api\/documents\//.test(request.url())) attempted.push(request.url());
  });
  await history(page, [answer({
    documentLinks: [
      { ...source, fragments: [{ ...fragment, contentHash: "c".repeat(64) }] },
      { documentId: secondId, fileName: "unsafe.pdf", downloadUrl: "https://nas.invalid/private/unsafe.pdf" },
    ],
  })]);
  await expect(page.locator("summary").filter({ hasText: "Источники и ограничения" })).toContainText("Конфликт версий");
  await openSources(page);
  await expect(page.getByRole("alert").filter({ hasText: "Конфликт версий" })).toBeVisible();
  await expect(page.getByText("Ссылка на файл недействительна.")).toBeVisible();
  await expect(page.getByRole("button", { name: /Скачать/ })).toHaveCount(0);
  expect(attempted).toEqual([]);
});

test("revoked_and_stale_downloads_preserve_version_and_never_follow_nas_redirects", async ({ page }) => {
  let status = 403;
  const paths: string[] = [];
  page.on("request", request => {
    const url = new URL(request.url());
    if (url.pathname.includes("/download") || url.hostname === "nas.invalid") paths.push(url.pathname + url.search);
  });
  await page.route(`**/backend${path}?*`, route => status === 302
    ? route.fulfill({ status, headers: { Location: "https://nas.invalid/report.pdf" } })
    : route.fulfill(denied(status)));
  await history(page, [answer()]);
  await openSources(page);
  for (const [response, error] of [
    [403, "Доступ к файлу закрыт или отозван."],
    [404, "Доступ мог быть отозван или версия файла могла измениться."],
    [503, "Хранилище временно недоступно."],
    [302, "Не удалось скачать файл через сервер."],
  ] as const) {
    status = response;
    await download(page).click();
    await expect(page.getByRole("alert")).toContainText(error);
  }
  expect(paths).toEqual(Array(4).fill("/backend" + path + query));
});

test("agent_chat_shows_inherited_sources_when_library_search_is_off", async ({ page }) => {
  const chatId = "10000000-0000-0000-0000-000000000001";
  const agentId = "30000000-0000-0000-0000-000000000001";
  await page.route(`**/backend/api/agent-chats/${chatId}`, route => route.fulfill({
    json: { id: chatId, agentId, title: "Агент", createdAtUtc: timestamp, updatedAtUtc: timestamp },
  }));
  await page.route(`**/backend/api/agent-chats/${chatId}/messages?*`, route => route.fulfill({
    json: [answer({ usedDocuments: false, documentsSearched: 0, sources: [] })],
  }));
  await page.goto(`/agents/chats/${chatId}`);
  await openSources(page);
  await expect(download(page)).toBeEnabled();
  await expect(page.getByText(/Просмотрено документов/)).toHaveCount(0);
});

test("account_history_opens_a_legacy_source_through_the_protected_current_file_route", async ({ page }) => {
  const admin = body("auth.me");
  const chatId = body("users.chats")[0].id;
  await page.route("**/backend/api/users", route => route.fulfill({ json: [admin] }));
  await page.route(`**/backend/api/users/${admin.id}/chats/${chatId}/messages?*`, route => route.fulfill({
    json: [answer({ documentLinks: [{ documentId: id, fileName: source.fileName, downloadUrl: path }] })],
  }));
  await page.route(`**/backend${path}`, route => route.fulfill({
    body: "current file", contentType: "application/octet-stream",
    headers: { "Content-Disposition": 'attachment; filename="report.pdf"' },
  }));
  await page.goto("/admin/accounts");
  await page.getByRole("button", { name: `История чатов ${admin.username}`, exact: true }).click();
  await openSources(page);
  await expect(page.getByText(/Версия источника в ответе не подтверждена/)).toBeVisible();
  const [file] = await Promise.all([
    page.waitForEvent("download"),
    page.getByRole("button", { name: "Скачать текущий файл «report.pdf»" }).click(),
  ]);
  expect(file.suggestedFilename()).toBe("report.pdf");
});

test("history_refusal_hides_the_completed_reply_and_its_sources", async ({ page }) => {
  let sent = false;
  const messages = /\/backend\/api\/chats\/[^/]+\/messages(?:\?|$)/;
  await page.route(messages, route => {
    if (route.request().method() === "GET") return route.fulfill(sent ? denied(403) : { json: [answer()] });
    sent = true;
    const reply = answer({ content: "Ответ до отзыва доступа." });
    return route.fulfill({
      contentType: "application/x-ndjson", body: JSON.stringify({ type: "completed", message: reply }) + "\n",
    });
  });
  await page.goto("/chat");
  await openSources(page);
  await expect(download(page)).toBeVisible();
  await page.getByRole("textbox", { name: "Сообщение", exact: true }).fill("Уточнение");
  await page.getByRole("button", { name: "Отправить сообщение", exact: true }).click();
  await expect(page.getByText(/Диалог удалён или недоступен/)).toBeVisible();
  await expect(page.getByRole("heading", { name: "Вывод", exact: true })).toHaveCount(0);
  await expect(page.getByText("Ответ до отзыва доступа.")).toHaveCount(0);
  await expect(download(page)).toHaveCount(0);
});
