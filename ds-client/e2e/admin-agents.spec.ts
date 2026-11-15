import { expect, test, type Page } from '@playwright/test';
import { readFileSync } from 'node:fs';
import type { AgentConfigurationResponse, AgentStatus, AgentVersionResponse, SaveAgentRequest } from '../src/api/generated.js';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const me = fixtures.scenarios.find((item: { id: string }) => item.id === 'auth.me').response.body;
const root = '**/backend/api/admin/agents';
const active: AgentConfigurationResponse = {
  id: '30000000-0000-0000-0000-000000000001', name: 'Помощник по отчётам', description: 'Собирает отчёты',
  status: 'active', systemInstructions: 'Текущие инструкции', instructionsVersion: '2',
  model: { model: 'report-model', contextTokens: 8192, temperature: 0, maxOutputTokens: null },
  knowledgeSourceIds: ['40000000-0000-0000-0000-000000000001'], allowedTools: ['report-search'],
  access: { userIds: [me.id], groupIds: ['50000000-0000-0000-0000-000000000001'] },
  responseFormat: 'markdown', updatedByUserId: me.id, updatedAtUtc: '2026-11-01T10:00:00Z',
};
const historical: AgentVersionResponse = {
  id: '60000000-0000-0000-0000-000000000001',
  configuration: { ...active, status: 'draft', instructionsVersion: '1', systemInstructions: 'Исходные инструкции' },
};
const apiError = { title: 'Временно недоступно', code: 'unavailable', requestId: 'admin-read-failed', status: 503, type: 'about:blank' };

async function detail(page: Page, configuration = active) {
  await page.route(`${root}/${configuration.id}`, route => route.fulfill({ json: configuration }));
  await page.route(`${root}/${configuration.id}/versions?*`, route => route.fulfill({ json: [historical] }));
}

test('admin_catalog_reads_all_statuses_and_exact_versions', async ({ page }, testInfo) => {
  const offsets: string[] = [];
  await page.route(`${root}?*`, route => {
    const offset = new URL(route.request().url()).searchParams.get('offset')!;
    offsets.push(offset);
    return route.fulfill(offset === '0'
      ? { json: [active], headers: { 'X-Has-More': 'true', 'X-Next-Offset': '1' } }
      : { json: (['draft', 'disabled'] as AgentStatus[]).map((status, i) => ({ ...active, id: `agent-${i}`, name: `Агент ${status}`, status })) });
  });
  await detail(page);
  const versionOffsets: string[] = [];
  await page.route(`${root}/${active.id}/versions?*`, route => {
    const offset = new URL(route.request().url()).searchParams.get('offset')!;
    versionOffsets.push(offset);
    return route.fulfill(offset === '0'
      ? { json: [{ id: 'latest-version', configuration: active }], headers: { 'X-Has-More': 'true', 'X-Next-Offset': '1' } }
      : { json: [historical] });
  });
  let versionReads = 0;
  await page.route(`${root}/${active.id}/versions/${historical.id}`, route => {
    versionReads++;
    return route.fulfill({ json: historical });
  });
  await page.goto('/guide');
  await page.getByRole('button', { name: 'Управление агентами', exact: true }).click();
  await expect(page).toHaveURL('/admin/agents');
  const catalog = page.getByRole('list', { name: 'Конфигурации агентов' });
  await expect(catalog.getByRole('listitem')).toHaveCount(3);
  for (const label of ['Активен', 'Черновик', 'Отключён']) await expect(catalog).toContainText(label);
  expect(offsets).toEqual(['0', '1']);
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  for (const value of [active.name, active.description, active.systemInstructions, 'report-model', '8192',
    'По настройкам сервера', active.knowledgeSourceIds[0]!, 'report-search', 'markdown', me.id, active.access.groupIds[0]!]) {
    await expect(viewer).toContainText(value);
  }
  await expect(viewer.locator('dt').filter({ hasText: /^Температура$/ }).locator('+ dd')).toHaveText('0');
  await expect(viewer.locator('time')).toHaveAttribute('datetime', active.updatedAtUtc);
  expect(versionOffsets).toEqual(['0', '1']);
  await page.getByRole('combobox', { name: 'Версия для просмотра' }).selectOption(historical.id);
  await expect(viewer).toContainText('Сохранённая версия (только просмотр)');
  await expect(viewer).toContainText('Исходные инструкции');
  await expect(viewer).not.toContainText('Текущие инструкции');
  expect(versionReads).toBe(1);
  await page.getByRole('combobox', { name: 'Версия для просмотра' }).selectOption('');
  await expect(viewer).toContainText('Текущие инструкции');
  await expect(viewer).not.toContainText('Исходные инструкции');
  await page.screenshot({ path: testInfo.outputPath('admin-agents.png') });
});

