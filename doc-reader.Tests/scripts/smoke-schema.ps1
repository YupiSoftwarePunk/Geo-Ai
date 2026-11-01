#requires -Version 7.0
[CmdletBinding()]
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runId = [Guid]::NewGuid().ToString('N')
$containerName = 'geo-ai-be03-' + $runId
$volumeName = 'geo-ai-be03-data-' + $runId
$databaseName = 'geo_ai_acceptance_' + $runId
$evidencePath = Join-Path $repoRoot "doc-reader.Tests/TestResults/be03-schema-$runId.json"
$image = 'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873'
$ownedContainer = $false
$ownedVolume = $false
$savedEnvironment = @{}
foreach ($key in @('GEO_AI_TEST_POSTGRES', 'GEO_AI_SCHEMA_PHASE', 'GEO_AI_SCHEMA_EVIDENCE')) {
    $savedEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
}

function Wait-AcceptanceDatabase {
    for ($attempt = 0; $attempt -lt 90; $attempt++) {
        & docker exec $containerName pg_isready -h 127.0.0.1 -U audit -d $databaseName *> $null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Milliseconds 500
    }
    throw 'Isolated acceptance PostgreSQL did not become ready.'
}

function Start-AcceptanceContainer {
    & docker run --detach --rm --name $containerName --publish '127.0.0.1::5432' `
        --mount "type=volume,source=$volumeName,target=/var/lib/postgresql" `
        --env POSTGRES_USER=audit --env "POSTGRES_DB=$databaseName" --env POSTGRES_PASSWORD=acceptance-only-password $image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated acceptance PostgreSQL.' }
    $script:ownedContainer = $true
    Wait-AcceptanceDatabase
    Update-AcceptanceConnection
}

function Update-AcceptanceConnection {
    $published = & docker port $containerName '5432/tcp'
    if ($LASTEXITCODE -ne 0 -or $published -notmatch ':(\d+)$') { throw 'Could not determine acceptance PostgreSQL port.' }
    $env:GEO_AI_TEST_POSTGRES = "Host=127.0.0.1;Port=$($Matches[1]);Database=$databaseName;Username=audit;Password=acceptance-only-password;Timeout=5;Command Timeout=60;Pooling=false"
}

function Test-AcceptancePhase([string]$phase, [string]$reportName) {
    $env:GEO_AI_SCHEMA_PHASE = $phase
    & dotnet test (Join-Path $repoRoot 'doc-reader.Tests/doc-reader.Tests.csproj') `
        --configuration $Configuration --no-restore --nologo `
        --filter 'FullyQualifiedName~PostgresSchemaAcceptanceTests.FullSchemaUpgradeAndRepeatedSqlPreserveAllDomainData' `
        --logger "trx;LogFileName=$reportName"
    if ($LASTEXITCODE -ne 0) { throw "Acceptance phase failed: $phase" }
    [xml]$report = Get-Content -LiteralPath (Join-Path $repoRoot "doc-reader.Tests/TestResults/$reportName") -Raw
    $counters = $report.TestRun.ResultSummary.Counters
    if ([int]$counters.total -ne 1 -or [int]$counters.executed -ne 1 -or [int]$counters.passed -ne 1) {
        throw 'The acceptance test must execute and pass without skips.'
    }
}

try {
    & docker volume create $volumeName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not create isolated acceptance volume.' }
    $ownedVolume = $true
    Start-AcceptanceContainer
    $env:GEO_AI_SCHEMA_EVIDENCE = $evidencePath
    Test-AcceptancePhase 'prepare' 'schema-prepare.trx'
    & docker restart --time 10 $containerName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Isolated PostgreSQL restart failed.' }
    Wait-AcceptanceDatabase
    # Docker may choose a new random host port even when restarting the same container.
    Update-AcceptanceConnection
    Test-AcceptancePhase 'verify' 'schema-restart.trx'
    # Recreate the container itself, retaining only the named volume created by this run.
    & docker stop $containerName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not stop isolated acceptance container.' }
    $ownedContainer = $false
    Start-AcceptanceContainer
    Test-AcceptancePhase 'verify' 'schema-recreate.trx'
    $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
    Write-Output "PASS: BE-03 acceptance; migrations=$($evidence.Migrations), domain_tables=$($evidence.Tables); full data/schema digests preserved across upgrade, repeated/idempotent SQL, PostgreSQL restart and container recreation using the same isolated volume. No inference or application database used."
}
finally {
    foreach ($key in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key, $savedEnvironment[$key]) }
    # Never remove anything except names generated and created by this invocation.
    if ($containerName -cnotmatch '^geo-ai-be03-[0-9a-f]{32}$' -or $volumeName -cnotmatch '^geo-ai-be03-data-[0-9a-f]{32}$') {
        throw 'Unexpected acceptance resource name; cleanup refused.'
    }
    if ($ownedContainer) { & docker stop $containerName | Out-Null }
    if ($ownedVolume) { & docker volume rm $volumeName | Out-Null }
}
