#Requires -Version 7.0
[CmdletBinding()]
param(
    [string[]]$ComposeFile = @(),
    [string]$EnvFile,
    [ValidatePattern('\A[A-Za-z0-9_.-]{1,64}\z')]
    [string]$RequestId,
    [ValidateRange(1, 1000)]
    [int]$LogTail = 200
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
$compose = @('compose', '--project-directory', $root, '--profile', 'certificates', '-f', (Join-Path $root 'compose.yaml'))
foreach ($file in $ComposeFile) { $compose += @('-f', (Resolve-Path -LiteralPath $file).Path) }
if ($EnvFile) { $compose += @('--env-file', (Resolve-Path -LiteralPath $EnvFile).Path) }

function Convert-Json([string[]]$Lines) {
    try { ($Lines -join "`n") | ConvertFrom-Json -AsHashtable -ErrorAction Stop }
    catch { $null }
}

function Get-ContainerSnapshot([string]$Service) {
    $ids = @(& docker @compose ps --all --quiet $Service 2>$null)
    if ($LASTEXITCODE -ne 0) { return @{ service = $Service; probe = 'unavailable' } }
    $containers = foreach ($id in $ids) {
        if ($id -cnotmatch '\A[a-f0-9]{12,64}\z') { continue }
        $format = '{{json .State.Status}} {{if .State.Health}}{{json .State.Health.Status}}{{else}}"none"{{end}} {{.RestartCount}} {{.State.ExitCode}} {{.State.OOMKilled}}'
        $state = & docker inspect --format $format $id 2>$null
        if ($LASTEXITCODE -ne 0 -or $state -cnotmatch '\A"(created|running|paused|restarting|removing|exited|dead)" "(none|starting|healthy|unhealthy)" (\d+) (\d+) (true|false)\z') {
            @{ probe = 'unavailable' }
            continue
        }
        @{
            state = $Matches[1]; health = $Matches[2]; restarts = [long]$Matches[3]
            exitCode = [long]$Matches[4]; oomKilled = $Matches[5] -ceq 'true'
        }
    }

    # Docker can deliver container stderr and its own CLI errors on the same stream.
    # Keep only counts and fixed categories from either stream.
    $errorCount = 0
    $matched = 0
    $categories = [ordered]@{
        inference = 'Inference failed|Generation failed|Agent generation failed|inference_(overloaded|queue_timeout|unavailable|deadline_exceeded|timeout)'
        postgres = 'PostgresException|NpgsqlException|database system is (starting up|shut down)'
        qdrant = 'Qdrant.*(unavailable|failed)|connection refused.*633[34]'
        storage = 'No space left on device|Read-only file system|Stale file handle|DiskFullException'
        application = 'Request failed with [A-Za-z0-9_]+'
    }
    $matchedCategories = [System.Collections.Generic.HashSet[string]]::new()
    $logs = @(& docker @compose logs --no-color --no-log-prefix --tail $LogTail $Service 2>&1)
    $logAvailable = $LASTEXITCODE -eq 0
    if ($logAvailable) {
        $requestPattern = if ($RequestId) {
            '(?:\[RequestId, |\bRequestId(?:[=:] ?| ))' + [regex]::Escape($RequestId) + '(?![A-Za-z0-9_.-])'
        }
        foreach ($line in $logs) {
            $line = [string]$line
            if ($line -match '\b(?:warn|fail|crit):|\[(?:warn|error|crit|alert|emerg)\]|\b(?:WARNING|ERROR|FATAL|PANIC):|level=(?:warn|error|fatal)\b') {
                $errorCount++
            }
            if ($requestPattern -and $line -cmatch $requestPattern) {
                $matched++
                foreach ($category in $categories.Keys) {
                    if ($line -match $categories[$category]) { $null = $matchedCategories.Add($category) }
                }
            }
        }
    }
    @{
        service = $Service; containers = @($containers); logsAvailable = $logAvailable
        warningOrErrorLines = if ($logAvailable) { $errorCount }
        requestMatchingLines = if ($logAvailable -and $RequestId) { $matched }
        requestCategories = @($matchedCategories | Sort-Object)
    }
}

$snapshots = foreach ($service in 'frontend', 'app', 'postgres', 'certbot') { Get-ContainerSnapshot $service }

$health = [ordered]@{}
foreach ($probe in 'live', 'ready') {
    $raw = & docker @compose exec -T app curl --silent --show-error --max-time 8 "http://127.0.0.1:8080/health/$probe" 2>$null
    $parsed = if ($LASTEXITCODE -eq 0) { Convert-Json $raw }
    $status = if ($probe -eq 'ready' -and $parsed.healthStatus) { $parsed.healthStatus } else { $parsed.status }
    $dependencies = [ordered]@{}
    if ($parsed.results -is [System.Collections.IDictionary]) {
        foreach ($name in $parsed.results.Keys) {
            if ($name -cmatch '\A(?:self|postgres|qdrant|ollama|inference|ollama-worker-[0-9]{1,5})\z' -and
                $parsed.results[$name].status -cin @('Healthy','Degraded','Unhealthy')) {
                $dependencies[$name] = $parsed.results[$name].status
            }
        }
    }
    $health[$probe] = @{
        status = if ($status -cin @('Healthy','Degraded','Unhealthy')) { $status } else { 'unavailable' }
        dependencies = $dependencies
    }
}

$sql = @'
SELECT json_build_object(
    'queued', (SELECT count(*) FROM processing_jobs WHERE "Status" = 'Queued'),
    'processing', (SELECT count(*) FROM processing_jobs WHERE "Status" = 'Processing'),
    'overloaded', (SELECT count(*) FROM chat_message_requests WHERE "Failure" = 'Overloaded'),
    'queueTimeout', (SELECT count(*) FROM chat_message_requests WHERE "Failure" = 'QueueTimeout'));
'@
$rawQueue = $sql | & docker @compose exec -T postgres sh -c 'PGCONNECT_TIMEOUT=3 PGOPTIONS="-c statement_timeout=3000 -c default_transaction_read_only=on" PGPASSWORD="$(cat /run/secrets/postgres_password)" exec psql -X -h postgres -U "$POSTGRES_USER" -d "$POSTGRES_DB" -At -v ON_ERROR_STOP=1' 2>$null
$queue = if ($LASTEXITCODE -eq 0) { Convert-Json $rawQueue }
$indexing = if ($queue.queued -is [long] -and $queue.processing -is [long] -and
    $queue.queued -ge 0 -and $queue.processing -ge 0) {
    @{ queued = $queue.queued; processing = $queue.processing }
} else { @{ probe = 'unavailable' } }
$inference = if ($queue.overloaded -is [long] -and $queue.queueTimeout -is [long] -and
    $queue.overloaded -ge 0 -and $queue.queueTimeout -ge 0) {
    @{ recordedOverloaded = $queue.overloaded; recordedQueueTimeout = $queue.queueTimeout }
} else { @{ probe = 'unavailable' } }

$rawGpu = @(& docker @compose exec -T app nvidia-smi --query-gpu=index,utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits 2>$null)
$gpu = if ($LASTEXITCODE -eq 0) {
    foreach ($line in $rawGpu) {
        if ($line -cmatch '\A\s*(\d{1,3}),\s*(\d{1,3}),\s*(\d{1,8}),\s*(\d{1,8})\s*\z') {
            @{ index = [int]$Matches[1]; utilizationPercent = [int]$Matches[2]; usedMiB = [int]$Matches[3]; totalMiB = [int]$Matches[4] }
        }
    }
}

[ordered]@{
    collectedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
    containers = @($snapshots)
    health = $health
    indexingQueue = $indexing
    inferenceBackpressure = $inference
    gpu = if ($gpu) { @($gpu) } else { @{ probe = 'unavailable' } }
} | ConvertTo-Json -Depth 8