test('admin_refresh_rereads_current_configuration', async ({ page }) => {
  let current = active;
  let reads = 0;
  await page.route(`${root}?*`, route => route.fulfill({ json: [current] }));
  await detail(page);
  await page.route(`${root}/${active.id}`, route => {
    reads++;
    return route.fulfill({ json: current });
  });
  await page.goto('/admin/agents');
  const open = () => page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await open();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer).toContainText(active.systemInstructions);
  current = { ...active, status: 'disabled', systemInstructions: 'Изменённые инструкции', instructionsVersion: '3' };
  await page.getByRole('button', { name: 'Прочитать текущую конфигурацию' }).click();
  await expect(viewer).toContainText('Изменённые инструкции');
  await expect(viewer).toContainText('Отключён');
  await page.getByRole('button', { name: 'Обновить список' }).click();
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toContainText('Отключён · Версия 3');
  await page.reload();
  await open();
  await expect(viewer).toContainText('Изменённые инструкции');
  expect(reads).toBe(3);
});

for (const role of ['user', 'department_head', 'knowledge_admin', 'auditor'] as const) {
  test(`non_admin_${role}_cannot_read_agent_administration`, async ({ page }) => {
    await page.route('**/backend/api/auth/me', route => route.fulfill({ json: { ...me, role } }));
    const requests: string[] = [];
    page.on('request', request => { if (request.url().includes('/api/admin/agents')) requests.push(request.url()); });
    await page.goto('/admin/agents');
    await expect(page.getByRole('alert')).toContainText('Доступ разрешён только администратору.');
    await expect(page.getByRole('button', { name: 'Управление агентами', exact: true })).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Управление агентами', exact: true })).toHaveCount(0);
    await page.getByRole('button', { name: 'На главную', exact: true }).click();
    await page.goBack();
    await expect(page.getByRole('alert')).toContainText('Доступ разрешён только администратору.');
    expect(requests).toEqual([]);
  });
}

test('admin_catalog_handles_loading_error_empty_and_retry', async ({ page }) => {
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route(`${root}?*`, async route => { await gate; await route.fulfill({ status: 503, json: apiError }); });
  await page.goto('/admin/agents');
  try { await expect(page.getByRole('status')).toHaveText('Загрузка конфигураций…'); }
  finally { release(); }
  await expect(page.getByRole('alert')).toContainText(apiError.requestId);
  await page.route(`${root}?*`, route => route.fulfill({ json: [] }));
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await expect(page.getByText('Агенты ещё не созданы.')).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('admin_detail_failure_and_switch_cancel_stale_reads', async ({ page }) => {
  const other = { ...active, id: '30000000-0000-0000-0000-000000000002', name: 'Второй агент', systemInstructions: 'Вторые инструкции' };
  await page.route(`${root}?*`, route => route.fulfill({ json: [active, other] }));
  await detail(page, other);
  await detail(page);
  await page.route(`${root}/${active.id}`, route => route.fulfill({ status: 503, json: apiError }));
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await expect(page.getByRole('alert')).toContainText(apiError.requestId);
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route(`${root}/${active.id}`, async route => { await gate; await route.fulfill({ json: active }); });
  const pending = page.waitForRequest(request => request.url().endsWith(`/api/admin/agents/${active.id}`));
  const canceled = page.waitForEvent('requestfailed', request => request.url().endsWith(`/api/admin/agents/${active.id}`));
  await page.getByRole('button', { name: 'Повторить', exact: true }).click();
  await pending;
  await page.getByRole('button', { name: `Просмотреть «${other.name}»` }).click();
  await canceled;
  release();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer).toContainText('Вторые инструкции');
  await expect(viewer).not.toContainText('Текущие инструкции');
});

test('admin_version_failure_retries_without_showing_a_previous_snapshot', async ({ page }) => {
  await page.route(`${root}?*`, route => route.fulfill({ json: [active] }));
  await detail(page);
  await page.route(`${root}/${active.id}/versions/${historical.id}`, route => route.fulfill({ status: 404, json: apiError }));
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await page.getByRole('combobox', { name: 'Версия для просмотра' }).selectOption(historical.id);
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer.getByRole('alert')).toContainText(apiError.requestId);
  await expect(viewer).not.toContainText(active.systemInstructions);
  await page.route(`${root}/${active.id}/versions/${historical.id}`, route => route.fulfill({ json: historical }));
  await viewer.getByRole('button', { name: 'Повторить' }).click();
  await expect(viewer).toContainText(historical.configuration.systemInstructions);
  await expect(viewer.getByRole('alert')).toHaveCount(0);
});

