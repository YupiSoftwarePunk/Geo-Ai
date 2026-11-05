#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$sensitive = 'synthetic-bearer-token-99 synthetic-private-conversation-99'

# Keep all inputs synthetic. The child script resolves this function before docker.exe.
function docker {
    $global:LASTEXITCODE = 0
    if ($args[0] -eq 'inspect') { '"running" "unhealthy" 2 0 false'; return }
    if ($args -contains 'ps') { 'abcdef123456'; return }
    if ($args -contains 'logs') {
        "fail: Generation failed. RequestId diag-42 ${sensitive}"
        "warn: Generation failed. RequestId diag-420 ${sensitive}"
        return
    }
    if ($args -contains 'curl') {
        @{
            healthStatus = 'Unhealthy'; requestId = $sensitive; detail = $sensitive
            results = @{ qdrant = @{ status = 'Unhealthy'; description = $sensitive }; $sensitive = @{ status = 'Healthy' } }
        } | ConvertTo-Json -Compress -Depth 4
        return
    }
    if ($args -contains 'nvidia-smi') { '0, 40, 1200, 8192'; $sensitive; return }
    if ($args -contains 'sh') {
        $input | Out-Null
        '{"queued":2,"processing":1,"overloaded":3,"queueTimeout":4,"description":"synthetic-bearer-token-99"}'
        return
    }
    throw 'Unexpected Docker call'
}

$json = & (Join-Path $PSScriptRoot 'collect-diagnostics.ps1') -RequestId 'diag-42'
foreach ($value in ($sensitive -split ' ')) {
    if ($json.Contains($value)) { throw 'The diagnostic bundle exposed a synthetic confidential value.' }
}
$report = $json | ConvertFrom-Json
if ($report.containers.Count -ne 4 -or $report.containers[0].containers[0].restarts -ne 2 -or
    $report.containers[0].containers[0].health -ne 'unhealthy' -or $report.containers[0].warningOrErrorLines -ne 2) {
    throw 'The diagnostic bundle omitted container state or error counts.'
}
if ($report.containers[0].requestMatchingLines -ne 1 -or $report.containers[0].requestCategories -notcontains 'inference') {
    throw 'The collector failed to correlate the exact request ID with its error category.'
}
if ($report.health.ready.dependencies.qdrant -ne 'Unhealthy' -or $report.indexingQueue.queued -ne 2 -or
    $report.indexingQueue.processing -ne 1 -or $report.inferenceBackpressure.recordedOverloaded -ne 3 -or
    $report.inferenceBackpressure.recordedQueueTimeout -ne 4 -or $report.gpu[0].usedMiB -ne 1200) {
    throw 'The diagnostic bundle omitted dependency, queue or GPU metrics.'
}
Write-Output 'PASS diagnostic_bundle_excludes_sensitive_values_and_preserves_operational_signals'
