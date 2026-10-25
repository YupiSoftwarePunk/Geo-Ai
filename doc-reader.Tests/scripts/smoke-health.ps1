#requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runId = [Guid]::NewGuid().ToString('N')
$containerName = "geo-ai-health-test-$runId"
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tempPath = Join-Path $tempRoot "geo-ai-health-test-$runId"
$databaseRunning = $false
$backend = $null
$stdout = $null
$stderr = $null
$passed = $false

function Assert-Response($Response, [int]$Status) {
    if ([int]$Response.StatusCode -ne $Status) { throw "Expected HTTP $Status, received $($Response.StatusCode)." }
    if ($Response.Headers['X-Request-ID'][0] -ne 'smoke-health') { throw 'Request ID was not preserved.' }
}

try {
    New-Item -ItemType Directory -Path $tempPath | Out-Null
    & dotnet build (Join-Path $repoRoot 'doc-reader/doc-reader.csproj') --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Backend build failed.' }
    & docker run --detach --rm --name $containerName --publish '127.0.0.1::5432' `
        --env POSTGRES_USER=audit --env POSTGRES_DB=audit --env POSTGRES_PASSWORD=audit-only-password `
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

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $backendPort = $listener.LocalEndpoint.Port
    $listener.Stop()
    $baseUrl = "http://127.0.0.1:$backendPort"
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.ArgumentList.Add((Join-Path $repoRoot 'doc-reader/bin/Debug/net10.0/doc-reader.dll'))
    $start.WorkingDirectory = $tempPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $settings = @{
        ConnectionStrings__ChatDatabase = "Host=127.0.0.1;Port=$databasePort;Database=audit;Username=audit;Password=audit-only-password;Timeout=2;Command Timeout=2"
        ASPNETCORE_URLS = $baseUrl
        ASPNETCORE_ENVIRONMENT = 'Production'
        DOTNET_ENVIRONMENT = 'Production'
        START_LOCAL_SERVICES = 'false'
        INITIAL_ADMIN_USERNAME = 'audit'
        INITIAL_ADMIN_PASSWORD = 'audit-only-password'
        AUTH_REQUIRE_HTTPS = 'false'
        DataProtection__KeyPath = (Join-Path $tempPath 'keys')
        DOCUMENT_ROOT = (Join-Path $tempPath 'documents')
        OLLAMA_URL = 'http://127.0.0.1:1'
        QDRANT_HOST = '127.0.0.1'
        QDRANT_HTTP_PORT = '1'
        QDRANT_GRPC_PORT = '1'
        HEALTH_CHECK_TIMEOUT_SECONDS = '1'
    }
    foreach ($entry in $settings.GetEnumerator()) { $start.Environment[$entry.Key] = $entry.Value }
    # Bootstrap settings are conditionally mandatory: verify their failure on a real empty DB.
    $start.Environment['INITIAL_ADMIN_PASSWORD'] = 's3cr3t'
    $invalidBootstrap = [Diagnostics.Process]::Start($start)
    try {
        $invalidOut = $invalidBootstrap.StandardOutput.ReadToEndAsync()
        $invalidError = $invalidBootstrap.StandardError.ReadToEndAsync()
        if (-not $invalidBootstrap.WaitForExit(30000)) { throw 'Invalid bootstrap did not terminate.' }
        $diagnostic = $invalidOut.GetAwaiter().GetResult() + $invalidError.GetAwaiter().GetResult()
        if ($invalidBootstrap.ExitCode -ne 1 -or -not $diagnostic.Contains('INITIAL_ADMIN_PASSWORD') -or
            $diagnostic.Contains('s3cr3t') -or $diagnostic.Contains('Unhandled exception')) {
            throw 'Bootstrap validation did not produce a safe configuration error.'
        }
    } finally {
        if (-not $invalidBootstrap.HasExited) { $invalidBootstrap.Kill($true); $invalidBootstrap.WaitForExit() }
        $invalidBootstrap.Dispose()
    }
    $start.Environment['INITIAL_ADMIN_PASSWORD'] = 'audit-only-password'
    $backend = [Diagnostics.Process]::Start($start)
    $stdout = $backend.StandardOutput.ReadToEndAsync()
    $stderr = $backend.StandardError.ReadToEndAsync()
    $headers = @{ 'X-Request-ID' = 'smoke-health' }
    $live = $null
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($backend.HasExited) { throw 'Backend exited before opening HTTP; see test logs.' }
        try { $live = Invoke-WebRequest "$baseUrl/health/live" -Headers $headers -TimeoutSec 2 -SkipHttpErrorCheck; break }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if ($null -eq $live) { throw 'Backend did not open HTTP.' }
    Assert-Response $live 200
    $readyResponse = Invoke-WebRequest "$baseUrl/health/ready" -Headers $headers -SkipHttpErrorCheck
    Assert-Response $readyResponse 503
    $report = $readyResponse.Content | ConvertFrom-Json
    if ($report.results.postgres.status -ne 'Healthy' -or $report.results.ollama.status -ne 'Unhealthy' -or $report.results.qdrant.status -ne 'Unhealthy') {
        throw 'Unexpected readiness dependency results.'
    }
    $unauthorized = Invoke-WebRequest "$baseUrl/api/auth/me" -Headers $headers -SkipHttpErrorCheck
    Assert-Response $unauthorized 401
    $csrfFailure = Invoke-WebRequest "$baseUrl/api/auth/login" -Method Post -Headers $headers `
        -ContentType 'application/json' -Body '{}' -SkipHttpErrorCheck
    Assert-Response $csrfFailure 400

    # A real session cookie must not make liveness depend on the session database.
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $csrf = Invoke-RestMethod "$baseUrl/api/auth/csrf" -WebSession $session
    Invoke-WebRequest "$baseUrl/api/auth/login" -Method Post -WebSession $session `
        -Headers @{ 'X-CSRF-TOKEN' = $csrf.token } -ContentType 'application/json' `
        -Body '{"username":"audit","password":"audit-only-password"}' | Out-Null
    & docker stop $containerName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not stop test PostgreSQL.' }
    $databaseRunning = $false
    $liveAfterFailure = Invoke-WebRequest "$baseUrl/health/live" -Headers $headers -WebSession $session -SkipHttpErrorCheck
    Assert-Response $liveAfterFailure 200
    $readyAfterFailure = Invoke-WebRequest "$baseUrl/health/ready" -Headers $headers -WebSession $session -SkipHttpErrorCheck
    Assert-Response $readyAfterFailure 503
    if (($readyAfterFailure.Content | ConvertFrom-Json).results.postgres.status -ne 'Unhealthy') { throw 'PostgreSQL outage was not detected.' }
    if ($readyAfterFailure.Content.Contains('audit-only-password')) { throw 'Synthetic password leaked in health response.' }
    $passed = $true
    Write-Output 'PASS: safe invalid-bootstrap diagnostic, standalone backend, migrations/bootstrap, live=200, ready=503 with unavailable AI services, request ID on 200/400/401/503, authenticated live=200 and postgres=Unhealthy after DB shutdown.'
}
finally {
    if ($null -ne $backend) {
        if (-not $backend.HasExited) { $backend.Kill($true); $backend.WaitForExit() }
        if ($null -ne $stdout) { [IO.File]::WriteAllText((Join-Path $tempPath 'stdout.log'), $stdout.GetAwaiter().GetResult()) }
        if ($null -ne $stderr) { [IO.File]::WriteAllText((Join-Path $tempPath 'stderr.log'), $stderr.GetAwaiter().GetResult()) }
        $backend.Dispose()
    }
    if ($databaseRunning) { & docker stop $containerName | Out-Null }
    if ($passed) {
        $resolved = [IO.Path]::GetFullPath($tempPath)
        if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($resolved) -ne "geo-ai-health-test-$runId") { throw 'Unexpected cleanup path.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    } else {
        Write-Output "Test artifacts retained at $tempPath"
    }
}
