#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$ServiceContainer = 'doc-reader-app-1',
    [string]$ChatModel = 'qwen3.5:4b',
    [string]$EmbeddingModel = 'nomic-embed-text',
    [ValidateRange(1, 3600)][int]$RequestTimeoutSeconds = 300
)

# Opt-in integration check: reuses installed Ollama/Qdrant, never their application database or document collection.
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runId = [Guid]::NewGuid().ToString('N')
$backendName = "geo-ai-model-test-$runId"
$databaseName = "geo-ai-model-db-$runId"
$collection = "model-audit-$runId"
$publishPath = Join-Path $repoRoot "doc-reader/obj/model-audit-$runId"
$databasePort = Get-Random -Minimum 30000 -Maximum 45000
$apiPort = Get-Random -Minimum 45001 -Maximum 60000
$backendStarted = $false
$databaseStarted = $false
$passed = $false

function Invoke-AuditApi([string]$Path, [int]$Expected = 200, [string]$Method = 'GET', $Body = $null) {
    $arguments = @('exec', '-i', $backendName, 'curl', '--silent', '--show-error', '--max-time', "$RequestTimeoutSeconds",
        '--cookie', '/tmp/audit-cookies', '--cookie-jar', '/tmp/audit-cookies',
        '--header', 'X-Request-ID: real-model-audit', '--write-out', '\n%{http_code}', '--request', $Method)
    if ($Method -ne 'GET') {
        $csrf = Invoke-AuditApi '/api/auth/csrf'
        $arguments += @('--header', "X-CSRF-TOKEN: $($csrf.token)")
    }
    $arguments += @("http://127.0.0.1:$apiPort$Path")
    if ($null -ne $Body) {
        $arguments += @('--header', 'Content-Type: application/json', '--data-binary', '@-')
        $output = ($Body | ConvertTo-Json -Compress -Depth 10) | & docker @arguments
    } else { $output = & docker @arguments }
    if ($LASTEXITCODE -ne 0) { throw "Request failed: $Method $Path" }
    $lines = @($output)
    $status = [int]$lines[-1]
    if ($status -ne $Expected) { throw "Expected HTTP $Expected, received $status for $Method $Path." }
    $json = $lines[0..($lines.Count - 2)] -join "`n"
    if (-not [string]::IsNullOrWhiteSpace($json)) { return ConvertFrom-Json -InputObject $json -NoEnumerate }
}

