import { expect, test, type Locator } from '@playwright/test';
import { readFileSync } from 'node:fs';

const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
const response = (id: string) => fixtures.scenarios.find((entry: { id: string }) => entry.id === id).response.body;
const widths = [
  { width: 1024, height: 768 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }, { width: 390, height: 844 },
];
const sourceId = '40000000-0000-0000-0000-000000000001';
const sourcePath = `/api/documents/${sourceId}/download`;
const contentHash = 'a'.repeat(64);
const extractionKey = 'b'.repeat(64);
const sourceVersion = `?contentHash=${contentHash}&extractionKey=${extractionKey}`;
const fileName = `Отчёт-${'длинноеназвание'.repeat(9)}.pdf`;
const headings = Array.from({ length: 10 }, (_, index) => `Колонка измерений ${index + 1}`);
const answer = [
  '## Результаты анализа', ('Длинное пояснение к результатам анализа. ').repeat(45), 'а'.repeat(180),
  `| ${headings.join(' | ')} |\n| ${headings.map(() => '---').join(' | ')} |\n| ${headings.map((_, index) => index + 1).join(' | ')} |`,
].join('\n\n');

test.beforeEach(({ browser }, testInfo) => {
  testInfo.annotations.push({ type: 'browser-version', description: browser.version() });
});

async function fitsHorizontally(control: Locator, container: Locator) {
  await expect(control).toBeVisible();
  await expect.poll(async () => {
    const [inner, outer] = await Promise.all([control.boundingBox(), container.boundingBox()]);
    return !!inner && !!outer && inner.x >= outer.x - 1 && inner.x + inner.width <= outer.x + outer.width + 1;
  }).toBe(true);
}

