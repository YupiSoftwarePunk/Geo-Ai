import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;

test('fixture_success_uses_backend_and_preserves_string_ids', async ({ page }) => {
  const requests: string[] = [];
  const ids: string[] = [];
  const messageBodies: unknown[] = [];
  page.on('request', (request) => {
    requests.push(request.url());
    if (request.url().includes('/backend/')) ids.push(request.headers()['x-request-id']);
    if (request.method() === 'POST' && request.url().endsWith('/messages')) messageBodies.push(request.postDataJSON());
  });
  await page.goto('/__fixtures/success');
  const messages = body('messages.page-latest');
  await expect(page.getByText('Ответ готовится…', { exact: true })).toBeVisible();
  await expect(page.getByText(messages[1].error, { exact: true })).toBeVisible();
  await page.getByRole('textbox', { name: 'Сообщение', exact: true }).fill('Проверка ответа');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.getByText(body('messages.completed').content, { exact: true })).toBeVisible();
  await expect(page.getByRole('article')).toHaveCount(3);
  // Leave model context to the backend; hidden UI defaults must not break its DTO validation.
  expect(messageBodies).toEqual([{ prompt: 'Проверка ответа', useDocuments: false }]);
  const frontendOrigin = new URL(page.url()).origin;
  expect(requests.every(url => new URL(url).origin === frontendOrigin)).toBe(true);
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

test('admin_can_load_more_chats_only_in_own_account_history', async ({ page }) => {
  const admin = body('auth.me');
  const otherAccounts = [
    { ...admin, id: '20000000-0000-0000-0000-000000000002', username: 'other-user', role: 'user' },
    { ...admin, id: '20000000-0000-0000-0000-000000000003', username: 'other-admin' },
  ];
  const chats = body('users.chats');
  const older = { ...chats[0], id: '40000000-0000-0000-0000-000000000009', title: 'Предыдущий диалог' };
  const offsets: string[] = [];
  const historyRequests: string[] = [];
  page.on('request', request => {
    const path = new URL(request.url()).pathname;
    if (/\/api\/users\/[^/]+\/chats/.test(path)) historyRequests.push(path);
  });
  await page.route('**/backend/api/users', route => route.fulfill({ json: [admin, ...otherAccounts] }));
  await page.route(`**/backend/api/users/${admin.id}/chats?*`, route => {
    const { searchParams } = new URL(route.request().url());
    expect(searchParams.get('limit')).toBe('20');
    const offset = searchParams.get('offset')!;
    offsets.push(offset);
    return route.fulfill(offset === '0'
      ? { json: chats, headers: { 'X-Has-More': 'true', 'X-Next-Offset': '3' } }
      : { json: [older], headers: { 'X-Has-More': 'false' } });
  });
  await page.goto('/admin/accounts');
  const table = page.getByRole('table', { name: 'Список аккаунтов' });
  await expect(table).toBeVisible();
  for (const account of otherAccounts) {
    const row = table.getByRole('row').filter({ has: page.getByRole('rowheader', { name: account.username, exact: true }) });
    await expect(row).toBeVisible();
    await expect(row.getByRole('button', { name: /История чатов/ })).toHaveCount(0);
    await expect(row.getByRole('button', { name: `Удалить аккаунт ${account.username}`, exact: true })).toBeVisible();
  }
  await expect(table.getByRole('button', { name: /История чатов/ })).toHaveCount(1);
  expect(historyRequests).toEqual([]);
  await table.getByRole('button', { name: `История чатов ${admin.username}`, exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `История чатов: ${admin.username}`, exact: true });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('combobox', { name: 'Диалог', exact: true })).toHaveValue(body('users.chats')[0].id);
  await expect(dialog.getByLabel('Сообщения диалога')).toHaveAttribute('aria-busy', 'false');
  await expect(dialog.getByRole('article')).not.toHaveCount(0);
  expect(historyRequests).toEqual([
    `/backend/api/users/${admin.id}/chats`,
    `/backend/api/users/${admin.id}/chats/${body('users.chats')[0].id}/messages`,
  ]);
  expect(offsets).toEqual(['0']);
  const loadMore = dialog.getByRole('button', { name: 'Загрузить ещё диалоги' });
  await loadMore.click();
  await expect(dialog.getByRole('option', { name: /Предыдущий диалог/ })).toBeAttached();
  await expect(dialog.getByRole('combobox', { name: 'Диалог', exact: true })).toHaveValue(chats[0].id);
  await expect(loadMore).toHaveCount(0);
  expect(offsets).toEqual(['0', '3']);
  await dialog.getByRole('button', { name: 'Закрыть историю чатов', exact: true }).click();
  await expect(dialog).toHaveCount(0);
});

