#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_.-]*$')][string]$ServiceContainer = 'doc-reader-app-1',
    [string]$ChatModel = 'qwen3.5:4b',
    [switch]$SkipBrowser
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repoRoot 'scripts/deployment-settings.ps1')
$runId = [Guid]::NewGuid().ToString('N')
$backendName = "geo-ai-be07-api-$runId"
$databaseName = "geo-ai-be07-db-$runId"
$proxyName = "geo-ai-be07-proxy-$runId"
$publishPath = Join-Path $repoRoot "doc-reader/obj/be07-$runId"
$reportPath = Join-Path $repoRoot "doc-reader.Tests/TestResults/be07-real-$runId.json"
$browserReport = Join-Path $repoRoot "doc-reader.Tests/TestResults/be07-browser-$runId.json"
$password = "be07-$runId-password" # Synthetic disposable account only.
$databasePort = Get-Random -Minimum 30000 -Maximum 44000
$apiPort = Get-Random -Minimum 45000 -Maximum 59000
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $proxyPort = $listener.LocalEndpoint.Port; $listener.Stop()
$client = $null
$handler = $null
$secrets = [Collections.Generic.List[string]]::new()
$secrets.Add($password)
$checks = [Collections.Generic.List[object]]::new()
$backendStarted = $databaseStarted = $proxyStarted = $false
$passed = $false
$published = $false
$revision = (& git -C $repoRoot rev-parse HEAD)
$scriptHash = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
$browserHash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'check-inference-browser.mjs') -Algorithm SHA256).Hash

