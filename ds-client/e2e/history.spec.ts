import { test, expect, type Page, type Locator } from '@playwright/test';
import { readFileSync } from 'node:fs';
import type { ChatSummaryResponse } from '../src/api/generated.js';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const body = (id: string) => fixtures.scenarios.find((item: { id: string }) => item.id === id).response.body;
const chat = (number: number): ChatSummaryResponse => ({
  ...body('chats.create'), id: `40000000-0000-0000-0000-${String(number).padStart(12, '0')}`,
  title: `Диалог ${number}`, messageCount: 1,
});

async function mockHistory(page: Page, chats: ChatSummaryResponse[]) {
  const state = {
    creates: 0, posts: [] as string[],
    chats: [...chats], serverPageSize: 20, failList: false, failDelete: false,
    deletes: [] as string[], offsets: [] as number[], reads: [] as string[],
    unavailable: new Map<string, number>(), gates: new Map<string, Promise<void>>(),
    deleteGate: undefined as Promise<void> | undefined,
    renameGate: undefined as Promise<void> | undefined,
    renameStatus: 200,
    renames: [] as { id: string; title: string }[],
    failListAfterRename: false,
    moveSentChatToFront: false,
  };
  await page.route(/\/backend\/api\/chats(?:\?.*)?$/, async route => {
    if (route.request().method() === 'POST') {
      state.creates++;
      const created = { ...chat(100 + state.creates), title: 'New chat' };
      state.chats.unshift(created);
      return route.fulfill({ status: 201, json: created });
    }
    if (state.failList) return route.fulfill({ status: 503, json: body('messages.generation-failed') });
    const url = new URL(route.request().url());
    const offset = Number(url.searchParams.get('offset') ?? 0);
    if (url.searchParams.has('offset')) {
      state.offsets.push(offset);
      expect(url.searchParams.get('limit')).toBe('20');
    }
    const items = state.chats.slice(offset, offset + state.serverPageSize);
    return route.fulfill({ json: items, headers: {
      'X-Page-Limit': String(state.serverPageSize),
      'X-Has-More': String(offset + items.length < state.chats.length),
      'X-Next-Offset': String(offset + items.length),
    } });
  });
  await page.route('**/backend/api/chats/*/messages*', async route => {
    const id = new URL(route.request().url()).pathname.split('/').at(-2)!;
    if (route.request().method() === 'POST') {
      state.posts.push(id);
      const selected = state.chats.find(item => item.id === id)!;
      selected.title = route.request().postDataJSON().prompt;
      if (state.moveSentChatToFront) state.chats = [selected, ...state.chats.filter(item => item.id !== id)];
      const reply = { ...body('messages.completed'), content: 'Ответ в новом диалоге' };
      return route.fulfill({ contentType: 'application/x-ndjson', body: JSON.stringify({ type: 'completed', message: reply }) + '\n' });
    }
    state.reads.push(id);
    await state.gates.get(id);
    if (state.unavailable.has(id)) return route.fulfill({ status: state.unavailable.get(id), json: body('chats.not-found') });
    const selected = state.chats.find(item => item.id === id)!;
    return route.fulfill({ json: [{ ...body('messages.completed'), id: '1', content: `История: ${selected.title}` }] });
  });
  await page.route('**/backend/api/chats/*', async route => {
    if (route.request().method() === 'PATCH') {
      const id = new URL(route.request().url()).pathname.split('/').at(-1)!;
      const request = route.request().postDataJSON();
      state.renames.push({ id, title: request.title });
      expect(route.request().headers()['x-csrf-token']).toBe('fixture-csrf-token');
      expect(route.request().headers()['x-request-id']).toBeTruthy();
      await state.renameGate;
      if (state.renameStatus !== 200) return route.fulfill({ status: state.renameStatus,
        json: { ...body(state.renameStatus === 404 ? 'chats.not-found' : 'messages.generation-failed'), status: state.renameStatus } });
      const index = state.chats.findIndex(item => item.id === id);
      const selected = state.chats[index];
      selected.title = request.title.trim().replace(/\s+/g, ' ');
      selected.updatedAtUtc = '2026-11-03T10:00:00Z';
      state.chats.splice(index, 1);
      state.chats.unshift(selected);
      if (state.failListAfterRename) state.failList = true;
      return route.fulfill({ json: { ...body('chats.rename'), id, title: selected.title, updatedAtUtc: selected.updatedAtUtc } });
    }
    const id = new URL(route.request().url()).pathname.split('/').at(-1)!;
    if (route.request().method() === 'GET' && state.moveSentChatToFront) {
      return route.fulfill({ json: state.chats.find(item => item.id === id) });
    }
    if (route.request().method() !== 'DELETE') return route.continue();
    state.deletes.push(id);
    await state.deleteGate;
    expect(route.request().headers()['x-csrf-token']).toBe('fixture-csrf-token');
    if (state.failDelete) return route.fulfill({ status: 503, json: body('messages.generation-failed') });
    state.chats = state.chats.filter(item => item.id !== id);
    return route.fulfill({ status: 204 });
  });
  return state;
}

