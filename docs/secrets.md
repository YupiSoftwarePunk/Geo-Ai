# Secrets and configuration

The current integration baseline is PostgreSQL, a host/volume document library,
and unauthenticated Ollama/Qdrant bound to backend loopback. No BE-02 document
or specification file is checked in. This change covers deployment configuration;
it does not introduce a NAS client or an authenticated inference API contract.

## Ownership and storage

Owners below are operational roles. Assign a named person and a backup for each
role in the deployment inventory before release. Store production source values
in the organization's secret manager, with access audit and separate environments.
Inject them as files at deployment time; never pass them as image build arguments.

| Secret | Owner | Authoritative storage / delivery | Consumer and minimum access |
| --- | --- | --- | --- |
| PostgreSQL password | Database operator | Secret manager; local `.secrets/postgres_password` | PostgreSQL only, read-only secret mount |
| Backend database connection string | Database operator + service operator | Derived from database settings and password; `.secrets/chat_database` | Backend only via `ConnectionStrings__ChatDatabase_FILE`; migrations use the same setting |
| Initial administrator password | Application operator | Secret manager; `.secrets/initial_admin_password` | Backend only via `INITIAL_ADMIN_PASSWORD_FILE`, bootstrap on an empty users table |
| NAS service credential | Storage administrator | Host secret store or root-owned credential file outside the repository | Host mount service only; read-only library share permissions; never sent to frontend or backend |
| Inference token / client key | Inference operator | Secret manager, scoped per environment and endpoint | Current local inference requires no token. Do not provision an unused token. Remote authenticated inference requires its BE-02 adapter/proxy contract before enablement |
| TLS private key / PFX and passphrase | PKI administrator | Certificate manager; protected PFX and passphrase files | TLS terminator only; optional backend Kestrel integration below |
| Cookie encryption keys | Application operator | Persistent `auth-keys` volume and encrypted, restricted backups | Backend UID only; do not export to source control or build artifacts |

The current database role also applies EF migrations and is the bootstrap
PostgreSQL administrator. This card retains that existing contract. Production
provisioning should separate migration and runtime roles with grants appropriate
to their consumers; host file protection does not reduce database privileges.

## Local initialization and templates

Run `./setup-local.ps1` (or the normal `start.cmd`). It creates missing `.env`
settings from `.env.example`, generates random credentials on a fresh install,
and prepares three private files. Existing legacy `.env` credentials are resolved
using Compose's dotenv rules, written into private files, then removed from `.env`.
Existing secret files take precedence over legacy values. Back up credentials in
the secret manager first. Existing database storage without its credential is
refused; setup never resets the database or guesses a replacement password.

`./setup-local.ps1 -SkipDatabaseStart` prepares files without changing containers.
The generated `.env.container` contains paths and public settings only. Visual
Studio mounts the two backend secret files read-only from the default `.secrets`
directory. Use Compose for a custom `SECRETS_DIR`, which must be outside the
repository so it cannot enter either build context. Keep external deployment
certificates and NAS credential files outside both build contexts as well.

All files in `config/secrets/*.example` are deliberately **empty**. For manual
provisioning, create a private `.secrets` directory, copy the needed templates
there without the `.example` suffix, then fill them in a local secure editor:

| Template | Local content |
| --- | --- |
| `postgres_password.example` | Database password on one line |
| `chat_database.example` | Npgsql connection string, including password; setup derives this file safely, including quoting special characters |
| `initial_admin_password.example` | Initial account password, 12–128 characters |
| `nas_credentials.example` | Host CIFS credential file: lines named `username=`, `password=`, and optional `domain=`, locally filled |
| `inference_token.example` | Provider token, only after an authenticated adapter or proxy has been configured |
| `tls_password.example` | PFX passphrase |

On Windows, `scripts/private-files.ps1` restricts each local credential file to
the current user and SYSTEM, removing inherited and other explicit grants. On
Unix hosts use directory mode `0700` and file mode `0600`; for a production
container bind mount give the service UID read access (for example owner UID
1654, mode `0400`). Apply permissions **before** filling manual templates.
Do not run setup against a shared directory: it restricts that directory's ACL.

Compose file secrets are read-only bind mounts, not an encrypted secret vault.
Local Compose does not implement `uid`, `gid`, or `mode` for file-backed secrets;
host permissions and Docker Desktop's file sharing determine access. The backend
runs as its existing non-root UID. PostgreSQL receives only its password, the
backend only its connection string and bootstrap password, and the frontend no
secrets. Docker/host administrators can read mounted files. The existing backend
also runs local inference subprocesses under the same UID; it is one trust boundary.

Secret `_FILE` settings override corresponding direct configuration values at
startup. A configured missing, unreadable, or empty file fails startup without
printing its contents. Files are read once; replace the file and **recreate**
the consumer container (a simple restart may retain an old bind-mounted inode).
Direct environment configuration remains supported for host development, but
mounted files are the default and avoid secrets in container configuration.

For NAS, mount the share on the host using its protected credential file, then
set `NAS_LIBRARY_PATH` to that mounted directory and include
`deploy/compose.nas.yaml`. The backend gets read-only documents; it does not get
the share password. On Windows use a supported Docker Desktop shared local path
or a host-managed synchronization/mount mechanism. Do not put NAS passwords in
volume options, command arguments, URLs, or Compose files.

