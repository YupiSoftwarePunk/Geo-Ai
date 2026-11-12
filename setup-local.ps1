[CmdletBinding()]
param([switch]$SkipDatabaseStart, [switch]$Public, [switch]$Cpu)

$ErrorActionPreference = 'Stop'
$repoRoot = $PSScriptRoot
$envPath = Join-Path $repoRoot '.env'
$containerEnvPath = Join-Path $repoRoot 'doc-reader/.env.container'
. (Join-Path $repoRoot 'scripts/private-files.ps1')
. (Join-Path $repoRoot 'scripts/deployment-settings.ps1')

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker is required. Install Docker Desktop and start it, then rerun this script.'
}

if (-not (Test-Path -LiteralPath $envPath)) {
    $existingVolume = & docker volume ls --filter 'name=^doc-reader_postgres-data$' --format '{{.Name}}'
    if ($LASTEXITCODE -ne 0) { throw 'Could not check Docker volumes. Start Docker Desktop and retry.' }
    if ($existingVolume) {
        throw 'The database volume exists but .env is missing. Restore the original settings and secret files; no database data was changed.'
    }
    Write-PrivateFile $envPath ([System.IO.File]::ReadAllText((Join-Path $repoRoot '.env.example')))
}
Protect-PrivatePath $envPath
$composeArgs = Get-DeploymentComposeArguments -Public:$Public -Cpu:$Cpu

