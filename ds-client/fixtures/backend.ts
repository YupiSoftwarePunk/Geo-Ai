import { readFileSync } from 'node:fs';
import type { Plugin } from 'vite';

interface Scenario {
  id: string;
  operationId: string | null;
  request: { method: string; path: string };
  response: { status: number; headers: Record<string, string | string[]>; body: unknown };
}

/** Development server only. The browser still calls the real same-origin client. */
export function fixtureBackend(): Plugin {
  const fixtures = JSON.parse(readFileSync(new URL('../../doc-reader.Tests/Fixtures/HTTP/current-api.json', import.meta.url), 'utf8'));
  const scenarios = fixtures.scenarios as Scenario[];
  const find = (id: string) => {
    const scenario = scenarios.find((item) => item.id === id);
    if (!scenario) throw new Error(`Unknown BE-02 fixture: ${id}`);
    return scenario;
  };
  return {
    name: 'be-02-fixture-backend',
    configureServer(server) {
      const pausedStreams = new Map<string, () => void>();
      server.middlewares.use(async (req, res, next) => {
        const url = new URL(req.url ?? '/', 'http://fixture.local');
        if (url.pathname === '/__fixtures/release-stream') {
          const key = url.searchParams.get('requestId') ?? '';
          const release = pausedStreams.get(key);
          if (!release) { res.writeHead(404).end(); return; }
          pausedStreams.delete(key);
          release();
          res.writeHead(204).end(); return;
        }
        if (url.pathname.startsWith('/__fixtures/')) {
          const scenario = url.pathname.slice('/__fixtures/'.length);
          if (!['success', 'api-error', 'empty', 'user', 'login', 'session-error', 'streaming', 'stream-gated', 'stream-error', 'stream-interrupted'].includes(scenario)) {
            res.writeHead(404).end(); return;
          }
          res.setHeader('Set-Cookie', [
            `frontend-fixture=${scenario}; Path=/; HttpOnly; SameSite=Strict`,
            'frontend-sent=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict',
          ]);
          res.writeHead(302, { Location: '/chat' }).end(); return;
        }
        if (!url.pathname.startsWith('/backend/')) return next();
        const mode = req.headers.cookie?.match(/(?:^|; )frontend-fixture=([^;]+)/)?.[1] ?? 'success';
        const path = url.pathname.slice('/backend'.length);
        const method = req.method ?? 'GET';
        let id: string | undefined;
        if (path === '/api/auth/me') id = mode === 'login' ? 'auth.session-ended' : 'auth.me';
        else if (path === '/api/auth/csrf') id = 'auth.csrf';
        else if (path === '/api/auth/login') {
          let body = '';
          for await (const chunk of req) body += chunk;
          id = JSON.parse(body).password === 'fixture-only-password' ? 'auth.login' : 'auth.invalid-credentials';
          if (id === 'auth.login') res.setHeader('Set-Cookie', 'frontend-fixture=success; Path=/; HttpOnly; SameSite=Strict');
        }
        else if (path === '/api/auth/logout') {
          id = 'auth.logout';
          res.setHeader('Set-Cookie', 'frontend-fixture=login; Path=/; HttpOnly; SameSite=Strict');
        }
        else if (path === '/api/agents' && method === 'GET') id = 'agents.empty';
        else if (path === '/api/admin/audit-events' && method === 'GET') id = 'audit.empty';
        else if (path === '/api/admin/status' && method === 'GET') id = 'system.status';
        else if (path === '/api/users' && method === 'GET') id = 'users.page-first';
        else if (path === '/api/chats') id = method === 'POST' ? 'chats.create' : mode === 'empty' ? 'chats.page-empty' : 'chats.page-first';
        else if (/^\/api\/chats\/[^/]+\/messages$/.test(path)) {
          id = method === 'POST' ? mode === 'api-error' ? 'messages.generation-failed' : 'messages.completed'
            : mode === 'api-error' ? 'messages.failed-history' : mode === 'empty' ? 'messages.page-empty' : 'messages.page-latest';
        }
        else if (/^\/api\/users\/[^/]+\/chats$/.test(path)) id = 'users.chats';
        else if (/^\/api\/users\/[^/]+\/chats\/[^/]+\/messages$/.test(path)) id = 'users.messages';

        if (!id) {
          res.writeHead(501, { 'Content-Type': 'application/problem+json' });
          res.end(JSON.stringify({ title: 'Для запроса нет фикстуры.', code: 'fixture_missing', status: 501, requestId: 'fixture-missing' }));
          return;
        }
        if (!/^[A-Za-z0-9_.-]{1,64}$/.test(String(req.headers['x-request-id'] ?? ''))) {
          res.writeHead(400).end('Missing request ID'); return;
        }
        if (method !== 'GET' && req.headers['x-csrf-token'] !== 'fixture-csrf-token') {
          id = 'auth.csrf-rejected';
        }
        const fixture = find(id);
        const response = structuredClone(fixture.response);
        if (id === 'messages.completed') {
          res.setHeader('Set-Cookie', 'frontend-sent=1; Path=/; HttpOnly; SameSite=Strict');
        }
        if (id === 'messages.page-latest' && req.headers.cookie?.includes('frontend-sent=1')) {
          (response.body as unknown[]).push(find('messages.completed').response.body);
        }
        if (mode === 'user' && id === 'auth.me') (response.body as { role: string }).role = 'user';
        if (mode === 'session-error' && id === 'auth.me') {
          res.writeHead(502, { 'Content-Type': 'text/html', 'X-Request-ID': 'fixture-proxy-error' });
          res.end('<html>Bad Gateway</html>'); return;
        }
        for (const [key, value] of Object.entries(response.headers)) {
          // Normalized backend cookies are examples, not live browser credentials.
          if (key.toLowerCase() !== 'set-cookie') res.setHeader(key, value);
        }
        if (id === 'messages.completed' && req.headers.accept?.includes('application/x-ndjson')) {
          res.setHeader('Content-Type', 'application/x-ndjson');
          res.setHeader('Cache-Control', 'no-store');
          res.statusCode = 200;
          const message = response.body as { content: string };
          const text = message.content;
          const split = Math.max(1, Math.floor(text.length / 2));
          if (mode === 'stream-error') {
            res.setHeader('X-Request-ID', (find('messages.generation-failed').response.body as { requestId: string }).requestId);
          }
          // Deliberately split the first JSON event across network writes.
          const first = Buffer.from(JSON.stringify({ type: 'delta', content: text.slice(0, split) }) + '\n');
          res.write(first.subarray(0, first.length - 3));
          await new Promise(resolve => setTimeout(resolve, 30));
          if (res.destroyed) return;
          res.write(first.subarray(first.length - 3));
          if (mode === 'stream-gated') {
            const key = String(req.headers['x-request-id']);
            try {
              await new Promise<void>(resolve => {
                pausedStreams.set(key, resolve);
                res.once('close', resolve);
              });
            } finally { pausedStreams.delete(key); }
          } else await new Promise(resolve => setTimeout(resolve, 700));
          if (res.destroyed) return;
          if (mode === 'stream-interrupted') { res.end(); return; }
          if (mode === 'stream-error') {
            res.end(JSON.stringify({ type: 'error', error: find('messages.generation-failed').response.body }) + '\n');
            return;
          }
          res.write(JSON.stringify({ type: 'delta', content: text.slice(split) }) + '\n');
          res.end(JSON.stringify({ type: 'completed', message }) + '\n');
          return;
        }
        res.statusCode = response.status;
        res.end(response.status === 204 ? undefined : JSON.stringify(response.body));
      });
    },
  };
}
