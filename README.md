# doc-reader

## Run with Docker Compose

On Windows, start Docker Desktop and double-click `start.cmd`. It runs setup
and starts all containers, then opens the frontend in your default browser
using its configured port. If startup fails, the window stays open to show the
error. The launcher applies PowerShell execution policy only to its own process;
it does not change your saved policy settings.

Install and start Docker Desktop, stop any Visual Studio container debugging
session using port 5080, then launch all services with one PowerShell command:

```powershell
./start.ps1
```

This prepares local credentials automatically, builds the images, and starts
PostgreSQL, the C# backend, and the frontend in that order. Compose waits for
the database and backend health checks before starting dependent services.
The first backend start downloads its language models and may take several
minutes. Later starts reuse the existing database and downloaded models.

For database setup only (for example, when debugging in Visual Studio), use:

```powershell
./setup-local.ps1
```

On a new device, the script creates a random local database password in `.env`,
generates `doc-reader/.env.container`, and starts PostgreSQL, waiting until it is
ready and checking database login. Both files are ignored by Git. Each device
gets its own database and password; no credentials need to be copied between
devices. Later runs preserve the existing credentials and database data and
recreate `.env.container` if it is missing. Keep `.env` while reusing its database
volume; the script refuses to generate replacement credentials for an existing
volume if that file is missing.

To generate or refresh the container environment file without starting the database:

```powershell
./setup-local.ps1 -SkipDatabaseStart
```

To run the whole application with Compose after setup:

```sh
docker compose up -d --build --wait --wait-timeout 1800
```

The frontend is available at `http://localhost:3000`, the API at `http://localhost:5080`, and PostgreSQL at `localhost:15432` by default (`POSTGRES_PORT` in `.env`). The app receives the database connection string through `ConnectionStrings__ChatDatabase` (host `postgres` on the Compose network). Database data persists when containers are recreated; `docker compose down -v` removes the database volume.

The separate `frontend` container builds the React application and serves it
through Nginx. Browser requests to `/backend/` are forwarded to the C# app on
the Docker network, so no browser CORS configuration is needed. Set
`FRONTEND_PORT` in `.env` to change the frontend port. After changing frontend
code, rebuild with `docker compose -p doc-reader up -d --build frontend`.

The app applies pending Entity Framework migrations during startup. Chat data is stored in PostgreSQL; document vectors remain in Qdrant. When running the app outside Compose, configure `ConnectionStrings__ChatDatabase` to point to a reachable PostgreSQL database before starting it.

To stop the stack while keeping its data, use `docker compose down`.
Use `docker compose logs -f` to follow service logs. Ollama and Qdrant are
started automatically inside the backend container.

## Debug the container in Visual Studio

Run setup before launching the `Container (Dockerfile)` profile:

```powershell
./setup-local.ps1
```

The profile joins the `doc-reader_default` network and reads
`doc-reader/.env.container` (ignored by Git). That file must contain a connection
string matching the database credentials in the root `.env`; setup generates it
automatically. If host port 15432 is unavailable, choose another `POSTGRES_PORT`
in `.env`. The container connection string still uses `postgres:5432`.

Start the container profile in Visual Studio after PostgreSQL is healthy. Keep
the Compose `app` service stopped while debugging, since both use port 5080.
Changing `.env` does not change the password of an existing database volume;
use its existing credentials in that case.

To run the frontend container against the backend started by Visual Studio,
launch the backend profile first, then use PowerShell:

```powershell
$env:FRONTEND_BACKEND_ADDRESS = 'host.docker.internal:5080'
docker compose -p doc-reader up -d --build --no-deps frontend
Remove-Item Env:FRONTEND_BACKEND_ADDRESS
```

Open `http://localhost:3000`. The `--no-deps` option avoids starting a second
backend on port 5080. For subsequent frontend rebuilds in this mode, use the same
commands so its proxy continues to target the Visual Studio backend. To switch
back to the full Compose stack, stop Visual Studio debugging and run
`docker compose -p doc-reader up -d --build` without the override.

## Accounts and sign-in

Run `./setup-local.ps1` (or `./start.ps1`) after pulling the account-system update.
Setup adds `INITIAL_ADMIN_USERNAME` and a randomly generated
`INITIAL_ADMIN_PASSWORD` to the Git-ignored root `.env`, preserving existing
database credentials. On the first backend start with an empty users table,
these values create the initial administrator. Read the values locally from
`.env` to sign in at `http://localhost:3000`. Existing anonymous chats are
preserved and assigned to that initial administrator.

