#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$containerName = 'geo-ai-migration-test-' + [Guid]::NewGuid().ToString('N')
$databaseRunning = $false
$previousConnection = [Environment]::GetEnvironmentVariable('GEO_AI_TEST_POSTGRES')

try {
    & docker run --detach --rm --name $containerName --publish '127.0.0.1::5432' `
        --env POSTGRES_USER=audit --env POSTGRES_DB=audit --env POSTGRES_PASSWORD=migration-audit-only-password `
        'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start the isolated PostgreSQL container.' }
    $databaseRunning = $true
    $published = & docker port $containerName '5432/tcp'
    if ($LASTEXITCODE -ne 0 -or $published -notmatch ':(\d+)$') { throw 'Could not determine PostgreSQL port.' }
    $databasePort = $Matches[1]
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $containerName pg_isready -U audit -d audit *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Test PostgreSQL did not become ready.' }

    $env:GEO_AI_TEST_POSTGRES = "Host=127.0.0.1;Port=$databasePort;Database=audit;Username=audit;Password=migration-audit-only-password;Timeout=5;Command Timeout=30;Pooling=false"
    & dotnet test (Join-Path $repoRoot 'doc-reader.Tests/doc-reader.Tests.csproj') `
        --configuration $Configuration --no-restore --nologo --filter 'Category=PostgreSQL' `
        --logger 'trx;LogFileName=postgres-migrations.trx'
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL migration tests failed.' }
    [xml]$report = Get-Content -LiteralPath (Join-Path $repoRoot 'doc-reader.Tests/TestResults/postgres-migrations.trx') -Raw
    $counters = $report.TestRun.ResultSummary.Counters
    if ([int]$counters.total -eq 0 -or $counters.executed -ne $counters.total -or $counters.passed -ne $counters.total) {
        throw 'All PostgreSQL tests must execute and pass; skipped or missing tests are not acceptance evidence.'
    }
    Write-Output 'PASS: empty PostgreSQL migrated; legacy users, sessions and messages preserved; repeated migrations retain data; role/membership constraints and cascades verified; failed DDL migration rolled back and retried.'
}
finally {
    [Environment]::SetEnvironmentVariable('GEO_AI_TEST_POSTGRES', $previousConnection)
    if ($databaseRunning) { & docker stop $containerName | Out-Null }
}
