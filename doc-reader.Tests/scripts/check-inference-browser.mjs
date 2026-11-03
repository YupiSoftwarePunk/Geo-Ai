// Opt-in, read-only frontend audit against an isolated backend. No UI source changes.
import { createRequire } from 'node:module';
import { writeFile } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
const require = createRequire(new URL('../../ds-client/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const base = new URL(process.env.BE07_BROWSER_URL);
if (base.protocol !== 'https:' || base.hostname !== 'localhost') throw new Error('Only isolated localhost HTTPS is supported.');
const browser = await chromium.launch();
try {
  const context = await browser.newContext(); // No production cookies or persisted browser profile.
  const page = await context.newPage();
  const urls = [];
  const replies = [];
  const csrfTokens = [];
  page.on('request', request => {
    urls.push(request.url());
    const token = request.headers()['x-csrf-token'];
    if (token) csrfTokens.push(token);
  });
  page.on('response', response => {
    if (response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith('/messages')) {
      replies.push({ status: response.status(), contentType: response.headers()['content-type'] });
    }
  });
  // Use the real Chromium network/trust store, not Node's separate CA bundle.
  await page.goto(new URL('/login', base).href);
  await page.getByLabel('Логин', { exact: true }).fill('be07-audit');
  await page.getByLabel('Пароль', { exact: true }).fill(process.env.BE07_BROWSER_PASSWORD);
  const loginResponse = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith('/auth/login'));
  await page.getByRole('button', { name: 'Войти', exact: true }).click();
  if ((await loginResponse).status() !== 200) throw new Error('Isolated browser login failed.');
  await page.getByRole('button', { name: 'Чат', exact: true }).click();
  const input = page.getByRole('textbox', { name: 'Сообщение', exact: true });
  await input.waitFor({ state: 'visible' });
  await page.waitForFunction(() => !document.querySelector('textarea[aria-label="Сообщение"]')?.disabled);
  const before = await page.locator('article.message-assistant').count();
  await input.fill('Ответь только одним русским словом: Привет');
  await page.getByRole('button', { name: 'Отправить сообщение', exact: true }).click();
  await page.waitForFunction(count => document.querySelectorAll('article.message-assistant:not(.is-streaming)').length > count &&
    !document.querySelector('textarea[aria-label="Сообщение"]')?.disabled, before, { timeout: 650000 });
  // The app cancels its reader after completed; CDP response.body() is not reliable
  // for that stream. Check the visible result and freshly persisted history instead.
  const completed = await page.evaluate(async () => {
    const chats = await (await fetch('/backend/api/chats')).json();
    const history = await (await fetch(`/backend/api/chats/${encodeURIComponent(chats[0].id)}/messages`)).json();
    const last = history.at(-1);
    return last?.role === 'assistant' && last.status === 'completed' && /[А-Яа-яЁё]/u.test(last.content);
  });
  if (replies.length !== 1 || replies[0].status !== 200 || !replies[0].contentType?.includes('application/x-ndjson') || !completed)
    throw new Error('Browser did not receive a completed Russian reply through NDJSON.');
  if (urls.some(url => new URL(url).origin !== base.origin)) throw new Error('Browser made an unexpected cross-origin request.');
  const directInference = urls.filter(url => /(?:^|\/)(?:v1\/(?:chat\/completions|completions|models|embeddings)|api\/(?:chat|generate|embed|embeddings|tags))(?=\/|$)/u.test(new URL(url).pathname));
  if (directInference.length) throw new Error('Browser called an inference protocol endpoint directly.');
  const logResult = spawnSync('docker', ['logs', process.env.BE07_BROWSER_BACKEND], { encoding: 'utf8' });
  if (logResult.status !== 0) throw new Error('Could not inspect isolated backend logs.');
  const logs = logResult.stdout + logResult.stderr;
  const secrets = [process.env.BE07_BROWSER_PASSWORD, ...(await context.cookies()).map(cookie => cookie.value), ...csrfTokens];
  if (secrets.some(value => value && logs.includes(value))) throw new Error('Browser credential/token appeared in backend logs.');
  const report = { browser: 'Chromium', tlsVerification: true, completedRussianReply: true,
    sameOriginRequestsOnly: true, backendMessageRequests: replies.length, directInferenceRequests: directInference.length, backendLogsSafe: true };
  await writeFile(process.env.BE07_BROWSER_REPORT, JSON.stringify(report, null, 2) + '\n');
  console.log('PASS: Chromium receives Russian NDJSON completion; browser requests use the backend origin only.');
} finally { await browser.close(); }
