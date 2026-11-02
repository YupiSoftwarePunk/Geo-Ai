import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;
const inputName = { name: 'Сообщение', exact: true };
const sendName = { name: 'Отправить сообщение', exact: true };

test('new_dialog_continues_without_duplicate_submissions_and_copies_answer', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  const saved = new Map<string, object[]>();
  const submissions: { url: string; prompt: string }[] = [];
  let creates = 0;
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/backend/api/chats', route => {
    if (route.request().method() === 'POST') {
      creates++;
      return route.fulfill({ json: { ...body('chats.create'), id: `30000000-0000-0000-0000-${String(creates).padStart(12, '0')}` } });
    }
    return route.fulfill({ json: [] });
  });
  await page.route('**/backend/api/chats/*/messages*', async route => {
    const chatId = new URL(route.request().url()).pathname.split('/').at(-2)!;
    const history = saved.get(chatId) ?? [];
    if (route.request().method() === 'GET') return route.fulfill({ json: history });
    const prompt = route.request().postDataJSON().prompt as string;
    submissions.push({ url: route.request().url(), prompt });
    const number = submissions.length;
    if (number === 1) await gate;
    const reply = { ...body('messages.completed'), id: String(number * 2), content: `Ответ ${number}` };
    history.push({ ...reply, id: String(number * 2 - 1), role: 'user', content: prompt }, reply);
    saved.set(chatId, history);
    await route.fulfill({ contentType: 'application/x-ndjson', body: JSON.stringify({ type: 'completed', message: reply }) + '\n' });
  });
  await page.goto('/__fixtures/empty');
  const input = page.getByRole('textbox', inputName);
  await expect(input).toBeEnabled();
  await input.fill('Первый вопрос');
  // Exercise the synchronous lock, including two submissions before React rerenders.
  await page.locator('.chat-composer').evaluate(form => {
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  });
  await expect.poll(() => submissions.length).toBe(1);
  await expect(input).toBeDisabled();
  await expect(page.getByRole('button', sendName)).toBeDisabled();
  await expect(page.getByRole('article').getByText('Первый вопрос', { exact: true })).toHaveCount(1);
  release();
  await expect(input).toHaveValue('');
  await expect(input).toBeEnabled();
  await input.fill('Уточни ответ');
  await page.getByRole('button', sendName).click();
  await expect(page.getByRole('article')).toHaveCount(4);
  expect(creates).toBe(1);
  expect(submissions.map(item => item.prompt)).toEqual(['Первый вопрос', 'Уточни ответ']);
  expect(submissions[0].url).toBe(submissions[1].url);
  const answer = page.getByRole('article').filter({ hasText: 'Ответ 2' });
  await answer.getByRole('button', { name: 'Копировать сообщение' }).click();
  await expect.poll(() => page.evaluate('navigator.clipboard.readText()')).toBe('Ответ 2');
  await expect(answer.getByRole('status')).toHaveText('Скопировано');
  await page.getByRole('button', { name: 'Новый диалог', exact: true }).click();
  await expect(page.getByRole('article')).toHaveCount(0);
  await input.fill('Другой вопрос');
  await page.getByRole('button', sendName).click();
  await expect(page.getByText('Ответ 3', { exact: true })).toBeVisible();
  await expect(page.getByRole('article')).toHaveCount(2);
  await expect(page.getByRole('article').getByText('Первый вопрос', { exact: true })).toHaveCount(0);
  expect(creates).toBe(2);
  expect(submissions[2].url).not.toBe(submissions[0].url);
});

for (const ending of ['cancel', 'timeout'] as const) {
  test(`${ending}_ends_wait_preserves_draft_and_refreshes_history_without_resending`, async ({ page }) => {
    let sends = 0;
    let historyReads = 0;
    page.on('request', request => {
      if (!request.url().includes('/messages')) return;
      if (request.method() === 'POST') sends++;
      else historyReads++;
    });
    await page.goto('/__fixtures/stream-gated');
    const input = page.getByRole('textbox', inputName);
    await expect(input).toBeEnabled();
    const initialReads = historyReads;
    await page.clock.install({ time: new Date('2026-11-02T00:00:00Z') });
    await page.clock.pauseAt(new Date('2026-11-02T00:00:01Z'));
    await input.fill('Сохранённый вопрос');
    await page.getByRole('button', sendName).click();
    await expect(page.locator('article.is-streaming')).toBeVisible();
    if (ending === 'cancel') {
      await page.getByRole('button', { name: 'Остановить запрос', exact: true }).click();
    } else {
      await page.clock.fastForward(119_999);
      await expect(input).toBeDisabled();
      await expect(page.getByRole('alert')).toHaveCount(0);
      await page.clock.fastForward(1);
    }
    await expect(page.getByRole('alert')).toContainText(ending === 'cancel' ? 'Запрос остановлен.' : 'Время ожидания ответа истекло.');
    await expect(input).toBeEnabled();
    await expect(input).toHaveValue('Сохранённый вопрос');
    await expect(page.locator('article.is-streaming')).toHaveCount(0);
    expect(historyReads).toBeGreaterThan(initialReads);
    await page.getByRole('button', { name: 'Повторить', exact: true }).click();
    await expect(input).toBeEnabled();
    expect(sends).toBe(1);
  });
}

