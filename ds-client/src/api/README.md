Import API methods from `src/api`. They return response data and reject with the
original Axios error on HTTP or network failures. Requests accept an optional
`AbortSignal`; failed message submissions are never automatically retried.

```ts
import { chatsApi, queryApi } from "./api";

const chat = await chatsApi.create({ title: "My chat" });
const reply = await chatsApi.sendMessage(chat.id, {
  prompt: "Summarize the documents",
  useDocuments: true,
});
const messages = await chatsApi.getMessages(chat.id, { limit: 50 });
const olderMessages = await chatsApi.getMessages(chat.id, {
  beforeMessageId: messages[0]?.id,
  limit: 50,
});
const answer = await queryApi.query({ prompt: "Hello", useDocuments: false });
```

`useDocuments` defaults to `true` on the server. Message history arrives in
chronological order. Sending a chat message saves the user message and assistant
reply, but returns only the assistant reply. API roles are `user` and `assistant`;
the current Message component calls the latter `AI`.

The development server proxies `/backend` to `http://localhost:5080`.
For production, configure the same reverse proxy or set `VITE_API_BASE_URL` at
build time to a backend URL that allows the frontend origin through CORS.
