# DO-12 operations kit

The operations kit contains the deployment configuration, operator templates,
Nginx configuration, EF migration sources, and installation instructions. The
matching DO-10 release bundle supplies the backend and frontend images. Keep
the kit and release bundle together for each handoff.

## Assemble the kit

From the repository, use PowerShell 7.3 or later and select the same commit
used for the [release bundle](release-build.md).

```powershell
./scripts/build-ops-kit.ps1 -Ref HEAD -IncludeSource -OutputArchive .tools/doc-reader-operations.zip
Get-FileHash .tools/doc-reader-operations.zip -Algorithm SHA256
```

The packager exports an explicit list of tracked deployment files and the EF
migrations from that commit. It adds this guide from the packager checkout
and records its SHA-256 in `kit.json`. The file also identifies the source
commit, the expected image bundle version, and the migration count. Transfer
the archive and its checksum through the release channel. Model snapshots,
runtime secrets, database backups, and document originals are provisioned
on the installation host.

For a Section 16 handoff, use `-IncludeSource` to include the matching frontend
and backend source ZIP. Verify its SHA-256 from `kit.json` after extraction.
Extract that ZIP separately to follow the build instructions or read source
references. The kit uses the same revision for the migration files and source.

Run the [isolated installation and recovery drill](operations-drill.md)
against the candidate kit and release bundle. Record the evidence using the
[release handoff review](handoff-review.md). Build the handoff ZIP at a new
path with `-IncludeSource -VerificationReportPath <protocol.md>
-ComponentInventoryPath <inventory.csv>` and send the final SHA-256 alongside
it. The protocol records the candidate kit checksum. The final archive also
contains the protocol and component inventory, with their checksums in
`kit.json`.

After verifying and loading both matching images, scan the final artifacts
using credential file paths supplied by the release operator. For example,
from the checkout:

```powershell
./scripts/check-handoff-secrets.ps1 -Kit $handoffZip `
    -CredentialFile @($databasePasswordFile, $adminPasswordFile) -ReleaseDirectory $releaseDir
```

Record which inputs were checked. The scan covers file paths, decoded ZIP
entry content, supplied credential values and common patterns, including the
nested source archive and loaded image configurations when present. Review
image layers and binary assets separately if they are in scope.

## Install the packaged release

Use a fresh Docker engine for an isolated drill. The Compose deployment has
fixed volume and network names that can be reused by different project names
on the same engine. The packaged images target Linux `amd64`. Use Docker
Compose 2.30 or later for the overlays in this kit.

1. Verify the ZIP checksum and extract it. From the extracted kit directory,
   set `$releaseDir` to the absolute path of the matching DO-10 bundle. Check
   the revision and version before loading the images.

   ```powershell
   $kit = Get-Content -Raw kit.json | ConvertFrom-Json
   $release = Get-Content -Raw (Join-Path $releaseDir 'release.json') | ConvertFrom-Json
   if ($kit.sourceRevision -cne $release.revision -or $kit.expectedImageBundleVersion -cne $release.version) {
       throw 'The kit and release bundle come from different revisions'
   }
   $releaseOverlay = Join-Path $releaseDir 'compose.release.yaml'
   ```

   Load both archives and verify the image IDs as described in
   [Verify the bundle](release-build.md#verify-the-bundle). Return to the kit
   directory before running the remaining commands.
2. On a fresh local install, run `pwsh -NoProfile -File setup-local.ps1
   -SkipDatabaseStart` to generate `.env` and the private PostgreSQL,
   connection string, and bootstrap admin files. Set `API_FIXTURES_ENABLED=false`
   in `.env` for real API checks. Set up the certificate and its hostname
   using the [local HTTPS procedure](https.md#local-windows-setup). For a
   server, provision the secret files with the documented ownership and
   follow the [public HTTPS procedure](https.md#first-public-deployment).
   Use those guides for certificate provisioning, then use the packaged
   Compose commands below for startup. Source-build commands require the
   full source checkout.
   [Secret file contract](secrets.md)
3. Choose an overlay set using the table below. For a fresh local GPU install,
   use the following commands after credentials and certificates are ready.
   Keep the release overlay last so it selects the imported images.

   ```powershell
   docker volume create doc-reader_postgres-data
   $compose = @('--env-file', '.env', '-f', 'compose.yaml', '-f', $releaseOverlay)
   docker compose @compose config --quiet
   docker compose @compose up --detach --no-build --wait --wait-timeout 1800
   docker compose @compose ps
   docker compose @compose exec -T app curl --fail --silent --show-error http://127.0.0.1:8080/health/ready
   ```

4. Open the configured HTTPS address and sign in with the provisioned admin.
   The default local address is `https://localhost:3443`. Check that Nginx serves
   the frontend, the backend readiness probe succeeds, and the app records
   the expected migrations. For a restored database use its existing account
   credentials. [Backend health checks](../doc-reader/README.md)

   ```powershell
   $sql = 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";'
   $psql = 'PGPASSWORD="$(cat /run/secrets/postgres_password)" exec psql -h postgres -X -w -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -At'
   $sql | docker compose @compose exec -T postgres sh -c $psql
   ```

   Compare the IDs with the migration filenames in the kit and the count in
   `kit.json` on a fresh install.

