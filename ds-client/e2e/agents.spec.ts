import { expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import type { AgentChatResponse, AgentResponse } from '../src/api/generated.js';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;
const active: AgentResponse = {
  id: '30000000-0000-0000-0000-000000000001', name: 'Помощник по отчётам',
  description: 'Собирает сведения для отчётов.', status: 'active',
};
const chat: AgentChatResponse = {
  id: '10000000-0000-0000-0000-000000000001', agentId: active.id, title: 'Новый диалог с агентом',
  createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z',
};

test('catalog_shows_active_agents_across_pages_and_opens_the_created_dialogue', async ({ page }) => {
  const offsets: Array<string | null> = [];
  await page.route('**/backend/api/agents?*', route => {
    const offset = new URL(route.request().url()).searchParams.get('offset');
    offsets.push(offset);
    return offset === '0'
      ? route.fulfill({
          headers: { 'X-Has-More': 'true', 'X-Next-Offset': '1' },
          json: [{ ...active, id: '30000000-0000-0000-0000-000000000002', name: 'Отключённый агент', status: 'disabled' }],
        })
      : route.fulfill({ headers: { 'X-Has-More': 'false' }, json: [active] });
  });
  const createPayloads: unknown[] = [];
  await page.route('**/backend/api/agent-chats', route => {
    expect(route.request().method()).toBe('POST');
    expect(route.request().headers()['x-csrf-token']).toBe('fixture-csrf-token');
    createPayloads.push(route.request().postDataJSON());
    return route.fulfill({ status: 201, json: chat });
  });
  await page.route(`**/backend/api/agent-chats/${chat.id}`, route => route.fulfill({ json: chat }));
  let sent = false;
  const reply = body('messages.completed');
  await page.route(`**/backend/api/agent-chats/${chat.id}/messages*`, route => {
    if (route.request().method() === 'POST') {
      sent = true;
      return route.fulfill({ json: reply });
    }
    return route.fulfill({ json: sent ? [reply] : [] });
  });
  const ordinaryCreates: string[] = [];
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().endsWith('/backend/api/chats')) ordinaryCreates.push(request.url());
  });
  await page.goto('/guide');
  await page.getByRole('button', { name: 'Агенты', exact: true }).click();
  const card = page.getByRole('listitem').filter({ has: page.getByRole('heading', { name: active.name }) });
  await expect(card.getByText(active.description)).toBeVisible();
  await expect(page.getByText('Отключённый агент')).toHaveCount(0);
  expect(offsets).toEqual(['0', '1']);

  await card.getByRole('button', { name: 'Начать диалог' }).click();
  await expect(page).toHaveURL(`/agents/chats/${chat.id}`);
  await expect(page.getByText(chat.title)).toBeVisible();
  expect(createPayloads).toEqual([{ agentId: active.id }]);
  await page.reload();
  await page.getByRole('textbox', { name: 'Сообщение' }).fill('Составь отчёт');
  await page.getByRole('button', { name: 'Отправить сообщение' }).click();
  await expect(page.getByText(reply.content, { exact: true })).toBeVisible();
  expect(sent).toBe(true);
  expect(ordinaryCreates).toEqual([]);
});

test('catalog_shows_loading_error_and_empty_after_retry', async ({ page }) => {
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/backend/api/agents?*', async route => {
    await gate;
    await route.fulfill({ status: 503, json: body('messages.generation-failed') });
  });
  await page.goto('/agents');
  try {
    await expect(page.getByRole('status')).toHaveText('Загрузка агентов…');
  } finally {
    release();
  }
  await expect(page.getByRole('alert')).toContainText(body('messages.generation-failed').requestId);
  await page.unroute('**/backend/api/agents?*');
  await page.getByRole('button', { name: 'Повторить' }).click();
  await expect(page.getByText('Доступных агентов нет.')).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('catalog_removes_an_agent_denied_at_dialogue_creation', async ({ page }) => {
  await page.route('**/backend/api/agents?*', route => route.fulfill({ json: [active] }));
  await page.route('**/backend/api/agent-chats', route =>
    route.fulfill({ status: 404, json: body('agent-chats.agent-not-found') }));
  await page.goto('/agents');
  await page.getByRole('button', { name: 'Начать диалог' }).click();
  await expect(page.getByRole('alert')).toHaveText('Агент больше недоступен.');
  await expect(page.getByText(active.name)).toHaveCount(0);
  await expect(page).toHaveURL('/agents');
});
