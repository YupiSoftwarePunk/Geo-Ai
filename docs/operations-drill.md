# Isolated installation and recovery drill

Run this drill from a fresh extraction of the operations kit in PowerShell
7.4 or newer. Use Docker Compose 2.30 or newer, OpenSSL, age, and age-keygen.
Use the bundled Ollama deployment with an approved model cache. Test with
synthetic data and disposable credentials on a local Docker engine.

## Prepare the release and isolated projects

Verify the published kit SHA-256 before extraction. Set `$releaseDir` to the
full path to the matching image bundle and follow [Verify the
bundle](release-build.md#verify-the-bundle) to load and check both images.
From the extracted kit directory run the following. If the network or ports
conflict with a local deployment, choose unused values before starting either
project.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$kit = Get-Content -Raw kit.json | ConvertFrom-Json
$release = Get-Content -Raw (Join-Path $releaseDir 'release.json') | ConvertFrom-Json
if ($kit.sourceRevision -cne $release.revision -or $kit.expectedImageBundleVersion -cne $release.version) {
    throw 'Kit and release revision mismatch.'
}
$kitRoot = (Get-Location).Path
$releaseOverlay = Join-Path $releaseDir 'compose.release.yaml'
$suffix = [guid]::NewGuid().ToString('N').Substring(0, 10)
$install = "do12-$suffix-install"
$restore = "do12-$suffix-restore"

. ./scripts/private-files.ps1
$private = New-Item -ItemType Directory -Path (Join-Path $kitRoot '.secrets')
Protect-PrivatePath $private.FullName
Write-PrivateFile (Join-Path $private.FullName 'postgres_password') (New-LocalPassword)
Copy-Item .env.example .env
$settings = [ordered]@{
    FRONTEND_PORT = '13000'
    FRONTEND_HTTPS_PORT = '13443'
    PROXY_SUBNET = '172.29.246.0/24'
    OLLAMA_WORKERS = '1'
    OLLAMA_NUM_PARALLEL = '1'
    OLLAMA_THINK = 'false'
    INFERENCE_MAX_OUTPUT_TOKENS = '128'
    API_FIXTURES_ENABLED = 'false'
}
$envText = Get-Content -Raw .env
foreach ($pair in $settings.GetEnumerator()) {
    $envText = [regex]::Replace($envText, "(?m)^$($pair.Key)=.*$", "$($pair.Key)=$($pair.Value)")
}
Write-PrivateFile (Join-Path $kitRoot '.env') $envText
./setup-local.ps1 -SkipDatabaseStart
$tls = New-Item -ItemType Directory -Path (Join-Path $private.FullName 'tls/live/localhost') -Force
openssl req -x509 -nodes -newkey rsa:2048 -days 1 -subj '/CN=localhost' `
    -addext 'subjectAltName=DNS:localhost' `
    -keyout (Join-Path $tls.FullName 'privkey.pem') -out (Join-Path $tls.FullName 'fullchain.pem')

@'
services:
  app:
    environment:
      AUTH_REQUIRE_HTTPS: "false"
    ports:
      - "127.0.0.1::8080"
networks:
  frontend:
    name: ${COMPOSE_PROJECT_NAME}_frontend
  database:
    name: ${COMPOSE_PROJECT_NAME}_database
  egress:
    name: ${COMPOSE_PROJECT_NAME}_egress
volumes:
  library:
    name: ${COMPOSE_PROJECT_NAME}_library
  postgres-data:
    name: ${COMPOSE_PROJECT_NAME}_postgres-data
'@ | Set-Content compose.drill.yaml

function Get-DrillArguments([string] $Project) {
    @('-p', $Project, '--env-file', '.env', '-f', 'compose.yaml',
        '-f', 'compose.drill.yaml', '-f', $releaseOverlay)
}
function Get-Migrations([string[]] $Arguments) {
    'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1;' |
        docker compose @Arguments exec -T postgres psql -X -v ON_ERROR_STOP=1 -U docreader -d docreader -At
}

'At test site DO12-GEO, the mineral present is quartz. This is synthetic recovery drill data.' |
    Set-Content synthetic-report.txt
$evidence = New-Item -ItemType Directory -Path (Join-Path $private.FullName 'evidence')
$identity = Join-Path $private.FullName 'drill.agekey'
$archive = Join-Path $private.FullName 'drill.age'
$identityText = (age-keygen) -join "`n"
Write-PrivateFile $identity "$identityText`n"
Remove-Variable identityText
$recipient = age-keygen -y $identity
```

Set `$modelCache` to an existing, approved local Ollama model volume containing
the generation and embedding models from `.env`. Confirm that the volume
exists with `docker volume inspect $modelCache --format '{{.Name}}'`. Record
the hashes and license blobs of the exact manifests used for the drill.

```powershell
foreach ($project in @($install, $restore)) {
    docker volume create "${project}_postgres-data" | Out-Null
    $models = "${project}_ollama-models"
    docker volume create --label "com.docker.compose.project=$project" `
        --label 'com.docker.compose.volume=ollama-models' $models | Out-Null
    docker run --rm --network none --user 0 --entrypoint sh `
        --mount "type=volume,source=$modelCache,target=/cache,readonly" `
        --mount "type=volume,source=$models,target=/seed" `
        $release.images.app.tag -c 'cp -a /cache/. /seed/ && chown -R 1654:1654 /seed'
}
$expected = @(Get-ChildItem doc-reader.Infrastructure/Persistence/Migrations -File |
    Where-Object Name -Match '^\d{14}_[A-Za-z0-9_]+\.cs$' |
    ForEach-Object BaseName | Sort-Object)
if ($expected.Count -ne $kit.migrationCount) { throw 'Migration manifest mismatch.' }
$adminPassword = Join-Path $private.FullName 'initial_admin_password'
$frontend = "https://localhost:$($settings.FRONTEND_HTTPS_PORT)"
```

## Install and back up

```powershell
$dc = Get-DrillArguments $install
docker compose @dc config --quiet
docker compose @dc up -d --no-build --wait --wait-timeout 1800
Invoke-WebRequest $frontend -NoProxy -SkipCertificateCheck | Out-Null
$ids = @(Get-Migrations $dc)
if (($ids -join ',') -cne ($expected -join ',')) { throw 'Fresh install migration mismatch.' }
$ids | Set-Content (Join-Path $evidence.FullName 'migration-ids.txt')
docker compose @dc cp ./synthetic-report.txt app:/app/documents/synthetic-report.txt
$api = 'http://' + (docker compose @dc port app 8080)
./scripts/check-ops-scenario.ps1 -Phase Install -Api $api `
    -EvidenceDirectory $evidence.FullName -AdminPasswordFile $adminPassword

docker compose @dc stop frontend app
docker compose @dc exec -T postgres pg_dump -U docreader -d docreader --format=custom |
    age --encrypt --recipient $recipient --output $archive
age --decrypt --identity $identity $archive |
    docker compose @dc exec -T postgres pg_restore --exit-on-error --file=/dev/null
Get-FileHash -LiteralPath $archive -Algorithm SHA256
docker compose @dc down
```

## Restore and compare

```powershell
$dc = Get-DrillArguments $restore
docker compose @dc up -d --no-build --wait postgres
age --decrypt --identity $identity $archive |
    docker compose @dc exec -T postgres pg_restore -U docreader -d docreader `
        --no-password --exit-on-error --single-transaction --no-owner --no-privileges
$ids = @(Get-Migrations $dc)
if (($ids -join ',') -cne ($expected -join ',')) { throw 'Restored migration mismatch.' }
docker compose @dc up -d --no-build --wait --wait-timeout 1800
Invoke-WebRequest $frontend -NoProxy -SkipCertificateCheck | Out-Null
docker compose @dc cp ./synthetic-report.txt app:/app/documents/synthetic-report.txt
$api = 'http://' + (docker compose @dc port app 8080)
./scripts/check-ops-scenario.ps1 -Phase Restore -Api $api `
    -EvidenceDirectory $evidence.FullName -AdminPasswordFile $adminPassword
```

The checks cover login, readiness, document registration, authorized download
SHA-256, denied access from a second account, indexing, a model answer with a
document link, and comparison of saved chat history and system settings.
Record failed commands as failures and retain the migration list, the two JSON
results, and the archive checksum. The disposable drill uses loopback API
access and a self-signed certificate. See the [handoff review](handoff-review.md)
for checks on the target deployment.

After recording the results, clean up only the two generated projects.

```powershell
foreach ($project in @($install, $restore)) {
    $dc = Get-DrillArguments $project
    docker compose @dc down --volumes
    docker volume rm "${project}_postgres-data"
}
```

Retain the report and non-secret evidence. Dispose of the private workspace
and its credentials, certificate key, age key, and synthetic backup according
to the test host's data handling procedure.
