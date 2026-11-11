# DO-06 Synology document library

The API and its in-process document worker use `DOCUMENT_ROOT=/app/documents`.
The NAS overlay replaces the local library volume with a read-only bind at that
path. Preserve each registered file's relative path and bytes during cutover so
existing document IDs, hashes, and application owners remain valid. PostgreSQL
stores the registration and application permissions, and the NAS stores the
original bytes. See the [BE-02 contract](../doc-reader.Application/DTO/README.md)
and the [document storage contract](../doc-reader.Infrastructure/Documents/README.md).

## Prepare Synology

1. Confirm SMB 3.1.1 with encryption on the target DSM and TCP 445 connectivity
   from the Linux Docker host. Create a dedicated source share containing only
   the directories approved for this application, under a `library` directory.
2. Create a dedicated non-administrative account with SMB access and effective
   **Read only** access to the source share. Check inherited group and directory
   permissions. Keep application volumes and NAS backups outside this share.
   Give the NAS backup job its own identity and destination. Deny the app account
   access to the backup destination and all other shares.
3. As the NAS administrator, create `library/.doc-reader-nas` containing
   `doc-reader-library-v1` followed by a newline. Grant it the same read
   permissions as the library. Keep the library layout under administrator
   control.

See [Synology shared folder permissions](https://kb.synology.com/en-global/DSM/help/DSM/AdminCenter/file_share_privilege?version=7).

## Configure the Linux Docker host

1. Install `cifs-utils` on the host. Create `/etc/doc-reader` as root with
   mode `0700`. Provision a root-owned, mode `0600` file
   at `/etc/doc-reader/nas.credentials` using the
   [credential template](../config/secrets/nas_credentials.example). Keep the
   real file outside the checkout and build contexts. The host mount uses it
   directly. See [secret handling and rotation](secrets.md).
2. Create an empty root-owned mountpoint with
   `sudo install -d -m 0700 /srv/doc-reader/nas`. Leave the underlying
   directory empty so the Compose bind source only exists when mounted.
   Add the following single line to `/etc/fstab`, replacing the example NAS
   name and share. Verify the image's runtime UID and GID with
   `docker compose run --rm --no-deps --entrypoint id app` from the checkout
   using the base deployment before cutover. The example uses the stock image's
   `1654:1654`. Use the mapped host IDs for a user-namespace deployment.

   ```fstab
   //nas.example/doc-reader-source /srv/doc-reader/nas cifs ro,_netdev,nofail,x-systemd.automount,x-systemd.mount-timeout=20s,credentials=/etc/doc-reader/nas.credentials,vers=3.1.1,seal,uid=1654,gid=1654,forceuid,forcegid,file_mode=0440,dir_mode=0550,nosuid,nodev,noexec,soft,cache=none,actimeo=0,echo_interval=10 0 0
   ```

   `soft` allows failed reads to surface to callers. Disabling data and
   attribute caching lets the marker read detect loss of NAS access. Leave the
   mount active so the kernel SMB client can reconnect after a network outage.
   See [systemd automount](https://www.freedesktop.org/software/systemd/man/latest/systemd.automount.html)
   and the host's `mount.cifs(8)` manual.
3. Reload systemd and start the generated automount. Confirm that the library
   probe triggers the mount and `findmnt` reports CIFS and read-only.

   ```sh
   sudo systemctl daemon-reload
   sudo systemctl start 'srv-doc\x2dreader-nas.automount'
   sudo /bin/sh deploy/nas/check-library.sh /srv/doc-reader/nas/library
   findmnt --target /srv/doc-reader/nas/library --output SOURCE,TARGET,FSTYPE,VFS-OPTIONS
   ```

4. Prepare the normal Compose deployment, including images, database volume and
   secrets. In `/etc/doc-reader/nas-deployment.env`, set the Compose file list
   in deployment order and put the NAS overlay last. Include any Compose
   overlays already used by this deployment. Keep the existing Compose
   interpolation settings in the checkout's deployment `.env`.

   ```dotenv
   COMPOSE_FILE=compose.yaml:deploy/compose.nas.yaml
   NAS_LIBRARY_PATH=/srv/doc-reader/nas/library
   ```

5. Install [the systemd unit](../deploy/nas/doc-reader-nas.service) into
   `/etc/systemd/system/`. Adjust its working directory if the checkout is
   outside `/opt/doc-reader`. Run `sudo systemctl daemon-reload` and
   `sudo systemctl enable --now doc-reader-nas.service`. On boot the unit
   checks for the marker on a read-only CIFS filesystem before running Compose.
   Failed starts retry every 30 seconds. For operator Compose commands below,
   use the same working directory, file list, project name and NAS path.

## Diagnose and recover

```sh
systemctl status doc-reader-nas.service 'srv-doc\x2dreader-nas.automount' 'srv-doc\x2dreader-nas.mount'
journalctl -u doc-reader-nas.service -u 'srv-doc\x2dreader-nas.mount' -n 50
sudo journalctl -k -g 'CIFS|SMB' -n 30
findmnt --target /srv/doc-reader/nas/library --output SOURCE,TARGET,FSTYPE,VFS-OPTIONS
sudo timeout -k 5s 35s /bin/sh deploy/nas/check-library.sh /srv/doc-reader/nas/library
docker compose ps
docker inspect --format '{{json .State.Health}}' "$(docker compose ps -q app)"
```

Run the host marker check as root or the mapped application identity. The
container health check probes the marker before calling existing HTTP readiness.
A marker error or health-check timeout can indicate an unavailable or
unreadable share. Check mount logs for network, authentication, or SMB negotiation
errors. If the marker check passes but readiness fails, inspect the backend
dependencies. Docker records health failures and resumes marking the container
healthy after successful checks. The NAS status is available in Docker health.

After restoring the connection, rerun the marker check and read a known document
from the container. If the mount needs replacement, stop the stack with
`sudo systemctl stop doc-reader-nas.service`, stop
`'srv-doc\x2dreader-nas.mount'` with systemctl, then start the deployment
service so it mounts and starts the stack again. Stop the stack **before**
unmounting so no container holds the old private bind. Apply the same procedure
for credential rotation. Check health and the known document before retrying
any failed document processing jobs.

## DO-06 target-host checklist

- [ ] **Acceptance — diagnose a NAS outage and verify credential handling.**
  During a maintenance window, interrupt SMB connectivity from the Docker host.
  Capture the probe failure in Docker health and the corresponding CIFS or
  mount diagnostics. Restore connectivity and confirm health and a known
  document read recover. Review the Git diff and effective container
  configuration for credentials. Check that `stat -c '%U:%G %a' /etc/doc-reader/nas.credentials`
  reports `root:root 600` without reading the credential contents.
- [ ] **Implementation — reconnect after restart and network failure.**
  Install and enable the deployment service. Start it while SMB is unavailable.
  Confirm a failed preflight in the service journal, then restore SMB and confirm
  a retry starts the stack. During a running-stack outage, observe the kernel
  reconnect and Docker health recover after SMB returns.
- [ ] **Acceptance — read only approved directories.**
  Confirm the app can read a known approved document. Using the same NAS service
  account, confirm that a known unapproved share and the backup share reject
  access. Verify the container mount flags with
  `docker inspect --format '{{json .Mounts}}' "$(docker compose ps -q app)"`.
  The mount at `/app/documents` must have type `bind` and `RW: false`.
- [ ] **Implementation — configure the mount and least-privilege account.**
  Confirm SMB 3.1.1 encryption on the target DSM, provision the SMB-only account
  and verify its effective read-only rights, then apply the host mount
  configuration. Record the expected share, filesystem type and read-only
  flag from `findmnt`.
- [ ] **Implementation — separate app access, originals and NAS backups.**
  Verify that the originals reside in the dedicated source share, app data
  resides in its Compose volumes, and the NAS backup uses its own identity
  and destination. Confirm the backup destination is absent from the container
  mounts.
- [ ] **Acceptance — preserve path, owner and originals across restart.**
  Use an existing registered document. Record its relative path, application
  owner, numeric filesystem owner and SHA-256. For the filesystem measurements,
  run the following with the approved document path. Repeat after restarting
  the stack and again after rebooting the Docker host. Compare the measurements
  and confirm an authorized API download of the same document still works.

  ```sh
  document_path='/app/documents/approved/example.pdf'
  docker compose exec -T app stat -c '%n %u:%g' -- "$document_path"
  docker compose exec -T app sha256sum -- "$document_path"
  ```
