# doc-reader

A local document assistant with a React frontend, an ASP.NET Core (.NET 10)
backend, PostgreSQL for accounts and chat history, Ollama for AI inference,
and Qdrant for document vectors.

See [PostgreSQL backups](docs/postgres-backup.md) for the Linux backup schedule,
encrypted storage, and archive verification.

See [release builds](docs/release-build.md) to package the backend and frontend
from one committed revision and verify the resulting images.

See the [operations kit](docs/operations-kit.md) to assemble and install the
deployment files for a matching release.

For backend-only startup, health endpoints, request IDs and isolated diagnostics tests,
see [the backend guide](doc-reader/README.md).
Compose keeps the backend private by default. For local HTTP tools, opt in with
`docker compose -f compose.yaml -f deploy/compose.debug.yaml up -d` after setup.
This publishes only `127.0.0.1:5080`; use Nginx HTTPS for browser sessions.
User access now requires HTTPS through Nginx. Before the first launch, provision
a hostname-matching certificate using [the HTTPS deployment guide](docs/https.md).
Public hosting uses `./start.ps1 -Public` and a filled `deploy/.env`; the proposed
domain is `geo-summary.ru`, and remains configurable. The ordinary launcher uses
loopback-only HTTPS and also requires a locally trusted certificate.

## Launch from scratch on Windows

### 1. Install the prerequisites

- Git, to clone the repository (or download and extract its source archive).
- Docker Desktop, running **Linux containers**. On Windows, enable its WSL 2
  backend and complete any installation/restart steps before continuing.
