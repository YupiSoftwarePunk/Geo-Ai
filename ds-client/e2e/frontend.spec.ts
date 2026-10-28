import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;

test('fixture_success_uses_backend_and_preserves_string_ids', async ({ page }) => {
  const requests: string[] = [];
  const ids: string[] = [];
  page.on('request', (request) => {
    requests.push(request.url());
    if (request.url().includes('/backend/')) ids.push(request.headers()['x-request-id']);
  });
  await page.goto('/__fixtures/success');
  const messages = body('messages.page-latest');
  await expect(page.getByText('Ответ готовится…', { exact: true })).toBeVisible();
  await expect(page.getByText(messages[1].error, { exact: true })).toBeVisible();
  await page.getByRole('textbox', { name: 'Сообщение', exact: true }).fill('Проверка ответа');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.getByText(body('messages.completed').content, { exact: true })).toBeVisible();
  await expect(page.getByRole('article')).toHaveCount(3);
  expect(requests.every(url => new URL(url).origin === 'http://127.0.0.1:5175')).toBe(true);
  expect(ids.length).toBeGreaterThan(3);
  expect(ids.every(id => /^[A-Za-z0-9_.-]{1,64}$/.test(id))).toBe(true);
  expect(new Set(ids).size).toBe(ids.length);
  expect(messages.some((message: { id: string }) => BigInt(message.id) > BigInt(Number.MAX_SAFE_INTEGER))).toBe(true);
});

test('fixture_api_error_shows_title_and_request_id_without_retrying_post', async ({ page }) => {
  let sends = 0;
  page.on('request', request => { if (request.method() === 'POST' && request.url().endsWith('/messages')) sends++; });
  await page.goto('/__fixtures/api-error');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Проверка ошибки');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  const error = body('messages.generation-failed');
  await expect(page.getByRole('alert')).toContainText(error.title);
  await expect(page.getByRole('alert')).toContainText(error.requestId);
  await expect(input).toHaveValue('Проверка ошибки');
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(input).toBeEnabled();
  expect(sends).toBe(1);
});

test('routes_support_deep_links_back_forward_and_admin_navigation', async ({ page }) => {
  await page.goto('/admin/accounts');
  await expect(page.getByRole('heading', { name: 'Аккаунты', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await expect(page).toHaveURL('/guide');
  await page.goBack();
  await expect(page).toHaveURL('/admin/accounts');
  await expect(page.getByRole('button', { name: 'Аккаунты', exact: true })).toHaveAttribute('aria-current', 'page');
  await page.goForward();
  await expect(page.getByRole('heading', { name: 'Как пользоваться чатом' })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('heading', { name: 'Как пользоваться чатом' })).toBeVisible();
});

test('user_cannot_open_admin_page_or_request_admin_data', async ({ page }) => {
  const adminRequests: string[] = [];
  page.on('request', request => { if (request.url().includes('/backend/api/users')) adminRequests.push(request.url()); });
  await page.goto('/__fixtures/user');
  await expect(page.getByRole('heading', { name: 'Ваш диалог' })).toBeVisible();
  await page.goto('/admin/accounts');
  await expect(page.getByText('Доступ разрешён только администратору.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Аккаунты', exact: true })).toHaveCount(0);
  expect(adminRequests).toEqual([]);
});

test('empty_chat_and_unknown_route_have_russian_states', async ({ page }) => {
  await page.goto('/__fixtures/empty');
  await expect(page.getByText('МЕСТО ДЛЯ ХОРОШИХ ВОПРОСОВ')).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
  await page.goto('/missing');
  await expect(page.getByText('Страница не найдена.')).toBeVisible();
  await page.getByRole('button', { name: 'На главную' }).click();
  await expect(page).toHaveURL('/guide');
});

test('login_errors_csrf_success_and_logout_use_shared_client', async ({ page }) => {
  await page.goto('/__fixtures/login');
  await page.getByRole('textbox', { name: 'Логин', exact: true }).fill('fixture-admin');
  await page.getByLabel('Пароль', { exact: true }).fill('wrong-password');
  await page.getByRole('button', { name: 'Войти', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText(body('auth.invalid-credentials').title);
  await expect(page.getByRole('alert')).toContainText(body('auth.invalid-credentials').requestId);
  await page.getByLabel('Пароль', { exact: true }).fill('fixture-only-password');
  await page.getByRole('button', { name: 'Войти', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Ваш диалог' })).toBeVisible();
  await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).click();
  await page.getByRole('button', { name: 'Выйти из аккаунта', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Войти', exact: true })).toBeVisible();
});

test('non_json_proxy_error_has_request_id_and_retry', async ({ page, context }) => {
  await page.goto('/__fixtures/session-error');
  await expect(page.getByRole('alert')).toContainText('Сервер не смог выполнить запрос.');
  await expect(page.getByRole('alert')).toContainText('fixture-proxy-error');
  await context.clearCookies();
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Ваш диалог' })).toBeVisible();
});

test('expired_session_returns_to_login', async ({ page }) => {
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('heading', { name: 'Ваш диалог' })).toBeVisible();
  await page.route('**/backend/api/users', route => route.fulfill({ status: 401, json: body('auth.session-ended') }));
  await page.getByRole('button', { name: 'Аккаунты', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Войти', exact: true })).toBeVisible();
});
