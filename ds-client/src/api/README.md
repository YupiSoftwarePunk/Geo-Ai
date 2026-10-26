Import API methods from `src/api`. They return response data and reject with the
original Axios error on HTTP or network failures. Requests accept an optional
`AbortSignal`; failed message submissions are never automatically retried.

Sign in with `accountsApi.login(username, password)` before calling chat or query
methods. The shared Axios client sends the HTTP-only session cookie and fetches
a fresh CSRF token before every state-changing request. Only admins can call
`accountsApi.list()` and `accountsApi.create(...)`. There is no public signup.

```ts
import { chatsApi, queryApi } from "./api";

const chat = await chatsApi.create({ title: "My chat" });
const reply = await chatsApi.sendMessage(chat.id, {
  prompt: "Summarize the documents",
  useDocuments: true,
  contextTokens: 4096,
});
const messages = await chatsApi.getMessages(chat.id, { limit: 50 });
const olderMessages = await chatsApi.getMessages(chat.id, {
  beforeMessageId: messages[0]?.id,
  limit: 50,
});
const answer = await queryApi.query({ prompt: "Hello", useDocuments: false });
```

`contextTokens` optionally overrides the model context window for this message
only (1,024–4,096 tokens, including prompt, history, documents, and output).
Omitting it uses the backend's `OLLAMA_CONTEXT_LENGTH` setting. Invalid values
return HTTP 400 before saving the message.

`useDocuments` defaults to `true` on the server. Message history arrives in
chronological order. Sending a chat message saves the user message and assistant
reply, but returns only the assistant reply. API roles are `user` and `assistant`;
the current Message component calls the latter `AI`.

The development server proxies `/backend` to `http://localhost:5080`.
For production, configure the same reverse proxy or set `VITE_API_BASE_URL` at
build time to a backend URL that allows the frontend origin through CORS.

Message IDs and `beforeMessageId` are decimal strings, including values beyond
JavaScript's safe integer range. Keep them as strings; use `BigInt` if comparison
is required. UUID entity IDs remain strings. Invalid paging values return the
unified `400 validation_failed` response.

Collection endpoints now accept `offset`/`limit`; history accepts
`beforeMessageId`/`limit`. Array response bodies are retained. Pagination metadata
is in `X-Page-Limit`, `X-Has-More`, `X-Next-Offset` or `X-Next-Cursor` headers.
Existing list screens currently show the default first page; page navigation for
those screens remains a separate frontend task.