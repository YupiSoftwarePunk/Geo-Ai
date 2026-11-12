# DO-09 PostgreSQL backups

The scheduled job takes a consistent PostgreSQL dump of the Doc Reader database.
It includes dialogs, users and application permissions, agent configurations and
versions, document metadata, application settings, and EF migration history.
The job uses the PostgreSQL client's custom archive format and the credentials
already mounted in the source `postgres` service. [PostgreSQL 18 pg_dump](https://www.postgresql.org/docs/18/app-pgdump.html)

Provision PostgreSQL roles and deployment secrets separately using the target
environment's secret store. Keep the deployed revision and non-secret Compose
settings in the deployment inventory. For an isolated drill, issue fresh
credentials and a fresh cookie key ring, then sign in again to verify restored
accounts. See [secrets and configuration](secrets.md).

PostgreSQL holds document registrations and permissions. The document library
holds original files, and Qdrant holds the search index. Track both separately
for a full recovery. The external PostgreSQL volume preserves data across
container removal on the same host. The encrypted archive lives on a separate
mount and can be taken to a different host. See [the NAS deployment](nas.md).

## Install on the Linux Docker host

1. Install `age` and use a dedicated backup mount for this Compose project.
   Use restricted storage outside the checkout and PostgreSQL data volume.
   Restrict the mount directory to the backup operator and arrange a second,
   independently retained copy of the encrypted archives on separate storage.
   The job fails if the configured destination is unmounted.
2. Generate an age key pair on a trusted recovery host. Escrow the private
   identity in the approved secret store and put only the public recipient in
   `/etc/doc-reader/postgres-backup.recipients` on the backup host. Restrict
   writes to this file to the administrator. Keep previous identities available
   while any retained archive still needs them. [age manual](https://github.com/FiloSottile/age/blob/main/doc/age.1.ronn)
3. Copy `deploy/postgres/postgres-backup.env.example` to
   `/etc/doc-reader/postgres-backup.env`. Use the active deployment's project
   name and ordered Compose file list. Set `COMPOSE_ENV_FILES` in that file if
   the active deployment uses a different interpolation file. If the checkout
   lives outside `/opt/doc-reader`, set `WorkingDirectory` in a service drop-in.
4. Install the units, run the first backup, and verify a stored copy from the
   recovery host before enabling the schedule.

   ```sh
   sudo install -m 0644 deploy/postgres/doc-reader-postgres-backup.{service,timer} /etc/systemd/system/
   sudo systemctl daemon-reload
   sudo systemctl start doc-reader-postgres-backup.service
   sudo journalctl -u doc-reader-postgres-backup.service -n 30
   ```

   After the stored copy passes verification, enable the timer.

   ```sh
   sudo systemctl enable --now doc-reader-postgres-backup.timer
   systemctl list-timers doc-reader-postgres-backup.timer
   ```

The proposed schedule is daily at 02:00 UTC, with one catch-up run after a
missed interval. The job keeps archives for 14 days on the backup mount and
prunes expired archives only after a new one is published. Monitor unit failures
and the age of the latest archive. Alert when a daily run fails or no new archive
appears within 26 hours. Confirm the schedule and retention with the deployment
owner. [systemd timer manual](https://www.freedesktop.org/software/systemd/man/latest/systemd.timer.html)

## Verify readability

The scheduled job streams the dump to both `pg_restore` and `age`. `pg_restore`
decodes the archive and sends its SQL to `/dev/null`. The job publishes the
encrypted file only when the dump, archive reader, and encryptor succeed. No
plaintext dump is written to disk. Treat the encrypted archives as sensitive
because they contain application data, including password hashes.

On the recovery host, use an approved PostgreSQL 18 client and a protected copy
of the age identity. Check one archive before enabling the timer, after rotating
recipients, and periodically from the second storage location. Run in Bash.

```bash
set -o pipefail
age --decrypt --identity "$BACKUP_IDENTITY_FILE" "$ARCHIVE" |
    (pg_restore --exit-on-error --file=/dev/null && cat > /dev/null)
```

Record the archive name, verification time in UTC, and command exit status. A
zero status confirms authenticated decryption and archive readability. Use the
isolated application recovery drill to verify restored data, access, and search.
[PostgreSQL 18 pg_restore](https://www.postgresql.org/docs/18/app-pgrestore.html)