After signing in, administrators can open **Аккаунты** to create users or other
administrators. Usernames use 3–100 ASCII letters, digits, dots, underscores or
hyphens and are unique without regard to case. Passwords require 12–128
characters and are stored as salted password hashes. No self-registration
endpoint exists. Both roles can use AI; each account can access only its own
chats, including administrators.

The **Мой аккаунт** sidebar tab shows the current login, role and creation date,
and provides a sign-out button. Administrators can delete accounts from
**Аккаунты** after confirming the action. Deletion permanently removes the
account's chats and messages and revokes all its sessions. Administrators may
never delete their own account; the final administrator
cannot be deleted either. This is enforced by the API, including concurrent deletion
requests.

The backend requires authentication for chat history and both AI routes, even
when called directly without the frontend. Sessions last up to eight hours;
logout revokes the session in the database. Five failed password attempts lock
that account for five minutes, and login requests are rate-limited. Changing
bootstrap values in `.env` does not reset an existing account's password.

Cookie encryption keys persist in a Docker volume across restarts. For access
beyond local development, serve the app over HTTPS and set
`AUTH_REQUIRE_HTTPS=true` so the authentication cookie is always marked Secure.

Authentication routes:

- `GET /api/auth/csrf` returns `{ "token": "..." }` and sets an antiforgery cookie.
- `POST /api/auth/login` accepts `{ "username": "...", "password": "..." }` and sets an HTTP-only session cookie.
- `GET /api/auth/me` returns the signed-in account.
- `POST /api/auth/logout` revokes the session.
- `GET /api/users` lists accounts (admin only).
- `POST /api/users` accepts `{ "username": "...", "password": "...", "role": "user" }` (admin only; role may also be `admin`).
- `DELETE /api/users/{userId}` deletes an account, its chat history and sessions (admin only; 409 if it is the last administrator, 404 if it does not exist).

All POST/DELETE requests, including login, require a current CSRF token in the
`X-CSRF-TOKEN` header and its matching cookie. Fetch a fresh token after login or
logout, since tokens are tied to the current identity. The client API handles
this automatically. API requests return 401 for a missing/expired session and
403 for an insufficient role.

## Chat API

- `POST /api/chats` with `{ "title": "Optional title" }` creates a chat.
- `GET /api/chats` lists chats, newest activity first.
- `GET /api/chats/{chatId}` returns chat metadata.
- `GET /api/chats/{chatId}/messages?limit=50&beforeMessageId=123` returns a chronological page of messages.
- `POST /api/chats/{chatId}/messages` with `{ "prompt": "...", "useDocuments": true }` stores the user message, generates a response using recent chat history, and stores the assistant response. Set `useDocuments` to `false` for a general model answer.
- `DELETE /api/chats/{chatId}` deletes the chat and its messages.

For example, after signing in through the client API:

```ts
const chat = await chatsApi.create({ title: "Project notes" });
const reply = await chatsApi.sendMessage(chat.id, {
  prompt: "Summarize the key points",
  useDocuments: true,
});
```

The message history sent to Ollama is limited to the latest 12 completed messages. Message records include whether documents were used, source filenames, processing status, and any generation error.

## GPU acceleration

The Docker launch profile passes all NVIDIA GPUs into the app container. Requests ask Ollama to offload all model layers, including both the Qwen answer model and the embedding model, to GPU VRAM. Ollama needs enough free VRAM for the model and its working context; if it does not fit, inference can fail with an out-of-memory error. The host must have a compatible NVIDIA GPU, current NVIDIA drivers, and Docker configured with the NVIDIA Container Toolkit. The Visual Studio container profile uses `--gpus all`; when starting the image manually, use the same Docker option:

```sh
docker run --gpus all -p 5080:8080 \
  -v ./documents:/app/documents \
  -v doc-reader-qdrant:/var/lib/qdrant/storage \
  -v doc-reader-ollama:/var/lib/ollama/models \
  doc-reader
```

Ollama logs GPU detection and model offloading at startup and during inference. If no compatible GPU is exposed to Docker, Ollama falls back to CPU. See the [Ollama Docker GPU instructions](https://github.com/ollama/ollama/blob/main/docs/docker.mdx) for host setup.
