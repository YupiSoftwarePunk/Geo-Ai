#!/usr/bin/env bash
set -euo pipefail
umask 077

: "${COMPOSE_PROJECT_NAME:?Set the source Compose project name}"
: "${BACKUP_DIRECTORY:?Set the dedicated backup mount point}"
: "${BACKUP_RECIPIENTS_FILE:?Set the path to the age public recipients file}"

backup_dir=$(realpath -e -- "$BACKUP_DIRECTORY")
checkout=$(pwd -P)
if [[ $backup_dir == "$checkout" || $backup_dir == "$checkout/"* ]]; then
    echo 'The backup mount must be outside the checkout.' >&2
    exit 1
fi
if ! mountpoint -q -- "$backup_dir"; then
    echo 'The backup destination is not mounted.' >&2
    exit 1
fi

exec 9>"$backup_dir/.doc-reader-postgres.lock"
flock -n 9
find "$backup_dir" -maxdepth 1 -type f -name '.doc-reader-postgres-*.partial.*' -delete

timestamp=$(date -u +%Y%m%dT%H%M%SZ)
temporary=$(mktemp "$backup_dir/.doc-reader-postgres-$timestamp.partial.XXXXXXXXXX")
trap 'rm -f -- "$temporary"' EXIT
trap 'exit 1' HUP INT TERM

# Feed the same dump to the archive reader and the encryptor. Only the
# ciphertext reaches a regular file. The PostgreSQL image supplies both tools.
docker compose --project-name "$COMPOSE_PROJECT_NAME" exec -T postgres sh -s \
    <<'POSTGRES' | age --encrypt --recipients-file "$BACKUP_RECIPIENTS_FILE" > "$temporary"
set -eu
set -o pipefail
umask 077

password=$(cat "${POSTGRES_PASSWORD_FILE:?}")
test -n "$password"
work_dir=$(mktemp -d)
trap 'rm -f "$work_dir/archive"; rmdir "$work_dir"' EXIT
mkfifo "$work_dir/archive"

(
    pg_restore --exit-on-error --file=/dev/null
    # Keep the FIFO open until the writer closes it.
    cat > /dev/null
) < "$work_dir/archive" &
reader=$!

PGPASSWORD="$password" pg_dump --host=127.0.0.1 --no-password \
    --username="$POSTGRES_USER" --dbname="$POSTGRES_DB" --format=custom |
    tee "$work_dir/archive"
wait "$reader"
POSTGRES

archive="$backup_dir/doc-reader-postgres-$timestamp-${temporary##*.}.dump.age"
sync -- "$temporary"
mv -T -- "$temporary" "$archive"
sync -f -- "$backup_dir"
printf 'Published readable PostgreSQL backup %s\n' "${archive##*/}"

# Prune only after publishing a new backup. 20160 minutes is 14 days.
find "$backup_dir" -maxdepth 1 -type f -name 'doc-reader-postgres-*.dump.age' \
    -mmin +20159 -delete
