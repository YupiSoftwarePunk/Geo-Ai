import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import type { UserResponse } from "../src/api/generated.js";

const fixtures = JSON.parse(readFileSync(new URL("../../doc-reader.Tests/Fixtures/HTTP/current-api.json", import.meta.url), "utf8"));
const account: UserResponse = fixtures.scenarios.find((item: { id: string }) => item.id === "auth.me").response.body;
const guide = (page: Page) => page.getByRole("region", { name: "Руководство", exact: true });
const personal = [["Мой аккаунт", "/account"]] as const;
const chat = [["Чат", "/chat"], ["Агенты", "/agents"]] as const;
const documents = [["Документы и индексация", "/admin/documents"]] as const;
const audit = [["Журнал аудита", "/admin/audit-events"]] as const;
const admin = [
  ["Управление агентами", "/admin/agents"], ...documents, ["Аккаунты", "/admin/accounts"], ...audit,
  ["Состояние сервисов", "/admin/status"], ["Эксплуатационные лимиты", "/admin/settings"],
] as const;
const roles = [
  { role: "user", label: "Пользователь", links: [...chat, ...personal] },
  { role: "department_head", label: "Руководитель отдела", links: [...chat, ...personal] },
  { role: "knowledge_admin", label: "Администратор знаний", links: [...chat, ...documents, ...personal] },
  { role: "auditor", label: "Аудитор", links: [...audit, ...personal] },
  { role: "admin", label: "Администратор", links: [...chat, ...admin, ...personal] },
] as const;

async function setRole(page: Page, role: UserResponse["role"]) {
  await page.route("**/backend/api/auth/me", route => route.fulfill({ json: { ...account, role } }));
}

for (const { role, label, links } of roles) {
  test(`guide_${role}_matches_the_sidebar_and_shows_only_allowed_operations`, async ({ page }) => {
    await setRole(page, role);
    await page.goto("/guide");
    await expect(guide(page).getByText(`Ваша роль — ${label}.`, { exact: true })).toBeVisible();
    await expect(guide(page).getByRole("link")).toHaveCount(links.length);
    for (const [title, path] of links) {
      await expect(guide(page).getByRole("link", { name: title, exact: true })).toHaveAttribute("href", path);
      await expect(page.getByRole("navigation", { name: "Основная навигация" })
        .getByRole("button", { name: title, exact: true })).toBeVisible();
    }
    if (role === "auditor") {
      await expect(guide(page).getByRole("heading", { name: "Как пользоваться чатом" })).toHaveCount(0);
      await expect(guide(page)).toContainText("назначенные события");
    }
    if (role === "knowledge_admin") {
      await expect(guide(page)).toContainText("назначенными документами");
      await expect(guide(page)).not.toContainText("Зарегистрировать файл с NAS");
    }
    if (role === "user" || role === "department_head") {
      await expect(guide(page).getByRole("heading", { name: "Администрирование" })).toHaveCount(0);
    }
  });
}

test("guide_links_open_each_screen_with_its_russian_heading", async ({ page }) => {
  await page.goto("/guide");
  const targets = [
    ["Чат", "/chat", "Ваш диалог"], ["Агенты", "/agents", "Доступные агенты"],
    ...admin.map(([name, path]) => [name, path, name]), ["Мой аккаунт", "/account", "Мой аккаунт"],
  ];
  for (const [link, path, heading] of targets) {
    await test.step(`Open ${path} from the guide`, async () => {
      await guide(page).getByRole("link", { name: link, exact: true }).click();
      await expect(page).toHaveURL(path);
      await expect(page.getByRole("heading", { name: heading, exact: true })).toBeVisible();
      await page.goBack();
      await expect(page).toHaveURL("/guide");
      await expect(guide(page)).toBeVisible();
    });
  }
});

test("returning_to_chat_from_the_guide_preserves_the_draft", async ({ page }) => {
  await page.goto("/chat");
  const prompt = page.getByRole("textbox", { name: "Сообщение", exact: true });
  await prompt.fill("Черновик вопроса");
  await page.getByRole("button", { name: "Руководство", exact: true }).click();
  await guide(page).getByRole("link", { name: "Чат", exact: true }).click();
  await expect(page).toHaveURL("/chat");
  await expect(prompt).toHaveValue("Черновик вопроса");
});

test("russian_guide_explains_statuses_limits_and_mvp_boundaries", async ({ page }) => {
  await page.goto("/guide");
  await expect(page.locator("html")).toHaveAttribute("lang", "ru");
  for (const label of ["Загрузить предыдущие сообщения", "Источники и ограничения", "Анализ таблицы опробования",
    "Копировать черновик", "Создать агента", "Назначения доступа", "Повторить обработку", "Обновить состояние", "Перечитать настройки"]) {
    await expect(guide(page)).toContainText(`«${label}»`);
  }
  await expect(guide(page)).toContainText("специалист должен проверить источники, пробелы, допущения и противоречия");
  await expect(guide(page)).toContainText("сохраняет запись документа и файл на NAS");
  await expect(guide(page)).toContainText("«Удалить исходный файл» в интерфейсе недоступно");
  await expect(guide(page)).toContainText("Ошибка API состояния показана отдельно");
  await expect(guide(page)).toContainText("Размер файла указывается в байтах, тайм-аут модели — в секундах, параллелизм — в числе заданий");
  await expect(guide(page)).not.toContainText(/Экспорт отчёта|Отправить отчёт|Фильтры журнала аудита/);
});
