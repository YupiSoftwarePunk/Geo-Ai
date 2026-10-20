# doc-reader

## Run with Docker Compose

Install and start Docker Desktop, then run the setup script from PowerShell:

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
docker compose -p doc-reader up --build
```

The API is available at `http://localhost:5080`, and PostgreSQL is available to local tools at `localhost:15432` by default (`POSTGRES_PORT` in `.env`). The app receives the database connection string through `ConnectionStrings__ChatDatabase` (host `postgres` on the Compose network). Database data persists when containers are recreated; `docker compose down -v` removes the database volume.

The app applies pending Entity Framework migrations during startup. Chat data is stored in PostgreSQL; document vectors remain in Qdrant. When running the app outside Compose, configure `ConnectionStrings__ChatDatabase` to point to a reachable PostgreSQL database before starting it.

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

## Chat API

- `POST /api/chats` with `{ "title": "Optional title" }` creates a chat.
- `GET /api/chats` lists chats, newest activity first.
- `GET /api/chats/{chatId}` returns chat metadata.
- `GET /api/chats/{chatId}/messages?limit=50&beforeMessageId=123` returns a chronological page of messages.
- `POST /api/chats/{chatId}/messages` with `{ "prompt": "...", "useDocuments": true }` stores the user message, generates a response using recent chat history, and stores the assistant response. Set `useDocuments` to `false` for a general model answer.
- `DELETE /api/chats/{chatId}` deletes the chat and its messages.

For example, create a chat and send a message:

```sh
curl -X POST http://localhost:5080/api/chats -H "Content-Type: application/json" -d '{"title":"Project notes"}'
curl -X POST http://localhost:5080/api/chats/<chat-id>/messages -H "Content-Type: application/json" -d '{"prompt":"Summarize the key points","useDocuments":true}'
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
