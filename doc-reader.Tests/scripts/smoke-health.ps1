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

function Get-ResponseJson($Response) {
    $json = if ($Response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($Response.Content) } else { $Response.Content }
    return $json | ConvertFrom-Json
}
function Assert-Response($Response, [int]$Status) {
    if ([int]$Response.StatusCode -ne $Status) { throw "Expected HTTP $Status, received $($Response.StatusCode)." }
    if ($Response.Headers['X-Request-ID'][0] -ne 'smoke-health') { throw 'Request ID was not preserved.' }
    if ($Status -ge 400) {
        $errorBody = Get-ResponseJson $Response
        if ($errorBody.status -ne $Status -or $errorBody.requestId -ne 'smoke-health' -or
            [string]::IsNullOrWhiteSpace($errorBody.code) -or $errorBody.type -ne "urn:doc-reader:error:$($errorBody.code)" -or
            $errorBody.detail -or $errorBody.stackTrace -or $errorBody.exception) {
            throw 'Error response does not match the unified contract.'
        }
    }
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
        API_DEFAULT_PAGE_SIZE = '50'
        API_MAX_PAGE_SIZE = '100'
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
    $openApiResponse = Invoke-WebRequest "$baseUrl/openapi/v1.json" -Headers $headers -SkipHttpErrorCheck
    Assert-Response $openApiResponse 200
    $openApi = Get-ResponseJson $openApiResponse
    if ($openApi.openapi -ne '3.1.1' -or -not $openApi.paths.'/api/chats/{chatId}/messages'.post -or
        $openApi.components.schemas.ChatMessageResponse.properties.id.type -ne 'string' -or
        $openApi.components.schemas.ApiErrorResponse.properties.status.type -ne 'integer') {
        throw 'Published OpenAPI does not describe the actual message/error contract.'
    }
    $readyResponse = Invoke-WebRequest "$baseUrl/health/ready" -Headers $headers -SkipHttpErrorCheck
    Assert-Response $readyResponse 503
    $report = Get-ResponseJson $readyResponse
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
    # Exercise the HTTP -> application -> EF adapters against this isolated database.
    function Invoke-CheckedApi([string]$Path, [int]$Expected = 200, [string]$Method = 'GET', $Body = $null, $WebSession = $session) {
        $requestHeaders = @{ 'X-Request-ID' = 'smoke-health' }
        if ($Method -ne 'GET') {
            $requestCsrf = Invoke-RestMethod "$baseUrl/api/auth/csrf" -WebSession $WebSession
            $requestHeaders['X-CSRF-TOKEN'] = $requestCsrf.token
        }
        $arguments = @{
            Uri = "$baseUrl$Path"; Method = $Method; Headers = $requestHeaders
            WebSession = $WebSession; SkipHttpErrorCheck = $true; TimeoutSec = 30
        }
        if ($null -ne $Body) { $arguments.ContentType = 'application/json'; $arguments.Body = ($Body | ConvertTo-Json -Compress) }
        $response = Invoke-WebRequest @arguments
        Assert-Response $response $Expected
        return $response
    }
    Invoke-CheckedApi '/' | Out-Null
    $admin = (Invoke-CheckedApi '/api/auth/me').Content | ConvertFrom-Json
    Invoke-CheckedApi "/api/users/$($admin.id)" 403 DELETE | Out-Null
    $user = (Invoke-CheckedApi '/api/users' 201 POST @{ username = 'regular'; password = 'synthetic-user-password'; role = 'user' }).Content | ConvertFrom-Json
    Invoke-CheckedApi '/api/users' 409 POST @{ username = 'REGULAR'; password = 'synthetic-user-password'; role = 'user' } | Out-Null
    $adminChat = (Invoke-CheckedApi '/api/chats' 201 POST @{ title = 'Admin chat' }).Content | ConvertFrom-Json
    $secondAdminChat = (Invoke-CheckedApi '/api/chats' 201 POST @{ title = 'Admin second' }).Content | ConvertFrom-Json
    $thirdAdminChat = (Invoke-CheckedApi '/api/chats' 201 POST @{ title = 'Admin third' }).Content | ConvertFrom-Json
    $chatPage = Invoke-CheckedApi '/api/chats?limit=1'
    if ($chatPage.Headers['X-Has-More'][0] -ne 'true' -or $chatPage.Headers['X-Next-Offset'][0] -ne '1') { throw 'SQL chat list page metadata failed.' }
    $nextChatPage = (Invoke-CheckedApi '/api/chats?offset=1&limit=1').Content | ConvertFrom-Json
    if ($nextChatPage[0].id -ne $secondAdminChat.id) { throw 'SQL chat offset/order failed.' }
    $userPage = Invoke-CheckedApi '/api/users?limit=1'
    if ($userPage.Headers['X-Next-Offset'][0] -ne '1') { throw 'SQL user page metadata failed.' }
    $nextUserPage = (Invoke-CheckedApi '/api/users?offset=1&limit=1').Content | ConvertFrom-Json
    if ($nextUserPage[0].id -ne $user.id) { throw 'SQL user offset/order failed.' }
    $regularSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    Invoke-CheckedApi '/api/auth/login' 200 POST @{ username = 'regular'; password = 'synthetic-user-password' } $regularSession | Out-Null
    Invoke-CheckedApi '/api/users' 403 GET $null $regularSession | Out-Null
    Invoke-CheckedApi "/api/chats/$($adminChat.id)" 404 GET $null $regularSession | Out-Null
    Invoke-CheckedApi "/api/chats/$($adminChat.id)/messages" 404 GET $null $regularSession | Out-Null
    Invoke-CheckedApi "/api/chats/$($adminChat.id)" 404 DELETE $null $regularSession | Out-Null
    $userChat = (Invoke-CheckedApi '/api/chats' 201 POST @{ title = 'User chat' } $regularSession).Content | ConvertFrom-Json
    $userChats = (Invoke-CheckedApi '/api/chats' 200 GET $null $regularSession).Content | ConvertFrom-Json
    if (@($userChats).Count -ne 1 -or $userChats[0].id -ne $userChat.id) { throw 'Chat ownership filter failed.' }
    # Exercise MVC DTO validation against the real backend and database.
    Invoke-CheckedApi "/api/chats/$($adminChat.id)/messages" 404 POST @{ prompt = 'hello'; useDocuments = $false; contextTokens = 1024 } $regularSession | Out-Null
    $dtoChat = (Invoke-CheckedApi '/api/chats' 201 POST @{ title = 'DTO validation' } $regularSession).Content | ConvertFrom-Json
    Invoke-CheckedApi "/api/chats/$($dtoChat.id)/messages" 400 POST @{ prompt = 'hello'; useDocuments = $false; contextTokens = 4097 } $regularSession | Out-Null
    $dtoMessages = (Invoke-CheckedApi "/api/chats/$($dtoChat.id)/messages" 200 GET $null $regularSession).Content | ConvertFrom-Json
    if (@($dtoMessages).Count -ne 0) { throw 'Invalid DTO wrote messages.' }
    # An unavailable model must produce a controlled 503, not a DTO metadata 500.
    Invoke-CheckedApi "/api/chats/$($dtoChat.id)/messages" 503 POST @{ prompt = 'hello'; useDocuments = $false; contextTokens = 1024 } $regularSession | Out-Null
    $dtoMessages = (Invoke-CheckedApi "/api/chats/$($dtoChat.id)/messages" 200 GET $null $regularSession).Content | ConvertFrom-Json
    if (@($dtoMessages).Count -ne 2 -or $dtoMessages[0].status -ne 'completed' -or $dtoMessages[1].status -ne 'failed') {
        throw 'Valid DTO did not reach generation and persist its failure.'
    }
    Invoke-CheckedApi "/api/chats/$($dtoChat.id)" 204 DELETE $null $regularSession | Out-Null
    # Seed deterministic message content for SQL cursor/order assertions.
    $seed = @"
INSERT INTO chat_messages ("ChatId", "Role", "Content", "CreatedAtUtc", "UsedDocuments", "DocumentsSearched", "Sources", "Status")
VALUES ('$($userChat.id)', 'User', 'first', now(), false, 0, ARRAY[]::text[], 'Completed'),
       ('$($userChat.id)', 'Assistant', 'answer', now(), false, 0, ARRAY[]::text[], 'Completed'),
       ('$($userChat.id)', 'User', 'next', now(), false, 0, ARRAY[]::text[], 'Completed');
"@
    $seed | & docker exec -i $containerName psql -U audit -d audit -v ON_ERROR_STOP=1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed test messages.' }
    $firstPageResponse = Invoke-CheckedApi "/api/chats/$($userChat.id)/messages?limit=2" 200 GET $null $regularSession
    $page = $firstPageResponse.Content | ConvertFrom-Json
    if (@($page).Count -ne 2 -or $page[0].content -ne 'answer' -or $page[1].content -ne 'next') { throw 'Message pagination/order changed.' }
    if ($firstPageResponse.Headers['X-Has-More'][0] -ne 'true' -or $firstPageResponse.Headers['X-Next-Cursor'][0] -ne $page[0].id) {
        throw 'Message next-cursor headers are incorrect.'
    }
    Invoke-CheckedApi "/api/chats/$($userChat.id)/messages?limit=0" 400 GET $null $regularSession | Out-Null
    Invoke-CheckedApi '/api/chats/not-a-uuid' 400 GET $null $regularSession | Out-Null
    $older = (Invoke-CheckedApi "/api/chats/$($userChat.id)/messages?beforeMessageId=$($page[0].id)&limit=2" 200 GET $null $regularSession).Content | ConvertFrom-Json
    if (@($older).Count -ne 1 -or $older[0].content -ne 'first') { throw 'Message cursor changed.' }
    $largeIds = @"
INSERT INTO chat_messages ("Id", "ChatId", "Role", "Content", "CreatedAtUtc", "UsedDocuments", "DocumentsSearched", "Sources", "Status")
VALUES (9007199254740993, '$($userChat.id)', 'User', 'large-id', now(), false, 0, ARRAY[]::text[], 'Completed'),
       (9223372036854775807, '$($userChat.id)', 'Assistant', 'max-id', now(), false, 0, ARRAY[]::text[], 'Completed');
"@
    $largeIds | & docker exec -i $containerName psql -U audit -d audit -v ON_ERROR_STOP=1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed Int64 boundary IDs.' }
    $largeResponse = Invoke-CheckedApi "/api/chats/$($userChat.id)/messages?limit=1" 200 GET $null $regularSession
    $largePage = $largeResponse.Content | ConvertFrom-Json
    if ($largePage[0].id -isnot [string] -or $largePage[0].id -cne '9223372036854775807') { throw 'Int64 ID was not serialized losslessly as a string.' }
    $nextCursor = $largeResponse.Headers['X-Next-Cursor'][0]
    if ($nextCursor -cne '9223372036854775807') { throw 'Int64 cursor was truncated.' }
    $largeOlder = (Invoke-CheckedApi "/api/chats/$($userChat.id)/messages?limit=1&beforeMessageId=$nextCursor" 200 GET $null $regularSession).Content | ConvertFrom-Json
    if ($largeOlder[0].id -isnot [string] -or $largeOlder[0].id -cne '9007199254740993') { throw 'Int64 cursor did not fetch the earlier row.' }
    $adminLarge = (Invoke-CheckedApi "/api/users/$($user.id)/chats/$($userChat.id)/messages?limit=1").Content | ConvertFrom-Json
    if ($adminLarge[0].id -cne '9223372036854775807') { throw 'Admin history changed the Int64 ID.' }
    Invoke-CheckedApi "/api/users/$($user.id)/chats" | Out-Null
    Invoke-CheckedApi "/api/users/$($user.id)/chats/$($userChat.id)/messages" | Out-Null
    Invoke-CheckedApi '/query' 400 POST @{ prompt = ' '; useDocuments = $false } | Out-Null
    $noDocuments = Invoke-CheckedApi '/query' 400 POST @{ prompt = 'hello'; useDocuments = $true }
    if ((Get-ResponseJson $noDocuments).supportedExtensions -notcontains '.txt') { throw 'Document query contract changed.' }
    $modelFailure = Invoke-CheckedApi '/query' 503 POST @{ prompt = 'hello'; useDocuments = $false }
    # PowerShell can treat application/problem+json as binary content.
    $problemText = if ($modelFailure.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($modelFailure.Content) } else { $modelFailure.Content }
    $problem = $problemText | ConvertFrom-Json
    if ($problem.title -ne 'The document query could not be completed.' -or $problem.requestId -ne 'smoke-health' -or $problem.detail) {
        throw 'Unexpected query ProblemDetails contract.'
    }
    Invoke-CheckedApi '/api/auth/logout' 204 POST $null $regularSession | Out-Null
    Invoke-CheckedApi '/api/auth/me' 401 GET $null $regularSession | Out-Null
    Invoke-CheckedApi '/api/auth/login' 200 POST @{ username = 'regular'; password = 'synthetic-user-password' } $regularSession | Out-Null
    Invoke-CheckedApi "/api/users/$($user.id)" 204 DELETE | Out-Null
    Invoke-CheckedApi '/api/auth/me' 401 GET $null $regularSession | Out-Null
    Invoke-CheckedApi "/api/users/$($user.id)/chats" 404 | Out-Null
    Invoke-CheckedApi "/api/chats/$($adminChat.id)" 204 DELETE | Out-Null
    Invoke-CheckedApi "/api/chats/$($adminChat.id)" 404 | Out-Null
    & docker stop $containerName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not stop test PostgreSQL.' }
    $databaseRunning = $false
    $liveAfterFailure = Invoke-WebRequest "$baseUrl/health/live" -Headers $headers -WebSession $session -SkipHttpErrorCheck
    Assert-Response $liveAfterFailure 200
    $readyAfterFailure = Invoke-WebRequest "$baseUrl/health/ready" -Headers $headers -WebSession $session -SkipHttpErrorCheck
    Assert-Response $readyAfterFailure 503
    if ((Get-ResponseJson $readyAfterFailure).results.postgres.status -ne 'Unhealthy') { throw 'PostgreSQL outage was not detected.' }
    if ((Get-ResponseJson $readyAfterFailure | ConvertTo-Json -Depth 8).Contains('audit-only-password')) { throw 'Synthetic password leaked in health response.' }
    $passed = $true
    Write-Output 'PASS: published OpenAPI 3.1, SQL pagination/cursor headers and lossless Int64 message IDs, message DTO validation and generation failure, account CRUD/conflicts, roles and chat ownership, logout/session revocation, query contracts/errors, safe invalid-bootstrap diagnostic, standalone backend, migrations/bootstrap, live=200, ready=503 with unavailable AI services, request ID on 200/400/401/503, authenticated live=200 and postgres=Unhealthy after DB shutdown.'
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
