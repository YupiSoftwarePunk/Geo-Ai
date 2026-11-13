import { expect, test } from "@playwright/test";
import type { AuditEventResponse } from "../src/api/generated.js";

const auditPath = "/admin/audit-events";
const auditRequest = /\/backend\/api\/admin\/audit-events(?:\?|$)/;
const title = "Журнал аудита";
const emptyMessage = "Нет назначенных вам событий аудита.";
const first: AuditEventResponse = {
  id: "80000000-0000-0000-0000-000000000001",
  actorUserId: "20000000-0000-0000-0000-000000000001",
  action: "document.access_replaced",
  entityType: "document",
  entityId: "30000000-0000-0000-0000-000000000001",
  occurredAtUtc: "2026-11-01T12:34:56+00:00",
  requestId: "audit-request-1",
};
const second: AuditEventResponse = {
  ...first, id: "80000000-0000-0000-0000-000000000002", actorUserId: null, requestId: null,
  action: "authentication.login_failed", entityType: "authentication", entityId: "unknown",
};
const lastPage = { "X-Page-Limit": "1", "X-Has-More": "false" };
const firstPage = { "X-Page-Limit": "1", "X-Has-More": "true", "X-Next-Offset": "1" };

test("shows_only_audit_fields_and_follows_server_offsets", async ({ page }) => {
  const offsets: Array<string | null> = [];
  await page.route(auditRequest, route => {
    const offset = new URL(route.request().url()).searchParams.get("offset");
    offsets.push(offset);
    return route.fulfill(offset === "0"
      ? { json: [{ ...first, changes: { token: "fixture-only-internal-value" } }], headers: firstPage }
      : { json: [second], headers: lastPage });
  });
  await page.goto("/guide");
  await page.getByRole("button", { name: title }).click();
  await expect(page).toHaveURL(auditPath);
  const table = page.getByRole("table", { name: "Назначенные события аудита" });
  for (const field of [first.actorUserId!, first.action, first.entityType, first.entityId, first.requestId!]) {
    await expect(table).toContainText(field);
  }
  await expect(table.locator("time")).toHaveAttribute("datetime", first.occurredAtUtc);
  await expect(table.locator("time")).toContainText("12:34:56");
  await expect(page.getByText("fixture-only-internal-value")).toHaveCount(0);

  const pagination = page.getByRole("navigation", { name: "Страницы журнала аудита" });
  await expect(pagination.getByRole("button", { name: "Назад" })).toBeDisabled();
  await pagination.getByRole("button", { name: "Далее" }).click();
  await expect(table).toContainText(second.action);
  await expect(table).not.toContainText(first.action);
  await expect(table.getByText("Не указан", { exact: true })).toHaveCount(2);
  await expect(pagination).toContainText("Страница 2");
  await expect(pagination.getByRole("button", { name: "Далее" })).toBeDisabled();
  await pagination.getByRole("button", { name: "Назад" }).click();
  await expect(table).toContainText(first.action);
  expect(offsets).toEqual(["0", "1", "0"]);
});

test("shows_loading_then_the_empty_assignment_state_for_an_auditor", async ({ page }) => {
  let release!: () => void;
  const responseGate = new Promise<void>(resolve => { release = resolve; });
  await page.route("**/backend/api/auth/me", async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), role: "auditor" } });
  });
  await page.route(auditRequest, async route => {
    await responseGate;
    await route.fallback();
  });
  await page.goto(auditPath);
  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await expect(page.getByRole("status")).toHaveText("Загрузка журнала аудита…");
  await expect(page.getByText(emptyMessage)).toHaveCount(0);
  release();
  await expect(page.getByText(emptyMessage)).toBeVisible();
  await expect(page.getByRole("table")).toHaveCount(0);
});

for (const { name, response } of [
  { name: "missing_event_field", response: { json: [first, { ...second, requestId: undefined }], headers: { ...lastPage, "X-Page-Limit": "2" } } },
  { name: "missing_pagination_headers", response: { json: [first] } },
  { name: "missing_next_offset", response: { json: [first], headers: { "X-Page-Limit": "1", "X-Has-More": "true" } } },
  { name: "partial_http_response", response: { status: 206, json: [first], headers: lastPage } },
]) {
  test(`rejects_${name}_and_retries_the_page`, async ({ page }) => {
    let retry = false;
    await page.route(auditRequest, route => route.fulfill(retry ? { json: [first], headers: lastPage } : response));
    await page.goto(auditPath);
    await expect(page.getByRole("alert")).toContainText("Сервер вернул неполную или некорректную страницу журнала.");
    await expect(page.getByRole("table")).toHaveCount(0);
    await expect(page.getByText(emptyMessage)).toHaveCount(0);
    retry = true;
    await page.getByRole("button", { name: "Повторить" }).click();
    await expect(page.getByRole("table")).toContainText(first.requestId!);
    await expect(page.getByRole("alert")).toHaveCount(0);
  });
}

test("server_denial_on_next_page_clears_previous_rows", async ({ page }) => {
  await page.route(auditRequest, route => route.fulfill(new URL(route.request().url()).searchParams.get("offset") === "0"
    ? { json: [first], headers: firstPage }
    : { status: 403, json: { title: "Forbidden" } }));
  await page.goto(auditPath);
  await expect(page.getByRole("table")).toContainText(first.action);
  await page.getByRole("button", { name: "Далее" }).click();
  await expect(page.getByRole("alert")).toHaveText("У вас нет доступа к журналу аудита.");
  await expect(page.getByRole("table")).toHaveCount(0);
  await expect(page.getByRole("navigation", { name: "Страницы журнала аудита" })).toHaveCount(0);
});

test("server_error_hides_diagnostics_and_retries_the_current_page", async ({ page }) => {
  let failedOffset: string | null = null;
  let retry = false;
  const internalDiagnostic = "fixture-internal-diagnostic";
  await page.route(auditRequest, route => {
    const offset = new URL(route.request().url()).searchParams.get("offset");
    if (offset === "0") return route.fulfill({ json: [first], headers: firstPage });
    if (retry) {
      expect(offset).toBe(failedOffset);
      return route.fulfill({ json: [second], headers: lastPage });
    }
    failedOffset = offset;
    return route.fulfill({ status: 500, json: { title: internalDiagnostic, requestId: internalDiagnostic },
      headers: { "X-Request-ID": internalDiagnostic } });
  });

  await page.goto(auditPath);
  await expect(page.getByRole("table")).toContainText(first.action);
  await page.getByRole("button", { name: "Далее" }).click();
  await expect(page.getByRole("alert")).toContainText("Сервер не смог выполнить запрос.");
  await expect(page.getByText(internalDiagnostic)).toHaveCount(0);
  await expect(page.getByRole("table")).toHaveCount(0);
  await expect(page.getByText(emptyMessage)).toHaveCount(0);
  retry = true;
  await page.getByRole("button", { name: "Повторить" }).click();
  await expect(page.getByRole("table")).toContainText(second.action);
  await expect(page.getByRole("alert")).toHaveCount(0);
});

test("ordinary_user_cannot_request_audit_on_direct_navigation", async ({ page }) => {
  await page.request.get("/__fixtures/user");
  const requests: string[] = [];
  await page.route(auditRequest, route => {
    requests.push(route.request().url());
    return route.fulfill({ json: [first], headers: lastPage });
  });
  await page.goto(auditPath);
  await expect(page.getByRole("alert")).toHaveText("У вашей роли нет доступа к журналу аудита.");
  await expect(page.getByRole("button", { name: title })).toHaveCount(0);
  await expect(page.getByRole("table")).toHaveCount(0);
  expect(requests).toEqual([]);
});