test('account_history_access_denial_clears_loaded_pages', async ({ page }) => {
  const admin = body('auth.me');
  const chats = body('users.chats');
  const offsets: string[] = [];
  await page.route('**/backend/api/users', route => route.fulfill({ json: [admin] }));
  await page.route(`**/backend/api/users/${admin.id}/chats?*`, route => {
    const offset = new URL(route.request().url()).searchParams.get('offset')!;
    offsets.push(offset);
    return route.fulfill(offset === '0'
      ? { json: chats, headers: { 'X-Has-More': 'true', 'X-Next-Offset': '1' } }
      : { status: 403, json: { title: 'Доступ к истории запрещён.' } });
  });
  await page.goto('/admin/accounts');
  await page.getByRole('button', { name: `История чатов ${admin.username}`, exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `История чатов: ${admin.username}`, exact: true });
  await expect(dialog.getByRole('article')).not.toHaveCount(0);
  await dialog.getByRole('button', { name: 'Загрузить ещё диалоги' }).click();
  await expect(dialog.getByRole('alert')).toContainText('Доступ к истории запрещён.');
  await expect(dialog.getByRole('combobox')).toHaveCount(0);
  await expect(dialog.getByRole('article')).toHaveCount(0);
  await dialog.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(dialog.getByRole('combobox', { name: 'Диалог', exact: true })).toHaveValue(chats[0].id);
  expect(offsets).toEqual(['0', '1', '0']);
});

test('user_cannot_open_admin_page_or_request_admin_data', async ({ page }) => {
  const adminRequests: string[] = [];
  page.on('request', request => { if (request.url().includes('/backend/api/users')) adminRequests.push(request.url()); });
  await page.goto('/__fixtures/user');
  await expect(page.getByRole('heading', { name: 'Ваш диалог' })).toBeVisible();
  await page.goto('/admin/accounts');
  await expect(page.getByText('Доступ разрешён только администратору.')).toBeVisible();
  await page.reload();
  await expect(page.getByRole('alert')).toHaveText('Доступ разрешён только администратору.');
  await expect(page.getByRole('table', { name: 'Список аккаунтов' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Аккаунты', exact: true })).toHaveCount(0);
  expect(adminRequests).toEqual([]);
});

test('auditor_cannot_open_chat_or_request_chat_data', async ({ page }) => {
  const chatRequests: string[] = [];
  page.on('request', request => { if (request.url().includes('/backend/api/chats')) chatRequests.push(request.url()); });
  await page.route('**/backend/api/auth/me', route => route.fulfill({ json: { ...body('auth.me'), role: 'auditor' } }));
  await page.goto('/chat');
  await expect(page.getByRole('alert')).toHaveText('У вашей роли нет доступа к чату.');
  await expect(page.getByRole('button', { name: 'Чат', exact: true })).toHaveCount(0);
  expect(chatRequests).toEqual([]);
});

test('returning_to_admin_rechecks_role_before_mounting_account_list', async ({ page }) => {
  let accountListRequests = 0;
  await page.route('**/backend/api/users', route => {
    accountListRequests++;
    return route.fulfill({ json: [{ ...body('auth.me'), username: 'private-admin-row' }] });
  });
  await page.goto('/admin/accounts');
  const privateRow = page.getByRole('rowheader', { name: 'private-admin-row (вы)' });
  await expect(privateRow).toBeVisible();
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await expect(privateRow).toHaveCount(0);

  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/backend/api/auth/me', async route => {
    await gate;
    await route.fulfill({ json: { ...body('auth.me'), role: 'user' } });
  });
  await page.goBack();
  try {
    await expect(page).toHaveURL('/admin/accounts');
    await expect(page.getByRole('status')).toHaveText('Проверка входа…');
    await expect(privateRow).toHaveCount(0);
  } finally {
    release();
  }
  await expect(page.getByRole('alert')).toHaveText('Доступ разрешён только администратору.');
  await expect(page.getByRole('button', { name: 'Аккаунты', exact: true })).toHaveCount(0);
  expect(accountListRequests).toBe(1);
});

test('resuming_admin_with_revoked_session_removes_account_list', async ({ page }) => {
  await page.goto('/admin/accounts');
  await expect(page.getByRole('table', { name: 'Список аккаунтов' })).toBeVisible();
  await page.route('**/backend/api/auth/me', route =>
    route.fulfill({ status: 401, json: body('auth.session-ended') }));
  await page.locator('html').evaluate(root => root.ownerDocument.dispatchEvent(new Event('visibilitychange')));
  await expect(page).toHaveURL('/login');
  await expect(page.getByRole('status')).toContainText('Сессия завершена.');
  await expect(page.getByRole('table', { name: 'Список аккаунтов' })).toHaveCount(0);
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
  await expect(page.getByRole('heading', { name: 'Как пользоваться чатом' })).toBeVisible();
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

test('streaming_reply_is_visible_before_completion', async ({ page }) => {
  let sends = 0;
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().endsWith('/messages')) {
      sends++;
      expect(request.headers()['accept']).toBe('application/x-ndjson');
      expect(request.headers()['x-csrf-token']).toBe('fixture-csrf-token');
      expect(request.headers()['x-request-id']).toMatch(/^[A-Za-z0-9_.-]{1,64}$/);
    }
  });
  await page.goto('/__fixtures/streaming');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Покажи ответ постепенно');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  const content = body('messages.completed').content as string;
  const partial = content.slice(0, Math.max(1, Math.floor(content.length / 2)));
  const streaming = page.locator('article.is-streaming');
  await expect(streaming.locator('.message-markdown')).toHaveText(partial);
  await expect(input).toBeDisabled();
  await expect(page.locator('article.message-user').getByText('Покажи ответ постепенно', { exact: true })).toBeVisible();
  await expect(streaming).toHaveAttribute('aria-busy', 'true');
  await expect(page.getByText(content, { exact: true })).toBeVisible();
  await expect(page.locator('article.is-streaming')).toHaveCount(0);
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('');
  await expect(page.getByText(content, { exact: true })).toHaveCount(1);
  expect(sends).toBe(1);
});