- PowerShell. The Windows launcher uses the built-in Windows PowerShell.
- A compatible NVIDIA GPU, an updated NVIDIA driver, and GPU support working
  inside Docker. The checked-in Compose configuration requests `gpus: all`;
  see [GPU acceleration](#gpu-acceleration) before launching on a CPU-only machine.
- Internet access for container images, build dependencies, and the initial
  model downloads. Allow disk space for images, both models, and your documents.

The normal Docker launch builds everything inside containers. You do not need
Node.js, a .NET SDK, a separate PostgreSQL installation, Ollama, or Qdrant on
the host. Use a Docker Compose version that supports `gpus`, `--wait`, and
`--wait-timeout`.

Open PowerShell and confirm Docker is ready:

```powershell
docker version
docker compose version
```

`docker version` must show both **Client** and **Server** information. If the
Server section fails, start Docker Desktop and wait for its engine to be ready.

### 2. Get the source

```powershell
git clone https://150.241.115.42/interns/geo-ai.git doc-reader
Set-Location doc-reader
```

Run the commands below from this repository root, where `compose.yaml`,
`start.cmd`, and `start.ps1` are located.

### 3. Start the whole application

Double-click **start.cmd** in the repository folder, or run:

```powershell
.\start.cmd
```

The launcher prepares local credentials, builds and starts all containers,
waits for readiness, and opens the frontend in your default browser. If startup
fails, its window stays open so you can read the error. It bypasses PowerShell
execution policy only for its own process; it does not change saved policies.

You can also launch directly from PowerShell:

```powershell
.\start.ps1 -OpenBrowser
```

Omit `-OpenBrowser` if you do not want to open a browser. If PowerShell blocks
scripts, use `start.cmd`.

The launcher performs these steps automatically:

1. Checks the Docker engine and required certificate files.
2. Runs `setup-local.ps1`, which creates root `.env` settings and private secret
   files with random database and initial administrator passwords, generates `doc-reader/.env.container` for
   Visual Studio, starts PostgreSQL, and checks database login.
3. Builds and starts the backend after PostgreSQL is healthy. The backend
   applies database migrations, creates the first administrator if no accounts
   exist, starts Ollama and Qdrant inside its container, and ensures
   the configured chat and embedding models are downloaded (defaults:
   `qwen3.5:4b` and `nomic-embed-text`).
4. Starts the Nginx frontend after the backend is healthy.

The first launch can take several minutes. The launcher allows up to 30 minutes
for Compose readiness; follow the logs if downloads are slow. Later launches
reuse database data and downloaded models.

### 4. Open the app and sign in

| Component | Default address | Purpose |
| --- | --- | --- |
| Frontend | https://localhost:3443 | Local HTTPS; public mode uses the configured domain on 443 |
| HTTP redirect | http://localhost:3000 | Redirects to HTTPS; public mode uses port 80 |
| Backend | Internal `app:8080` | No published host port; operational checks run inside its container |
| PostgreSQL | Internal Docker network, `postgres:5432` | Database access from the backend; no published host port |
| Ollama / Qdrant | Internal to the backend container | No host ports published by Compose |

Read `INITIAL_ADMIN_USERNAME` from `.env` (default `admin`) and the password
from `.secrets/initial_admin_password` locally to sign in. Setup restricts
secret file access to your Windows user and SYSTEM. Keep these files private.

The first administrator can create more accounts in **Аккаунты**. Bootstrap
credentials apply only when the users table is empty; editing its secret file later
does not reset an existing account password.

### 5. Add documents and check an answer

The document storage lives in the Docker volume **doc-reader_library**, mounted
at `/app/documents` in the backend. Compose creates it automatically on startup.
With the app running, copy a file or a folder's contents into the library:

```powershell
# Add one file (replace the example path with your file).
docker compose cp "C:/Users/you/Documents/manual.pdf" app:/app/documents/manual.pdf

# Add all files and nested folders from the previous local document folder.
docker compose cp ./doc-reader/documents/. app:/app/documents/

# List the library contents.
docker compose exec app find /app/documents -type f
```

Existing files in `doc-reader/documents/` are not moved automatically; use the
folder-copy command above to migrate them. The trailing `/.` copies the folder's
contents, including nested folders. Files persist when the backend container is
replaced. Compose and Visual Studio backend containers use the same storage.
Each document must also be registered with an owner and explicit reader
assignments; filesystem access alone does not grant access through the API.
Follow the [document registration and access guide](doc-reader.Infrastructure/Documents/README.md)
after copying files. Registration currently uses the authenticated server commands;
some administrative document HTTP routes still return explicitly enabled fixtures.

Supported formats include `.txt`, `.md`, `.rtf`, `.csv`, `.tsv`, `.json`, `.xml`,
`.html`, `.htm`, `.log`, `.yaml`, `.yml`, `.ini`, `.toml`, `.cs`, `.js`, `.ts`,
`.py`, `.java`, `.sql`, `.sh`, `.ps1`, `.pdf`, `.docx`, `.xlsx`, and `.pptx`.
PDFs must contain extractable text; there is no OCR step for scanned images.

After signing in, create a chat and send a message. Enable the document toggle
to ask about files; leave it off for a general model answer. Documents are read
when a document question is submitted, using only registered, enabled files that
the current account may read. Changed files require an explicit metadata refresh.
Indexing preserves other users' document vectors and searches only the permitted
document versions. Adding and registering files requires no image rebuild or restart.
The first document question can take longer while embeddings are generated.

To check container readiness and the frontend-to-backend connection:

```powershell
docker compose ps
docker compose exec app curl --fail http://127.0.0.1:8080/
```

The three application services should be running and healthy. The second command should
return a response with `service` set to `doc-reader`. Sign-in and a successful
chat answer also verify authentication and model inference.

## Configuration and saved data

All external container images in both Dockerfiles and Compose are pinned by
SHA-256 digest: Ollama, Qdrant, the .NET runtime and SDK, Node.js, Nginx, and
PostgreSQL. The digest fixes the exact image even when its descriptive tag
changes. To upgrade, update the relevant digest deliberately, rebuild, and
verify startup. Application packages remain locked by the existing NuGet
version declarations and frontend `package-lock.json`; downloaded Ollama model
tags and operating-system package repositories are separate from image pins.

Services use explicit Docker bridge networks:

| Network | Attached services | Purpose |
| --- | --- | --- |
| `doc-reader_edge` | Frontend, temporary Certbot | Published HTTPS/redirect ingress and certificate validation |
| `doc-reader_frontend` | Frontend, backend | Internal proxy traffic; `internal: true` |
| `doc-reader_database` | Backend, PostgreSQL | Internal database traffic; `internal: true` disables external routing |
| `doc-reader_egress` | Backend | Outbound model downloads |

The frontend cannot reach PostgreSQL directly through these networks. All
published ports bind to `127.0.0.1` in local mode; only Nginx 80/443 are published
in public mode. The backend has no host port in Compose. Ollama and
Qdrant remain private inside the backend container. PostgreSQL has no published
host port; use `docker compose exec postgres` for local administration.
These networks reuse the existing data
volumes; changing networks does not initialize a new database.

On a fresh machine, let setup create `.env`; copying `.env.example` is optional.
Secrets live in `.secrets`, supplied to each consumer as read-only files, and
are excluded from Git, image builds and backend publish output. Setup migrates
legacy passwords out of `.env` while preserving their values. See
[secret ownership, empty templates, rotation and verification](docs/secrets.md).

| Root `.env` setting | Default / behavior |
| --- | --- |
| `POSTGRES_DB` | `docreader` |
| `POSTGRES_USER` | `docreader` |
| `SECRETS_DIR` | `./.secrets`; private host files mounted by Compose |
| `FRONTEND_PORT` | `3000` |
| `FRONTEND_HTTPS_PORT` | `3443` locally; public ingress uses 443 |
| `PUBLIC_HOST` | `localhost` locally; filled real domain for public deployment |
| `TLS_DIRECTORY` | `./.secrets/tls`; complete protected certificate lineage |
| `INITIAL_ADMIN_USERNAME` | `admin`, used only to bootstrap the first account |
| `FRONTEND_BACKEND_ADDRESS` | `app:8080`; the full-stack launcher enforces this value during startup |
| `FRONTEND_BIND_ADDRESS` | `127.0.0.1`; set the server's LAN IP or `0.0.0.0` to share HTTPS on the local network; see [LAN setup](docs/https.md#local-network-access) |
| `AUTH_REQUIRE_HTTPS` | Enforced as `true` by Compose |
| `OLLAMA_CONTEXT_LENGTH` | Default `4096` tokens for the model's live context window; a positive override is no longer silently capped at `4096` |
| `OLLAMA_THINK` | Optional `true`/`false` override. Empty uses `false` for Qwen3.5 (direct answer generation); other model families keep their own default. Thinking output is separate from answer text. |
| `OLLAMA_NUM_PARALLEL` | `4`; maximum simultaneous generations per worker for model architectures supporting parallel slots |
| `OLLAMA_WORKERS` | Empty: two independent workers for managed Qwen3.5, one for other models. Explicit override: `1`–`16`. Each worker loads a model copy. |
| `OLLAMA_MAX_QUEUE` | `64`; additional requests queued per worker while slots are occupied; further requests fail with the existing generation error |
| `OLLAMA_KEEP_ALIVE` | `-1m`; disable idle unloading of the model after a reply. Use `30m` for timed unloading or `0` to unload immediately |
| `OLLAMA_FLASH_ATTENTION` | `1`; enable Flash Attention to reduce context memory use on supported GPUs |

The backend requests all model layers on the GPU and an explicit context window
for both chat and standalone answers. Ollama owns the live K/V context cache and
can reuse cached prompt prefixes while its runner remains loaded. Keeping the
model loaded does not reserve a permanent GPU cache for every chat: other chats,
model switches, memory pressure, or a restart can replace it. Full GPU residency
requires enough free VRAM for model weights, context, and working memory. Reduce
`OLLAMA_CONTEXT_LENGTH` if necessary. History remains saved in PostgreSQL; the
backend supplies the latest completed messages with each chat prompt (default 12, configurable with `CHAT_HISTORY_MESSAGES`).

Separate chats/users can stream responses concurrently. The bundled Qwen3.5
runner does not support parallel slots, so the managed backend starts two
independent Ollama workers on private loopback ports and routes each generation
to the least-busy worker. Each has one generation slot and its own model copy.
Other model architectures use one worker with `OLLAMA_NUM_PARALLEL` slots.
Only sends within the
same chat are serialized to keep its history ordered. Document indexing and
retrieval capture a consistent prompt/source snapshot, then release their shared
lock before generation, so another document-backed chat can proceed. Parallel
generation shares model compute and needs more context-cache memory; individual
tokens can arrive more slowly. Set `OLLAMA_WORKERS=1` to conserve model memory
with Qwen3.5 (serial generation), reduce `OLLAMA_NUM_PARALLEL` for compatible
models, or lower the
context size if memory is tight. Requests beyond the active slots wait in the
bounded queue. A separately managed Ollama server must have these settings set
on that server; backend settings cannot reconfigure a remote process. See
[Ollama concurrent requests](https://docs.ollama.com/faq#how-does-ollama-handle-concurrent-requests).

On the chat page, the context slider selects 1,024–4,096 tokens in steps of
1,024 (initially 4,096). Its value overrides `OLLAMA_CONTEXT_LENGTH` for that
message only, for both general and document answers. It controls the total
context window, rather than just the answer length. Larger values require more
VRAM. Clients that omit `contextTokens` continue to use the backend default;
out-of-range values are rejected before a message is saved.

After changing these settings in `.env`, rerun `start.cmd` (or rerun
`setup-local.ps1` and restart the Visual Studio container). For a separately
managed Ollama server, set `OLLAMA_FLASH_ATTENTION=1` on that server and restart
it as well. Once a reply has completed, `docker compose exec app ollama ps`
shows model residency: `100% GPU` means the model is fully on the GPU, and
`UNTIL` reflects the keep-alive setting. See the
[Ollama memory and GPU documentation](https://docs.ollama.com/faq).

Edit `FRONTEND_PORT` or `FRONTEND_HTTPS_PORT` in `.env` if a local default is
occupied, then rerun the launcher. Backend host port **5080**
exists only in the loopback-bound Visual Studio debugging profile.

Both `.env` and `doc-reader/.env.container` are ignored by Git and contain paths
and settings after setup. Keep `.env` and the private secret files with an
existing database volume. Changing `postgres_password` does not change a password
already stored in PostgreSQL. Setup refuses to invent credentials for existing
storage. Follow the [rotation procedure](docs/secrets.md#rotation-and-revocation).

Compose uses project name `doc-reader` and these persistent volumes:

| Volume | Contents |
| --- | --- |
| `doc-reader_library` | Original library documents used for document prompts |
| `doc-reader_postgres-data` | Accounts, sessions, chats, and messages; external volume preserved when Compose removes the stack |
| `doc-reader_ollama-models` | Downloaded AI models |
| `doc-reader_qdrant-storage` | Document vectors |
| `doc-reader_auth-keys` | Authentication cookie encryption keys |

The backend reads the library again for each prompt with documents enabled.
Supported files are indexed for retrieval, and relevant excerpts are supplied
to the model with the prompt.

## Stop, restart, update, and inspect

Docker health checks monitor the frontend HTTP server, the backend API plus
Ollama and Qdrant, and an authenticated PostgreSQL query. The backend allows
30 minutes for initial model downloads. Check status with `docker compose ps`
or Docker Desktop. Health-check failures mark a container unhealthy; the
`unless-stopped` policy restarts exited containers, not containers that are
still running but unhealthy.

Run these commands from the repository root:

```powershell
# Stop and remove containers while keeping saved data.
docker compose down

# Start again, including setup and rebuilding changed code.
.\start.cmd

# Follow logs (Ctrl+C stops following logs, not the containers).
docker compose logs -f

# Inspect backend startup/model downloads only.
docker compose logs --tail 100 -f app
```

Compose retains up to three 10 MB stdout/stderr log segments per container
with Docker's `local` driver. Docker removes the oldest segments as they rotate.
Certbot's verbose file logs use a private 16 MiB temporary mount and expire
with the one-shot container. Read Certbot's terminal output when troubleshooting
an issuance or renewal. A legacy `certificate-logs` volume from an earlier
deployment can still hold prior logs and requires separate retention review.

Apply the policy by recreating containers during the next deployment. Inspect
the logging settings for a running service without dumping its environment.

```powershell
docker inspect --format '{{json .HostConfig.LogConfig}}' (docker compose ps -q app)
```

After pulling source updates with `git pull`, rerun `start.cmd`. The backend
applies pending database migrations on startup. To rebuild only the frontend
while the Compose backend is already running, double-click
**rebuild-frontend.cmd** or run:

```powershell
.\rebuild-frontend.cmd
```

This rebuilds and restarts only the frontend, waits for its health check, and
leaves the backend and database running. Refresh the browser after it completes.
Docker Desktop must be running. Errors keep the launcher window open.
An existing `FRONTEND_BACKEND_ADDRESS` override is respected; use
`host.docker.internal:5080` for a backend running through Visual Studio.

For manual startup after setup has completed:

```powershell
.\setup-local.ps1
docker compose up -d --build --wait --wait-timeout 1800
```

Unlike `start.ps1`, manual Compose commands respect any
`FRONTEND_BACKEND_ADDRESS` override in your shell or `.env`. Use `app:8080`
for the full Compose stack.

Database data lives in the external volume **doc-reader_postgres-data**, created
by `setup-local.ps1` on first launch. Container rebuilds, replacements, and
`docker compose down` reuse it. Even `docker compose down -v` leaves this
database volume intact. Existing installations reuse the same volume without
moving or resetting records. Keep the original `.env` settings and secret files.

**Other saved data:** `docker compose down -v` still deletes the Compose-managed
library, model, vector, and authentication-key volumes. Ordinary shutdown
requires no `-v`. Explicitly deleting the external database volume or resetting
Docker Desktop storage can still erase the database; volume persistence is not
a backup.

## Develop with Visual Studio and Vite

### Backend container debugging

In addition to Docker prerequisites, install Visual Studio with .NET 10 support,
the ASP.NET/web workload, and container development tools.

1. Stop the full Compose stack with `docker compose down` if it is running.
2. Prepare PostgreSQL and the container environment:

   ```powershell
   .\setup-local.ps1
   ```

3. Open `doc-reader.slnx` in Visual Studio, select **Container (Dockerfile)**,
   and start debugging. The plain **doc-reader** profile runs on the host and
   does not automatically provide Ollama or Qdrant.
4. Wait until the backend responds at http://localhost:5080/.

Setup alone starts only PostgreSQL. The container debugging profile joins the
`doc-reader_frontend`, `doc-reader_database` and `doc-reader_egress` networks, reads
`doc-reader/.env.container`, and starts
Ollama and Qdrant inside its backend container. Keep the Compose `app` service
stopped so only one backend operates on the development database.

To refresh the generated environment file without starting PostgreSQL:

```powershell
.\setup-local.ps1 -SkipDatabaseStart
```

Docker is still required to resolve the Compose configuration. This option does
not start containers or verify database login.

### Option A: frontend development server

Install Node.js 24 (matching the frontend Docker build), then open a second
PowerShell window in the repository root while the backend is running:

```powershell
Set-Location ds-client
npm ci
npm run dev
```

Open the address printed by Vite, usually http://localhost:5173. Vite forwards
`/backend` requests to the loopback Visual Studio backend at
`http://localhost:5080`; the Compose backend no longer publishes that port.
Use Nginx HTTPS for authenticated browser flows with Secure cookies; the plain
Vite server is a local development tool and is not a public deployment.
`VITE_API_BASE_URL` defaults to `/backend`. Stop the development server with Ctrl+C.

### Option B: frontend container with the Visual Studio backend

Start the Visual Studio backend first, then run from the repository root:

```powershell
$env:FRONTEND_BACKEND_ADDRESS = 'host.docker.internal:5080'
try {
    docker compose up -d --build --no-deps frontend
} finally {
    Remove-Item Env:FRONTEND_BACKEND_ADDRESS
}
```

Open https://localhost:3443 with a matching locally trusted certificate. `--no-deps`
avoids starting a second backend. Repeat these commands for frontend rebuilds
in this mode so the proxy continues to target Visual Studio.

The Visual Studio profile uses separate volumes named `doc-reader-ollama`,
`doc-reader-qdrant`, and `doc-reader-auth-keys`. Switching between debugging
and Compose may download models again and require signing in again; both modes
use the same PostgreSQL database prepared by setup and the same
`doc-reader_library` document volume.

To return to the full Compose stack, stop Visual Studio debugging and run
`start.cmd`.

## Troubleshooting startup

| Symptom | What to check |
| --- | --- |
| Docker CLI is missing | Install Docker Desktop, then reopen PowerShell. |
| Docker Server is unavailable or access is denied | Start Docker Desktop, wait for its Linux engine, and make sure the current user can access it; check `docker version`. |
| PowerShell says scripts are disabled | Run `start.cmd`; it sets execution policy for its own process only. |
| Port 5080 is already allocated | Stop Visual Studio container debugging or the other process/container using that port. |
| Frontend host port is occupied | Change `FRONTEND_PORT` in `.env` and rerun the launcher. |
| Docker cannot select a GPU device driver | Check NVIDIA driver and Docker GPU support, or follow the CPU-only configuration note below. |
| Backend remains unhealthy on the first launch | Follow `docker compose logs -f app`; check model downloads, network access, and Ollama/Qdrant errors. Rerun the launcher after resolving the cause. |
| Existing database login fails / configuration is missing | Restore the settings and secret files for that database volume; changing a file alone cannot reset its password. |
| Login fails after editing bootstrap credentials | Use the existing account credentials; bootstrap values do not update existing users. |
| General chat works but document questions fail | Copy supported, readable files into the library with `docker compose cp` (see step 5), enable the document toggle, and check backend logs. |
| Frontend returns 502 | Check backend health and proxy target: `app:8080` for Compose or `host.docker.internal:5080` for Visual Studio. |
| Inference fails with an out-of-memory error | Free GPU memory and inspect Ollama output in the backend logs. |


## Accounts and sign-in

Run `./setup-local.ps1` (or `./start.ps1`) after pulling the account-system update.
Setup prepares `INITIAL_ADMIN_USERNAME` in `.env` and a randomly generated
password in `.secrets/initial_admin_password`, preserving existing database
credentials. On the first backend start with an empty users table, these values
create the initial administrator. Read them locally to sign in at
`https://localhost:3443` locally, or the configured public HTTPS domain. Existing anonymous chats are
preserved and assigned to that initial administrator.

After signing in, administrators can open **Аккаунты** to create users or other
administrators. Usernames use 3–100 ASCII letters, digits, dots, underscores or
hyphens and are unique without regard to case. Passwords require 12–128
characters and are stored as salted password hashes. No self-registration
endpoint exists. Both roles can use AI and manage their own chats.
Administrators can use **История чатов** next to their own account in **Аккаунты**
to open a read-only popup with their chats, select a conversation,
and load older messages. Account administration does not grant access to another
account's conversations, including those of other administrators.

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
bootstrap secret files does not reset an existing account's password.

Cookie encryption keys persist in a Docker volume across restarts. For access
beyond local development, serve the app over HTTPS and set
`AUTH_REQUIRE_HTTPS=true` so the authentication cookie is always marked Secure.

Authentication routes:

- `GET /api/auth/csrf` returns `{ "token": "..." }` and sets an antiforgery cookie.
- `POST /api/auth/login` accepts `{ "username": "...", "password": "..." }` and sets an HTTP-only session cookie.
- `GET /api/auth/me` returns the signed-in account.
- `POST /api/auth/logout` revokes the session.
- `GET /api/users` lists accounts (admin only).
- `GET /api/users/{userId}/chats` lists the signed-in administrator's chats (admin only; 404 for another or unknown account).
- `GET /api/users/{userId}/chats/{chatId}/messages?limit=50&beforeMessageId=123` returns a chronological page of the signed-in administrator's messages (admin only; 404 for another account or a chat that does not belong to that account; limit is clamped to 1–100).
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

The message history sent to Ollama is limited by `CHAT_HISTORY_MESSAGES` (default 12). Message records include whether documents were used, source filenames, processing status, and a safe error message when generation fails. Model and storage settings are documented in [the configuration contract](doc-reader.Infrastructure/Configuration/ModelAndStorage.md).

## GPU acceleration

Both Compose (`gpus: all`) and the Visual Studio container profile (`--gpus all`)
request NVIDIA GPU access. Configure the host driver and Docker GPU support
before launching. On Linux hosts, this includes the NVIDIA Container Toolkit.
Ollama reports device detection and model offloading in the backend logs.

The application requests GPU offloading for both the answer and embedding
models. Available VRAM must accommodate the model and its working context;
inference can fail if memory is insufficient.

For a CPU-only machine, use `./start.ps1 -Cpu`. The optional
`deploy/compose.cpu.yaml` overlay disables GPU access and sets `OLLAMA_GPU_LAYERS=0`.
If debugging in Visual Studio, remove
`--gpus all` from `containerRunArguments` in
`doc-reader/Properties/launchSettings.json`. Docker can otherwise reject container
creation before Ollama has a chance to fall back to CPU. CPU inference can be
substantially slower; verify it by sending a chat message after startup.