test('admin_forbidden_clears_configuration', async ({ page }) => {
  await page.route(`${root}?*`, route => route.fulfill({ json: [active] }));
  await detail(page);
  await page.route(`${root}/${active.id}/versions/${historical.id}`, route => route.fulfill({ status: 403, json: apiError }));
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await expect(page.getByText(active.systemInstructions, { exact: true })).toBeVisible();
  await page.getByRole('combobox', { name: 'Версия для просмотра' }).selectOption(historical.id);
  await expect(page.getByRole('alert')).toHaveText('Доступ к управлению агентами запрещён сервером.');
  await expect(page.getByText(active.systemInstructions, { exact: true })).toHaveCount(0);
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toHaveCount(0);
});

test('admin_invalid_pagination_stops_with_error', async ({ page }) => {
  let reads = 0;
  await page.route(`${root}?*`, route => {
    reads++;
    return route.fulfill({ json: [active], headers: { 'X-Has-More': 'true', 'X-Next-Offset': '0' } });
  });
  await page.goto('/admin/agents');
  await expect(page.getByRole('alert')).toContainText('Не удалось выполнить запрос.');
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toHaveCount(0);
  expect(reads).toBe(1);
});

test('admin_empty_history_and_optional_settings_remain_readable', async ({ page }) => {
  const minimal = { ...active, description: '', systemInstructions: '',
    model: { model: 'default-model', contextTokens: null, temperature: null, maxOutputTokens: null },
    knowledgeSourceIds: [], allowedTools: [], access: { userIds: [], groupIds: [] } };
  await page.route(`${root}?*`, route => route.fulfill({ json: [minimal] }));
  await detail(page, minimal);
  await page.route(`${root}/${active.id}/versions?*`, route => route.fulfill({ json: [] }));
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer.getByText('История версий пуста.')).toBeVisible();
  await expect(viewer.getByText('По настройкам сервера', { exact: true })).toHaveCount(3);
  await expect(viewer.getByText('Не выбраны', { exact: true })).toHaveCount(2);
  await expect(viewer.getByText('Не назначены', { exact: true })).toHaveCount(2);
  await expect(viewer.getByText('—', { exact: true })).toHaveCount(2);
  await expect(viewer.getByRole('combobox').getByRole('option')).toHaveCount(1);
});

test('returning_to_agent_admin_rechecks_role_before_reading', async ({ page }) => {
  let reads = 0;
  await page.route(`${root}?*`, route => { reads++; return route.fulfill({ json: [active] }); });
  await page.goto('/admin/agents');
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toBeVisible();
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  let release!: () => void;
  const gate = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/backend/api/auth/me', async route => { await gate; await route.fulfill({ json: { ...me, role: 'user' } }); });
  await page.goBack();
  try {
    await expect(page.getByRole('status')).toHaveText('Проверка входа…');
    await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toHaveCount(0);
  } finally { release(); }
  await expect(page.getByRole('alert')).toHaveText('Доступ разрешён только администратору.');
  await expect(page.getByRole('button', { name: 'Управление агентами', exact: true })).toHaveCount(0);
  expect(reads).toBe(1);
});

