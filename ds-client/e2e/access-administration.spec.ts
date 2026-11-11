import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import type { AccessPolicy, UserResponse } from "../src/api/generated.js";

const fixtures = JSON.parse(readFileSync(new URL("../../doc-reader.Tests/Fixtures/HTTP/current-api.json", import.meta.url), "utf8"));
const admin: UserResponse = fixtures.scenarios.find((item: { id: string }) => item.id === "auth.me").response.body;
const reader: UserResponse = { ...admin, id: "20000000-0000-0000-0000-000000000002", username: "library-reader", role: "user" };
const group = { id: "30000000-0000-0000-0000-000000000001", name: "Редакторы", userIds: [admin.id] };
const api = "**/backend/api";
const users = /\/backend\/api\/users(?:\?|$)/;
const rolePath = `${api}/admin/users/${reader.id}/role`;
const empty: AccessPolicy = { userIds: [], groupIds: [] };
const problem = (status: number, code: string, title: string) => ({
  status, json: { status, code, title, type: "about:blank", requestId: "access-test" },
});

async function mockUsers(page: Page) {
  await page.route(users, route => route.fulfill({ json: [admin, reader] }));
  await page.route(`${api}/admin/roles`, route => route.fulfill({ json: [
    { id: "user", name: "Пользователь" },
    { id: "knowledge_admin", name: "Администратор знаний" },
    { id: "auditor", name: "Аудитор" },
  ] }));
}

test("user_search_pages_and_role_form_uses_server_response", async ({ page }) => {
  await mockUsers(page);
  const offsets: string[] = [];
  await page.route(users, route => {
    const { searchParams } = new URL(route.request().url());
    if (!searchParams.has("search")) return route.fulfill({ json: [admin, reader] });
    expect(searchParams.get("search")).toBe("reader");
    const offset = searchParams.get("offset") ?? "0";
    offsets.push(offset);
    return route.fulfill(offset === "0" ? {
      json: [], headers: { "X-Has-More": "true", "X-Next-Offset": "1" },
    } : { json: [reader] });
  });
  await page.route(rolePath, route => {
    expect(route.request().method()).toBe("PUT");
    expect(route.request().postDataJSON()).toEqual({ roleId: "auditor", expectedRoleId: "user" });
    return route.fulfill({ json: { ...reader, role: "knowledge_admin" } });
  });
  await page.goto("/admin/accounts");
  await page.getByRole("searchbox", { name: "Поиск пользователей по логину" }).fill("  reader  ");
  await page.getByRole("button", { name: "Найти" }).click();
  await page.getByRole("button", { name: `Изменить роль ${reader.username}` }).click();
  expect(offsets).toEqual(["0", "1"]);
  const editor = page.getByRole("region", { name: `Роль пользователя ${reader.username}` });
  await expect(editor).toContainText("завершит активные сессии");
  await editor.getByRole("combobox").selectOption("auditor");
  await editor.getByRole("button", { name: "Сохранить" }).click();
  await expect(editor.getByText("Сохранённая роль: Администратор знаний")).toBeVisible();
  await expect(editor.getByRole("combobox")).toHaveValue("knowledge_admin");
  await expect(page.getByRole("row").filter({ has: page.getByRole("rowheader", { name: reader.username }) }))
    .toContainText("Администратор знаний");
});

