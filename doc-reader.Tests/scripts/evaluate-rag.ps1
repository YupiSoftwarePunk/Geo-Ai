#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Profile,
    [Parameter(Mandatory)][string]$Report,
    [string]$PreviousReport,
    [switch]$AllowRuntime
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$names = @('GEO_AI_RAG_EVALUATION_PROFILE', 'GEO_AI_RAG_EVALUATION_REPORT', 'GEO_AI_RAG_EVALUATION_PREVIOUS', 'GEO_AI_ALLOW_RUNTIME_EVALUATION')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:GEO_AI_RAG_EVALUATION_PROFILE = (Resolve-Path -LiteralPath $Profile).Path
    $env:GEO_AI_RAG_EVALUATION_REPORT = [IO.Path]::GetFullPath($Report)
    $env:GEO_AI_RAG_EVALUATION_PREVIOUS = if ($PreviousReport) { (Resolve-Path -LiteralPath $PreviousReport).Path } else { $null }
    if ($env:GEO_AI_RAG_EVALUATION_REPORT -eq $env:GEO_AI_RAG_EVALUATION_PROFILE -or
        ($env:GEO_AI_RAG_EVALUATION_PREVIOUS -and $env:GEO_AI_RAG_EVALUATION_REPORT -eq $env:GEO_AI_RAG_EVALUATION_PREVIOUS)) {
        throw 'Report must differ from the profile and previous report paths.'
    }
    $env:GEO_AI_ALLOW_RUNTIME_EVALUATION = if ($AllowRuntime) { '1' } else { $null }
    & dotnet test (Join-Path $repoRoot 'doc-reader.Tests/doc-reader.Tests.csproj') --no-restore `
        --filter 'FullyQualifiedName~RagEvaluationRunnerTests.ExplicitEvaluationEntryPoint' --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'RAG evaluation failed; inspect the report if one was produced.' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}