async function openHistory(page: Page) {
  const dialog = page.getByRole('complementary', { name: 'История диалогов', exact: true });
  await expect(dialog).toBeVisible();
  return dialog;
}

async function deleteAction(panel: Locator, title: string) {
  await panel.getByRole('button', { name: `Действия диалога «${title}»` }).click();
  await panel.getByRole('menuitem', { name: `Удалить диалог «${title}»` }).click();
}

async function renameAction(panel: Locator, title: string) {
  await panel.getByRole('button', { name: `Действия диалога «${title}»` }).click();
  await panel.getByRole('menuitem', { name: `Переименовать диалог «${title}»` }).click();
  return panel.getByRole('textbox', { name: 'Название диалога', exact: true });
}

test('empty_history_and_list_failure_offer_recovery', async ({ page }) => {
  const state = await mockHistory(page, []);
  await page.goto('/__fixtures/empty');
  await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeEnabled();
  const dialog = await openHistory(page);
  await expect(dialog.getByText('У вас пока нет диалогов.', { exact: true })).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Следующая страница' })).toBeDisabled();
  state.failList = true;
  await page.reload();
  await openHistory(page);
  await expect(dialog.getByRole('alert')).toContainText(body('messages.generation-failed').title);
  state.failList = false;
  state.chats = [chat(1)];
  await dialog.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 1»' })).toBeVisible();
});

test('long_history_uses_server_paging_metadata_and_opens_selected_chat', async ({ page }) => {
  const state = await mockHistory(page, Array.from({ length: 45 }, (_, index) => chat(index + 1)));
  state.serverPageSize = 2;
  await page.goto('/__fixtures/success');
  const dialog = await openHistory(page);
  await expect(dialog.getByRole('listitem')).toHaveCount(2);
  await dialog.getByRole('button', { name: 'Следующая страница' }).click();
  await expect(dialog.getByText('Страница 2', { exact: true })).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 3»' })).toBeVisible();
  await dialog.getByRole('button', { name: 'Предыдущая страница' }).click();
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 1»' })).toBeVisible();
  expect(state.offsets).toEqual([0, 2, 0]);
  await dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByRole('article')).toContainText('История: Диалог 2');
  await expect(page.locator('.workspace-header')).toContainText('Диалог 2');
  await openHistory(page);
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' })).toHaveAttribute('aria-current', 'true');
  await dialog.getByRole('button', { name: 'Действия диалога «Диалог 2»' }).click();
  await expect(dialog.getByRole('menuitem', { name: 'Переименовать диалог «Диалог 2»' })).toBeEnabled();
  await page.screenshot({ path: 'test-results/fe-05-history.png' });
});

test('sending_a_message_refreshes_the_current_history_page', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  state.serverPageSize = 1;
  state.moveSentChatToFront = true;
  await page.goto('/__fixtures/success');
  const sidebar = await openHistory(page);
  await sidebar.getByRole('button', { name: 'Следующая страница' }).click();
  await sidebar.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await page.getByRole('textbox', { name: 'Сообщение', exact: true }).fill('Обновлённый диалог');
  await page.getByRole('button', { name: 'Отправить сообщение' }).click();
  await expect(page.locator('.workspace-header')).toContainText('Обновлённый диалог');
  await expect(sidebar.getByRole('button', { name: 'Открыть диалог «Диалог 1»' })).toBeVisible();
  await expect(sidebar.getByText('Страница 2', { exact: true })).toBeVisible();
  expect(state.offsets).toEqual([0, 1, 1]);
});

