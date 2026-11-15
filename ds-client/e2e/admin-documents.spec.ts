import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import type { DocumentAdministrationResponse, KnowledgeSourceResponse, ProcessingJobResponse, UserResponse } from "../src/api/generated.js";

type FixtureJob = ProcessingJobResponse & { stage: string | null };

const fixtures = JSON.parse(readFileSync(new URL("../../doc-reader.Tests/Fixtures/HTTP/current-api.json", import.meta.url), "utf8"));
const account: UserResponse = fixtures.scenarios.find((item: { id: string }) => item.id === "auth.me").response.body;
const root = "**/backend/api/admin/documents";
const queue = "**/backend/api/jobs?*";
const time = "2026-11-01T10:00:00Z";
const source: KnowledgeSourceResponse = {
  id: "40000000-0000-0000-0000-000000000001",
  name: "База инструкций", description: "", isEnabled: true, access: { userIds: [account.id], groupIds: [] },
};
const entry: DocumentAdministrationResponse = {
  document: {
    id: "50000000-0000-0000-0000-000000000001", fileName: "manual.pdf",
    sourceFileId: "50000000-0000-0000-0000-000000000001", mediaType: "application/pdf",
    ownerId: account.id, version: "2026.1", sizeBytes: 128, modifiedAtUtc: time,
    contentHash: "document-hash", isEnabled: true, status: null, lastJobId: null, warnings: [], failure: null,
  },
  knowledgeSourceIds: [source.id], access: { userIds: [], groupIds: [] },
};
const id = entry.document.id;
const file = { sourceFileId: "opaque-file-reference", fileName: "nas-file.pdf", sizeBytes: 512, modifiedAtUtc: time };
const failure = { code: "extraction_failed", message: "Не удалось извлечь текст из файла." };
const warning = { code: "possible_ocr_required", message: "Некоторым страницам может потребоваться OCR." };
const failed: FixtureJob = {
  id: "60000000-0000-0000-0000-000000000001", kind: "document_indexing", documentId: id,
  status: "failed", attempt: 1, createdAtUtc: time, startedAtUtc: time, finishedAtUtc: time,
  stage: null, failure, warnings: [],
};
const rejected = (status: number, code: string, title: string) => ({
  status, json: { status, code, title, requestId: "fe08-rejected", type: "about:blank" },
});

async function mockCatalog(page: Page, role: UserResponse["role"] = "admin") {
  await page.route("**/backend/api/auth/me", route => route.fulfill({ json: { ...account, role } }));
  await page.route(`${root}?*`, route => route.fulfill({ json: [entry] }));
  await page.route("**/backend/api/admin/knowledge-sources?*", route => route.fulfill({ json: [source] }));
  await page.route(queue, route => route.fulfill({ json: [] }));
}

test("queue_shows_five_statuses_and_polls_only_active_jobs", async ({ page }) => {
  await mockCatalog(page, "knowledge_admin");
  const attempts: FixtureJob[] = [
    failed,
    { ...failed, id: "queued", status: "queued", stage: null, failure: null, startedAtUtc: null, finishedAtUtc: null },
    { ...failed, id: "processing", status: "processing", stage: "extracting", failure: null, finishedAtUtc: null },
    { ...failed, id: "success", status: "succeeded", failure: null },
    { ...failed, id: "warning", status: "succeeded_with_warnings", failure: null, warnings: [warning] },
  ];
  const offsets: string[] = [];
  const polledJobs: string[] = [];
  let stage = "extracting";
  await page.route("**/backend/api/jobs/*", route => {
    const jobId = new URL(route.request().url()).pathname.split("/").at(-1)!;
    polledJobs.push(jobId);
    const job = attempts.find(item => item.id === jobId)!;
    return route.fulfill({ json: job.status === "processing" ? { ...job, stage } : job });
  });
  await page.route(`${root}/${id}`, route => route.fulfill({ json: entry }));
  await page.route(queue, route => {
    const offset = new URL(route.request().url()).searchParams.get("offset")!;
    offsets.push(offset);
    return route.fulfill(offset === "0" ? {
      json: attempts.slice(0, 2), headers: { "X-Has-More": "true", "X-Next-Offset": "2" },
    } : { json: attempts.slice(2) });
  });
  await page.goto("/guide");
  await page.getByRole("button", { name: "Документы и индексация" }).click();
  await page.getByRole("combobox", { name: "Документ", exact: true }).selectOption(id);
  await expect(page.getByRole("article")).toContainText("2026.1");
  await expect(page.getByRole("article")).toContainText(source.name);
  await expect(page.getByRole("button", { name: "Зарегистрировать файл с NAS" })).toHaveCount(0);
  await page.getByRole("button", { name: "Очередь индексации" }).click();
  const list = page.getByRole("list", { name: "Задания индексации" });
  await expect(list.locator(":scope > li")).toHaveCount(5);
  for (const label of ["В очереди", "Обрабатывается", "Успешно ·", "Успешно с предупреждениями", "Ошибка", failure.message, warning.message]) {
    await expect(list).toContainText(label);
  }
  await expect(list).toContainText("Извлечение текста");
  expect(offsets.slice(0, 2)).toEqual(["0", "2"]);
  stage = "indexing";
  await expect(list).toContainText("Стадия · Индексация", { timeout: 12_000 });
  expect(polledJobs.sort()).toEqual(["processing", "queued"]);
  expect(offsets).toEqual(["0", "2"]);
});