async function editorBackend(page: Page, create = false) {
  const state = {
    current: create ? null : structuredClone(active) as AgentConfigurationResponse | null,
    saves: [] as SaveAgentRequest[], saveStatus: 200, failReadback: false,
    saveGate: undefined as Promise<void> | undefined,
  };
  await page.route(url => url.pathname.startsWith('/backend/api/admin/agents'), async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.slice('/backend/api/admin/agents'.length);
    if (request.method() === 'POST' || request.method() === 'PUT') {
      expect(request.headers()['x-csrf-token']).toBe('fixture-csrf-token');
      const payload = request.postDataJSON() as SaveAgentRequest;
      state.saves.push(payload);
      if (state.saveGate) await state.saveGate;
      if (state.saveStatus !== 200) return route.fulfill({ status: state.saveStatus, json: {
        ...apiError, status: state.saveStatus, errors: { 'Model.Temperature': ['Температура не поддерживается моделью.'] },
      } });
      state.current = { ...active, ...payload, name: payload.name.trim(),
        instructionsVersion: String(Number(state.current?.instructionsVersion ?? '0') + 1), updatedAtUtc: '2026-11-10T12:00:00Z' };
      return route.fulfill({ status: request.method() === 'POST' ? 201 : 200, json: state.current });
    }
    if (path === '') return route.fulfill({ json: state.current ? [state.current] : [] });
    if (path.endsWith('/versions')) return route.fulfill({ json: state.current ? [{ id: 'current-version', configuration: state.current }, historical] : [] });
    if (path.endsWith(`/versions/${historical.id}`)) return route.fulfill({ json: historical });
    if (state.failReadback && state.saves.length) return route.fulfill({ status: 503, json: apiError });
    return route.fulfill({ json: state.current });
  });
  return state;
}

async function openEditor(page: Page) {
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await page.getByRole('button', { name: 'Редактировать агента', exact: true }).click();
  return page.getByRole('form', { name: 'Конфигурация агента' });
}

test('create_active_agent_with_named_assignments_and_advanced_settings', async ({ page }, testInfo) => {
  const state = await editorBackend(page, true);
  await page.route(url => url.pathname === '/backend/api/users', route => route.fulfill({ json: [me] }));
  await page.route(url => url.pathname === '/backend/api/admin/groups', route =>
    route.fulfill({ json: [{ id: active.access.groupIds[0], name: 'Аналитики' }] }));
  await page.route(url => url.pathname === '/backend/api/admin/knowledge-sources', route =>
    route.fulfill({ json: [{ id: active.knowledgeSourceIds[0], name: 'Шаблоны отчётов' }] }));
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  const form = page.getByRole('form', { name: 'Конфигурация агента' });
  await form.getByLabel('Имя агента', { exact: true }).fill('  Новый помощник  ');
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Помогай составлять отчёты');
  await form.getByLabel('Модель', { exact: true }).fill('custom-model');
  await expect(form.getByLabel('Контекст (токены)', { exact: true })).toBeHidden();
  await form.getByText('Дополнительные настройки', { exact: true }).click();
  await form.getByLabel('Описание агента').fill('Описание нового агента');
  await form.getByLabel('Контекст (токены)', { exact: true }).fill('16384');
  await form.getByLabel('Температура', { exact: true }).fill('0');
  await form.getByLabel('Максимум токенов ответа', { exact: true }).fill('1024');
  await form.getByLabel('Разрешённые инструменты (по одному на строку)', { exact: true }).fill('search\nreport');
  await form.getByLabel('Формат ответа', { exact: true }).fill('plain text');
  await form.getByText('Источники знаний · без источников', { exact: true }).click();
  await form.getByRole('checkbox', { name: 'Шаблоны отчётов', exact: true }).check();
  await form.getByText('Доступ к агенту · никому', { exact: true }).click();
  await expect(form).toContainText('Для чтения документов нужны отдельные разрешения.');
  await form.getByRole('checkbox', { name: me.username, exact: true }).check();
  await form.getByRole('checkbox', { name: 'Аналитики', exact: true }).check();
  await expect(form.getByText('Доступ к агенту · 2', { exact: true })).toBeVisible();
  await form.getByLabel('Системные инструкции', { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: testInfo.outputPath('agent-editor.png') });
  await form.getByRole('button', { name: 'Создать и активировать' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves).toEqual([{
    name: '  Новый помощник  ', description: 'Описание нового агента', status: 'active', systemInstructions: 'Помогай составлять отчёты',
    model: { model: 'custom-model', contextTokens: 16384, temperature: 0, maxOutputTokens: 1024 },
    knowledgeSourceIds: active.knowledgeSourceIds, allowedTools: ['search', 'report'],
    access: active.access, responseFormat: 'plain text',
  }]);
  await page.reload();
  await page.getByRole('button', { name: 'Просмотреть «Новый помощник»' }).click();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer).toContainText('Помогай составлять отчёты');
  await expect(viewer).toContainText('Активен');
  await expect(viewer.locator('time')).toHaveAttribute('datetime', '2026-11-10T12:00:00Z');
});