test('full_final_page_disables_next_using_server_header', async ({ page }) => {
  await mockHistory(page, Array.from({ length: 20 }, (_, index) => chat(index + 1)));
  await page.goto('/__fixtures/success');
  const dialog = await openHistory(page);
  await expect(dialog.getByRole('listitem')).toHaveCount(20);
  await expect(dialog.getByRole('button', { name: 'Следующая страница' })).toBeDisabled();
});

test('switching_ignores_late_history_and_preserves_draft_when_reopening_active_chat', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  let release!: () => void;
  state.gates.set(chat(1).id, new Promise<void>(resolve => { release = resolve; }));
  await page.goto('/__fixtures/success');
  await expect.poll(() => state.reads.length).toBeGreaterThan(0);
  const dialog = await openHistory(page);
  await dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await expect(page.getByRole('article')).toContainText('История: Диалог 2');
  release();
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await input.fill('Черновик второго диалога');
  await openHistory(page);
  // The current design keeps this notice hidden; the draft itself must survive.
  await expect(dialog.getByText('При открытии другого диалога неотправленный текст будет очищен.')).toBeAttached();
  await dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await expect(input).toHaveValue('Черновик второго диалога');
  await expect(page.getByRole('article')).toHaveCount(1);
  await expect(page.getByRole('article')).toContainText('История: Диалог 2');
});

for (const status of [403, 404]) {
  test(`unavailable_chat_${status}_clears_old_messages_and_allows_new_dialog`, async ({ page }) => {
    const state = await mockHistory(page, [chat(1), chat(2)]);
    state.unavailable.set(chat(2).id, status);
    await page.goto('/__fixtures/success');
    await expect(page.getByRole('article')).toContainText('История: Диалог 1');
    const dialog = await openHistory(page);
    await dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
    await expect(page.getByText('Диалог удалён или недоступен. Выберите другой диалог в истории.')).toBeVisible();
    await expect(page.getByRole('article')).toHaveCount(0);
    await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeDisabled();
    await page.getByRole('button', { name: 'Новый диалог', exact: true }).click();
    await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeEnabled();
    await expect(page.getByText('МЕСТО ДЛЯ ХОРОШИХ ВОПРОСОВ')).toBeVisible();
  });
}

test('delete_requires_confirmation_and_failure_retains_chat_until_explicit_retry', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  state.failDelete = true;
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  const dialog = await openHistory(page);
  await deleteAction(dialog, 'Диалог 2');
  await expect(dialog.getByText('Диалог и его сообщения будут удалены из вашей истории. Восстановление через интерфейс недоступно.')).toBeVisible();
  expect(state.deletes).toEqual([]);
  await dialog.getByRole('button', { name: 'Отмена', exact: true }).click();
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' })).toBeVisible();
  expect(state.deletes).toEqual([]);
  await deleteAction(dialog, 'Диалог 2');
  await dialog.getByRole('button', { name: 'Да, удалить диалог' }).click();
  await expect(dialog.getByRole('alert')).toContainText(body('messages.generation-failed').requestId);
  expect(state.chats.map(item => item.id)).toContain(chat(2).id);
  expect(state.deletes).toEqual([chat(2).id]);
  await dialog.getByRole('button', { name: 'Отмена', exact: true }).click();
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' })).toBeVisible();
  state.failDelete = false;
  await deleteAction(dialog, 'Диалог 2');
  await dialog.getByRole('button', { name: 'Да, удалить диалог' }).click();
  await expect(dialog.getByRole('listitem')).toHaveCount(1);
  await expect(dialog.getByRole('button', { name: 'Открыть диалог «Диалог 2»' })).toHaveCount(0);
  expect(state.deletes).toEqual([chat(2).id, chat(2).id]);
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  await expect(page.locator('.workspace-header')).toContainText('Диалог 1');
});

