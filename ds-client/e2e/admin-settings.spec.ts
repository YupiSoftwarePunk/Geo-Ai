import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";

const path = "/admin/settings";
const request = /\/backend\/api\/admin\/settings(?:\?|$)/;
const title = "Эксплуатационные лимиты";
const file = "Максимальный размер файла (байты)";
const timeout = "Тайм-аут запроса к модели (секунды)";
const jobs = "Максимум параллельных задач (задания)";
const confirmed = "Введённые настройки подтверждены сервером.";
const defaults = { maxFileSizeBytes: null, modelTimeoutSeconds: null, maxConcurrentJobs: null };
const fixtures = JSON.parse(readFileSync(new URL("../../doc-reader.Tests/Fixtures/HTTP/current-api.json", import.meta.url), "utf8"));
const invalid = fixtures.scenarios.find((scenario: { id: string }) => scenario.id === "system.settings.invalid").response;
const save = (page: Page) => page.getByRole("button", { name: "Сохранить настройки" });

test("preserves_int64_limits_and_confirms_explicit_null_via_fresh_get", async ({ page }) => {
  let release!: () => void;
  const readback = new Promise<void>(resolve => { release = resolve; });
  const requests: string[] = [];
  let wrote = false;
  await page.route(request, async route => {
    const method = route.request().method();
    requests.push(method);
    if (method === "PUT") {
      expect(route.request().headers()["x-csrf-token"]).toBe("fixture-csrf-token");
      expect(route.request().postDataJSON()).toEqual({
        maxFileSizeBytes: "9223372036854775807", modelTimeoutSeconds: null, maxConcurrentJobs: 4,
      });
      wrote = true;
      return route.fulfill({ json: defaults });
    }
    if (wrote) {
      await readback;
      return route.fulfill({ contentType: "application/json", body:
        '{"maxFileSizeBytes":9223372036854775807,"modelTimeoutSeconds":null,"maxConcurrentJobs":4}' });
    }
    return route.fulfill({ contentType: "application/json", body:
      '{"maxFileSizeBytes":9007199254740993,"modelTimeoutSeconds":60,"maxConcurrentJobs":null}' });
  });

  await page.goto("/guide");
  await page.getByRole("button", { name: title }).click();
  await expect(page).toHaveURL(path);
  await expect(page.getByLabel(file)).toHaveValue("9007199254740993");
  await expect(page.getByLabel(timeout)).toHaveValue("60");
  await expect(page.getByLabel(jobs)).toHaveValue("");
  await page.getByLabel(file).fill("9223372036854775807");
  await page.getByLabel(timeout).fill("");
  await page.getByLabel(jobs).fill("4");
  await save(page).click();
  await expect.poll(() => requests).toEqual(["GET", "PUT", "GET"]);
  await expect(save(page)).toBeDisabled();
  await expect(page.getByText(confirmed)).toHaveCount(0);
  release();
  await expect(page.getByRole("status")).toHaveText(confirmed);
  await expect(page.getByLabel(file)).toHaveValue("9223372036854775807");
  await expect(page.getByLabel(timeout)).toHaveValue("");
  await expect(page.getByLabel(jobs)).toHaveValue("4");
});

test("invalid_drafts_show_limits_and_never_send_a_write", async ({ page }) => {
  let writes = 0;
  await page.route(request, route => {
    if (route.request().method() === "PUT") writes++;
    return route.fulfill({ json: defaults });
  });
  await page.goto(path);
  for (const [label, limit] of [[file, "9223372036854775807"], [timeout, "2147483"], [jobs, "2147483647"]]) {
    await expect(page.getByLabel(label)).toHaveAccessibleDescription(`Целое число от 1 до ${limit}`);
  }
  for (const values of [["9223372036854775808", "2147484", "0"], ["1.5", "1e6", "-1"]]) {
    for (const [index, label] of [file, timeout, jobs].entries()) await page.getByLabel(label).fill(values[index]);
    await save(page).click();
    await expect(page.getByRole("alert")).toHaveText("Проверьте значения полей.");
    for (const label of [file, timeout, jobs]) await expect(page.getByLabel(label)).toHaveAttribute("aria-invalid", "true");
  }
  expect(writes).toBe(0);
  await expect(page.getByText(confirmed)).toHaveCount(0);
});