test('history_failure_blocks_resend_until_refresh_succeeds', async ({ page }) => {
  let failHistory = false;
  let sends = 0;
  await page.route('**/backend/api/chats/*/messages*', async route => {
    if (route.request().method() === 'POST') {
      sends++;
      failHistory = true;
      return route.fulfill({ status: 503, json: body('messages.generation-failed') });
    }
    if (failHistory) return route.fulfill({ status: 503, body: 'Unavailable' });
    return route.fulfill({ json: [] });
  });
  await page.goto('/__fixtures/success');
  const input = page.getByRole('textbox', inputName);
  await expect(input).toBeEnabled();
  await input.fill('Не потеряй вопрос');
  await page.getByRole('button', sendName).click();
  await expect(page.getByRole('alert')).toContainText('Обновите историю');
  await expect(input).toBeDisabled();
  await expect(page.getByRole('article').getByText('Не потеряй вопрос', { exact: true })).toBeVisible();
  failHistory = false;
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(input).toBeEnabled();
  await expect(input).toHaveValue('Не потеряй вопрос');
  expect(sends).toBe(1);
});

test('successful_reply_remains_after_prompt_when_history_refresh_fails', async ({ page }) => {
  let sent = false;
  let failHistory = true;
  const reply = { ...body('messages.completed'), id: '2', content: 'Сохранённый ответ' };
  const saved = [{ ...reply, id: '1', role: 'user', content: 'Мой вопрос' }, reply];
  await page.route('**/backend/api/chats/*/messages*', async route => {
    if (route.request().method() === 'POST') {
      sent = true;
      return route.fulfill({ contentType: 'application/x-ndjson', body: JSON.stringify({ type: 'completed', message: reply }) + '\n' });
    }
    if (sent && failHistory) return route.fulfill({ status: 503, body: 'Unavailable' });
    return route.fulfill({ json: sent ? saved : [] });
  });
  await page.goto('/__fixtures/success');
  const input = page.getByRole('textbox', inputName);
  await expect(input).toBeEnabled();
  await input.fill('Мой вопрос');
  await page.getByRole('button', sendName).click();
  await expect(page.getByRole('alert')).toContainText('Обновите историю');
  const messages = page.getByRole('article');
  await expect(messages).toHaveCount(2);
  await expect(messages.nth(0)).toContainText('Мой вопрос');
  await expect(messages.nth(1)).toContainText('Сохранённый ответ');
  await expect(input).toHaveValue('');
  failHistory = false;
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(input).toBeEnabled();
  await expect(messages).toHaveCount(2);
  await expect(messages.nth(0)).toContainText('Мой вопрос');
  await expect(messages.nth(1)).toContainText('Сохранённый ответ');
});

test('older_history_preserves_visible_message_position', async ({ page }) => {
  const message = body('messages.completed');
  const history = Array.from({ length: 50 }, (_, index) => ({ ...message, id: String(index + 51), content: `Сообщение ${index + 51}\n\n${'Текст сообщения. '.repeat(20)}` }));
  await page.route('**/backend/api/chats/*/messages*', route => route.fulfill({ json:
    new URL(route.request().url()).searchParams.has('beforeMessageId')
      ? [{ ...message, id: '50', content: 'Предыдущее сообщение' }] : history,
  }));
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toHaveCount(50);
  const list = page.locator('.message-list');
  await list.evaluate(element => { element.scrollTop = 0; });
  const anchor = page.getByRole('article').first();
  const before = (await anchor.boundingBox())!.y;
  await page.getByRole('button', { name: 'Загрузить предыдущие сообщения', exact: true }).click();
  await expect(page.getByRole('article')).toHaveCount(51);
  const after = (await page.getByRole('article').nth(1).boundingBox())!.y;
  expect(Math.abs(after - before)).toBeLessThan(2);
});

test('stream_updates_and_navigation_preserve_position_when_reading_history', async ({ page }) => {
  const message = body('messages.completed');
  await page.route('**/backend/api/chats/*/messages*', async route => {
    if (route.request().method() === 'POST') return route.continue();
    return route.fulfill({ json: Array.from({ length: 20 }, (_, index) => ({
      ...message, id: String(index + 1), content: `История ${index}\n\n${'Текст. '.repeat(100)}`,
    })) });
  });
  await page.goto('/__fixtures/stream-gated');
  const input = page.getByRole('textbox', inputName);
  await expect(input).toBeEnabled();
  await input.fill('Продолжи');
  const posted = page.waitForRequest(request => request.method() === 'POST' && request.url().endsWith('/messages'));
  await page.getByRole('button', sendName).click();
  const request = await posted;
  await expect(page.locator('article.is-streaming')).toBeVisible();
  const list = page.locator('.message-list');
  await list.evaluate(element => { element.scrollTop = 150; });
  await expect.poll(() => list.evaluate(element => element.scrollTop)).toBe(150);
  await page.request.get('/__fixtures/release-stream?requestId=' + encodeURIComponent(request.headers()['x-request-id']));
  await expect(input).toBeEnabled();
  expect(await list.evaluate(element => element.scrollTop)).toBe(150);
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await page.getByRole('button', { name: 'Чат', exact: true }).click();
  await expect.poll(() => list.evaluate(element => element.scrollTop)).toBe(150);
  await page.screenshot({ path: 'test-results/fe-04-chat.png' });
});