test('deleting_active_chat_clears_messages_title_and_history_entry', async ({ page }) => {
  const state = await mockHistory(page, [chat(1)]);
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  const dialog = await openHistory(page);
  await deleteAction(dialog, 'Диалог 1');
  await dialog.getByRole('button', { name: 'Да, удалить диалог' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByRole('article')).toHaveCount(0);
  await expect(page.locator('.workspace-header')).not.toContainText('Диалог 1');
  await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeEnabled();
  expect(state.deletes).toEqual([chat(1).id]);
  await openHistory(page);
  await expect(dialog.getByText('У вас пока нет диалогов.', { exact: true })).toBeVisible();
});

test('pending_delete_blocks_duplicates_and_dismissal_until_response', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  let release!: () => void;
  state.deleteGate = new Promise<void>(resolve => { release = resolve; });
  await page.goto('/__fixtures/success');
  const dialog = await openHistory(page);
  await deleteAction(dialog, 'Диалог 2');
  await dialog.getByRole('button', { name: 'Да, удалить диалог' }).evaluate(button => {
    button.click();
    button.click();
  });
  await expect.poll(() => state.deletes.length).toBe(1);
  await expect(dialog.getByRole('button', { name: 'Удаление…' })).toBeDisabled();
  await expect(dialog.getByRole('button', { name: 'Новый диалог', exact: true })).toBeDisabled();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeVisible();
  release();
  await expect(dialog.getByRole('listitem')).toHaveCount(1);
  expect(state.deletes).toEqual([chat(2).id]);
});

test('deleting_last_item_on_later_page_returns_to_previous_page', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2), chat(3)]);
  state.serverPageSize = 2;
  await page.goto('/__fixtures/success');
  const dialog = await openHistory(page);
  await dialog.getByRole('button', { name: 'Следующая страница' }).click();
  await deleteAction(dialog, 'Диалог 3');
  await dialog.getByRole('button', { name: 'Да, удалить диалог' }).click();
  await expect(dialog.getByText('Страница 1', { exact: true })).toBeVisible();
  await expect(dialog.getByRole('listitem')).toHaveCount(2);
  await expect(dialog.getByRole('button', { name: 'Следующая страница' })).toBeDisabled();
  expect(state.offsets).toEqual([0, 2, 2, 0]);
});

test('left_history_resizes_with_pointer_and_keyboard_and_keeps_width_between_chats', async ({ page }) => {
  await mockHistory(page, [chat(1), chat(2)]);
  await page.goto('/__fixtures/success');
  const panel = await openHistory(page);
  const handle = page.getByRole('separator', { name: 'Ширина истории диалогов' });
  const before = (await panel.boundingBox())!;
  const conversation = page.locator('.chat-page');
  expect(before.x + before.width).toBeLessThan((await conversation.boundingBox())!.x);
  const grip = (await handle.boundingBox())!;
  await page.mouse.move(grip.x + grip.width / 2, grip.y + 150);
  await page.mouse.down();
  await page.mouse.move(grip.x + grip.width / 2 + 80, grip.y + 150);
  await page.mouse.up();
  await expect(handle).toHaveAttribute('aria-valuenow', '360');
  expect((await panel.boundingBox())!.width).toBe(360);
  await handle.focus();
  await page.keyboard.press('Home');
  await expect(handle).toHaveAttribute('aria-valuenow', '220');
  await page.keyboard.press('ArrowLeft');
  await expect(handle).toHaveAttribute('aria-valuenow', '220');
  await page.keyboard.press('End');
  const maximum = await handle.getAttribute('aria-valuemax');
  await expect(handle).toHaveAttribute('aria-valuenow', maximum!);
  await page.keyboard.press('ArrowRight');
  await expect(handle).toHaveAttribute('aria-valuenow', maximum!);
  await page.keyboard.press('ArrowLeft');
  const width = Number(maximum) - 20;
  await expect(handle).toHaveAttribute('aria-valuenow', String(width));
  await panel.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await expect(page.getByRole('article')).toContainText('История: Диалог 2');
  expect((await panel.boundingBox())!.width).toBe(width);
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await page.getByRole('button', { name: 'Чат', exact: true }).click();
  expect((await panel.boundingBox())!.width).toBe(width);
  await expect(panel.getByRole('button', { name: 'Закрыть историю диалогов' })).toHaveCount(0);
  await expect(page.locator('.workspace-header').getByRole('button', { name: 'Новый диалог' })).toHaveCount(0);
  expect((await panel.boundingBox())!.width).toBe(width);
  await page.screenshot({ path: 'test-results/fe-05-resizable-history.png' });
});

test('narrow_screen_keeps_history_and_chat_visible', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await mockHistory(page, [chat(1), chat(2)]);
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeVisible();
  const panel = await openHistory(page);
  await expect(page.getByRole('separator')).toBeVisible();
  await panel.getByRole('button', { name: 'Открыть диалог «Диалог 2»' }).click();
  await expect(panel).toBeVisible();
  await expect(page.getByRole('article')).toContainText('История: Диалог 2');
  await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeEnabled();
  await expect.poll(() => page.locator('.chat-workspace').evaluate(element => element.scrollWidth - element.clientWidth)).toBe(0);
});