for (const viewport of widths) {
  const size = `${viewport.width}x${viewport.height}`;
  test.describe(size, () => {
    test.use({ viewport });

    test('keyboard_login_recovers_focus_and_associates_the_error', async ({ page }) => {
      await page.goto('/__fixtures/login');
      const form = page.getByRole('form', { name: 'Вход в приложение' });
      const username = form.getByRole('textbox', { name: 'Логин' });
      const password = form.getByLabel('Пароль', { exact: true });
      const signIn = form.getByRole('button', { name: 'Войти', exact: true });
      await expect(username).toBeFocused();
      await username.fill('fixture-admin');
      await page.keyboard.press('Tab');
      await expect(password).toBeFocused();
      await password.fill('fixture-wrong-password');
      await page.keyboard.press('Tab');
      await expect(form.getByRole('button', { name: 'Показать пароль' })).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(password).toHaveAttribute('type', 'text');
      await page.keyboard.press('Tab');
      await expect(signIn).toBeFocused();
      await fitsHorizontally(signIn, form);
      await page.keyboard.press('Enter');
      await expect(form.getByRole('alert')).toContainText(response('auth.invalid-credentials').title);
      await expect(password).toBeFocused();
      await expect(password).toHaveAccessibleDescription(/Неверный логин или пароль/);
      await expect(password).toHaveValue('');
      await password.fill('fixture-only-password');
      await page.keyboard.press('Enter');
      await expect(page.getByRole('navigation', { name: 'Основная навигация' })).toBeVisible();
    });

    test('account_dialog_focus_order_and_settings_validation_remain_usable', async ({ page }) => {
      await page.route(/\/backend\/api\/users$/, route => route.request().method() === 'POST'
        ? route.fulfill({ status: 409, json: { title: 'Логин уже используется.', requestId: 'fixture-account-conflict' } })
        : route.fallback());
      await page.route('**/backend/api/admin/settings', route => route.fulfill({ json: response('system.settings') }));
      await page.goto('/admin/accounts');
      const create = page.getByRole('button', { name: 'Создать аккаунт', exact: true });
      await create.focus();
      await page.keyboard.press('Enter');
      const dialog = page.getByRole('dialog', { name: 'Новый аккаунт' });
      const login = dialog.getByRole('textbox', { name: 'Логин' });
      const password = dialog.getByLabel('Пароль', { exact: true });
      const submit = dialog.getByRole('button', { name: 'Создать аккаунт', exact: true });
      await expect(login).toBeFocused();
      await expect(login).toHaveAccessibleDescription(/От 3 до 100 символов/);
      await login.fill('fixture-reader');
      await page.keyboard.press('Tab');
      await expect(password).toBeFocused();
      await expect(password).toHaveAccessibleDescription(/От 12 до 128 символов/);
      await password.fill('fixture-only-password');
      for (const next of [dialog.getByRole('button', { name: 'Показать пароль' }), dialog.getByRole('combobox', { name: 'Роль' }),
        dialog.getByRole('button', { name: 'Отмена' }), submit]) {
        await page.keyboard.press('Tab');
        await expect(next).toBeFocused();
      }
      await fitsHorizontally(submit, dialog);
      await page.keyboard.press('Enter');
      const error = dialog.getByRole('alert');
      await expect(error).toContainText('Логин уже используется.');
      await expect(error).toBeFocused();
      await page.keyboard.press('Escape');
      await expect(dialog).toBeHidden();
      await expect(create).toBeFocused();

      await page.goto('/admin/settings');
      const fileLimit = page.getByRole('textbox', { name: 'Максимальный размер файла (байты)' });
      await fileLimit.fill('0');
      for (const name of ['Тайм-аут запроса к модели (секунды)', 'Максимум параллельных задач (задания)']) {
        await page.keyboard.press('Tab');
        await expect(page.getByRole('textbox', { name })).toBeFocused();
      }
      await page.keyboard.press('Tab');
      const save = page.getByRole('button', { name: 'Сохранить настройки' });
      await expect(save).toBeFocused();
      await fitsHorizontally(save, page.locator('.settings-page'));
      await page.keyboard.press('Enter');
      await expect(fileLimit).toBeFocused();
      await expect(fileLimit).toHaveAttribute('aria-invalid', 'true');
      await expect(fileLimit).toHaveAccessibleDescription(/Введите целое число от 1 до/);
    });

    test('long_chat_answer_keeps_composer_table_and_sources_reachable', async ({ page }) => {
      await page.route('**/backend/api/chats/*/messages?*', route => route.fulfill({ json: [{
        ...response('messages.completed'), content: answer, usedDocuments: true, documentsSearched: 1,
        documentLinks: [{ documentId: sourceId, fileName, downloadUrl: sourcePath + sourceVersion }],
      }] }));
      await page.route(`**/backend${sourcePath}?*`, route => {
        expect(new URL(route.request().url()).search).toBe(sourceVersion);
        return route.fulfill({ body: 'fixture source', contentType: 'application/octet-stream',
          headers: { 'Content-Disposition': 'attachment; filename="fixture.pdf"' } });
      });
      await page.goto('/chat');
      const composer = page.locator('.chat-composer');
      const prompt = page.getByRole('textbox', { name: 'Сообщение', exact: true });
      const send = page.getByRole('button', { name: 'Отправить сообщение' });
      await prompt.fill('Продолжение анализа');
      await expect(send).toBeEnabled();
      await fitsHorizontally(prompt, composer);
      await fitsHorizontally(send, composer);
      await fitsHorizontally(composer, page.locator('.chat-page'));
      await expect.poll(() => page.locator('.chat-workspace').evaluate(element => element.scrollWidth - element.clientWidth)).toBe(0);

      const table = page.getByRole('region', { name: 'Таблица ответа' });
      await expect(table.getByRole('columnheader')).toHaveCount(headings.length);
      await expect.poll(() => table.evaluate(element => element.scrollWidth - element.clientWidth)).toBeGreaterThan(0);
      await page.getByRole('button', { name: 'Копировать сообщение' }).focus();
      await page.keyboard.press('Tab');
      await expect(table).toBeFocused();
      await page.keyboard.press('ArrowRight');
      await expect.poll(() => table.evaluate(element => element.scrollLeft)).toBeGreaterThan(0);

      const summary = page.locator('summary').filter({ hasText: 'Источники и ограничения' });
      await page.keyboard.press('Tab');
      await expect(summary).toBeFocused();
      await page.keyboard.press('Enter');
      const download = page.getByRole('button', { name: `Скачать источник «${fileName}»` });
      await page.keyboard.press('Tab');
      await expect(download).toBeFocused();
      await fitsHorizontally(download, page.locator('.message-list'));
      const [file] = await Promise.all([page.waitForEvent('download'), page.keyboard.press('Enter')]);
      const suggested = file.suggestedFilename();
      expect(suggested).toMatch(/^Отчёт-длинноеназвание.*\.pdf$/u);
      expect(fileName.startsWith(suggested.slice(0, -4))).toBe(true);
      expect(await file.failure()).toBeNull();
    });
  });
}

test('narrow_navigation_escape_and_tab_leave_the_overlay_predictably', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/guide');
  const chatLink = page.getByRole('link', { name: 'Чат', exact: true });
  await expect(chatLink).toBeVisible();
  const menu = page.getByRole('button', { name: 'Развернуть меню' });
  await menu.focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Чат', exact: true })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(menu).toBeFocused();
  await expect(menu).toHaveAttribute('aria-expanded', 'false');

  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: 'Мой аккаунт', exact: true }).focus();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('region', { name: 'Содержание руководства' })).toBeFocused();
  await expect(menu).toHaveAttribute('aria-expanded', 'false');
  await page.keyboard.press('Tab');
  await expect(chatLink).toBeFocused();
});
