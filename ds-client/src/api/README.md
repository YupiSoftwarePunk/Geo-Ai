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

Pass a fourth argument to `chatsApi.sendMessage(chatId, request, signal, onDelta)`
to receive text as it is generated. It requests `application/x-ndjson` through
the shared Axios client using its fetch adapter, preserving cookies, CSRF,
request IDs and session expiry. Each callback receives only the next text
fragment. The promise resolves on the `completed` frame with the saved reply,
including sources; it rejects on an error frame or an incomplete stream.
Network chunks may divide JSON lines or UTF-8 characters, so the client decodes
and buffers them before parsing. HTTP and in-stream errors retain the common
error presentation. The chat shows the user prompt immediately, updates an
assistant message as fragments arrive, and reconciles saved history on finish.
The chat renders actual backend deltas immediately, without a typing animation
or artificial pacing. A complete JSON response to a streaming request is treated
as a deployment error, so an outdated backend cannot silently fall back to
buffering the whole answer. Leaving the chat session cancels the request.
Interrupted sends are never automatically retried. Without a callback, the API
retains the existing complete-JSON behavior.

The chat UI limits generation (including chat creation) to two minutes and
history requests to 15 seconds. “Остановить запрос” aborts the active HTTP
request; it does not promise to undo messages already saved by the server.
Cancellation, timeout and generation failure retain the draft and reconcile
history using a fresh signal. If reconciliation fails, sending stays blocked
until “Повторить” successfully reloads history. That button only reads history;
the user explicitly resends the retained draft after reviewing saved messages.
Successful replies remain visible if the subsequent history read fails.
“Новый диалог” clears the current conversation view and creates a chat on the
next send. Scrolling follows new text only while near the bottom; prepending
older messages preserves the visible position. Completed answers can be copied
using the existing message action.

The development server proxies `/backend` to `http://localhost:5080`.
For production, configure the same reverse proxy. `VITE_API_BASE_URL` accepts
only a same-origin path (default `/backend`). Absolute URLs and other `VITE_*`
settings fail the build; internal service addresses and keys belong to backend
configuration. Model-provided Markdown images render as text so they cannot
make automatic third-party requests.

DTOs are generated from the implemented BE-02 OpenAPI snapshot in
`contracts/openapi.v1.json`; `types.ts` and `accounts.ts` expose those types.
Run `npm run api:generate` after updating the snapshot. `npm run api:check`
detects stale output and runs as part of the production build. The small
dependency-free generator handles the JSON Schema constructs used by BE-02
DTOs and rejects unsupported constructs. Validation constraints remain the
backend's responsibility. See `contracts/README.md` for snapshot updates.

Use `apiErrorText(error)` in every request catch handler. It reads the BE-02
`title`, uses a Russian fallback for network/non-JSON responses, and includes
`X-Request-ID` (or body `requestId`, then the outgoing request ID). It never
renders raw proxy HTML or validation internals. The client creates a unique
`X-Request-ID` for every exchange, including CSRF requests. Axios errors remain
intact for status/code inspection. Session expiry on 401 returns to login;
login failure itself remains on the form. No state-changing call is retried
automatically.

Message IDs and `beforeMessageId` are decimal strings, including values beyond
JavaScript's safe integer range. Keep them as strings; use `BigInt` if comparison
is required. UUID entity IDs remain strings. Invalid paging values return the
unified `400 validation_failed` response.

Collection endpoints now accept `offset`/`limit`; history accepts
`beforeMessageId`/`limit`. Array response bodies are retained. Pagination metadata
is in `X-Page-Limit`, `X-Has-More`, `X-Next-Offset` or `X-Next-Cursor` headers.
The resizable left history panel uses `chatsApi.listPage({ offset, limit }, signal)` and
the server's `X-Has-More`/`X-Next-Offset` headers for next/previous navigation.
It opens ordinary `/api/chats` conversations, resets the previous message view
on switching, and cancels its outstanding requests. Reopening the active chat
preserves the draft and reading position. Opening another chat clears the draft;
the panel warns about that before selection. Drag the divider or focus it and use
Left/Right (20px steps), Home (minimum), or End (maximum). Its width is retained
while switching chats and navigating between app pages. History is permanent and
has no close control; both history and chat remain visible on narrow screens.
Width is bounded to 220–480px on desktop, with a 120px minimum in narrow workspaces,
while reserving room for the conversation. The chat-style “Новый диалог” row opens
an empty draft without a POST. The first send creates the chat; completing the
request refreshes the first history page and synchronizes the saved title.
Each saved chat has an ellipsis button that opens its rename/delete menu; Escape
or an outside click dismisses it. The list refreshes after sends; switching/deletion is disabled
while a send is active, and composing is blocked during deletion confirmation.

Deletion requires explicit confirmation and only removes a row after HTTP
success. A failed delete keeps the chat and allows an explicit retry. Deleting
the active conversation clears its messages/title and starts a new empty view;
deleting an inactive one preserves the active conversation. Empty later pages
return to the preceding page. A missing/inaccessible conversation disables
sending and offers history selection or a new chat. The Accounts page offers a
separate read-only history popup only for the signed-in administrator's own
account. Other accounts have no history action; administrative permissions do
not grant access to their conversations.

Rename uses `chatsApi.rename(chatId, { title }, signal)`, which calls the implemented
`PATCH /api/chats/{chatId}` and returns `ChatDetailResponse`. The menu opens a
prefilled form with a required, nonblank title of at most 200 characters. Cancel
does not send a request. The browser does not retry PATCH automatically and
prevents duplicate saves while a request is pending. A failed rename retains the
old title and edited input with the common error/request ID and explicit retry.
On success, the server's normalized title updates the list and active header
without remounting the conversation or clearing its draft. Since rename updates
`updatedAtUtc`, the list reloads its first page in server order. If that read fails,
the successfully saved title remains visible and history can be refreshed.
The frontend snapshot is refreshed from the existing backend HTTP contract test's
export, including the matching `chats.rename` fixture; generated DTOs are updated
using `npm run api:generate`.

The referenced
Word specification and its retention wording are absent from the repository.
The confirmation therefore states only removal from history, lack of UI restore,
and that deleting history does not establish backup erasure. Exact retention
terms still require confirmation before full FE-05 acceptance.