test('permanent_history_new_chat_row_creates_only_on_send_then_enters_history', async ({ page }) => {
  const state = await mockHistory(page, [chat(1)]);
  await page.goto('/__fixtures/success');
  const panel = await openHistory(page);
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  await expect(page.locator('.workspace-header').getByRole('button')).toHaveCount(0);
  await expect(panel.getByRole('button', { name: 'Закрыть историю диалогов' })).toHaveCount(0);
  await panel.getByRole('button', { name: 'Новый диалог', exact: true }).click();
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await expect(input).toBeEnabled();
  await expect(page.getByRole('article')).toHaveCount(0);
  await expect(panel.getByRole('listitem')).toHaveCount(1);
  expect(state.creates).toBe(0);
  await input.fill('Мой новый вопрос');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await expect(input).toHaveValue('');
  const saved = panel.getByRole('button', { name: 'Открыть диалог «Мой новый вопрос»' });
  await expect(saved).toBeVisible();
  await expect(saved).toHaveAttribute('aria-current', 'true');
  await expect(page.locator('.workspace-header')).toContainText('Мой новый вопрос');
  await expect(panel.getByRole('listitem')).toHaveCount(2);
  await expect(panel.getByRole('button', { name: 'Новый диалог', exact: true })).not.toHaveAttribute('aria-current', 'true');
  expect(state.creates).toBe(1);
  expect(state.posts).toEqual([state.chats[0].id]);
});

test('chat_actions_are_hidden_until_ellipsis_and_close_with_escape_or_outside_click', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  await page.goto('/__fixtures/success');
  const panel = await openHistory(page);
  await expect(panel.getByRole('menu')).toHaveCount(0);
  await expect(panel.getByRole('menuitem')).toHaveCount(0);
  const trigger = panel.getByRole('button', { name: 'Действия диалога «Диалог 1»' });
  await trigger.click();
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  await expect(panel.getByRole('menuitem', { name: 'Удалить диалог «Диалог 1»' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(panel.getByRole('menu')).toHaveCount(0);
  await expect(trigger).toBeFocused();
  await trigger.click();
  await panel.getByRole('heading', { name: 'История диалогов' }).click();
  await expect(panel.getByRole('menu')).toHaveCount(0);
  expect(state.deletes).toEqual([]);
  await page.screenshot({ path: 'test-results/fe-05-permanent-history.png' });
});

test('rename_updates_active_title_and_history_without_losing_messages_or_draft', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2)]);
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  const draft = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await draft.fill('Неотправленный вопрос');
  const panel = await openHistory(page);
  const input = await renameAction(panel, 'Диалог 1');
  await expect(input).toHaveValue('Диалог 1');
  await expect(input).toBeFocused();
  await input.fill('  Новое   имя  ');
  await panel.getByRole('button', { name: 'Сохранить название' }).click();
  await expect(panel.getByRole('button', { name: 'Открыть диалог «Новое имя»' })).toHaveAttribute('aria-current', 'true');
  await expect(page.locator('.workspace-header')).toContainText('Новое имя');
  await expect(panel.getByRole('button', { name: 'Открыть диалог «Диалог 1»' })).toHaveCount(0);
  await expect(draft).toHaveValue('Неотправленный вопрос');
  await expect(draft).toBeEnabled();
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  expect(state.renames).toEqual([{ id: chat(1).id, title: 'Новое   имя' }]);
  await page.reload();
  await expect(page.locator('.workspace-header')).toContainText('Новое имя');
  await expect(draft).toBeEnabled();
  await page.screenshot({ path: 'test-results/fe-05-renamed-chat.png' });
});

test('rename_inactive_chat_returns_to_first_page_and_keeps_active_conversation', async ({ page }) => {
  const state = await mockHistory(page, [chat(1), chat(2), chat(3)]);
  state.serverPageSize = 2;
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  const panel = await openHistory(page);
  await panel.getByRole('button', { name: 'Следующая страница' }).click();
  const input = await renameAction(panel, 'Диалог 3');
  await input.fill('Название третьего');
  await input.press('Enter');
  await expect(panel.getByText('Страница 1', { exact: true })).toBeVisible();
  await expect(panel.getByRole('listitem').first()).toContainText('Название третьего');
  await expect(page.locator('.workspace-header')).toContainText('Диалог 1');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  await panel.getByRole('button', { name: 'Открыть диалог «Название третьего»' }).click();
  await expect(page.locator('.workspace-header')).toContainText('Название третьего');
});

