[CmdletBinding()]
param(
    # Recreate environment files without starting or changing containers.
    [switch]$SkipDatabaseStart
)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
$envPath = Join-Path $repoRoot '.env'
$containerEnvPath = Join-Path $repoRoot 'doc-reader/.env.container'
$utf8 = [System.Text.UTF8Encoding]::new($false)

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker is required. Install Docker Desktop and start it, then rerun this script.'
}

if (-not (Test-Path -LiteralPath $envPath)) {
    # A missing file must not silently replace credentials for an existing database.
    $existingVolume = & docker volume ls --filter 'name=^doc-reader_postgres-data$' --format '{{.Name}}'
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not check Docker volumes. Start Docker Desktop and rerun this script.'
    }
    if ($existingVolume) {
        throw 'The database volume already exists but .env is missing. Restore its original .env credentials before continuing. No files or database data were changed.'
    }

    $randomBytes = New-Object byte[] 24
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($randomBytes) } finally { $generator.Dispose() }
    $password = [System.BitConverter]::ToString($randomBytes).Replace('-', '').ToLowerInvariant()
    $envContents = "POSTGRES_DB=docreader`nPOSTGRES_USER=docreader`nPOSTGRES_PASSWORD=$password`n"
    # CreateNew also protects against overwriting a file created by another launch.
    $stream = [System.IO.File]::Open($envPath, [System.IO.FileMode]::CreateNew)
    try {
        $bytes = $utf8.GetBytes($envContents)
        $stream.Write($bytes, 0, $bytes.Length)
    } finally { $stream.Dispose() }
    Write-Host 'Created .env with a random local database password.'
} else {
    Write-Host 'Keeping existing .env credentials.'
}

# Let Compose interpret dotenv quoting, defaults and environment overrides, so
# the Visual Studio container receives exactly the same database credentials.
$existingSettings = [System.IO.File]::ReadAllText($envPath)
$adminSettings = ""
if ($existingSettings -notmatch '(?m)^INITIAL_ADMIN_USERNAME=[^\r\n]+\r?$') {
    $adminSettings += "`nINITIAL_ADMIN_USERNAME=admin`n"
}
if ($existingSettings -notmatch '(?m)^INITIAL_ADMIN_PASSWORD=[^\r\n]+\r?$') {
    $adminBytes = New-Object byte[] 24
    $adminGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $adminGenerator.GetBytes($adminBytes) } finally { $adminGenerator.Dispose() }
    $adminPassword = [System.BitConverter]::ToString($adminBytes).Replace('-', '').ToLowerInvariant()
    $adminSettings += "`nINITIAL_ADMIN_PASSWORD=$adminPassword`n"
}
if ($adminSettings) {
    [System.IO.File]::AppendAllText($envPath, $adminSettings, $utf8)
    Write-Host 'Initial admin credentials saved in .env. They are used only when no accounts exist.'
}

$composeArgs = @('compose', '--project-directory', $repoRoot, '--env-file', $envPath, '-p', 'doc-reader')
$configJson = & docker @composeArgs config --format json
if ($LASTEXITCODE -ne 0) { throw 'Could not read the Compose configuration. Check .env and Docker Compose.' }
$config = ($configJson -join "`n") | ConvertFrom-Json
$database = $config.services.postgres.environment
if ([string]::IsNullOrWhiteSpace($database.POSTGRES_PASSWORD) -or
    $database.POSTGRES_PASSWORD -eq 'replace-with-a-strong-local-password') {
    throw 'Set POSTGRES_PASSWORD in the existing .env to the database password. Existing credentials were not changed.'
}

$connection = [System.Data.Common.DbConnectionStringBuilder]::new()
$connection.Add('Host', 'postgres')
$connection.Add('Port', 5432)
$connection.Add('Database', [string]$database.POSTGRES_DB)
$connection.Add('Username', [string]$database.POSTGRES_USER)
$connection.Add('Password', [string]$database.POSTGRES_PASSWORD)
$containerContents = "ConnectionStrings__ChatDatabase=$($connection.ConnectionString)`n"
if ($containerContents.Contains("`r") -or $containerContents.TrimEnd("`n").Contains("`n") -or
    $config.services.app.environment.INITIAL_ADMIN_USERNAME -match '[\r\n]' -or
    $config.services.app.environment.INITIAL_ADMIN_PASSWORD -match '[\r\n]') {
    throw 'Database credentials cannot contain line breaks in a Docker environment file.'
}
$containerContents += "INITIAL_ADMIN_USERNAME=$($config.services.app.environment.INITIAL_ADMIN_USERNAME)`nINITIAL_ADMIN_PASSWORD=$($config.services.app.environment.INITIAL_ADMIN_PASSWORD)`n"
foreach ($settingName in @('OLLAMA_MODEL', 'OLLAMA_EMBEDDING_MODEL', 'OLLAMA_CONTEXT_LENGTH', 'OLLAMA_KEEP_ALIVE',
    'OLLAMA_GPU_LAYERS', 'OLLAMA_REQUEST_TIMEOUT_SECONDS', 'OLLAMA_FLASH_ATTENTION', 'QDRANT_COLLECTION',
    'EMBEDDING_DIMENSIONS', 'EMBEDDING_BATCH_SIZE', 'RAG_CHUNK_SIZE', 'RAG_CHUNK_OVERLAP', 'RAG_SEARCH_LIMIT', 'CHAT_HISTORY_MESSAGES', 'API_DEFAULT_PAGE_SIZE', 'API_MAX_PAGE_SIZE')) {
    $settingValue = [string]$config.services.app.environment.$settingName
    if ($settingValue -match '[\r\n]') {
        throw "$settingName cannot contain line breaks in a Docker environment file."
    }
    $containerContents += "$settingName=$settingValue`n"
}
if (-not (Test-Path -LiteralPath $containerEnvPath) -or
    [System.IO.File]::ReadAllText($containerEnvPath) -cne $containerContents) {
    [System.IO.File]::WriteAllText($containerEnvPath, $containerContents, $utf8)
}
Write-Host 'Container environment file is ready. Both environment files are ignored by Git.'

if ($SkipDatabaseStart) { return }

# Visual Studio joins both networks even when setup starts only PostgreSQL.
$frontendNetworks = & docker network ls --filter 'name=^doc-reader_frontend$' --format '{{.Name}}'
if ($LASTEXITCODE -ne 0) { throw 'Could not check the frontend Docker network.' }
if (-not $frontendNetworks) {
    & docker network create --driver bridge --label com.docker.compose.project=doc-reader --label com.docker.compose.network=frontend doc-reader_frontend | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the frontend Docker network.' }
}

# This volume is external to Compose so removing/recreating the stack cannot
# delete the database. Creation is idempotent and reuses all existing data.
& docker volume create doc-reader_postgres-data | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw 'Could not prepare the persistent database volume. Existing database data was not removed.'
}

& docker @composeArgs up -d --wait --wait-timeout 120 postgres
if ($LASTEXITCODE -ne 0) {
    throw 'PostgreSQL could not start. Check Docker Desktop and docker compose logs postgres. Database data was not removed.'
}

# Read the password inside the container, without printing it or putting it in
# command-line arguments. A health check alone does not verify authentication.
& docker @composeArgs exec -T postgres sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-password -c "SELECT 1;"' > $null
if ($LASTEXITCODE -ne 0) {
    throw 'Database login failed. Restore the .env credentials used to initialize the existing database volume; this script does not reset passwords or delete data.'
}
Write-Host 'PostgreSQL is ready. Launch Container (Dockerfile) in Visual Studio.'
