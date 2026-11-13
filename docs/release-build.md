# DO-10 release build

Build the backend and frontend from a single committed Git revision. The release
script exports two Linux `amd64` Docker archives, a version manifest, and a
Compose override for loading the same pair on another host. The Git commit ID
is the release version. Keep the bundle and its commit in the release inventory.

## Build the image pair

Use PowerShell 7.3 or newer, Git, `tar`, and Docker with Buildx. Prepare a
single-node `docker-container` builder. Use the same BuildKit image digest and
Buildx version on repeat builds. The Docker archive exporter requires a
compatible Buildx driver. [Docker exporter documentation](https://docs.docker.com/build/exporters/oci-docker/)

Resolve the BuildKit version tag once, then use the resulting digest for the
builder. The release script records the configured digest in the manifest.

```powershell
$buildKitDigest = docker buildx imagetools inspect moby/buildkit:v0.33.0 --format '{{.Manifest.Digest}}'
if ($LASTEXITCODE -ne 0 -or $buildKitDigest -cnotmatch '^sha256:[0-9a-f]{64}$') {
    throw 'Could not resolve the BuildKit image digest'
}
docker buildx create --name doc-reader-release --driver docker-container `
    --driver-opt "image=moby/buildkit@$buildKitDigest"
```

From the checkout, select a commit that contains the release recipe. Choose a
new output directory with space for both archives.

```powershell
./scripts/build-release.ps1 -Ref HEAD -Builder doc-reader-release `
    -OutputDirectory .tools/releases/candidate
```

The script builds from `git archive`, so the context is limited to tracked
files at the selected commit. Both builds use digest-pinned base images. The
frontend already uses `npm ci` and its committed lockfile. The backend restores
from the committed NuGet locks and uses the Ubuntu snapshot recorded in its
Dockerfile. The commit timestamp drives the image labels and BuildKit timestamp
normalization. [Ubuntu snapshots](https://ubuntu.com/server/docs/how-to/software/snapshot-service/)
[BuildKit reproducibility](https://github.com/moby/buildkit/blob/v0.33.0/docs/build-repro.md)

When backend dependencies change, regenerate and review the four project lock
files with `dotnet restore doc-reader/doc-reader.csproj --use-lock-file`. Update
the Ubuntu snapshot deliberately alongside changes to the runtime image or
system packages. [NuGet lock files](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies)

## Verify the bundle

`release.json` records the revision, platform, builder versions, image tags,
config and manifest digests, and the SHA-256 of each Docker archive. Load a
trusted bundle on the target Docker host. Depending on its image store, Docker
can report either digest as the imported image ID. Run these commands from the
bundle directory.

```powershell
$release = Get-Content -Raw release.json | ConvertFrom-Json -AsHashtable
foreach ($image in $release.images.Values) {
    $hash = (Get-FileHash -LiteralPath $image.archive -Algorithm SHA256).Hash
    if ($hash -ne $image.archiveSha256) { throw "Archive checksum failed for $($image.archive)" }
    docker image load --input $image.archive
    if ($LASTEXITCODE -ne 0) { throw "Image load failed for $($image.archive)" }
    $imageId = docker image inspect --format '{{.Id}}' $image.tag
    if ($LASTEXITCODE -ne 0 -or $imageId -cnotin @($image.configDigest, $image.manifestDigest)) {
        throw "Image ID mismatch for $($image.tag)"
    }
}
```

Use `compose.release.yaml` last in the deployment's Compose file list. It
selects the loaded image tags and disables building and pulling for the app
and frontend services. Keep the manifest with the archives and check the image
IDs before each rollout. To check build reproducibility, build the same revision
in a second fresh builder with the same BuildKit digest and Buildx version, then
compare the config and manifest digests across `release.json` files.

Follow the [release update and rollback runbook](release-rollout.md) for an
existing deployment.