test('edit_disable_and_reread', async ({ page }) => {
  const state = await editorBackend(page);
  const form = await openEditor(page);
  await expect(form.getByLabel('Описание агента')).toHaveValue(active.description);
  await form.getByLabel('Статус агента').selectOption('disabled');
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Новые инструкции после отключения');
  await form.getByRole('button', { name: 'Сохранить агента' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves).toHaveLength(1);
  expect(state.saves[0]).toMatchObject({ status: 'disabled', systemInstructions: 'Новые инструкции после отключения', access: active.access });
  expect(state.saves[0]?.model).toEqual({ model: 'report-model', contextTokens: 8192, temperature: 0, maxOutputTokens: null });
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toContainText('Отключён · Версия 3');
  await page.getByRole('button', { name: 'Прочитать текущую конфигурацию' }).click();
  await expect(page.getByRole('region', { name: 'Конфигурация и версии' })).toContainText('Новые инструкции после отключения');
  await page.reload();
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  const viewer = page.getByRole('region', { name: 'Конфигурация и версии' });
  await expect(viewer).toContainText('Отключён');
  await expect(viewer).toContainText('Новые инструкции после отключения');
  await viewer.getByRole('combobox').selectOption(historical.id);
  await expect(viewer).toContainText('Исходные инструкции');
  await expect(viewer.getByRole('button', { name: 'Редактировать агента', exact: true })).toHaveCount(0);
  await viewer.getByRole('combobox').selectOption('');
  await viewer.getByRole('button', { name: 'Редактировать агента', exact: true }).click();
  await form.getByLabel('Статус агента').selectOption('active');
  await form.getByRole('button', { name: 'Сохранить агента' }).click();
  await expect(form).toHaveCount(0);
  await expect(viewer).toContainText('Активен');
  expect(state.saves).toHaveLength(2);
});

for (const status of [400, 409, 503] as const) {
  test(`save_failure_${status}_preserves_input_with_warning`, async ({ page }) => {
    const state = await editorBackend(page); state.saveStatus = status;
    const form = await openEditor(page);
    await form.getByLabel('Системные инструкции', { exact: true }).fill('Не терять этот черновик');
    await form.getByLabel('Температура', { exact: true }).fill('3');
    await form.getByRole('button', { name: 'Сохранить агента' }).click();
    await expect(form.getByRole('alert')).toContainText('ввод сохранён');
    await expect(form.getByRole('alert')).toContainText(apiError.requestId);
    await expect(form.getByLabel('Системные инструкции', { exact: true })).toHaveValue('Не терять этот черновик');
    await expect(form.getByLabel('Температура', { exact: true })).toHaveValue('3');
    await expect(form.getByLabel('Температура', { exact: true })).toHaveAttribute('aria-invalid', 'true');
    await expect(form.getByLabel('Ошибки параметров')).toContainText('Температура не поддерживается моделью.');
    expect(state.saves).toHaveLength(1);
  });
}

test('local_invalid_parameters_preserve_raw_input_and_prevent_save', async ({ page }) => {
  const state = await editorBackend(page);
  const form = await openEditor(page);
  for (const value of ['-1', 'not-a-number']) {
    await form.getByLabel('Температура', { exact: true }).fill(value);
    await form.getByLabel('Контекст (токены)', { exact: true }).fill('1.5');
    await form.getByLabel('Источники знаний (UUID, по одному на строку)', { exact: true }).fill('invalid-source');
    await form.getByRole('button', { name: 'Сохранить агента' }).click();
    await expect(form.getByRole('alert')).toContainText('Введённые данные сохранены');
    await expect(form.getByLabel('Температура', { exact: true })).toHaveValue(value);
    await expect(form.getByLabel('Контекст (токены)', { exact: true })).toHaveValue('1.5');
    await expect(form.getByLabel('Источники знаний (UUID, по одному на строку)', { exact: true })).toHaveValue('invalid-source');
    expect(state.saves).toEqual([]);
  }
});

test('changed_version_blocks_save_until_explicit_review', async ({ page }) => {
  const state = await editorBackend(page);
  const form = await openEditor(page);
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Мой черновик');
  state.current = { ...active, instructionsVersion: '3', systemInstructions: 'Чужая новая версия' };
  await form.getByRole('button', { name: 'Сохранить агента' }).click();
  await expect(form.getByRole('alert')).toContainText('изменена другим администратором');
  await expect(form.getByLabel('Системные инструкции', { exact: true })).toHaveValue('Мой черновик');
  expect(state.saves).toEqual([]);
  await form.getByRole('button', { name: 'Сравнить с текущей конфигурацией' }).click();
  await expect(form.getByText('Чужая новая версия', { exact: true })).toBeVisible();
  page.once('dialog', dialog => dialog.accept());
  await form.getByRole('button', { name: 'Использовать просмотренную версию как основу' }).click();
  await form.getByRole('button', { name: 'Сохранить агента' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves[0]?.systemInstructions).toBe('Мой черновик');
});

test('unsaved_navigation_and_reload_require_confirmation', async ({ page }) => {
  await editorBackend(page);
  await page.goto('/guide');
  await page.getByRole('button', { name: 'Управление агентами', exact: true }).click();
  await page.getByRole('button', { name: `Просмотреть «${active.name}»` }).click();
  await page.getByRole('button', { name: 'Редактировать агента', exact: true }).click();
  const input = page.getByRole('textbox', { name: 'Системные инструкции', exact: true });
  await input.fill('Несохранённый текст');
  let warnings = 0;
  page.on('dialog', async dialog => { warnings++; await dialog.dismiss(); });
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await expect(page).toHaveURL('/admin/agents');
  await page.getByRole('button', { name: 'Обновить список', exact: true }).click();
  await page.getByRole('button', { name: 'Прочитать текущую конфигурацию' }).click();
  await page.getByRole('combobox', { name: 'Версия для просмотра' }).selectOption(historical.id);
  await expect(page.getByRole('combobox', { name: 'Версия для просмотра' })).toHaveValue('');
  await page.goBack();
  await expect(page).toHaveURL('/admin/agents');
  await page.locator('html').evaluate(root => root.ownerDocument.defaultView?.location.reload());
  await expect(input).toHaveValue('Несохранённый текст');
  expect(warnings).toBe(6);
  page.removeAllListeners('dialog');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Руководство', exact: true }).click();
  await expect(page).toHaveURL('/guide');
});

test('save_blocks_duplicates_and_reconciles_failed_readback', async ({ page }) => {
  const state = await editorBackend(page);
  let release!: () => void;
  state.saveGate = new Promise<void>(resolve => { release = resolve; });
  state.failReadback = true;
  const form = await openEditor(page);
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Сохранённый черновик');
  await form.evaluate(element => {
    element.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    element.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  });
  await expect.poll(() => state.saves.length).toBe(1);
  await expect(form.getByRole('button', { name: 'Сохранить агента' })).toBeDisabled();
  release();
  await expect(form.getByRole('alert')).toContainText('повторное чтение не удалось');
  await expect(form.getByLabel('Системные инструкции', { exact: true })).toHaveValue('Сохранённый черновик');
  await expect(form.getByRole('button', { name: 'Сохранить агента' })).toBeDisabled();
  await form.evaluate(element => element.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })));
  expect(state.saves).toHaveLength(1);
  state.failReadback = false;
  await form.getByRole('button', { name: 'Прочитать результат сохранения' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves).toHaveLength(1);
  await expect(page.getByRole('region', { name: 'Конфигурация и версии' })).toContainText('Сохранённый черновик');
});