| Deployment | Files after `compose.yaml`, in order |
| --- | --- |
| Local bundled Ollama and Qdrant | Release overlay |
| Local CPU test | `deploy/compose.cpu.yaml`, release overlay |
| Server with separate vLLM and Qdrant | `deploy/compose.vllm.yaml`, any applicable overlays below, release overlay |
| Server with TEI embeddings | Add `deploy/compose.embedding.yaml` after the vLLM overlay |
| Public HTTPS | Add `deploy/compose.public.yaml` before the release overlay |
| Read-only NAS library | Add `deploy/compose.nas.yaml` after overlays that modify the app's document mount, then use the release overlay |

For GPU deployment, verify the host driver and GPU access in Docker. The
bundled local profile uses Ollama with the generation and embedding models
from `.env`. The two-RTX-3090 target uses the pinned vLLM image and model
snapshot in `deploy/model.lock.json`. Follow the preflight and snapshot
verification in the [vLLM deployment guide](../deploy/VllmDeployment.md).
Document workflows with vLLM also require a compatible embedding transport
and an indexed collection. The [TEI deployment guide](../deploy/EmbeddingDeployment.md)
describes the optional embedding overlay, model pin, and separate collection.
Check NAS mount and path requirements in the [NAS guide](nas.md).

To update a model, record the current model revisions and library recovery
point before changing the selected profile. Install and verify the approved
replacement using the matching model guide above. For a new embedding model,
index into a separate compatible collection and test retrieval and access
before changing the active collection. Preserve the previous model and
collection until the [rollout checks](release-rollout.md) pass.

## Network and database

```mermaid
flowchart LR
    Client[Browser] -->|HTTPS| Nginx[Nginx frontend]
    Nginx -->|Private frontend network| App[Backend]
    App -->|Private database network| PG[(PostgreSQL)]
    App -->|Bundled loopback| Local[Ollama and Qdrant]
    App -->|Server shared loopback| VLLM[vLLM]
    App -->|Server vector network| Qdrant[(Qdrant)]
    App -->|Optional private embedding network| TEI[Embedding gateway and TEI]
    Library[Document volume or read-only NAS] --> App
```

The bundled and server paths in the diagram are alternatives. Public ingress
publishes Nginx only. The debug overlay is intended for loopback diagnostics.
PostgreSQL stores accounts, authorization, chat history, agent versions,
document registrations and fragments, processing jobs, and settings. The
document library stores the original bytes and Qdrant stores derived vectors.

```mermaid
erDiagram
    USERS ||--o{ CHATS : owns
    CHATS ||--o{ CHAT_MESSAGES : contains
    AGENTS ||--o{ AGENT_VERSIONS : versions
    AGENT_VERSIONS o|--o{ CHATS : pins
    USERS ||--o{ DOCUMENTS : owns
    DOCUMENTS ||--o{ DOCUMENT_FRAGMENTS : contains
    DOCUMENTS ||--o{ DOCUMENT_KNOWLEDGE_SOURCES : joins
    KNOWLEDGE_SOURCES ||--o{ DOCUMENT_KNOWLEDGE_SOURCES : joins
    DOCUMENTS ||--o{ PROCESSING_JOBS : queues
```

The diagram shows the primary data relationships. The authoritative schema
and access constraints are in the migration sources and EF snapshot in
`doc-reader.Infrastructure/Persistence/Migrations`. Backend startup applies
forward migrations before opening HTTP. Review applied IDs in
`public."__EFMigrationsHistory"`. The source checkout can also generate an
idempotent SQL script using the [EF migration instructions](../doc-reader.Infrastructure/Persistence/README.md).
Follow the [rollout and rollback runbook](release-rollout.md) for existing data.

## Release inventory and license review

Record the kit SHA-256 and the `release.json` revision, image config and
manifest digests, platform, and builder version in the handoff. Record the
actual image IDs from the selected Compose profiles, the Ubuntu snapshot
from the backend Dockerfile, the matching NuGet and npm lockfiles, and the
PostgreSQL major version. The kit includes the matching Dockerfiles and
dependency lockfiles for inventory and review. Build from the full source
checkout. `deploy/model.lock.json` and
`deploy/embedding-model.lock.json` capture the pinned server model and runtime
revisions. For bundled Ollama, record the actual local model manifest hashes
and license blobs. Tags such as `latest` can resolve to different weights.

