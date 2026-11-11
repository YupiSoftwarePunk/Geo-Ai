#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Profile,
    [Parameter(Mandatory)][string]$Report,
    [string]$PreviousReport,
    [switch]$AllowRuntime,
    [switch]$TemporaryQdrant,
    [string]$QuestionId
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$names = @('GEO_AI_RAG_EVALUATION_PROFILE', 'GEO_AI_RAG_EVALUATION_REPORT', 'GEO_AI_RAG_EVALUATION_PREVIOUS', 'GEO_AI_ALLOW_RUNTIME_EVALUATION', 'GEO_AI_RAG_EVALUATION_QUESTION', 'QDRANT_HOST', 'QDRANT_GRPC_PORT')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
$temporaryName = $null
$temporaryStarted = $false
try {
    $env:GEO_AI_RAG_EVALUATION_PROFILE = (Resolve-Path -LiteralPath $Profile).Path
    $env:GEO_AI_RAG_EVALUATION_REPORT = [IO.Path]::GetFullPath($Report)
    $env:GEO_AI_RAG_EVALUATION_PREVIOUS = if ($PreviousReport) { (Resolve-Path -LiteralPath $PreviousReport).Path } else { $null }
    if ($env:GEO_AI_RAG_EVALUATION_REPORT -eq $env:GEO_AI_RAG_EVALUATION_PROFILE -or
        ($env:GEO_AI_RAG_EVALUATION_PREVIOUS -and $env:GEO_AI_RAG_EVALUATION_REPORT -eq $env:GEO_AI_RAG_EVALUATION_PREVIOUS)) {
        throw 'Report must differ from the profile and previous report paths.'
    }
    $env:GEO_AI_ALLOW_RUNTIME_EVALUATION = if ($AllowRuntime) { '1' } else { $null }
    if ($QuestionId -and $QuestionId -notmatch '^[a-z0-9-]+$') { throw 'Invalid question ID.' }
    if ($QuestionId -and $PreviousReport) { throw 'A scoped run cannot be compared with a full report.' }
    $env:GEO_AI_RAG_EVALUATION_QUESTION = if ($QuestionId) { $QuestionId } else { $null }
    if ($TemporaryQdrant) {
        if (-not $AllowRuntime) { throw '-TemporaryQdrant requires -AllowRuntime.' }
        $temporaryName = 'geo-ai-rag-evaluation-' + [Guid]::NewGuid().ToString('N')
        & docker run --detach --rm --name $temporaryName --publish '127.0.0.1::6333' --publish '127.0.0.1::6334' `
            'qdrant/qdrant:v1.19.1@sha256:12364fe851b9f17356fc88189fc06d1b521262e04659ec7345975b00c9246a10' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated Qdrant; check Docker Engine.' }
        $temporaryStarted = $true
        $httpMapping = & docker port $temporaryName '6333/tcp'
        if ($LASTEXITCODE -ne 0 -or $httpMapping -notmatch ':(\d+)$') { throw 'Could not determine Qdrant HTTP port.' }
        $httpPort = $Matches[1]
        $grpcMapping = & docker port $temporaryName '6334/tcp'
        if ($LASTEXITCODE -ne 0 -or $grpcMapping -notmatch ':(\d+)$') { throw 'Could not determine Qdrant gRPC port.' }
        $env:QDRANT_HOST = '127.0.0.1'
        $env:QDRANT_GRPC_PORT = $Matches[1]
        $ready = $false
        for ($attempt = 0; $attempt -lt 60; $attempt++) {
            try { if ((Invoke-WebRequest "http://127.0.0.1:$httpPort/healthz" -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { }
            Start-Sleep -Milliseconds 500
        }
        if (-not $ready) { throw 'Isolated Qdrant did not become ready.' }
    }
    if ($AllowRuntime) {
        $qdrantHost = if ($env:QDRANT_HOST) { $env:QDRANT_HOST } else { 'localhost' }
        $qdrantPort = if ($env:QDRANT_GRPC_PORT) { $env:QDRANT_GRPC_PORT } else { '6334' }
        $parsedPort = 0
        if (-not [int]::TryParse($qdrantPort, [ref]$parsedPort) -or $parsedPort -lt 1 -or $parsedPort -gt 65535) { throw 'Invalid QDRANT_GRPC_PORT.' }
        $probe = [System.Net.Sockets.TcpClient]::new()
        try {
            $connection = $probe.ConnectAsync($qdrantHost, $parsedPort)
            if (-not $connection.Wait(3000) -or -not $probe.Connected) { throw 'Qdrant connection failed.' }
        } catch { throw 'Qdrant gRPC is unavailable. Start Qdrant or use -TemporaryQdrant with Docker Engine.' }
        finally { $probe.Dispose() }
    }
    $startedAt = [DateTime]::UtcNow
    & dotnet test (Join-Path $repoRoot 'doc-reader.Tests/doc-reader.Tests.csproj') --no-restore `
        --filter 'FullyQualifiedName~RagEvaluationRunnerTests.ExplicitEvaluationEntryPoint' --verbosity quiet
    if ($LASTEXITCODE -ne 0) {
        if ((Test-Path -LiteralPath $env:GEO_AI_RAG_EVALUATION_REPORT) -and
            (Get-Item -LiteralPath $env:GEO_AI_RAG_EVALUATION_REPORT).LastWriteTimeUtc -ge $startedAt) {
            $reportData = Get-Content -LiteralPath $env:GEO_AI_RAG_EVALUATION_REPORT -Raw | ConvertFrom-Json
            $reportData.results | Where-Object { -not $_.passed } |
                Select-Object id, status, errorCode, @{Name='validation';Expression={$_.validationSteps -join ','}}, evidenceHits, evidenceExpected, noEvidenceMatched |
                Format-Table | Out-Host
            Write-Host "Report: $env:GEO_AI_RAG_EVALUATION_REPORT"
        }
        throw 'RAG evaluation failed; inspect the failed scenarios and report.'
    }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ($temporaryStarted) {
        & docker stop $temporaryName | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not stop temporary Qdrant container $temporaryName; remove it manually." }
    }
}
