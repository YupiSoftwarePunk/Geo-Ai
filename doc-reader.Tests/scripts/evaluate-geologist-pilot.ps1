#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Profile)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$profilePath = (Resolve-Path -LiteralPath $Profile).Path
$postgresName = 'geo-ai-be30-postgres-' + [Guid]::NewGuid().ToString('N')
$qdrantName = 'geo-ai-be30-qdrant-' + [Guid]::NewGuid().ToString('N')
$postgresStarted = $false
$qdrantStarted = $false
$names = @('GEO_AI_BE30_PILOT', 'GEO_AI_RAG_EVALUATION_PROFILE', 'GEO_AI_TEST_POSTGRES', 'GEO_AI_TEST_QDRANT_GRPC_PORT')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    & docker run --detach --rm --name $postgresName --publish '127.0.0.1::5432' `
        --env POSTGRES_USER=audit --env POSTGRES_DB=audit --env POSTGRES_PASSWORD=migration-audit-only-password `
        'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated PostgreSQL.' }
    $postgresStarted = $true
    $mapping = & docker port $postgresName '5432/tcp'
    if ($LASTEXITCODE -ne 0 -or $mapping -notmatch ':(\d+)$') { throw 'Could not determine PostgreSQL port.' }
    $databasePort = $Matches[1]
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $postgresName pg_isready -U audit -d audit *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'PostgreSQL did not become ready.' }
    & docker run --detach --rm --name $qdrantName --publish '127.0.0.1::6333' --publish '127.0.0.1::6334' `
        'qdrant/qdrant:v1.19.1@sha256:12364fe851b9f17356fc88189fc06d1b521262e04659ec7345975b00c9246a10' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated Qdrant.' }
    $qdrantStarted = $true
    $mapping = & docker port $qdrantName '6334/tcp'
    if ($LASTEXITCODE -ne 0 -or $mapping -notmatch ':(\d+)$') { throw 'Could not determine Qdrant gRPC port.' }
    $env:GEO_AI_TEST_QDRANT_GRPC_PORT = $Matches[1]
    $mapping = & docker port $qdrantName '6333/tcp'
    if ($LASTEXITCODE -ne 0 -or $mapping -notmatch ':(\d+)$') { throw 'Could not determine Qdrant HTTP port.' }
    $httpPort = $Matches[1]
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        try { if ((Invoke-WebRequest "http://127.0.0.1:$httpPort/healthz" -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Qdrant did not become ready.' }
    $env:GEO_AI_TEST_POSTGRES = "Host=127.0.0.1;Port=$databasePort;Database=audit;Username=audit;Password=migration-audit-only-password;Timeout=5;Command Timeout=30;Pooling=false"
    $env:GEO_AI_BE30_PILOT = '1'
    $env:GEO_AI_RAG_EVALUATION_PROFILE = $profilePath
    & dotnet test (Join-Path $repoRoot 'doc-reader.Tests/doc-reader.Tests.csproj') --no-restore -m:1 `
        --filter 'FullyQualifiedName~GeologistPilotTests.RealModelRunsChatRetrievalCalculationAndDraftOnSyntheticFiles' `
        --logger 'trx;LogFileName=be30-geologist-pilot.trx' --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'BE-30 pilot failed; inspect test output and TRX.' }
    [xml]$result = Get-Content -LiteralPath (Join-Path $repoRoot 'doc-reader.Tests/TestResults/be30-geologist-pilot.trx') -Raw
    $counts = $result.TestRun.ResultSummary.Counters
    if ([int]$counts.total -ne 1 -or [int]$counts.executed -ne 1 -or [int]$counts.passed -ne 1) { throw 'The pilot must execute and pass, not be skipped.' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ($qdrantStarted) { & docker stop $qdrantName | Out-Null }
    if ($postgresStarted) { & docker stop $postgresName | Out-Null }
}