test("registration_reports_nas_unavailability_and_invalid_file", async ({ page }) => {
  await mockCatalog(page);
  let nasAvailable = false;
  await page.route("**/backend/api/admin/document-files?*", route => route.fulfill(nasAvailable
    ? { json: [file] } : rejected(503, "service_unavailable", "Хранилище NAS недоступно.")));
  let fileValid = false;
  await page.route(root, route => {
    expect(route.request().method()).toBe("POST");
    expect(route.request().postDataJSON()).toEqual({
      sourceFileId: file.sourceFileId, knowledgeSourceIds: [source.id], access: { userIds: [], groupIds: [] },
    });
    return route.fulfill(fileValid
      ? { status: 201, json: entry }
      : rejected(400, "document_extraction_failed", "Ошибка обработки файла."));
  });
  await page.goto("/admin/documents");
  await page.getByRole("button", { name: "Зарегистрировать файл с NAS" }).click();
  const submit = page.getByRole("button", { name: "Зарегистрировать", exact: true });
  await expect(page.getByRole("alert")).toContainText("Хранилище NAS недоступно.");
  await expect(submit).toBeDisabled();
  nasAvailable = true;
  await page.getByRole("button", { name: "Обновить список файлов NAS" }).click();
  await page.getByLabel("Файл на NAS").selectOption(file.sourceFileId);
  await page.getByRole("checkbox", { name: source.name }).check();
  await submit.click();
  await expect(page.getByRole("alert")).toContainText("Ошибка обработки файла.");
  await expect(page.getByText("Файл зарегистрирован.", { exact: false })).toHaveCount(0);
  fileValid = true;
  await submit.click();
  await expect(page.getByRole("status")).toContainText("Файл зарегистрирован.");
  await expect(page.getByRole("alert")).toHaveCount(0);
});

test("retry_shows_api_refusal_then_a_new_queued_attempt", async ({ page }) => {
  await mockCatalog(page);
  const next: FixtureJob = {
    ...failed, id: "60000000-0000-0000-0000-000000000002", attempt: 2, status: "queued",
    startedAtUtc: null, finishedAtUtc: null, failure: null,
  };
  let allowed = false;
  let jobs = [failed];
  await page.route(queue, route => route.fulfill({ json: jobs }));
  await page.route("**/backend/api/admin/jobs/retry", route => {
    expect(route.request().postDataJSON()).toEqual({ jobId: failed.id });
    if (!allowed) return route.fulfill(rejected(409, "conflict", "Повтор сейчас недоступен."));
    jobs = [next, failed];
    return route.fulfill({ status: 202, json: next });
  });
  await page.goto("/admin/documents");
  await page.getByRole("button", { name: "Очередь индексации" }).click();
  const retry = page.getByRole("button", { name: "Повторить обработку" });
  await retry.click();
  await expect(page.getByRole("alert")).toContainText("Повтор сейчас недоступен.");
  await expect(page.getByText(/Повтор поставлен/)).toHaveCount(0);
  allowed = true;
  await retry.click();
  await expect(page.getByRole("status")).toContainText("Повтор поставлен в очередь. Номер попытки: 2.");
  await expect(page.getByText(/В очереди · Попытка 2/)).toBeVisible();
  await expect(retry).toBeDisabled();
});