function New-AuditRequest([string]$Method, [string]$Path, $Body = $null) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), "backend$Path")
    $request.Headers.Add('X-Request-ID', "be07-$runId")
    if ($Method -notin @('GET', 'HEAD')) {
        $csrf = Invoke-AuditApi '/api/auth/csrf'
        $secrets.Add([string]$csrf.token)
        $request.Headers.Add('X-CSRF-TOKEN', [string]$csrf.token)
    }
    if ($null -ne $Body) { $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json') }
    return $request
}
function Read-AuditResponse($Response, [int]$Expected) {
    $text = $Response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if ([int]$Response.StatusCode -ne $Expected) { throw "Unexpected HTTP $([int]$Response.StatusCode), expected $Expected." }
    if ($Response.Headers.GetValues('X-Request-ID') -notcontains "be07-$runId") { throw 'Request ID was lost.' }
    if ($text.Contains($password) -or $text.Contains('stackTrace')) { throw 'Unsafe API response.' }
    if ($text) { return ConvertFrom-Json -InputObject $text -NoEnumerate }
}
function Invoke-AuditApi([string]$Path, [int]$Expected = 200, [string]$Method = 'GET', $Body = $null) {
    $request = New-AuditRequest $Method $Path $Body
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try { return Read-AuditResponse $response $Expected } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}
function Check-Logs {
    if (-not $backendStarted) { return }
    foreach ($cookie in $handler.CookieContainer.GetCookies($client.BaseAddress)) { if ($cookie.Value.Length -gt 20) { $secrets.Add($cookie.Value) } }
    $logs = (& docker logs $backendName 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect isolated backend logs.' }
    foreach ($secret in $secrets) { if ($secret.Length -gt 0 -and $logs.Contains($secret)) { throw 'Credential/token appeared in backend logs.' } }
}
function Start-AuditBackend([string]$Model, [int]$Deadline = 600, [int]$QueueCapacity = 4, [int]$QueueWait = 60) {
    if ($backendStarted) {
        Check-Logs
        $client.Dispose(); $handler.Dispose()
        & docker rm --force --volumes $backendName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not remove isolated backend.' }
        $script:backendStarted = $false
    }
    & docker run --detach --rm --name $backendName --network "container:$ServiceContainer" --no-healthcheck `
        --mount "type=bind,source=$publishPath,target=/audit,readonly" --workdir /tmp `
        --env "ConnectionStrings__ChatDatabase=Host=127.0.0.1;Port=$databasePort;Database=audit;Username=audit;Password=$password" `
        --env "ASPNETCORE_URLS=http://0.0.0.0:$apiPort" --env ASPNETCORE_ENVIRONMENT=Production --env DOTNET_ENVIRONMENT=Production `
        --env START_LOCAL_SERVICES=false --env INITIAL_ADMIN_USERNAME=be07-audit --env "INITIAL_ADMIN_PASSWORD=$password" `
        --env AUTH_REQUIRE_HTTPS=true --env "TRUSTED_PROXY_NETWORKS=$trustedNetwork" `
        --env DataProtection__KeyPath=/tmp/be07-keys --env DOCUMENT_ROOT=/tmp/be07-documents `
        --env OLLAMA_URL=http://127.0.0.1:11434 --env "OLLAMA_MODEL=$Model" --env OLLAMA_CONTEXT_LENGTH=4096 `
        --env OLLAMA_GPU_LAYERS=0 --env OLLAMA_THINK=false --env OLLAMA_REQUEST_TIMEOUT_SECONDS=600 `
        --env INFERENCE_MAX_CONCURRENT_REQUESTS=1 --env "INFERENCE_QUEUE_CAPACITY=$QueueCapacity" `
        --env "INFERENCE_QUEUE_TIMEOUT_SECONDS=$QueueWait" --env "INFERENCE_DEADLINE_SECONDS=$Deadline" `
        --env QDRANT_HOST=127.0.0.1 --env QDRANT_HTTP_PORT=6333 --env QDRANT_GRPC_PORT=6334 `
        --env "QDRANT_COLLECTION=be07-unused-$runId" --entrypoint dotnet $image /audit/doc-reader.dll | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start isolated backend.' }
    $script:backendStarted = $true
    $script:handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false; $handler.AllowAutoRedirect = $false
    $script:client = [Net.Http.HttpClient]::new($handler)
    $client.BaseAddress = [uri]"https://localhost:$proxyPort/"
    $client.Timeout = [TimeSpan]::FromSeconds(650)
    $ready = $false
    $lastFailure = ''
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        try { $null = Invoke-AuditApi '/api/auth/me' 401; $ready = $true; break } catch { $lastFailure = $_.Exception.Message; Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) {
        # Synthetic setup only; sanitize its password before printing bounded startup diagnostics.
        $startupLog = ((& docker logs --tail 12 $backendName 2>&1) -join "`n").Replace($password, '[redacted]')
        $proxyLog = ((& docker logs --tail 8 $proxyName 2>&1) -join "`n").Replace($password, '[redacted]')
        throw "Isolated HTTPS startup failed: $lastFailure`n$startupLog`n$proxyLog"
    }
    # Readiness is intentionally private in Nginx; never widen its browser allowlist.
    & docker exec $backendName curl -fsS "http://127.0.0.1:$apiPort/health/ready" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Private readiness check failed.' }
    Invoke-AuditApi '/api/auth/login' 200 POST @{ username = 'be07-audit'; password = $password } | Out-Null
}
function New-AuditChat { return Invoke-AuditApi '/api/chats' 201 POST @{ title = 'BE07 synthetic acceptance' } }
function Assert-Failed($ChatId) {
    $history = Invoke-AuditApi "/api/chats/$ChatId/messages"
    if ($history.Count -ne 2 -or @($history | Where-Object status -eq 'pending').Count -ne 0 -or $history[-1].status -ne 'failed') { throw 'Message did not reach failed state.' }
}

try {
    $configuration = Read-DeploymentConfiguration (Get-DeploymentComposeArguments)
    if ($configuration.services.frontend.environment.PUBLIC_HOST -ne 'localhost') { throw 'Local acceptance requires a trusted localhost certificate.' }
    $tls = ($configuration.services.frontend.volumes | Where-Object target -eq '/etc/nginx/tls').source
    $trustedNetwork = [string]$configuration.services.app.environment.TRUSTED_PROXY_NETWORKS
    $image = & docker inspect --format '{{.Image}}' $ServiceContainer
    if ($LASTEXITCODE -ne 0) { throw 'Source runtime container is unavailable.' }
    $frontendId = & docker compose ps -q frontend
    $frontendImage = & docker inspect --format '{{.Image}}' $frontendId
    if ($LASTEXITCODE -ne 0) { throw 'Existing frontend image is required for the HTTPS acceptance proxy.' }
    $tags = (& docker exec $ServiceContainer curl -fsS http://127.0.0.1:11434/api/tags) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $ChatModel -notin @($tags.models.name)) { throw 'Requested model is not installed; no weights will be downloaded.' }
    $modelDigest = [string]($tags.models | Where-Object name -eq $ChatModel | Select-Object -First 1).digest
    $runtimeVersion = (& docker exec $ServiceContainer ollama --version) -join ' '
    & dotnet publish (Join-Path $repoRoot 'doc-reader/doc-reader.csproj') -c Release --no-restore --nologo -p:UseAppHost=false -o $publishPath
    if ($LASTEXITCODE -ne 0) { throw 'Fresh backend publish failed.' }
    $published = $true
    if (Test-Path (Join-Path $publishPath '.env')) { throw 'Publish contains an environment file.' }
    [IO.Directory]::CreateDirectory((Split-Path $reportPath)) | Out-Null
    & docker run --detach --rm --name $databaseName --network "container:$ServiceContainer" `
        --env POSTGRES_USER=audit --env POSTGRES_DB=audit --env "POSTGRES_PASSWORD=$password" `
        'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873' postgres -p $databasePort | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Isolated PostgreSQL could not start.' }
    $databaseStarted = $true
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $databaseName pg_isready -h 127.0.0.1 -p $databasePort -U audit -d audit *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }; Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Isolated PostgreSQL did not become ready.' }
    & docker run --detach --rm --name $proxyName --network $configuration.networks.edge.name `
        --publish "127.0.0.1:${proxyPort}:443" --mount "type=bind,source=$tls,target=/etc/nginx/tls,readonly" `
        --env "BACKEND_ADDRESS=${ServiceContainer}:$apiPort" --env PUBLIC_HOST=localhost --env "PUBLIC_HTTPS_PORT=$proxyPort" $frontendImage | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Isolated HTTPS proxy could not start.' }
    $proxyStarted = $true
    & docker network connect $configuration.networks.frontend.name $proxyName
    if ($LASTEXITCODE -ne 0) { throw 'Isolated HTTPS proxy could not reach the backend network.' }

    Start-AuditBackend $ChatModel
    $chat = New-AuditChat
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $answer = Invoke-AuditApi "/api/chats/$($chat.id)/messages" 200 POST @{ prompt = 'Ответь только одним русским словом: Привет'; useDocuments = $false }
    if ($answer.status -ne 'completed' -or $answer.content -notmatch '[А-Яа-яЁё]') { throw 'Real runtime did not produce a completed Russian response.' }
    $checks.Add(@{ check = 'real-russian-response'; passed = $true; elapsedSeconds = [math]::Round($timer.Elapsed.TotalSeconds, 2); responseCharacters = $answer.content.Length })
    Write-Output 'PASS: real Russian response through fresh backend, HTTPS, cookie/CSRF and temporary PostgreSQL.'

    if (-not $SkipBrowser) {
        $previousBrowserValues = @{}
        foreach ($name in @('BE07_BROWSER_URL', 'BE07_BROWSER_PASSWORD', 'BE07_BROWSER_REPORT', 'BE07_BROWSER_BACKEND')) { $previousBrowserValues[$name] = [Environment]::GetEnvironmentVariable($name) }
        try {
            $env:BE07_BROWSER_URL = $client.BaseAddress.AbsoluteUri; $env:BE07_BROWSER_PASSWORD = $password; $env:BE07_BROWSER_REPORT = $browserReport
            $env:BE07_BROWSER_BACKEND = $backendName
            & node (Join-Path $PSScriptRoot 'check-inference-browser.mjs')
            if ($LASTEXITCODE -ne 0) { throw 'Browser acceptance failed; inspect browser diagnostics and local certificate trust. No TLS verification bypass is permitted.' }
            $checks.Add(@{ check = 'real-browser-backend-only'; passed = $true; evidence = [IO.Path]::GetFileName($browserReport) })
        } finally { foreach ($name in $previousBrowserValues.Keys) { [Environment]::SetEnvironmentVariable($name, $previousBrowserValues[$name]) } }
    }

    Start-AuditBackend "missing-be07-$runId"
    $chat = New-AuditChat
    $errorBody = Invoke-AuditApi "/api/chats/$($chat.id)/messages" 503 POST @{ prompt = 'Проверка отказа'; useDocuments = $false }
    if ($errorBody.code -ne 'inference_unavailable') { throw 'Runtime rejection did not produce inference_unavailable.' }
    Assert-Failed $chat.id
    $checks.Add(@{ check = 'real-runtime-rejection'; passed = $true; code = $errorBody.code })
    Write-Output 'PASS: missing installed alias is rejected, no download, saved message is failed.'

    Start-AuditBackend $ChatModel -Deadline 1 -QueueWait 1
    $chat = New-AuditChat
    $longPrompt = 'Напиши 200 отдельных пронумерованных строк о географии. Каждая строка содержит отдельное развёрнутое предложение. Не сокращай список.'
    $errorBody = Invoke-AuditApi "/api/chats/$($chat.id)/messages" 503 POST @{ prompt = $longPrompt; useDocuments = $false }
    if ($errorBody.code -ne 'inference_deadline_exceeded') { throw 'Fault-injection deadline did not produce its expected error.' }
    Assert-Failed $chat.id
    $checks.Add(@{ check = 'real-deadline'; passed = $true; testDeadlineSeconds = 1; code = $errorBody.code })
    Write-Output 'PASS: finite deadline cancels an actual model request and persists failed.'

    Start-AuditBackend $ChatModel -Deadline 30 -QueueCapacity 0 -QueueWait 1
    $chat = New-AuditChat
    $request = New-AuditRequest POST "/api/chats/$($chat.id)/messages" @{ prompt = $longPrompt; useDocuments = $false }
    $cancellation = [Threading.CancellationTokenSource]::new()
    $pending = $client.SendAsync($request, $cancellation.Token)
    try {
        $observed = $false
        for ($attempt = 0; $attempt -lt 50; $attempt++) {
            $history = Invoke-AuditApi "/api/chats/$($chat.id)/messages"
            if (@($history | Where-Object status -eq 'pending').Count -gt 0) { $observed = $true; break }
            if ($pending.IsCompleted) { break }; Start-Sleep -Milliseconds 100
        }
        if (-not $observed) { throw 'Could not observe a running request for overload/cancellation.' }
        $errorBody = Invoke-AuditApi '/query' 503 POST @{ prompt = 'Не должен выполняться'; useDocuments = $false }
        if ($errorBody.code -ne 'inference_overloaded') { throw 'Real overload did not reject the additional request.' }
        $cancellation.Cancel()
        $aborted = $false
        try { $null = $pending.GetAwaiter().GetResult() } catch { if ($pending.IsCanceled -or $_.Exception.GetBaseException() -is [OperationCanceledException]) { $aborted = $true } else { throw } }
        if (-not $aborted) { throw 'Client cancellation did not abort the HTTP request.' }
        $failed = $false
        for ($attempt = 0; $attempt -lt 50; $attempt++) { try { Assert-Failed $chat.id; $failed = $true; break } catch { Start-Sleep -Milliseconds 100 } }
        if (-not $failed) { throw 'Aborted request left a pending message.' }
    } finally { $cancellation.Cancel(); $cancellation.Dispose(); $request.Dispose() }
    $recovered = Invoke-AuditApi '/query' 200 POST @{ prompt = 'Ответь одним русским словом: Привет'; useDocuments = $false }
    if ($recovered.answer -notmatch '[А-Яа-яЁё]') { throw 'Admission/runtime did not recover after abort.' }
    $checks.Add(@{ check = 'real-overload-and-client-abort'; passed = $true; testQueueCapacity = 0; recovered = $true })
    Write-Output 'PASS: real overload returns inference_overloaded; client abort persists failed; next Russian request succeeds.'
    Check-Logs
    $checks.Add(@{ check = 'backend-log-secret-exclusion'; passed = $true })
    Write-Output 'PASS: used test credentials/cookies/CSRF tokens are absent from backend logs.'
    $passed = $true
}
finally {
    $report = @{ passed = $passed; timestampUtc = [DateTime]::UtcNow.ToString('O'); model = $ChatModel; runtime = 'existing Ollama';
        completeAcceptance = ($passed -and -not $SkipBrowser); modelDigest = $modelDigest; runtimeVersion = $runtimeVersion; backendRevision = $revision;
        scriptSha256 = $scriptHash; browserScriptSha256 = $browserHash;
        gpuLayers = 0; contextTokens = 4096; freshBackendPublish = $published; syntheticAccountAndData = $true; browserSkipped = [bool]$SkipBrowser;
        physicalGpuAbortProven = $false; checks = $checks.ToArray() }
    [IO.Directory]::CreateDirectory((Split-Path $reportPath)) | Out-Null
    [IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 8) + "`n")
    if ($null -ne $client) { $client.Dispose() }; if ($null -ne $handler) { $handler.Dispose() }
    foreach ($entry in @(@{ started = $proxyStarted; name = $proxyName }, @{ started = $backendStarted; name = $backendName }, @{ started = $databaseStarted; name = $databaseName })) {
        if ($entry.started) { & docker rm --force --volumes $entry.name | Out-Null }
    }
    Write-Output "Acceptance report: $reportPath"
}
