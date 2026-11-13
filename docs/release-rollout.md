# DO-10 release update and rollback

Use this procedure for app and frontend releases on an existing Compose stack.
Keep the PostgreSQL engine major version and document storage layout fixed. A
database engine upgrade or a library migration needs its own tested procedure.
Keep the current and candidate image bundles, source revisions, Compose files,
and deployment settings available throughout the change window. [Release build](release-build.md)

## Prepare and stop writes

1. Verify both bundles and their imported image IDs using the release build
   instructions. Record the current PostgreSQL migration IDs from
   `public."__EFMigrationsHistory"`. Compare the current and candidate migration
   sources. Review `Up` and `Down`, including dropped or rewritten data and any
   operations that run outside transactions. Record whether the old app has
   been tested against the candidate schema.
2. Compare the deployed and candidate Compose configurations. Keep the existing
   project name, database and application volume names, NAS mount and relative
   paths, Qdrant storage and collection, and cookie key ring. Check compatibility
   with any separately managed model services. For an isolated drill, use a
   separate Docker host or engine. The base stack uses fixed names for its
   PostgreSQL volume, library volume, and several networks, so a different
   Compose project name alone can still point at live resources.
3. Capture the baseline from the application checks below. Put ingress in
   maintenance mode, block direct API traffic, and drain active requests and
   document processing. Stop the frontend and app in that order, including any
   other app instances or workers that write to the database. Keep PostgreSQL
   running for the backup. Pause changes to document originals during the
   backup and record the matching library recovery point. Use the approved
   Qdrant recovery point or record the collection and embedding settings needed
   to rebuild the index from those originals.

   The examples use Bash. Set the project, interpolation file, and release
   override paths to the approved absolute paths. Run from the deployment
   checkout. Include all active environment overlays, in their deployed order,
   before the release override. If the candidate changes an overlay, prepare a
   separate Compose command for it and keep the previous file set for rollback.

   ```bash
   set -euo pipefail
   common=(--project-name "$PROJECT" --env-file "$DEPLOY_ENV" -f compose.yaml)
   current() { docker compose "${common[@]}" -f "$CURRENT_RELEASE_OVERLAY" "$@"; }
   candidate() { docker compose "${common[@]}" -f "$CANDIDATE_RELEASE_OVERLAY" "$@"; }

   current config --quiet
   candidate config --quiet
   candidate config --images
   current stop --timeout 60 frontend
   current stop --timeout 60 app
   ```

4. With writers stopped, take a fresh encrypted PostgreSQL backup. From the
   recovery host, verify authenticated decryption and readability of the
   stored copy. Record the archive name, checksum, verification result, and
   associated library recovery point. For a risky migration, rehearse restoring
   that archive into an empty isolated database before applying the change.
   Keep ingress closed if the required backup or recovery point fails
   verification. [PostgreSQL backup and readability procedure](postgres-backup.md)

## Start and verify the candidate