test('rename_validates_blank_title_accepts_200_characters_and_cancel_sends_nothing', async ({ page }) => {
  const state = await mockHistory(page, [chat(1)]);
  await page.goto('/__fixtures/success');
  const panel = await openHistory(page);
  const input = await renameAction(panel, 'Диалог 1');
  await input.fill('');
  await expect(panel.getByRole('button', { name: 'Сохранить название' })).toBeDisabled();
  await input.fill('   ');
  await expect(panel.getByRole('button', { name: 'Сохранить название' })).toBeDisabled();
  await expect(input).toHaveAttribute('maxlength', '200');
  await input.fill('Имя без сохранения');
  await panel.getByRole('button', { name: 'Отмена', exact: true }).click();
  await expect(panel.getByRole('button', { name: 'Открыть диалог «Диалог 1»' })).toBeVisible();
  expect(state.renames).toEqual([]);
  await renameAction(panel, 'Диалог 1');
  const maximumTitle = 'я'.repeat(200);
  await input.fill(maximumTitle);
  await expect(panel.getByRole('button', { name: 'Сохранить название' })).toBeEnabled();
  await input.press('Enter');
  await expect(panel.getByRole('button', { name: `Открыть диалог «${maximumTitle}»` })).toBeVisible();
  expect(state.renames).toEqual([{ id: chat(1).id, title: maximumTitle }]);
});

for (const status of [400, 403, 404, 503]) {
  test(`rename_failure_${status}_retains_old_title_and_allows_explicit_retry`, async ({ page }) => {
    const state = await mockHistory(page, [chat(1)]);
    state.renameStatus = status;
    await page.goto('/__fixtures/success');
    await expect(page.getByRole('article')).toContainText('История: Диалог 1');
    const panel = await openHistory(page);
    const input = await renameAction(panel, 'Диалог 1');
    await input.fill('Новое название');
    await panel.getByRole('button', { name: 'Сохранить название' }).click();
    await expect(panel.getByRole('alert')).toContainText(body(status === 404 ? 'chats.not-found' : 'messages.generation-failed').requestId);
    await expect(input).toHaveValue('Новое название');
    await expect(input).toBeEnabled();
    await expect(page.locator('.workspace-header')).toContainText('Диалог 1');
    expect(state.chats[0].title).toBe('Диалог 1');
    expect(state.renames).toHaveLength(1);
    state.renameStatus = 200;
    await panel.getByRole('button', { name: 'Сохранить название' }).click();
    await expect(panel.getByRole('button', { name: 'Открыть диалог «Новое название»' })).toBeVisible();
    await expect(page.locator('.workspace-header')).toContainText('Новое название');
    expect(state.renames).toHaveLength(2);
  });
}

test('rename_blocks_duplicate_submit_and_keeps_saved_title_if_history_reload_fails', async ({ page }) => {
  const state = await mockHistory(page, [chat(1)]);
  state.failListAfterRename = true;
  let release!: () => void;
  state.renameGate = new Promise<void>(resolve => { release = resolve; });
  await page.goto('/__fixtures/success');
  await expect(page.getByRole('article')).toContainText('История: Диалог 1');
  const panel = await openHistory(page);
  const input = await renameAction(panel, 'Диалог 1');
  await input.fill('Сохранённое название');
  await panel.getByRole('form', { name: 'Переименовать диалог' }).evaluate(form => {
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  });
  await expect.poll(() => state.renames.length).toBe(1);
  await expect(input).toBeDisabled();
  await expect(panel.getByRole('button', { name: 'Отмена', exact: true })).toBeDisabled();
  await expect(page.getByRole('textbox', { name: 'Сообщение', exact: true })).toBeDisabled();
  release();
  await expect(panel.getByRole('alert')).toBeVisible();
  await expect(panel.getByRole('button', { name: 'Открыть диалог «Сохранённое название»' })).toBeVisible();
  await expect(page.locator('.workspace-header')).toContainText('Сохранённое название');
  state.failList = false;
  await panel.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(panel.getByRole('alert')).toHaveCount(0);
  expect(state.renames).toHaveLength(1);
});