test("missing_user_and_role_conflict_preserve_saved_state_until_reload", async ({ page }) => {
  await mockUsers(page);
  let current = reader;
  await page.route(users, route => route.fulfill({ json: [admin, current] }));
  let calls = 0;
  await page.route(rolePath, route => {
    calls++;
    if (calls === 3) {
      expect(route.request().postDataJSON()).toEqual({ roleId: "auditor", expectedRoleId: "knowledge_admin" });
      return route.fulfill({ json: { ...current, role: "auditor" } });
    }
    expect(route.request().postDataJSON()).toEqual({ roleId: "auditor", expectedRoleId: "user" });
    if (calls === 1) return route.fulfill(problem(404, "user_not_found", "Пользователь не найден."));
    current = { ...reader, role: "knowledge_admin" };
    return route.fulfill(problem(409, "conflict", "Роль уже изменена другим администратором."));
  });
  await page.goto("/admin/accounts");
  const open = page.getByRole("button", { name: `Изменить роль ${reader.username}` });
  const role = page.getByRole("combobox", { name: "Новая роль" });
  const save = page.getByRole("button", { name: "Сохранить" });
  await open.click();
  await role.selectOption("auditor");
  await save.click();
  await expect(page.getByRole("alert")).toContainText("Пользователь не найден.");
  await expect(page.getByText("Сохранённая роль: Пользователь")).toBeVisible();
  await expect(page.getByText("Изменения сохранены.")).toHaveCount(0);
  await save.click();
  await expect(page.getByRole("alert")).toContainText("Роль уже изменена");
  await expect(save).toBeDisabled();
  await page.getByRole("button", { name: "Загрузить сохранённое состояние" }).click();
  await open.click();
  await expect(role).toHaveValue("knowledge_admin");
  await role.selectOption("auditor");
  await save.click();
  await expect(page.getByText("Сохранённая роль: Аудитор")).toBeVisible();
  expect(calls).toBe(3);
});

test("group_search_and_membership_use_saved_group_response", async ({ page }) => {
  await mockUsers(page);
  let userReads = 0;
  await page.route(users, route => {
    userReads++;
    return route.fulfill({ json: [admin, reader] });
  });
  let search: string | null = null;
  await page.route(`${api}/admin/groups?*`, route => {
    search = new URL(route.request().url()).searchParams.get("search");
    return route.fulfill({ json: search ? [group] : [] });
  });
  let current = group;
  await page.route(`${api}/admin/groups/${group.id}`, route => route.fulfill({ json: current }));
  await page.route(`${api}/admin/groups/${group.id}/members`, route => {
    if (current === group) {
      expect(route.request().postDataJSON()).toEqual({ userIds: [admin.id, reader.id], expectedUserIds: [admin.id] });
      current = { ...group, userIds: [reader.id] };
      return route.fulfill({ json: current });
    }
    expect(route.request().postDataJSON()).toEqual({ userIds: [reader.id, admin.id], expectedUserIds: [reader.id] });
    current = { ...group, userIds: [] };
    return route.fulfill(problem(409, "conflict", "Состав группы уже изменился."));
  });
  await page.goto("/admin/accounts");
  await page.getByRole("button", { name: "Группы", exact: true }).click();
  await page.getByRole("searchbox", { name: "Поиск групп по имени" }).fill("Ред");
  await page.getByRole("button", { name: "Найти" }).click();
  await page.getByRole("combobox", { name: "Группа", exact: true }).selectOption(group.id);
  expect(search).toBe("Ред");
  await page.getByRole("checkbox", { name: reader.username }).check();
  await page.getByRole("button", { name: "Сохранить" }).click();
  await expect(page.getByText(`Сохранённые участники: ${reader.username}`)).toBeVisible();
  const adminCheckbox = page.getByRole("checkbox", { name: admin.username });
  await expect(adminCheckbox).not.toBeChecked();
  await adminCheckbox.check();
  await page.getByRole("button", { name: "Сохранить" }).click();
  await expect(page.getByRole("alert")).toContainText("Состав группы уже изменился.");
  const readsBeforeReload = userReads;
  await page.getByRole("button", { name: "Загрузить сохранённое состояние" }).click();
  await expect(page.getByText("Сохранённые участники: Нет")).toBeVisible();
  expect(userReads).toBe(readsBeforeReload + 1);
});