test('session_check_preserves_draft_and_revocation_purges_it', async ({ page }) => {
  await editorBackend(page);
  const form = await openEditor(page);
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Приватный черновик');
  const recheck = page.waitForResponse('**/backend/api/auth/me');
  await page.locator('html').evaluate(root => root.ownerDocument.dispatchEvent(new Event('visibilitychange')));
  await recheck;
  await expect(form.getByLabel('Системные инструкции', { exact: true })).toHaveValue('Приватный черновик');
  await page.route('**/backend/api/auth/me', route => route.fulfill({ json: { ...me, role: 'user' } }));
  await page.locator('html').evaluate(root => root.ownerDocument.dispatchEvent(new Event('visibilitychange')));
  await expect(page.getByRole('alert')).toHaveText('Доступ разрешён только администратору.');
  await expect(form).toHaveCount(0);
  await expect(page.getByText('Приватный черновик', { exact: true })).toHaveCount(0);
});

test('create_validates_required_fields_and_saves_server_defaults', async ({ page }) => {
  const state = await editorBackend(page, true);
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  const form = page.getByRole('form', { name: 'Конфигурация агента' });
  await form.getByRole('button', { name: 'Сохранить черновик' }).click();
  await expect(form.getByLabel('Имя агента', { exact: true })).toHaveAttribute('aria-invalid', 'true');
  await expect(form.getByLabel('Модель', { exact: true })).toHaveAttribute('aria-invalid', 'true');
  expect(state.saves).toEqual([]);
  await form.getByLabel('Имя агента', { exact: true }).fill('Пустые настройки');
  await form.getByLabel('Модель', { exact: true }).fill('default-model');
  await form.getByRole('button', { name: 'Сохранить черновик' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves[0]).toEqual({ name: 'Пустые настройки', model: { model: 'default-model', contextTokens: null, temperature: null, maxOutputTokens: null },
    status: 'draft', description: '', systemInstructions: '', allowedTools: [], knowledgeSourceIds: [], access: { userIds: [], groupIds: [] }, responseFormat: 'markdown' });
});

test('create_above_catalog_with_model_suggestion_and_unavailable_group_directory', async ({ page }) => {
  const state = await editorBackend(page);
  await page.route(url => url.pathname === '/backend/api/admin/groups', route =>
    route.fulfill({ status: 503, json: apiError }));
  await page.goto('/admin/agents');
  await expect(page.getByRole('heading', { name: active.name })).toBeVisible();
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  const form = page.getByRole('form', { name: 'Конфигурация агента' });
  const editor = page.getByRole('region', { name: 'Новый агент' });
  const list = page.getByRole('list', { name: 'Конфигурации агентов' });
  expect((await editor.boundingBox())!.y).toBeLessThan((await list.boundingBox())!.y);
  await expect(page.locator('#agent-model-suggestions option')).toHaveAttribute('value', active.model.model);
  await form.getByLabel('Имя агента', { exact: true }).fill('Новый помощник');
  await form.getByLabel('Модель', { exact: true }).fill(active.model.model);
  await form.getByText('Доступ к агенту · никому', { exact: true }).click();
  await form.getByLabel('Назначенные группы (UUID, по одному на строку)', { exact: true }).fill(active.access.groupIds[0]);
  await form.getByRole('button', { name: 'Сохранить черновик' }).click();
  await expect(form).toHaveCount(0);
  expect(state.saves).toHaveLength(1);
  expect(state.saves[0]).toMatchObject({ status: 'draft', access: { groupIds: active.access.groupIds, userIds: [] } });
});

test('create_draft_replacement_requires_confirmation_and_resets_fields', async ({ page }) => {
  await editorBackend(page, true);
  await page.goto('/admin/agents');
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  const input = page.getByRole('textbox', { name: 'Имя агента', exact: true });
  await input.fill('Первый черновик');
  page.once('dialog', dialog => dialog.dismiss());
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  await expect(input).toHaveValue('Первый черновик');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Создать агента', exact: true }).click();
  await expect(input).toHaveValue('');
});

test('save_forbidden_removes_draft_and_admin_data', async ({ page }) => {
  const state = await editorBackend(page); state.saveStatus = 403;
  const form = await openEditor(page);
  await form.getByLabel('Системные инструкции', { exact: true }).fill('Секретный текст');
  await form.getByRole('button', { name: 'Сохранить агента' }).click();
  await expect(page.getByRole('alert')).toHaveText('Доступ к управлению агентами запрещён сервером.');
  await expect(form).toHaveCount(0);
  await expect(page.getByRole('list', { name: 'Конфигурации агентов' })).toHaveCount(0);
});