| Component | License evidence and handoff check |
| --- | --- |
| Pinned Qwen server model | Apache-2.0. The kit carries the upstream license copy. Verify it against `deploy/model.lock.json` and retain applicable notices. [Pinned model and license](../deploy/VllmDeployment.md) |
| Pinned Qwen embedding model | Apache-2.0 declaration in the pinned model card. Keep that evidence and the applicable notices with the approved snapshot. [Embedding model license evidence](../deploy/EmbeddingDeployment.md) |
| Bundled Ollama model defaults | Upstream Qwen3.5-4B and the Nomic Ollama model publish Apache-2.0 terms. Check the exact model manifests and license blobs on the installation host before approval. [Qwen upstream model card](https://huggingface.co/Qwen/Qwen3.5-4B) [Nomic Ollama model license](https://ollama.com/library/nomic-embed-text%3Alatest) |
| Primary service code | Review the upstream notices for [PostgreSQL](https://www.postgresql.org/about/licence/), [Qdrant](https://github.com/qdrant/qdrant/blob/v1.19.1/LICENSE), [Ollama](https://github.com/ollama/ollama/blob/main/LICENSE), [Nginx](https://github.com/nginx/nginx/blob/master/LICENSE), and [ASP.NET Core](https://github.com/dotnet/aspnetcore/blob/main/LICENSE.txt). Server profiles also include [vLLM](https://github.com/vllm-project/vllm/blob/main/LICENSE) and optionally [TEI](https://github.com/huggingface/text-embeddings-inference/blob/main/LICENSE). |
| Runtime images and dependencies | Inventory the selected images and their shipped package licenses and notices. Review CUDA libraries copied into the backend against the matching NVIDIA redistribution terms. [NVIDIA CUDA license](https://docs.nvidia.com/cuda/eula/) |
| Doc Reader code | Confirm the project owner's distribution terms for the intended recipients. The repository inventory has no project-wide license file. |

For Apache-2.0 redistribution, include the license, retain applicable
notices, and identify modified files as required by the license. Record the
reviewer, approved artifact digests, intended use, distribution scope, and
outstanding restrictions before operational handoff. The model declarations
above cover the cited models. The full software and image inventory still
requires release-owner approval. [Apache licensing guidance](https://apache.org/foundation/license-faq.html)

## Operate the document library

See the [customer administration guide](customer-administration.md) for the
settings customers can edit and the approvals required before adding files.

1. Put approved originals in the configured library, preserving the registered
   relative paths during updates and recovery. The application reads NAS
   through the read-only mount. Use the storage administrator's process for
   changing or removing NAS originals. [NAS deployment](nas.md)
2. Register files through the admin document catalog. Assign the users,
   groups, and sources explicitly. Use a test account with access and one
   without access to check downloads. A source assignment and an admin role
   do not by themselves grant access to a document. [Document storage and access](../doc-reader.Infrastructure/Documents/README.md)
3. Submit a refresh when bytes or extraction settings change. Verify the job
   completes and the current revision is searchable. Database registrations
   and ACLs persist separately from the original files and Qdrant vectors.
   [BE-02 document and job operations](../doc-reader/OpenApi/Api.md)

## Back up, recover, and roll back

- Use the [PostgreSQL backup runbook](postgres-backup.md) for encrypted copies
  and readability checks. Record the matching library recovery point, Qdrant
  collection, and embedding model revision. Keep the original-file backup in
  the storage administrator's approved backup location.
- Restore into a new PostgreSQL database of the supported major version using
  the documented restore procedure. Reattach the matching library with the
  same relative paths and bytes. Use the approved Qdrant recovery point, or
  refresh the registered documents with the same embedding model into an
  empty compatible collection. Verify download hashes, permissions, and search
  before reopening access. The target NAS backup policy and Qdrant recovery
  procedure still require acceptance under DO-09.
- Use the [rollout and rollback runbook](release-rollout.md) to select the
  previous images, assess schema compatibility, and restore a verified
  pre-update archive when needed.

Record the kit checksum, release digest pair, exact overlay order, migration
IDs, health and functional checks, backup and restore results, and known
limitations in the installation protocol. Keep passwords, identity keys,
database dumps, and customer originals out of the handoff archive.

### Isolated Compose drill on a shared engine

Use the [isolated drill runbook](operations-drill.md) for fresh installation,
backup, and restore with separate projects and synthetic data.