User-facing TLS now terminates at Nginx using the protected certificate directory
described in [the HTTPS runbook](https.md). The older `deploy/compose.tls.yaml`
can additionally enable private Kestrel TLS with `TLS_PFX_FILE` and
`TLS_PASSWORD_FILE`; it publishes no backend ports and is not the browser ingress.
Kestrel loads its PFX password through
`Kestrel__Certificates__Default__Password_FILE`. Verify certificate hostname,
chain and expiration from the client network. Certificate and key values never
enter the frontend image.

## Rotation and revocation

Record the owner, credential ID/version (never the value), consumers, rotation
time, verification, and revocation time in the deployment inventory. Take a
restricted backup and prepare rollback before changing a live dependency.

**PostgreSQL:** changing a file does not change an existing database password.

1. Schedule a brief maintenance window and stop backend consumers. Retain the
   old credential in the vault for rollback. Choose the new value in the vault.
2. Open `docker compose exec postgres psql -U <configured-user> -d <configured-db>`.
   In psql use `\password <configured-user>` and supply the new password at its
   hidden prompts. This avoids plaintext values in shell history and SQL logs.
   Do not issue a literal `ALTER ROLE ... PASSWORD 'value'` in an operational log.
3. Securely replace `postgres_password` with that same value, then run
   `./setup-local.ps1 -SkipDatabaseStart` to regenerate `chat_database`.
4. Run `docker compose up -d --force-recreate postgres app` (include any enabled
   deployment overlays). Do not delete volumes. Check authenticated TCP login,
   backend readiness, and an existing account login. Confirm a **fresh** database
   connection with the old password is rejected; existing sessions are not
   revoked by a password change, so terminate affected sessions on compromise.

   Use `-h postgres` for password checks inside the database container. The
   image's loopback rules can use trust authentication; `-h 127.0.0.1` or a local
   socket can succeed even with a wrong password. The Compose health check and
   setup use the service network address to exercise password authentication.
5. On failure, reset the role through the same hidden prompt to the old value,
   restore both old files, and recreate consumers. On success revoke/delete the
   old vault version and protected temporary copies according to retention policy.

**Bootstrap administrator:** replacing its file does not change an existing
account. Reset/revoke the actual account through the account administration flow
and invalidate its sessions. Rotate/remove the bootstrap secret according to
policy; the default stack still requires a non-empty mounted file at startup.

**NAS:** issue a new read-only service credential, replace the host credential
file, remount/reconnect, and read a known document. Revoke the old NAS identity or
password and confirm an old-credential connection fails. Neither source nor the
backend image changes.

**Remote inference:** after its integration contract exists, provision a new
scoped token in the consuming adapter/proxy, recreate it, verify an inference
request, then revoke the old token at the provider and confirm rejection. No
browser token is permitted. For the current loopback model there is no token
to rotate; enforce loopback binding and no published inference ports.

**TLS:** issue a renewed certificate/key, replace PFX and passphrase files,
recreate the terminator, and verify a new connection serves the new fingerprint
and valid chain. Revoke the old certificate through PKI when compromised; remove
old private keys from active storage and inventory backups for follow-up.

**Cookie keys:** keep the persistent key ring restricted. For compromise,
stop all backend instances, revoke sessions and replace the key ring through the
application operator's recovery procedure; expect all cookies to be invalidated.

## Release verification

Never echo secret values or run dotenv/config dumps in CI. Mask secret-manager
outputs, disable shell tracing, and keep diagnostic logs and build artifacts
restricted. The Vite build allows only the public `VITE_API_BASE_URL`; it rejects
other `VITE_*` inputs and URLs with embedded credentials or query parameters.
Git and both Docker contexts exclude dotenv variants, private directories and
key files. Backend publish excludes private configuration and certificate files.

After setup, build normally with logs saved privately, then run:

```powershell
./scripts/check-secret-exposure.ps1 -IncludeHistory -RequireFrontend -BuildLog <private-build-log-path>
```

This scans files eligible for Git, reachable textual history, the frontend output,
and supplied logs for actual locally supplied secrets (including URL/base64
forms) and selected credential patterns. It prints labels only on failure.
It cannot prove arbitrary unknown strings are not credentials, inspect remote
CI logs, or audit inaccessible/unreachable Git objects. Use the organization's
secret scanner on the complete repository and release artifacts as well.

For acceptance, use a **disposable** database and two random test passwords:
start from the empty templates after local filling, verify readiness, change
the database role and mounted file, recreate the backend, confirm readiness and
new-password login, and confirm old-password login fails. Scan captured build
and runtime logs and frontend assets against **both** test values before
destroying only that disposable deployment. Record the results in the release
evidence; never rotate a live credential just to exercise this check.

The repeatable local check is `./scripts/verify-secret-deployment.ps1` after
`docker compose build`. It fills copies of the empty templates, starts a
uniquely named PostgreSQL/backend deployment, checks password enforcement before
rotation, rotates the test role and files, verifies the old credential is
rejected, and scans both test values against runtime logs and container metadata.
It removes only its own containers, database volume, and temporary credential
files. Private logs remain under ignored `.tools/` for inspection. It disables
local inference during this check; model generation is outside this card.