test("server_validation_maps_field_errors_and_preserves_the_draft", async ({ page }) => {
  const requests: string[] = [];
  await page.route(request, route => {
    const method = route.request().method();
    requests.push(method);
    return route.fulfill(method === "GET" ? { json: defaults } : {
      status: invalid.status, headers: invalid.headers,
      json: { ...invalid.body, errors: { ...invalid.body.errors, modelTimeoutSeconds: ["Недопустимый тайм-аут."] } },
    });
  });
  await page.goto(path);
  await page.getByLabel(timeout).fill("60");
  await save(page).click();
  await expect(page.getByRole("alert")).toContainText("Проверьте поля запроса.");
  await expect(page.getByRole("alert")).toContainText("Недопустимое значение поля.");
  await expect(page.getByLabel(timeout)).toHaveAccessibleDescription(/Недопустимый тайм-аут/);
  await expect(page.getByLabel(timeout)).toHaveValue("60");
  await expect(page.getByText(confirmed)).toHaveCount(0);
  expect(requests).toEqual(["GET", "PUT"]);
});

for (const failure of ["write", "readback"] as const) {
  test(`failed_${failure}_requires_a_fresh_read_without_repeating_the_write`, async ({ page }) => {
    let writes = 0;
    let reads = 0;
    await page.route(request, route => {
      if (route.request().method() === "PUT") {
        writes++;
        return route.fulfill(failure === "write" ? { status: 500, json: {} } : { json: defaults });
      }
      reads++;
      if (failure === "readback" && reads === 2) return route.fulfill({ status: 503, json: {} });
      return route.fulfill({ json: reads === 1 ? defaults : { ...defaults, maxConcurrentJobs: 2 } });
    });
    await page.goto(path);
    await page.getByLabel(jobs).fill("2");
    await save(page).click();
    await expect(page.getByRole("alert")).toContainText("Результат сохранения не подтверждён.");
    await expect(save(page)).toBeDisabled();
    await expect(page.getByText(confirmed)).toHaveCount(0);
    await page.getByRole("button", { name: "Перечитать настройки" }).click();
    await expect(page.getByRole("status")).toHaveText(confirmed);
    expect(writes).toBe(1);
    expect(reads).toBe(failure === "write" ? 2 : 3);
  });
}

test("readback_with_different_values_shows_current_settings_without_confirmation", async ({ page }) => {
  let wrote = false;
  await page.route(request, route => {
    if (route.request().method() === "PUT") {
      wrote = true;
      return route.fulfill({ json: { ...defaults, maxConcurrentJobs: 3 } });
    }
    return route.fulfill({ json: wrote ? { ...defaults, maxConcurrentJobs: 4 } : defaults });
  });
  await page.goto(path);
  await page.getByLabel(jobs).fill("3");
  await save(page).click();
  await expect(page.getByRole("alert")).toContainText("Сервер вернул другие значения.");
  await expect(page.getByLabel(jobs)).toHaveValue("4");
  await expect(page.getByText(confirmed)).toHaveCount(0);
});

test("incomplete_initial_response_never_opens_the_form", async ({ page }) => {
  let complete = false;
  await page.route(request, route => route.fulfill({ json: complete ? defaults : { maxConcurrentJobs: 4 } }));
  await page.goto(path);
  await expect(page.getByRole("alert")).toContainText("Не удалось загрузить настройки.");
  await expect(page.getByRole("form", { name: title })).toHaveCount(0);
  complete = true;
  await page.getByRole("button", { name: "Повторить" }).click();
  await expect(page.getByRole("form", { name: title })).toBeVisible();
});

for (const forbidden of ["read", "write"] as const) {
  test(`server_denial_on_${forbidden}_hides_the_settings_form`, async ({ page }) => {
    await page.route(request, route => route.fulfill(forbidden === "read" || route.request().method() === "PUT"
      ? { status: 403, json: { title: "Forbidden" } } : { json: defaults }));
    await page.goto(path);
    if (forbidden === "write") {
      await page.getByLabel(jobs).fill("2");
      await save(page).click();
    }
    await expect(page.getByRole("alert")).toHaveText("Доступ к эксплуатационным лимитам запрещён.");
    await expect(page.getByRole("form", { name: title })).toHaveCount(0);
    await expect(page.getByText(confirmed)).toHaveCount(0);
  });
}

test("regular_user_cannot_view_or_request_settings_via_direct_navigation", async ({ page }) => {
  await page.request.get("/__fixtures/user");
  let requests = 0;
  await page.route(request, route => {
    requests++;
    return route.fulfill({ json: defaults });
  });
  await page.goto(path);
  await expect(page.getByRole("alert")).toHaveText("Доступ разрешён только администратору.");
  await expect(page.getByRole("button", { name: title })).toHaveCount(0);
  await expect(page.getByRole("form", { name: title })).toHaveCount(0);
  expect(requests).toBe(0);
});