try {
    $image = & docker inspect --format '{{.Image}}' $ServiceContainer
    if ($LASTEXITCODE -ne 0) { throw 'The service container must already be running with installed models.' }
    & docker exec $ServiceContainer curl -fsS http://127.0.0.1:11434/api/tags | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Ollama is not available inside the service container.' }
    & docker exec $ServiceContainer curl -fsS http://127.0.0.1:6333/healthz | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Qdrant is not available inside the service container.' }

    & dotnet publish (Join-Path $repoRoot 'doc-reader/doc-reader.csproj') -c Release --no-restore --nologo -p:UseAppHost=false -o $publishPath
    if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed.' }
    if (Test-Path (Join-Path $publishPath '.env')) { throw 'A local environment file was included in publish output.' }

    # Share only the existing network namespace: loopback Ollama/Qdrant remain accessible.
    # New PostgreSQL owns its temporary storage; no application volumes are mounted.
    & docker run --detach --rm --name $databaseName --network "container:$ServiceContainer" `
        --env POSTGRES_USER=audit --env POSTGRES_DB=audit --env POSTGRES_PASSWORD=audit-only-password `
        'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873' postgres -p $databasePort | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Test PostgreSQL could not start.' }
    $databaseStarted = $true
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $databaseName pg_isready -h 127.0.0.1 -p $databasePort -U audit -d audit *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Test PostgreSQL did not become ready.' }

    & docker run --detach --rm --name $backendName --network "container:$ServiceContainer" --no-healthcheck `
        --mount "type=bind,source=$publishPath,target=/audit,readonly" --workdir /tmp `
        --env "ConnectionStrings__ChatDatabase=Host=127.0.0.1;Port=$databasePort;Database=audit;Username=audit;Password=audit-only-password" `
        --env "ASPNETCORE_URLS=http://127.0.0.1:$apiPort" --env ASPNETCORE_ENVIRONMENT=Production --env DOTNET_ENVIRONMENT=Production `
        --env START_LOCAL_SERVICES=false --env INITIAL_ADMIN_USERNAME=audit --env INITIAL_ADMIN_PASSWORD=audit-only-password `
        --env AUTH_REQUIRE_HTTPS=false --env DataProtection__KeyPath=/tmp/audit-keys --env DOCUMENT_ROOT=/tmp/audit-documents `
        --env OLLAMA_URL=http://127.0.0.1:11434 --env "OLLAMA_MODEL=$ChatModel" --env "OLLAMA_EMBEDDING_MODEL=$EmbeddingModel" `
        --env "OLLAMA_REQUEST_TIMEOUT_SECONDS=$RequestTimeoutSeconds" --env OLLAMA_CONTEXT_LENGTH=4096 `
        --env QDRANT_HOST=127.0.0.1 --env QDRANT_HTTP_PORT=6333 --env QDRANT_GRPC_PORT=6334 `
        --env "QDRANT_COLLECTION=$collection" --env EMBEDDING_DIMENSIONS=768 `
        --entrypoint dotnet $image /audit/doc-reader.dll | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Test backend could not start.' }
    $backendStarted = $true
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        & docker exec $backendName curl -fsS "http://127.0.0.1:$apiPort/health/live" *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Test backend did not open HTTP.' }
    Invoke-AuditApi '/health/ready' | Out-Null
    Invoke-AuditApi '/api/auth/login' 200 POST @{ username = 'audit'; password = 'audit-only-password' } | Out-Null
    $chat = Invoke-AuditApi '/api/chats' 201 POST @{ title = 'Real model audit' }
    Invoke-AuditApi "/api/chats/$($chat.id)/messages" 400 POST @{ prompt = 'hello'; useDocuments = $false; contextTokens = 4097 } | Out-Null
    $messages = Invoke-AuditApi "/api/chats/$($chat.id)/messages"
    if ($messages.Count -ne 0) { throw 'Invalid DTO wrote messages.' }

    $timer = [Diagnostics.Stopwatch]::StartNew()
    $answer = Invoke-AuditApi "/api/chats/$($chat.id)/messages" 200 POST @{
        prompt = 'Remember the test code ORBIT-742 for the next question. Reply only ACK.'; useDocuments = $false; contextTokens = 2048
    }
    if ($answer.status -ne 'completed' -or [string]::IsNullOrWhiteSpace($answer.content) -or $answer.usedDocuments) { throw 'Model-only answer was not completed.' }
    Write-Output "PASS model-only: $ChatModel, context=2048, completed, elapsed=$([math]::Round($timer.Elapsed.TotalSeconds, 1))s"
    $timer.Restart()
    $answer = Invoke-AuditApi "/api/chats/$($chat.id)/messages" 200 POST @{
        prompt = 'What test code did I ask you to remember? Reply only with that code.'; useDocuments = $false
    }
    if ($answer.status -ne 'completed' -or $answer.content -notmatch 'ORBIT-742') { throw 'The real model did not recover the code from conversation history.' }
    Write-Output "PASS history: code recovered, default context, elapsed=$([math]::Round($timer.Elapsed.TotalSeconds, 1))s"

    'The synthetic inspection code for the test pump is GEO-74219. Its test pressure is 17 bar.' |
        & docker exec -i $backendName sh -c 'cat > /tmp/audit-documents/audit.txt'
    if ($LASTEXITCODE -ne 0) { throw 'Could not prepare synthetic document.' }
    # Register this test file explicitly; the administrator role alone grants no document read access.
    'audit-only-password' | & docker exec -i $backendName sh -c 'umask 077; cat > /tmp/document-admin.secret'
    if ($LASTEXITCODE -ne 0) { throw 'Could not prepare the temporary maintenance credential.' }
    $auditAccount = Invoke-AuditApi '/api/auth/me'
    $source = Invoke-AuditApi '/api/admin/knowledge-sources' 201 POST @{
        name = 'Synthetic smoke source'; description = 'Isolated model test'; isEnabled = $true
        access = @{ userIds = @($auditAccount.id); groupIds = @() }
    }
    $registration = & docker exec --env DOCUMENT_ADMIN_PASSWORD_FILE=/tmp/document-admin.secret $backendName `
        dotnet /audit/doc-reader.dll documents register --username audit --file audit.txt --owner "$($auditAccount.id)" --sources "$($source.id)"
    if ($LASTEXITCODE -ne 0) { throw 'Could not register the explicitly owned test document.' }
    $document = $registration | ConvertFrom-Json
    $job = Invoke-AuditApi "/api/admin/documents/$($document.documentId)/refresh?knowledgeSourceId=$($source.id)" 202 POST
    $jobDeadline = [DateTime]::UtcNow.AddSeconds($RequestTimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 500
        $jobStatus = Invoke-AuditApi "/api/jobs/$($job.id)"
        if ($jobStatus.status -eq 'failed') { throw "Document indexing failed: $($jobStatus.failure.code)" }
    } while ($jobStatus.status -notin @('succeeded', 'succeeded_with_warnings') -and [DateTime]::UtcNow -lt $jobDeadline)
    if ($jobStatus.status -notin @('succeeded', 'succeeded_with_warnings')) { throw 'Document indexing timed out.' }
    $ragChat = Invoke-AuditApi '/api/chats' 201 POST @{ title = 'Real RAG audit' }
    $timer.Restart()
    $answer = Invoke-AuditApi "/api/chats/$($ragChat.id)/messages" 200 POST @{
        prompt = 'What is the synthetic inspection code for the test pump in audit.txt? Include the code and cite the file.'; useDocuments = $true; contextTokens = 4096
    }
    if ($answer.status -ne 'completed' -or -not $answer.usedDocuments -or $answer.content -notmatch 'GEO-74219' -or
        $answer.sources -notcontains 'audit.txt' -or $answer.documentsSearched -lt 1) { throw 'RAG answer did not contain the synthetic fact and its source.' }
    Write-Output "PASS RAG: $EmbeddingModel + Qdrant + $ChatModel, fact/source confirmed, elapsed=$([math]::Round($timer.Elapsed.TotalSeconds, 1))s"
    $history = Invoke-AuditApi "/api/chats/$($chat.id)/messages"
    if ($history.Count -ne 4 -or @($history | Where-Object status -ne 'completed').Count -ne 0) { throw 'Conversation history was not persisted correctly.' }
    $passed = $true
    Write-Output 'PASS: actual HTTP DTO validation, cookies/CSRF, PostgreSQL persistence, model generation, conversation history and RAG.'
}
finally {
    if ($backendStarted) {
        if (-not $passed) { & docker logs $backendName 2>&1 | Set-Content (Join-Path $publishPath 'backend-test.log') }
        # The name is unique to this run; an untouched collection returns 404, which is harmless.
        & docker exec $backendName curl --silent --show-error --max-time 10 -X DELETE "http://127.0.0.1:6333/collections/$collection" | Out-Null
        & docker rm --force --volumes $backendName | Out-Null
    }
    if ($databaseStarted) { & docker rm --force --volumes $databaseName | Out-Null }
    Write-Output "Published audit build: $publishPath"
}
