import { expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import type { AgentChatResponse, AgentResponse, UserResponse } from '../src/api/generated.js';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const response = (id: string) => fixtures.scenarios.find((scenario: { id: string }) => scenario.id === id).response;
const reader: UserResponse = { ...response('auth.login').body, username: 'fixture-geologist-reader', role: 'user' };
const geologist: AgentResponse = {
  id: '30000000-0000-0000-0000-000000000001', name: 'Геолог', status: 'active', description: 'Геологические материалы',
};
const chat: AgentChatResponse = {
  id: '10000000-0000-0000-0000-000000000001', agentId: geologist.id, title: 'Сводка опробования',
  createdAtUtc: '2026-11-12T00:00:00Z', updatedAtUtc: '2026-11-12T00:00:00Z',
};
const chatRoute = `/agents/chats/${chat.id}`;
const chatApi = `/api/agent-chats/${chat.id}`;
const messageApi = `${chatApi}/messages`;
const sourceId = '40000000-0000-0000-0000-000000000001';
const sourceApi = `/api/documents/${sourceId}/download`;
const contentHash = 'a'.repeat(64);
const extractionKey = 'b'.repeat(64);
const sourceName = 'sampling.pdf';
const sourceVersion = `?contentHash=${contentHash}&extractionKey=${extractionKey}`;
const source = { documentId: sourceId, fileName: sourceName, downloadUrl: sourceApi + sourceVersion, fragments: [{
  chunkId: '50000000-0000-0000-0000-000000000001', fragmentId: null, ordinal: 0, page: 7, section: 'Опробование',
  contentHash, extractionKey, modifiedAtUtc: null, isTruncated: false,
}] };
const question = 'Подготовь сводку по опробованию';
const result = 'В журнале приведены результаты опробования участка.';
const failed = response('messages.generation-failed');
const message = {
  ...response('messages.completed').body, id: '9007199254740999', content: result,
  usedDocuments: true, documentsSearched: 1, documentLinks: [source], sources: [sourceName],
};
const questionMessage = { ...message, id: '9007199254740998', role: 'user', content: question, documentLinks: [], sources: [] };

test('reader_recovers_a_geologist_chat_and_opens_the_saved_versioned_source', async ({ page }) => {
  const submissions: unknown[] = [];
  const privilegedRequests: string[] = [];
  let created = false;
  let history: unknown[] = [];
  const waitForApi = (path: string, method: string) => page.waitForResponse(received =>
    new URL(received.url()).pathname === `/backend${path}` && received.request().method() === method);

  for (const routePath of ['/api/auth/login', '/api/auth/me']) {
    await page.route(`**/backend${routePath}`, async route => {
      const fixture = await route.fetch();
      if (fixture.ok()) await route.fulfill({ response: fixture, json: reader });
      else await route.fulfill({ response: fixture });
    });
  }
  await page.route('**/backend/api/agents?*', route => route.fulfill({
    json: [geologist], headers: { 'X-Has-More': 'false' },
  }));
  await page.route(`**/backend/api/agents/${geologist.id}`, route => route.fulfill({ json: geologist }));
  await page.route('**/backend/api/agent-chats', route => {
    expect(route.request().method()).toBe('POST');
    expect(route.request().postDataJSON()).toEqual({ agentId: geologist.id });
    expect(route.request().headers()['x-csrf-token']).toBe('fixture-csrf-token');
    created = true;
    return route.fulfill({ status: 201, json: chat });
  });
  await page.route(`**/backend${chatApi}`, route => route.fulfill({ status: created ? 200 : 404, json: created ? chat : {} }));
  await page.route(`**/backend${messageApi}*`, route => {
    if (route.request().method() === 'GET') return route.fulfill({ json: history });
    expect(route.request().method()).toBe('POST');
    submissions.push(route.request().postDataJSON());
    if (submissions.length === 1) {
      history = response('messages.failed-history').body.map((entry: { role: string }) =>
        entry.role === 'user' ? { ...entry, content: question } : entry);
      return route.fulfill({ status: failed.status, headers: failed.headers, json: failed.body });
    }
    history = [...history, questionMessage, message];
    return route.fulfill({ json: message });
  });
  await page.route(`**/backend${sourceApi}?*`, route => {
    expect(new URL(route.request().url()).search).toBe(sourceVersion);
    return route.fulfill({ body: 'fixture evidence', contentType: 'application/octet-stream',
      headers: { 'Content-Disposition': `attachment; filename="${sourceName}"` } });
  });
  page.on('request', request => {
    if (/\/backend\/api\/(?:admin\/|users(?:\?|$))/.test(request.url())) privilegedRequests.push(request.url());
  });

  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  const send = page.getByRole('button', { name: 'Отправить сообщение', exact: true });

  await test.step('Sign in and verify the reader session', async () => {
    await page.goto('/__fixtures/login');
    await page.getByRole('textbox', { name: 'Логин', exact: true }).fill(reader.username);
    await page.getByLabel('Пароль', { exact: true }).fill('fixture-only-password');
    const [login] = await Promise.all([waitForApi('/api/auth/login', 'POST'), page.getByRole('button', { name: 'Войти', exact: true }).click()]);
    expect(login.status()).toBe(200);
    expect(await login.json()).toMatchObject({ id: reader.id, role: 'user' });
    await expect(page.getByRole('navigation').getByText(reader.username)).toBeVisible();
  });

  await test.step('Select Geologist and verify the new chat starts with empty history', async () => {
    await page.getByRole('button', { name: 'Агенты', exact: true }).click();
    const card = page.getByRole('listitem').filter({ has: page.getByRole('heading', { name: geologist.name, exact: true }) });
    const [createdChat, emptyHistory] = await Promise.all([
      waitForApi('/api/agent-chats', 'POST'), waitForApi(messageApi, 'GET'),
      card.getByRole('button', { name: 'Начать диалог' }).click(),
    ]);
    expect(createdChat.status()).toBe(201);
    expect(await createdChat.json()).toMatchObject({ id: chat.id, agentId: geologist.id });
    expect(await emptyHistory.json()).toEqual([]);
    await expect(page).toHaveURL(chatRoute);
    await expect(page.getByRole('heading', { name: 'Что исследуем сегодня?' })).toBeVisible();
  });

  await test.step('Show the model failure and retain the question through a history refresh', async () => {
    await input.fill(question);
    const [outage] = await Promise.all([waitForApi(messageApi, 'POST'), send.click()]);
    expect(outage.status()).toBe(503);
    expect(await outage.json()).toMatchObject({ code: failed.body.code, requestId: failed.body.requestId });
    await expect(page.getByRole('alert')).toContainText(failed.body.title);
    await expect(page.getByRole('alert')).toContainText(failed.body.requestId);
    await expect(input).toHaveValue(question);
    const [refreshed] = await Promise.all([
      waitForApi(messageApi, 'GET'), page.getByRole('button', { name: 'Повторить', exact: true }).click(),
    ]);
    expect(await refreshed.json()).toEqual(history);
    await expect(input).toBeEnabled();
    await expect(input).toHaveValue(question);
    expect(submissions).toEqual([{ prompt: question, useDocuments: false }]);
  });

  await test.step('Explicitly resend and verify the saved answer after reopening the chat', async () => {
    const [recovered] = await Promise.all([waitForApi(messageApi, 'POST'), send.click()]);
    expect(recovered.status()).toBe(200);
    expect(await recovered.json()).toMatchObject({ id: message.id, content: result, documentLinks: [source] });
    await expect(page.getByText(result, { exact: true })).toHaveCount(1);
    await expect(input).toHaveValue('');
    const [savedHistory] = await Promise.all([waitForApi(messageApi, 'GET'), page.reload()]);
    expect((await savedHistory.json()).at(-1)).toMatchObject({ id: message.id, content: result });
    await expect(page.getByText(result, { exact: true })).toBeVisible();
    expect(submissions).toEqual([{ prompt: question, useDocuments: false }, { prompt: question, useDocuments: false }]);
  });

  await test.step('Review the draft and download the exact cited file version', async () => {
    const answer = page.getByRole('article').filter({ hasText: result });
    await answer.getByRole('button', { name: 'Открыть как черновик отчёта' }).click();
    const draft = answer.getByRole('region', { name: 'Черновик отчёта Геолога' });
    await expect(draft).toContainText('Требуется обязательная проверка специалистом');
    await expect(draft).toContainText('Страница 7');
    const [file, sourceResponse] = await Promise.all([page.waitForEvent('download'), waitForApi(sourceApi, 'GET'),
      draft.getByRole('button', { name: `Скачать источник «${sourceName}»` }).click()]);
    expect(sourceResponse.status()).toBe(200);
    expect(file.suggestedFilename()).toBe(sourceName);
    expect(await file.failure()).toBeNull();
  });

  await test.step('Deny direct admin navigation for the signed-in reader', async () => {
    await page.goto('/admin/accounts');
    await expect(page.getByRole('alert')).toContainText('Доступ разрешён только администратору.');
    expect(privilegedRequests).toEqual([]);
  });
});
