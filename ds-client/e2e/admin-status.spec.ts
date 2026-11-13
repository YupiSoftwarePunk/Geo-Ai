import { expect, test, type Page } from "@playwright/test";
import type { SystemStatusResponse } from "../src/api/generated.js";

const statusPath = "/admin/status";
const statusRequest = /\/backend\/api\/admin\/status(?:\?|$)/;
const title = "Состояние сервисов";
const healthy: SystemStatusResponse = {
  backend: "healthy", model: "healthy", postgres: "healthy", qdrant: "healthy",
  queuedJobs: 12, processingJobs: 3,
};
const services = [
  ["backend", "Backend"], ["model", "Модель"], ["postgres", "PostgreSQL"], ["qdrant", "Qdrant"],
] as const;

function serviceRow(page: Page, label: string) {
  return page.getByRole("list", { name: "Сервисы" }).getByRole("listitem")
    .filter({ has: page.getByText(label, { exact: true }) });
}

function queue(page: Page) {
  return page.getByRole("region", { name: "Обработка документов" });
}

test("checks_on_entry_and_manual_refresh_only_and_updates_timestamp", async ({ page }) => {
  const initialTime = "2026-11-12T10:00:00.000Z";
  const refreshTime = "2026-11-12T10:10:00.000Z";
  await page.clock.install({ time: new Date(initialTime) });
  await page.clock.setFixedTime(new Date(initialTime));
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  let requests = 0;
  await page.route(statusRequest, async route => {
    requests++;
    expect(route.request().method()).toBe("GET");
    if (requests === 1) {
      await gate;
      await route.fallback();
    } else {
      await route.fulfill({ json: healthy });
    }
  });

  await page.goto("/guide");
  await page.getByRole("button", { name: title }).click();
  await expect(page).toHaveURL(statusPath);
  const refresh = page.getByRole("button", { name: "Обновить состояние" });
  await expect(page.getByRole("status")).toContainText("Проверяем состояние сервисов и очереди");
  await expect(serviceRow(page, "Backend")).toContainText("Проверяется");
  await expect(queue(page).getByText("Проверяется", { exact: true })).toHaveCount(2);
  await expect(refresh).toBeDisabled();
  release();
  await expect(serviceRow(page, "Backend")).toContainText("Доступен");
  await expect(serviceRow(page, "Модель")).toContainText("Неизвестно");
  await expect(queue(page).getByText("0", { exact: true })).toHaveCount(2);
  await expect(page.locator("time")).toHaveAttribute("datetime", initialTime);

  await page.clock.fastForward(120_000);
  await expect(refresh).toBeEnabled();
  expect(requests).toBe(1);
  await page.clock.setFixedTime(new Date(refreshTime));
  await refresh.click();
  await expect(serviceRow(page, "Модель")).toContainText("Доступен");
  await expect(queue(page).getByText("12", { exact: true })).toBeVisible();
  await expect(queue(page).getByText("3", { exact: true })).toBeVisible();
  await expect(page.locator("time")).toHaveAttribute("datetime", refreshTime);
  expect(requests).toBe(2);
});

for (const [failed, label] of services) {
  test(`shows_${failed}_outage_alongside_healthy_services`, async ({ page }) => {
    await page.route(statusRequest, route => route.fulfill({ json: { ...healthy, [failed]: "unhealthy" } }));
    await page.goto(statusPath);
    await expect(serviceRow(page, label)).toContainText("Недоступен");
    for (const [key, other] of services) {
      if (key !== failed) await expect(serviceRow(page, other)).toContainText("Доступен");
    }
    await expect(page.getByRole("alert")).toHaveCount(0);
    await expect(queue(page).getByText("3", { exact: true })).toBeVisible();
  });
}

test("shows_degraded_and_unknown_without_rendering_internal_fields", async ({ page }) => {
  const diagnostic = "fixture-internal-configuration";
  await page.route(statusRequest, route => route.fulfill({ json: {
    backend: "healthy", model: "degraded", qdrant: diagnostic,
    queuedJobs: null, processingJobs: -1, internalAddress: diagnostic,
  } }));
  await page.goto(statusPath);
  await expect(serviceRow(page, "Модель")).toContainText("Работает с ограничениями");
  await expect(serviceRow(page, "PostgreSQL")).toContainText("Неизвестно");
  await expect(serviceRow(page, "Qdrant")).toContainText("Неизвестно");
  await expect(queue(page).getByText("Неизвестно", { exact: true })).toHaveCount(2);
  await expect(page.getByText(diagnostic)).toHaveCount(0);
});

test("status_api_failure_clears_previous_states_and_can_be_retried", async ({ page }) => {
  let outage = false;
  const diagnostic = "fixture-internal-connection-string";
  await page.route(statusRequest, route => route.fulfill(outage ? {
    status: 503, json: { title: diagnostic }, headers: { "X-Request-ID": diagnostic },
  } : { json: healthy }));
  await page.goto(statusPath);
  await expect(serviceRow(page, "PostgreSQL")).toContainText("Доступен");
  const lastUpdated = await page.locator("time").getAttribute("datetime");
  outage = true;
  const refresh = page.getByRole("button", { name: "Обновить состояние" });
  await refresh.click();
  await expect(page.getByRole("alert")).toContainText("API состояния недоступен");
  for (const [, label] of services) await expect(serviceRow(page, label)).toContainText("Неизвестно");
  await expect(queue(page).getByText("Неизвестно", { exact: true })).toHaveCount(2);
  await expect(page.locator("time")).toHaveAttribute("datetime", lastUpdated!);
  await expect(page.getByText(diagnostic)).toHaveCount(0);
  outage = false;
  await refresh.click();
  await expect(serviceRow(page, "PostgreSQL")).toContainText("Доступен");
  await expect(page.getByRole("alert")).toHaveCount(0);
});

test("malformed_success_is_a_status_api_error", async ({ page }) => {
  await page.route(statusRequest, route => route.fulfill({ contentType: "text/html", body: "<html>Proxy error</html>" }));
  await page.goto(statusPath);
  await expect(page.getByRole("alert")).toContainText("Сервер вернул некорректный ответ.");
  await expect(page.locator("time")).toHaveCount(0);
  await expect(page.getByText("Proxy error")).toHaveCount(0);
});

test("server_access_denial_is_distinct_from_a_service_outage", async ({ page }) => {
  await page.route(statusRequest, route => route.fulfill({ status: 403, json: { title: "Forbidden" } }));
  await page.goto(statusPath);
  await expect(page.getByRole("alert")).toHaveText("Доступ к API состояния запрещён.");
  await expect(serviceRow(page, "Backend")).toContainText("Неизвестно");
});

test("regular_user_cannot_request_status_via_direct_navigation", async ({ page }) => {
  await page.request.get("/__fixtures/user");
  let requests = 0;
  await page.route(statusRequest, route => {
    requests++;
    return route.fulfill({ json: healthy });
  });
  await page.goto(statusPath);
  await expect(page.getByRole("alert")).toHaveText("Доступ разрешён только администратору.");
  await expect(page.getByRole("button", { name: title })).toHaveCount(0);
  expect(requests).toBe(0);
});
