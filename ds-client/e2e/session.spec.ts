import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;

test('login_validates_clears_password_and_blocks_duplicate_submission', async ({ page }) => {
  const urls: string[] = [];
  const logs: string[] = [];
  page.on('request', request => urls.push(request.url()));
  page.on('console', message => logs.push(message.text()));
  page.on('pageerror', error => logs.push(error.message));
  let submissions = 0;
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/backend/api/auth/login', async route => {
    submissions++;
    await gate;
    await route.fulfill({ status: 401, json: body('auth.invalid-credentials') });
  });
  await page.goto('/__fixtures/login');
  const submit = page.getByRole('button', { name: 'Войти', exact: true });
  const username = page.getByRole('textbox', { name: 'Логин', exact: true });
  const password = page.getByLabel('Пароль', { exact: true });
  await submit.click();
  expect(submissions).toBe(0);
  await username.fill('   ');
  await password.fill('private-test-password');
  await submit.click();
  await expect(page.getByRole('alert')).toContainText('Введите логин и пароль.');
  expect(submissions).toBe(0);
  await username.fill('fixture-admin');
  await page.getByRole('button', { name: 'Показать пароль', exact: true }).click();
  await expect(password).toHaveAttribute('type', 'text');
  // Two synchronous submit events also exercise the guard before React renders.
  await page.getByRole('form').evaluate(form => {
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  });
  await expect(password).toHaveValue('');
  await expect(password).toHaveAttribute('type', 'password');
  await expect(page.getByRole('button', { name: 'Вход…', exact: true })).toBeDisabled();
  await expect.poll(() => submissions).toBe(1);
  release();
  await expect(page.getByRole('alert')).toContainText('Неверный логин или пароль');
  await expect(password).toHaveValue('');
  await expect(submit).toBeEnabled();
  expect(submissions).toBe(1);
  expect([...urls, ...logs].join('\n')).not.toContain('private-test-password');
});

for (const failure of ['network', 'unavailable'] as const) {
  test(`login_distinguishes_${failure}_from_invalid_credentials`, async ({ page }) => {
    await page.goto('/__fixtures/login');
    await page.route('**/backend/api/auth/login', route => failure === 'network'
      ? route.abort('failed')
      : route.fulfill({ status: 503, contentType: 'text/html', body: 'Unavailable' }));
    await page.getByRole('textbox', { name: 'Логин', exact: true }).fill('fixture-admin');
    await page.getByLabel('Пароль', { exact: true }).fill('private-test-password');
    await page.getByRole('button', { name: 'Войти', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText(failure === 'network'
      ? 'Не удалось связаться с сервером.' : 'Сервер не смог выполнить запрос.');
    await expect(page.getByRole('alert')).not.toContainText('Неверный логин или пароль');
    await expect(page.getByLabel('Пароль', { exact: true })).toHaveValue('');
    await expect(page.getByRole('button', { name: 'Войти', exact: true })).toBeEnabled();
  });
}

for (const ending of ['logout', 'expiry'] as const) {
  test(`${ending}_clears_previous_user_history_and_draft_before_next_login`, async ({ page }) => {
    await page.goto('/__fixtures/success');
    const oldMessage = body('messages.page-latest')[1].error;
    await expect(page.getByText(oldMessage, { exact: true })).toBeVisible();
    await page.getByRole('textbox', { name: 'Сообщение', exact: true }).fill('Previous user private draft');
    if (ending === 'logout') {
      await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).click();
      await page.getByRole('button', { name: 'Выйти из аккаунта', exact: true }).click();
    } else {
      await page.route('**/backend/api/users', route => route.fulfill({ status: 401, json: body('auth.session-ended') }));
      await page.getByRole('button', { name: 'Аккаунты', exact: true }).click();
    }
    await expect(page).toHaveURL('/login');
    await expect(page.getByRole('status')).toContainText(ending === 'logout' ? 'Вы вышли из аккаунта.' : 'Сессия завершена.');
    await expect(page.getByRole('article')).toHaveCount(0);
    await expect(page.getByText('fixture-admin', { exact: true })).toHaveCount(0);
    await page.route('**/backend/api/auth/login', route => route.fulfill({ json: {
      ...body('auth.login'), id: '20000000-0000-0000-0000-000000000002', username: 'second-user', role: 'user',
    } }));
    await page.route('**/backend/api/chats', route => route.fulfill({ json: [] }));
    await page.getByRole('textbox', { name: 'Логин', exact: true }).fill('second-user');
    await page.getByLabel('Пароль', { exact: true }).fill('second-password');
    await page.getByRole('button', { name: 'Войти', exact: true }).click();
    await page.getByRole('button', { name: 'Чат', exact: true }).click();
    await expect(page.getByText('МЕСТО ДЛЯ ХОРОШИХ ВОПРОСОВ')).toBeVisible();
    await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toHaveValue('');
    await expect(page.getByText(oldMessage, { exact: true })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Аккаунты', exact: true })).toHaveCount(0);
    await page.goBack();
    await page.goBack();
    await expect(page.getByText(oldMessage, { exact: true })).toHaveCount(0);
    await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).click();
    await expect(page.getByText('second-user', { exact: true }).first()).toBeVisible();
  });
}

test('logout_failure_allows_retry_without_claiming_session_ended', async ({ page }) => {
  await page.goto('/account');
  await page.route('**/backend/api/auth/logout', route => route.fulfill({ status: 503, body: 'Unavailable' }));
  await page.getByRole('button', { name: 'Выйти из аккаунта', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Сервер не смог выполнить запрос.');
  await expect(page.getByRole('button', { name: 'Выйти из аккаунта', exact: true })).toBeEnabled();
  await expect(page.getByRole('heading', { name: 'Мой аккаунт', exact: true })).toBeVisible();
  await page.unroute('**/backend/api/auth/logout');
  await page.getByRole('button', { name: 'Выйти из аккаунта', exact: true }).click();
  await expect(page).toHaveURL('/login');
  await expect(page.getByRole('status')).toContainText('Вы вышли из аккаунта.');
});

test('logout_cancels_pending_mutation_and_ignores_its_late_401', async ({ page }) => {
  const otherUser = { ...body('auth.me'), id: '20000000-0000-0000-0000-000000000002', username: 'other-user' };
  await page.route('**/backend/api/users', route => route.fulfill({ json: [body('auth.me'), otherUser] }));
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route(`**/backend/api/users/${otherUser.id}`, async route => {
    await gate;
    await route.fulfill({ status: 401, json: body('auth.session-ended') });
  });
  await page.goto('/admin/accounts');
  await page.getByRole('button', { name: 'Удалить аккаунт other-user', exact: true }).click();
  const pending = page.waitForRequest(request => request.method() === 'DELETE');
  const canceled = page.waitForEvent('requestfailed', request => request.method() === 'DELETE');
  await page.getByRole('button', { name: 'Да, удалить аккаунт', exact: true }).click();
  await pending;
  await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).click();
  await page.getByRole('button', { name: 'Выйти из аккаунта', exact: true }).click();
  await expect(page).toHaveURL('/login');
  await canceled;
  await page.getByRole('textbox', { name: 'Логин', exact: true }).fill('fixture-admin');
  await page.getByLabel('Пароль', { exact: true }).fill('fixture-only-password');
  await page.getByRole('button', { name: 'Войти', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Как пользоваться чатом' })).toBeVisible();
  release();
  await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Мой аккаунт', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Войти', exact: true })).toHaveCount(0);
});