test("agent_document_and_source_assignments_are_independent", async ({ page }) => {
  await mockUsers(page);
  await page.route(`${api}/admin/groups?*`, route => route.fulfill({ json: [group] }));
  const id = "40000000-0000-0000-0000-000000000001";
  const cases = [
    { kind: "agents", tab: "Агенты", target: "Агент", item: { id, name: "Помощник" }, copy: "Для документов и источников знаний нужны отдельные разрешения." },
    { kind: "documents", tab: "Документы", target: "Документ", item: { document: { id, fileName: "manual.pdf" } }, copy: "Доступ владельца сохраняется." },
    { kind: "knowledge-sources", tab: "Источники знаний", target: "Источник знаний", item: { id, name: "Библиотека" }, copy: "Чтение его документов требует отдельного доступа." },
  ];
  const writes: string[] = [];
  for (const resource of cases) {
    const path = `${api}/admin/${resource.kind}`;
    await page.route(`${path}?*`, route => route.fulfill({ json: [resource.item] }));
    await page.route(`${path}/${id}`, route => route.fulfill({ json: { ...resource.item, access: empty } }));
    await page.route(`${path}/${id}/access`, route => {
      expect(route.request().method()).toBe("PUT");
      expect(route.request().postDataJSON()).toEqual({
        access: { userIds: [reader.id], groupIds: [] }, expectedAccess: empty,
      });
      writes.push(resource.kind);
      return route.fulfill({ json: { userIds: [], groupIds: [group.id] } });
    });
  }
  await page.goto("/admin/accounts");
  await page.getByRole("button", { name: "Назначения доступа", exact: true }).click();
  const panel = page.getByRole("region", { name: "Назначения доступа" });
  for (const [index, resource] of cases.entries()) {
    await panel.getByRole("button", { name: resource.tab, exact: true }).click();
    await expect(panel).toContainText(resource.copy);
    await panel.getByRole("combobox", { name: resource.target, exact: true }).selectOption(id);
    await expect(panel.getByRole("checkbox", { name: group.name })).not.toBeChecked();
    await panel.getByRole("checkbox", { name: reader.username }).check();
    await panel.getByRole("button", { name: "Сохранить" }).click();
    await expect(panel.getByText(`Группы: ${group.name}`)).toBeVisible();
    await expect(panel.getByRole("checkbox", { name: reader.username })).not.toBeChecked();
    expect(writes).toEqual(cases.slice(0, index + 1).map(item => item.kind));
  }
});

test("admin_route_gate_and_server_acl_refusal_prevent_success", async ({ page }) => {
  const requests: string[] = [];
  page.on("request", request => {
    if (users.test(request.url()) || request.url().includes("/backend/api/admin/")) requests.push(request.url());
  });
  await page.route(`${api}/auth/me`, route => route.fulfill({ json: { ...admin, role: "knowledge_admin" } }));
  await page.goto("/admin/accounts");
  await expect(page.getByRole("alert")).toContainText("Доступ разрешён только администратору.");
  expect(requests).toEqual([]);
  await page.unroute(`${api}/auth/me`);
  await mockUsers(page);
  await page.route(`${api}/admin/groups?*`, route => route.fulfill({ json: [group] }));
  await page.route(`${api}/admin/agents?*`, route => route.fulfill({ json: [{ id: group.id, name: "Агент" }] }));
  await page.route(`${api}/admin/agents/${group.id}`, route => route.fulfill({ json: { access: empty } }));
  await page.route(`${api}/admin/agents/${group.id}/access`, route =>
    route.fulfill(problem(403, "access_denied", "Недостаточно прав.")));
  await page.reload();
  await page.getByRole("button", { name: "Назначения доступа", exact: true }).click();
  const panel = page.getByRole("region", { name: "Назначения доступа" });
  await panel.getByRole("combobox", { name: "Агент", exact: true }).selectOption(group.id);
  await panel.getByRole("checkbox", { name: reader.username }).check();
  await panel.getByRole("button", { name: "Сохранить" }).click();
  await expect(panel.getByRole("alert")).toContainText("Недостаточно прав.");
  await expect(panel.getByText("Пользователи: Нет")).toBeVisible();
  await expect(panel.getByText("Изменения сохранены.")).toHaveCount(0);
});