The app runs EF Core `MigrateAsync` before opening HTTP. Start one app instance
with the migration-capable database role. PostgreSQL and other existing
dependencies must already be running. Compose `--no-deps` leaves those services
in place. Check app startup logs and compare `__EFMigrationsHistory` with the
expected IDs before starting the frontend. [Compose up options](https://docs.docker.com/reference/cli/docker/compose/up/)

```bash
candidate up --detach --no-deps --no-build --pull never --wait --wait-timeout 1800 app
candidate exec -T app curl --fail --silent --show-error http://127.0.0.1:8080/health/live
candidate exec -T app curl --fail --silent --show-error http://127.0.0.1:8080/health/ready
candidate logs --tail 100 app
candidate up --detach --no-deps --no-build --pull never --wait --wait-timeout 120 frontend
candidate ps
```

With ingress still limited to testers, confirm HTTPS on the normal ingress
path. Use real backend routes with `API_FIXTURES_ENABLED=false` on the test
contour. Run the same checks on the previous release before the update, on the
candidate, and again after rollback. Keep credentials and response bodies with
user data out of the evidence log. [Backend HTTP contract](../doc-reader/OpenApi/Api.md)

| Check | Evidence to compare |
| --- | --- |
| Dialog history | As the owner, read `/api/chats/{id}/messages` and an existing agent conversation via `/api/agent-chats/{id}/messages`. Compare IDs, order, and content with the baseline. |
| Settings and agent configuration | As an administrator, read `/api/admin/settings` and the existing agent configuration. Compare saved values and the agent version pinned to the baseline conversation. |
| Documents and access | Read and download an existing document as an authorized user. Compare its ID, metadata, and download SHA-256. Request that document as a user without access and confirm the expected denial. |
| Search | Send a known query with document grounding enabled. Verify the expected document citation for the allowed user and verify that the restricted user receives no citation to that document. |

Open ingress only after readiness and the application checks pass. If a check
fails, keep ingress in maintenance mode and follow the rollback decision below.

## Roll back

Stop the candidate frontend and app before switching images or database
connections. Record the applied migration IDs and keep a copy of the failed
state if needed for diagnosis or reconciliation.

- If the schema is unchanged, or the previous app passed compatibility checks
  on the resulting schema, start the previous app and frontend with the
  `current` Compose command and the same health and data checks. Switching
  images leaves the applied migrations in PostgreSQL.
- If compatibility is unknown or the schema is incompatible, restore the
  verified pre-update archive into a fresh empty PostgreSQL database of the
  original major version. Provision the previous deployment's database roles
  and grants, restore the matching library/index state when needed, and point
  the previous app at that recovered database through its mounted connection
  secret. Keep the failed database available for reconciliation. A pre-update
  restore can discard writes accepted after that backup. Keep ingress closed
  until the operator has accounted for those writes and repeated the checks.
- An EF `Down` migration may drop data or fail to reverse a transformation.
  For example, `AgentSamplingContext.Down` drops `agent_sampling_contexts`,
  including any sampling context saved since the update.
  Use a down migration only when its SQL and data effects were reviewed and
  exercised on a disposable copy, with a verified backup available. Leave EF
  migration history under migration control. [EF Core migration rollback](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)

For a database restore, run the following on a recovery host with a private
route to the target. Set up the libpq service `doc-reader-recovery` with the
recovery server, its dedicated empty database, and the deployment owner role.
Use the recovery host's protected PostgreSQL credential store. Verify the
server and database identity before starting. The example restores database
objects as that owner and expects any additional database grants to be
provisioned separately. [PostgreSQL pg_restore](https://www.postgresql.org/docs/18/app-pgrestore.html)

```bash
set -euo pipefail
psql -X -w --dbname='service=doc-reader-recovery' -v ON_ERROR_STOP=1 \
  -c 'SELECT current_database(), current_user, inet_server_addr(), inet_server_port()'
# Confirm the expected recovery server, database, and role before proceeding.
age --decrypt --identity "$BACKUP_IDENTITY_FILE" "$ARCHIVE" |
  pg_restore --dbname='service=doc-reader-recovery' --no-password --single-transaction \
    --exit-on-error --no-owner --no-privileges
```

Require a successful pipeline before starting the previous release. Verify
the restored migration IDs match the baseline. Repeat readiness and the
application checks while ingress is still limited to testers. If recovery
changes the active database, update the backup job to use that database and
verify its first stored copy.

## Record the isolated drill

Record the test environment and UTC times, both Git revisions and image IDs,
the verified backup and library recovery point, migration IDs before and after
each phase, and the outcome of each application check. Record the rollback
method, any writes that required reconciliation, and failures or skipped
checks. Confirm that the candidate applies at least one migration when testing
the migration recovery path. Retain the report with the release evidence.

### Local verification on 2026-11-13

The previous backend was built from `9d1266517c03b907d9200f15c3f86d3d523b7129`
and the candidate backend from `e1d0a736e396f0d4eba24acd5c33885ae29d5f8c`.
The drill ran on an isolated Docker network with a disposable PostgreSQL 18
container and a local library containing one synthetic document. The candidate
ran from its built image. The previous binaries were mounted into the same
runtime image for the baseline and rollback.

| Phase | Result |
| --- | --- |
| Before update | The previous backend passed HTTP liveness and authenticated checks of stored history, settings, document metadata, the original file SHA-256, and allowed and denied access. |
| Backup gate | The `age`-encrypted custom archive decrypted and passed `pg_restore` readability. A restore into an empty database matched the baseline data and migration IDs before the candidate started. Archive SHA-256 was `1bd9537505e99248a1c8d98252c00669d330648cfc9a2ea8394c0c6ceab05b2c`. |
| Update | Candidate startup applied `20261112133932_AgentSamplingContext`. The same HTTP and data checks passed against the upgraded database. |
| Rollback | The encrypted archive restored to another empty database at `20261112085150_AgentDocumentGrounding`. The previous backend passed the same HTTP checks against it. The upgraded database kept its candidate migration until test cleanup. |

The PostgreSQL migration acceptance suite also preserved 38 domain tables
across upgrade, repeated migration SQL, container restart, and container
recreation. Both Docker archives built and loaded with matching manifest
digests. The frontend also passed its private health check, served HTML over
loopback HTTPS, and reproduced its digests on an uncached rebuild. The image
builds used the candidate files from the working tree over a Git archive. The
committed-revision release command, full Compose ingress, and model-backed
search remain outside the recorded drill.