test('streaming_failure_does_not_retry_post', async ({ page }) => {
  let sends = 0;
  page.on('request', request => { if (request.method() === 'POST' && request.url().endsWith('/messages')) sends++; });
  await page.goto('/__fixtures/stream-error');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Проверка потока');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.locator('article.is-streaming')).toBeVisible();
  await expect(page.getByRole('alert')).toContainText(body('messages.generation-failed').title);
  await expect(page.getByRole('alert')).toContainText(body('messages.generation-failed').requestId);
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('Проверка потока');
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(input).toBeEnabled();
  expect(sends).toBe(1);
});

test('interrupted_stream_requires_history_refresh', async ({ page }) => {
  let sends = 0;
  page.on('request', request => { if (request.method() === 'POST' && request.url().endsWith('/messages')) sends++; });
  await page.goto('/__fixtures/stream-interrupted');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Проверка прерывания');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.locator('article.is-streaming')).toBeVisible();
  await expect(page.getByRole('alert')).toContainText('Соединение прервано до завершения ответа.');
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('Проверка прерывания');
  expect(sends).toBe(1);
});

test('frontend_renders_plain_text_deltas_and_formats_the_completed_reply', async ({ page }) => {
  let postFinished = false;
  let historyReads = 0;
  page.on('requestfinished', request => {
    if (request.method() === 'POST' && request.url().endsWith('/messages')) postFinished = true;
  });
  page.on('request', request => {
    if (request.method() === 'GET' && request.url().includes('/messages')) historyReads++;
  });
  await page.goto('/__fixtures/stream-gated');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  const initialHistoryReads = historyReads;
  const requestPromise = page.waitForRequest(request => request.method() === 'POST' && request.url().endsWith('/messages'));
  await input.fill('Покажи реальный поток');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  const request = await requestPromise;
  const content = body('messages.completed').content as string;
  const partial = content.slice(0, Math.max(1, Math.floor(content.length / 2)));
  const liveText = page.locator('article.is-streaming .message-markdown');
  try {
    await expect(liveText).toHaveText(partial);
    await expect(liveText.locator('p')).toHaveCount(0);
    await expect(input).toBeDisabled();
    expect(postFinished).toBe(false);
    expect(historyReads).toBe(initialHistoryReads);
    // Time passing cannot create text: the backend has not produced the rest.
    await page.clock.install();
    await page.clock.fastForward(30_000);
    await expect(liveText).toHaveText(partial);
    expect(postFinished).toBe(false);
  } finally {
    const released = await page.request.get('/__fixtures/release-stream?requestId=' + encodeURIComponent(request.headers()['x-request-id']));
    expect(released.status()).toBe(204);
  }
  await expect(page.locator('article.message-assistant .message-markdown p').filter({ hasText: content })).toBeVisible();
  await expect(input).toBeEnabled();
  await expect(page.locator('article.is-streaming')).toHaveCount(0);
  // The reader cancels after completed, so browser requestfinished ordering
  // is not part of the protocol. Visible completion and enabled input are.
});

test('streaming_request_rejects_buffered_json_response', async ({ page }) => {
  let sends = 0;
  await page.route('**/backend/api/chats/*/messages', async route => {
    if (route.request().method() !== 'POST') { await route.continue(); return; }
    sends++;
    await route.fulfill({ json: body('messages.completed') });
  });
  await page.goto('/__fixtures/success');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Проверка старого backend');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Сервер не поддерживает потоковый ответ.');
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('Проверка старого backend');
  await expect(page.getByText(body('messages.completed').content, { exact: true })).toHaveCount(0);
  expect(sends).toBe(1);
});

test('empty_completed_reply_is_shown_as_error_and_draft_is_preserved', async ({ page }) => {
  await page.route('**/backend/api/chats/*/messages', async route => {
    if (route.request().method() === 'POST') {
      await route.fulfill({ contentType: 'application/x-ndjson',
        body: JSON.stringify({ type: 'completed', message: { ...body('messages.completed'), content: '  ' } }) + '\n' });
    } else await route.continue();
  });
  await page.goto('/__fixtures/success');
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await input.fill('Не возвращай пустой ответ');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Модель вернула пустой ответ.');
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('Не возвращай пустой ответ');
  await expect(page.locator('article.is-streaming')).toHaveCount(0);
});