test("role_gate_and_server_denial_do_not_change_document_state", async ({ page }) => {
  await mockCatalog(page, "user");
  let catalogReads = 0;
  await page.route(`${root}?*`, route => {
    catalogReads++;
    return route.fulfill({ json: [entry] });
  });
  await page.goto("/admin/documents");
  await expect(page.getByRole("alert")).toContainText("У вашей роли нет доступа");
  await expect(page.getByRole("button", { name: "Документы и индексация" })).toHaveCount(0);
  expect(catalogReads).toBe(0);
  await mockCatalog(page, "knowledge_admin");
  await page.route(`${root}/${id}/enabled`, route => {
    expect(route.request().postDataJSON()).toEqual({ isEnabled: false });
    return route.fulfill(rejected(403, "access_denied", "Недостаточно прав."));
  });
  await page.reload();
  await page.getByRole("combobox", { name: "Документ", exact: true }).selectOption(id);
  await page.getByRole("button", { name: "Отключить документ" }).click();
  await expect(page.getByRole("alert")).toContainText("Недостаточно прав.");
  await expect(page.getByRole("button", { name: "Отключить документ" })).toBeEnabled();
  await expect(page.getByText("Документ отключён.")).toHaveCount(0);
});

test("index_deletion_requires_confirmation_and_keeps_original_action_unavailable", async ({ page }) => {
  await mockCatalog(page, "knowledge_admin");
  let requests = 0;
  await page.route(`${root}/${id}/index`, route => {
    expect(route.request().method()).toBe("DELETE");
    requests++;
    return route.fulfill({ status: 204 });
  });
  await page.goto("/admin/documents");
  await page.getByRole("combobox", { name: "Документ", exact: true }).selectOption(id);
  const remove = page.getByRole("button", { name: "Удалить индекс" });
  await expect(page.getByRole("button", { name: "Удалить исходный файл" })).toBeDisabled();
  page.once("dialog", dialog => dialog.dismiss());
  await remove.click();
  expect(requests).toBe(0);
  let confirmation = "";
  page.once("dialog", dialog => {
    confirmation = dialog.message();
    return dialog.accept();
  });
  await remove.click();
  await expect(page.getByRole("status")).toContainText("Поисковый индекс удалён.");
  expect(confirmation).toContain("Исходный файл и запись документа сохранятся.");
  expect(requests).toBe(1);
});

test("indexing_uses_selected_source_and_disable_uses_confirmed_state", async ({ page }) => {
  await mockCatalog(page, "knowledge_admin");
  const second = { ...source, id: "40000000-0000-0000-0000-000000000002", name: "Вторая база" };
  let current = { ...entry, knowledgeSourceIds: [source.id, second.id] };
  await page.route(`${root}?*`, route => route.fulfill({ json: [current] }));
  await page.route("**/backend/api/admin/knowledge-sources?*", route => route.fulfill({ json: [source, second] }));
  await page.route(`${root}/${id}/refresh?*`, route => {
    expect(route.request().method()).toBe("POST");
    expect(new URL(route.request().url()).searchParams.get("knowledgeSourceId")).toBe(second.id);
    return route.fulfill({ status: 202, json: { ...failed, status: "queued", failure: null } });
  });
  await page.route(`${root}/${id}/enabled`, route => {
    expect(route.request().postDataJSON()).toEqual({ isEnabled: false });
    current = { ...current, document: { ...current.document, isEnabled: false } };
    return route.fulfill({ json: current });
  });
  await page.goto("/admin/documents");
  await page.getByRole("combobox", { name: "Документ", exact: true }).selectOption(id);
  const start = page.getByRole("button", { name: "Запустить индексацию" });
  await expect(start).toBeDisabled();
  await page.getByLabel("Источник для индексации").selectOption(second.id);
  await start.click();
  await expect(page.getByRole("status")).toContainText("Задание поставлено в очередь.");
  await page.getByRole("button", { name: "Отключить документ" }).click();
  await expect(page.getByRole("status")).toContainText("Документ отключён.");
  await expect(page.getByRole("button", { name: "Включить документ" })).toBeEnabled();
  await expect(start).toBeDisabled();
});
