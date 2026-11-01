#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$sourceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixtureRoot = Join-Path $temporaryRoot ('geo-ai-setup-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $fixtureRoot 'scripts'), (Join-Path $fixtureRoot 'doc-reader') | Out-Null
Copy-Item -LiteralPath (Join-Path $sourceRoot 'setup-local.ps1') -Destination $fixtureRoot
foreach ($name in @('private-files.ps1', 'deployment-settings.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $fixtureRoot 'scripts')
}
$private = Join-Path $fixtureRoot '.secrets'
$settings = @{
    INITIAL_ADMIN_USERNAME = 'merge-admin'; AUTH_REQUIRE_HTTPS = 'true'; TRUSTED_PROXY_NETWORKS = '172.29.244.0/24'
    OLLAMA_MODEL = 'merge-model:latest'; OLLAMA_EMBEDDING_MODEL = 'merge-embedding'; OLLAMA_CONTEXT_LENGTH = '8192'; OLLAMA_THINK = 'true'
    OLLAMA_KEEP_ALIVE = '-1m'; OLLAMA_GPU_LAYERS = '0'; OLLAMA_REQUEST_TIMEOUT_SECONDS = 'infinite'; OLLAMA_NUM_PARALLEL = '6'; OLLAMA_MAX_QUEUE = '20'; OLLAMA_WORKERS = '2'; OLLAMA_FLASH_ATTENTION = '1'
    QDRANT_COLLECTION = 'merge-documents'; EMBEDDING_DIMENSIONS = '768'; EMBEDDING_BATCH_SIZE = '24'
    INFERENCE_MAX_CONCURRENT_REQUESTS = '2'; INFERENCE_QUEUE_CAPACITY = '3'; INFERENCE_QUEUE_TIMEOUT_SECONDS = '45'; INFERENCE_DEADLINE_SECONDS = '120'
    RAG_CHUNK_SIZE = '500'; RAG_CHUNK_OVERLAP = '50'; RAG_SEARCH_LIMIT = '5'; CHAT_HISTORY_MESSAGES = '24'
    API_DEFAULT_PAGE_SIZE = '25'; API_MAX_PAGE_SIZE = '200'
}
$configuration = @{
    services = @{
        app = @{ environment = $settings }
        postgres = @{ environment = @{ POSTGRES_DB = 'merge-test'; POSTGRES_USER = 'merge-test' } }
    }
    secrets = @{
        postgres_password = @{ file = (Join-Path $private 'postgres_password') }
        chat_database = @{ file = (Join-Path $private 'chat_database') }
        initial_admin_password = @{ file = (Join-Path $private 'initial_admin_password') }
    }
}
$configJson = $configuration | ConvertTo-Json -Depth 10
$legacyDatabasePassword = 'synthetic-database-password'
$legacyAdminPassword = 'synthetic-administrator-password'

# A function shadows Docker only within this script's scope. No engine or real
# application configuration is used, and unexpected commands fail immediately.
function docker {
    $global:LASTEXITCODE = 0
    if ($args -contains '--environment') {
        return @("POSTGRES_PASSWORD=$legacyDatabasePassword", "INITIAL_ADMIN_PASSWORD=$legacyAdminPassword")
    }
    if ($args -contains '--format' -and $args -contains 'json') { return $configJson }
    throw 'Unexpected Docker call in the disposable setup test.'
}

function Assert-SetupContract {
    $container = [IO.File]::ReadAllText((Join-Path $fixtureRoot 'doc-reader/.env.container'))
    foreach ($entry in $settings.GetEnumerator()) {
        if ($container -notmatch ('(?m)^' + [regex]::Escape($entry.Key + '=' + $entry.Value) + '\r?$')) {
            throw "Container settings lost $($entry.Key)."
        }
    }
    foreach ($line in @('ConnectionStrings__ChatDatabase_FILE=/run/secrets/chat_database', 'INITIAL_ADMIN_PASSWORD_FILE=/run/secrets/initial_admin_password')) {
        if (-not $container.Contains($line)) { throw 'Container secret-file paths were lost.' }
    }
    if ($container -match '(?m)^INITIAL_ADMIN_PASSWORD=' -or $container.Contains($legacyDatabasePassword) -or $container.Contains($legacyAdminPassword)) {
        throw 'Container settings contain a direct credential.'
    }
    $dotenv = [IO.File]::ReadAllText((Join-Path $fixtureRoot '.env'))
    if ($dotenv -match '(?m)^\s*(?:export\s+)?(?:POSTGRES_PASSWORD|INITIAL_ADMIN_PASSWORD)\s*=') {
        throw 'Legacy credential assignments survived migration.'
    }
    if (-not $dotenv.Contains('OLLAMA_MODEL=keep-this-setting')) { throw 'Migration removed an unrelated setting.' }
    if ([IO.File]::ReadAllText((Join-Path $private 'postgres_password')) -cne $legacyDatabasePassword) { throw 'Database credential changed.' }
    if ([IO.File]::ReadAllText((Join-Path $private 'initial_admin_password')) -cne $legacyAdminPassword) { throw 'Admin credential changed.' }
    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection.set_ConnectionString([IO.File]::ReadAllText((Join-Path $private 'chat_database')))
    if ($connection['password'] -cne $legacyDatabasePassword -or $connection['host'] -ne 'postgres' -or $connection['database'] -ne 'merge-test') {
        throw 'Generated connection string lost the existing database settings.'
    }
}

try {
    [IO.File]::WriteAllText((Join-Path $fixtureRoot '.env'), "POSTGRES_PASSWORD=$legacyDatabasePassword`nexport INITIAL_ADMIN_PASSWORD=$legacyAdminPassword`nOLLAMA_MODEL=keep-this-setting`n")
    & (Join-Path $fixtureRoot 'setup-local.ps1') -SkipDatabaseStart -Cpu
    Assert-SetupContract
    & (Join-Path $fixtureRoot 'setup-local.ps1') -SkipDatabaseStart -Cpu
    Assert-SetupContract
    Write-Host 'PASS: Assert-SetupContract preserves credentials, secret paths, HTTPS/proxy settings, model/RAG settings and pagination across repeated setup.'

    foreach ($length in @(12, 128, 11, 129)) {
        [IO.File]::WriteAllText((Join-Path $private 'initial_admin_password'), ('a' * $length))
        $rejected = $false
        try { & (Join-Path $fixtureRoot 'setup-local.ps1') -SkipDatabaseStart }
        catch {
            if ($_.Exception.Message -ne 'Initial admin password must have 12-128 characters.') { throw }
            $rejected = $true
        }
        if ($rejected -ne ($length -lt 12 -or $length -gt 128)) { throw 'Administrator password boundary validation failed.' }
    }
    Write-Host 'PASS: administrator password lengths 12 and 128 accepted, 11 and 129 rejected.'
} finally {
    $resolvedFixture = [IO.Path]::GetFullPath($fixtureRoot)
    if (-not $resolvedFixture.StartsWith((Join-Path $temporaryRoot 'geo-ai-setup-test-'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to remove a fixture outside the temporary test directory.'
    }
    Remove-Item -LiteralPath $resolvedFixture -Recurse -Force
}