# Capture privately: Compose handles legacy dotenv quoting and shell overrides.
# Do not print config --environment: it may contain pre-migration credentials.
$resolvedEnvironment = & docker @composeArgs config --environment 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve local configuration. Check .env syntax.' }
$settings = @{}
foreach ($line in $resolvedEnvironment) {
    if ($line -match '^([^=]+)=(.*)$') { $settings[$Matches[1]] = $Matches[2] }
}
$configJson = & docker @composeArgs config --format json 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the Compose configuration.' }
$config = ($configJson -join "`n") | ConvertFrom-Json
$database = $config.services.postgres.environment
$databasePasswordPath = [string]$config.secrets.postgres_password.file
$connectionPath = [string]$config.secrets.chat_database.file
$adminPath = [string]$config.secrets.initial_admin_password.file
$defaultSecretDirectory = [System.IO.Path]::GetFullPath((Join-Path $repoRoot '.secrets'))
foreach ($path in @($databasePasswordPath, $connectionPath, $adminPath)) {
    $directory = Split-Path -Parent $path
    $resolvedDirectory = [System.IO.Path]::GetFullPath($directory)
    if (($resolvedDirectory -eq $repoRoot -or $resolvedDirectory.StartsWith($repoRoot + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) -and
        $resolvedDirectory -ne $defaultSecretDirectory) {
        throw 'SECRETS_DIR must be .secrets or outside the repository so credentials cannot enter a build context.'
    }
    [System.IO.Directory]::CreateDirectory($directory) | Out-Null
    Protect-PrivatePath $directory
}

if (-not (Test-Path -LiteralPath $databasePasswordPath)) {
    $legacyPassword = [string]$settings['POSTGRES_PASSWORD']
    if ($legacyPassword -eq 'replace-with-a-strong-local-password') { throw 'Replace the example database password locally before continuing.' }
    if ([string]::IsNullOrWhiteSpace($legacyPassword)) {
        $existingVolume = & docker volume ls --filter 'name=^doc-reader_postgres-data$' --format '{{.Name}}'
        if ($LASTEXITCODE -ne 0) { throw 'Could not check existing database storage.' }
        if ($existingVolume) { throw 'Database storage exists but its password file is missing. Restore the credential; setup will not invent a replacement.' }
        $legacyPassword = New-LocalPassword
    }
    Write-PrivateFile $databasePasswordPath $legacyPassword
}
$databasePassword = Read-PrivateValue $databasePasswordPath
if ($databasePassword -eq 'replace-with-a-strong-local-password') { throw 'Replace the example database password locally before continuing.' }

$connection = [System.Data.Common.DbConnectionStringBuilder]::new()
$connection.Add('Host', 'postgres')
$connection.Add('Port', 5432)
$connection.Add('Database', [string]$database.POSTGRES_DB)
$connection.Add('Username', [string]$database.POSTGRES_USER)
$connection.Add('Password', $databasePassword)
Write-PrivateFile $connectionPath $connection.ConnectionString

if (-not (Test-Path -LiteralPath $adminPath)) {
    $adminPassword = [string]$settings['INITIAL_ADMIN_PASSWORD']
    if ([string]::IsNullOrWhiteSpace($adminPassword)) { $adminPassword = New-LocalPassword }
    Write-PrivateFile $adminPath $adminPassword
}
$adminPassword = Read-PrivateValue $adminPath
if ($adminPassword.Length -lt 12 -or $adminPassword.Length -gt 128) { throw 'Initial admin password must have 12-128 characters.' }

# Remove migrated values only after all private files have been written successfully.
$envContents = [System.IO.File]::ReadAllText($envPath)
$envContents = [regex]::Replace($envContents, '(?m)^[ \t]*(?:export[ \t]+)?(POSTGRES_PASSWORD|INITIAL_ADMIN_PASSWORD)[ \t]*=[^\r\n]*(\r?\n|$)', '')
Write-PrivateFile $envPath $envContents

$containerContents = "ConnectionStrings__ChatDatabase_FILE=/run/secrets/chat_database`nINITIAL_ADMIN_PASSWORD_FILE=/run/secrets/initial_admin_password`n"
foreach ($settingName in @('INITIAL_ADMIN_USERNAME', 'AUTH_REQUIRE_HTTPS', 'TRUSTED_PROXY_NETWORKS',
    'OLLAMA_MODEL', 'OLLAMA_EMBEDDING_MODEL', 'OLLAMA_CONTEXT_LENGTH', 'OLLAMA_THINK', 'OLLAMA_KEEP_ALIVE',
    'INFERENCE_MAX_OUTPUT_TOKENS', 'INFERENCE_CONTEXT_OVERHEAD_TOKENS',
    'OLLAMA_GPU_LAYERS', 'OLLAMA_REQUEST_TIMEOUT_SECONDS', 'OLLAMA_NUM_PARALLEL', 'OLLAMA_MAX_QUEUE', 'OLLAMA_WORKERS', 'OLLAMA_FLASH_ATTENTION', 'QDRANT_COLLECTION',
    'INFERENCE_MAX_CONCURRENT_REQUESTS', 'INFERENCE_QUEUE_CAPACITY', 'INFERENCE_QUEUE_TIMEOUT_SECONDS', 'INFERENCE_DEADLINE_SECONDS',
    'EMBEDDING_DIMENSIONS', 'EMBEDDING_BATCH_SIZE', 'RAG_CHUNK_SIZE', 'RAG_CHUNK_OVERLAP', 'RAG_SEARCH_LIMIT', 'RAG_SEARCH_MIN_SCORE', 'RAG_CONTEXT_BUDGET_TOKENS', 'RAG_SEARCH_MODE', 'RAG_RERANKER', 'RAG_VERIFY_EVIDENCE_RELEVANCE', 'CHAT_HISTORY_MESSAGES', 'API_DEFAULT_PAGE_SIZE', 'API_MAX_PAGE_SIZE', 'API_FIXTURES_ENABLED', 'AUTH_SESSION_LIFETIME_SECONDS',
    'AUTH_MAX_FAILED_ATTEMPTS', 'AUTH_LOCKOUT_SECONDS', 'AUTH_LOGIN_RATE_LIMIT', 'AUTH_LOGIN_RATE_WINDOW_SECONDS')) {
    $settingValue = [string]$config.services.app.environment.$settingName
    if ($settingValue -match '[\r\n]') { throw "$settingName cannot contain line breaks." }
    $containerContents += "$settingName=$settingValue`n"
}
Write-PrivateFile $containerEnvPath $containerContents
if ([System.IO.Path]::GetFullPath((Split-Path -Parent $connectionPath)) -ne $defaultSecretDirectory) {
    Write-Host 'Custom SECRETS_DIR configured. Use Compose; the Visual Studio profile mounts the default .secrets directory.'
}
Write-Host 'Private secret files are ready. .env and .env.container contain settings and paths only.'
if ($SkipDatabaseStart) { return }

foreach ($networkName in @('frontend', 'egress')) {
    $network = $config.networks.$networkName
    $networkId = & docker network ls --filter "name=^$($network.name)$" --format '{{.ID}}'
    if ($LASTEXITCODE -ne 0) { throw 'Could not check application Docker networks.' }
    if ($networkId -and $networkName -eq 'frontend') {
        $existingJson = & docker network inspect $networkId
        if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the private proxy network.' }
        $existing = @(($existingJson -join "`n") | ConvertFrom-Json)[0]
        if (-not $existing.Internal -or $existing.IPAM.Config[0].Subnet -ne $network.ipam.config[0].subnet) {
            if (@($existing.Containers.PSObject.Properties).Count -gt 0) { throw 'Stop the old stack with docker compose down before upgrading its proxy network. Do not use -v.' }
            & docker network rm $networkId | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Could not replace the unused legacy proxy network.' }
            $networkId = $null
        }
    }
    if (-not $networkId) {
        $networkArgs = @('network', 'create', '--driver', 'bridge', '--label', 'com.docker.compose.project=doc-reader', '--label', "com.docker.compose.network=$networkName")
        if ($networkName -eq 'frontend') { $networkArgs += @('--internal', '--subnet', [string]$network.ipam.config[0].subnet) }
        & docker @networkArgs $network.name | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not create an application Docker network.' }
    }
}
& docker volume create doc-reader_postgres-data | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not prepare persistent database storage.' }
& docker @composeArgs up -d --wait --wait-timeout 120 postgres
if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL could not start. Check its service status. Database data was not removed.' }
# Windows PowerShell 5.1 strips embedded quotes from native command arguments.
# Send the shell program on stdin so start.cmd and PowerShell 7 execute the same
# authenticated TCP check. exec also avoids interpreting the Windows pipe's
# trailing CRLF as another shell command; SQL accepts it as whitespace.
$databaseLoginCheck = 'PGCONNECT_TIMEOUT=5 PGPASSWORD="$(cat /run/secrets/postgres_password)" exec psql -h postgres -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-password -v ON_ERROR_STOP=1 -c "SELECT 1;"'
$databaseLoginCheck | & docker @composeArgs exec -T postgres sh -s > $null
if ($LASTEXITCODE -ne 0) { throw 'Database login failed. Restore the original password file or follow docs/secrets.md to rotate it; changing a file does not reset PostgreSQL.' }
Write-Host 'PostgreSQL is ready. Launch Container (Dockerfile) in Visual Studio.'
