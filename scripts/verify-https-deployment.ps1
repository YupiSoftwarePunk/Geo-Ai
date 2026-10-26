#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'private-files.ps1')
. (Join-Path $PSScriptRoot 'deployment-settings.ps1')
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = 'doc-reader-https-check-' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$work = Join-Path $repoRoot ".tools/$project"
$private = Join-Path $work '.secrets'
$tls = Join-Path $private 'tls'
$lineage = Join-Path $tls 'live/localhost'
[IO.Directory]::CreateDirectory($lineage) > $null
Protect-PrivatePath $work
Protect-PrivatePath $private
$log = Join-Path $work 'runtime.log'
$caKey = [Security.Cryptography.RSA]::Create(2048)
$caRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Disposable HTTPS acceptance CA', $caKey, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
$caRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
$caRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new([Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign, $true))
$ca = $caRequest.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays(2))
$caFile = Join-Path $private 'ca.crt'
Write-PrivateFile $caFile $ca.ExportCertificatePem()

function Set-FixtureCertificate {
    $key = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $key, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $san.AddDnsName('localhost')
        $request.CertificateExtensions.Add($san.Build())
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
        $usages = [Security.Cryptography.OidCollection]::new()
        $null = $usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $true))
        $serial = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
        $certificate = $request.Create($ca, [DateTimeOffset]::UtcNow.AddMinutes(-2), [DateTimeOffset]::UtcNow.AddDays(1), $serial)
        Write-PrivateFile (Join-Path $lineage 'fullchain.pem') ($certificate.ExportCertificatePem() + "`n" + $ca.ExportCertificatePem())
        Write-PrivateFile (Join-Path $lineage 'privkey.pem') $key.ExportPkcs8PrivateKeyPem()
        return $certificate.Thumbprint
    } finally { $key.Dispose() }
}
$originalFingerprint = Set-FixtureCertificate
$databasePassword = New-LocalPassword
$adminPassword = New-LocalPassword
Write-PrivateFile (Join-Path $private 'postgres_password') $databasePassword
Write-PrivateFile (Join-Path $private 'initial_admin_password') $adminPassword
Write-PrivateFile (Join-Path $private 'chat_database') "Host=postgres;Database=httpscheck;Username=httpscheck;Password=$databasePassword"

# Start from the real deployment configuration, with isolated resource names.
$fixture = Read-DeploymentConfiguration (Get-DeploymentComposeArguments)
$fixture.name = $project
foreach ($property in $fixture.networks.PSObject.Properties) { $property.Value.name = "${project}_$($property.Name)" }
$fixture.networks.frontend.ipam.config[0].subnet = '172.29.245.0/24'
foreach ($property in $fixture.volumes.PSObject.Properties) {
    $property.Value.name = "${project}_$($property.Name)"
    $property.Value.PSObject.Properties.Remove('external')
}
$fixture.services.PSObject.Properties.Remove('certbot')
foreach ($service in @('app', 'frontend')) {
    $fixture.services.$service.PSObject.Properties.Remove('build')
    $fixture.services.$service | Add-Member -NotePropertyName image -NotePropertyValue "doc-reader-${service}:latest" -Force
}
$fixture.services.app.PSObject.Properties.Remove('gpus')
$fixture.services.app.environment.START_LOCAL_SERVICES = 'false'
$fixture.services.app.environment.TRUSTED_PROXY_NETWORKS = '172.29.245.0/24'
$fixture.services.app.environment.OLLAMA_URL = 'http://inference:11434'
$fixture.services.app.healthcheck.test = @('CMD', 'curl', '-fsS', 'http://127.0.0.1:8080/')
$fixture.services.app.healthcheck.start_period = '5s'
$fixture.services.app.healthcheck.interval = '2s'
$fixture.services.postgres.environment.POSTGRES_DB = 'httpscheck'
$fixture.services.postgres.environment.POSTGRES_USER = 'httpscheck'
foreach ($property in $fixture.secrets.PSObject.Properties) { $property.Value.file = Join-Path $private $property.Name }
$fixture.services.frontend.environment.PUBLIC_HOST = 'localhost'
$fixture.services.frontend.environment.PUBLIC_HTTPS_PORT = '3443'
$fixture.services.frontend.ports = @('127.0.0.1::80', '127.0.0.1::443')
($fixture.services.frontend.volumes | Where-Object target -eq '/etc/nginx/tls').source = $tls
$fixture.services | Add-Member -NotePropertyName inference -NotePropertyValue @{
    image = 'certbot/certbot@sha256:f70ad0adbb7e117f0fe42a63c553f28ea451edabc0148757b6efcd9735acaa20'
    entrypoint = @('python', '/fixture/inference.py')
    volumes = @(@{ type = 'bind'; source = (Join-Path $PSScriptRoot 'fixtures/inference.py'); target = '/fixture/inference.py'; read_only = $true })
    networks = @('egress')
}
$composeFile = Join-Path $work 'compose.json'
Write-PrivateFile $composeFile ($fixture | ConvertTo-Json -Depth 30)
$composeArgs = @('compose', '-f', $composeFile, '-p', $project)
$curl = if (Get-Command curl.exe -ErrorAction SilentlyContinue) { 'curl.exe' } else { 'curl' }
$cookies = Join-Path $private 'cookies'
Write-PrivateFile $cookies ''

function Invoke-FixtureRequest([string]$Path, [int]$ExpectedStatus = 200, [string]$BodyFile, [string]$Token, [switch]$Http) {
    $headers = Join-Path $private 'headers'
    $response = Join-Path $private 'response'
    $arguments = @('--silent', '--show-error', '--cacert', $caFile, '--max-time', '100', '--dump-header', $headers, '--output', $response, '--write-out', '%{http_code}', '--cookie', $cookies, '--cookie-jar', $cookies)
    # A client must not be able to spoof the original transport or source.
    $arguments += @('--header', 'X-Forwarded-Proto: http', '--header', 'X-Forwarded-For: 198.51.100.123')
    # The disposable CA has no public revocation service. Keep chain, expiry and
    # hostname validation enabled; this fixture-only flag tolerates absent CRLs.
    if ($env:OS -eq 'Windows_NT') { $arguments += '--ssl-revoke-best-effort' }
    if ($BodyFile) { $arguments += @('--header', 'Content-Type: application/json', '--data-binary', "@$BodyFile") }
    if ($Token) {
        $curlSettings = Join-Path $private 'curl-settings'
        Write-PrivateFile $curlSettings "header = `"X-CSRF-TOKEN: $Token`""
        $arguments += @('--config', $curlSettings)
    }
    $origin = if ($Http) { $script:httpOrigin } else { $script:httpsOrigin }
    $status = & $curl @arguments ($origin + $Path) 2>> $log
    if ($LASTEXITCODE -ne 0 -or [int]$status -ne $ExpectedStatus) { throw "Unexpected HTTPS proxy result for $Path (expected $ExpectedStatus, received $status)." }
    return [IO.File]::ReadAllText($response)
}

function Get-ServedFingerprint {
    $client = [Net.Sockets.TcpClient]::new('localhost', $script:httpsPort)
    $stream = [Net.Security.SslStream]::new($client.GetStream())
    try {
        $policy = [Security.Cryptography.X509Certificates.X509ChainPolicy]::new()
        $policy.TrustMode = [Security.Cryptography.X509Certificates.X509ChainTrustMode]::CustomRootTrust
        $policy.CustomTrustStore.Add($ca)
        $policy.RevocationMode = [Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
        $options = [Net.Security.SslClientAuthenticationOptions]::new()
        $options.TargetHost = 'localhost'
        $options.CertificateChainPolicy = $policy
        $stream.AuthenticateAsClient($options)
        return [Security.Cryptography.X509Certificates.X509Certificate2]::new($stream.RemoteCertificate).Thumbprint
    } finally { $stream.Dispose(); $client.Dispose() }
}

try {
    & docker @composeArgs up -d --wait --wait-timeout 150 >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Disposable HTTPS startup failed. Inspect its private runtime.log.' }
    $httpAddress = & docker @composeArgs port frontend 80
    $httpsAddress = & docker @composeArgs port frontend 443
    $script:httpsPort = [int]($httpsAddress -split ':')[-1]
    $script:httpOrigin = 'http://localhost:' + ($httpAddress -split ':')[-1]
    $script:httpsOrigin = 'https://localhost:' + $script:httpsPort
    $null = Invoke-FixtureRequest '/' -Http -ExpectedStatus 308
    if ([IO.File]::ReadAllText((Join-Path $private 'headers')) -notmatch 'Location: https://localhost:3443/') { throw 'HTTP redirect did not use the configured canonical HTTPS origin.' }
    $null = Invoke-FixtureRequest '/'
    if ((Get-ServedFingerprint) -ne $originalFingerprint) { throw 'Unexpected initial TLS certificate.' }
    $challengeVolume = $fixture.volumes.'acme-challenge'.name
    & docker run --rm --mount "type=volume,source=$challengeVolume,target=/var/www/acme" --entrypoint python certbot/certbot@sha256:f70ad0adbb7e117f0fe42a63c553f28ea451edabc0148757b6efcd9735acaa20 -c 'from pathlib import Path; p=Path("/var/www/acme/.well-known/acme-challenge/fixture-token"); p.parent.mkdir(parents=True,exist_ok=True); p.write_text("fixture-validation")' >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage the disposable ACME validation token.' }
    $challenge = Invoke-FixtureRequest '/.well-known/acme-challenge/fixture-token' -Http
    if ($challenge -ne 'fixture-validation') { throw 'HTTP certificate validation webroot is not reachable.' }
    foreach ($path in @('/healthz', '/metrics', '/backend/', '/backend/healthz', '/backend/api/tags', '/swagger/index.html')) {
        $null = Invoke-FixtureRequest $path -ExpectedStatus 404
    }
    $null = Invoke-FixtureRequest '/backend/api/chats' -ExpectedStatus 401
    Write-Host 'PASS: verified TLS chain/hostname, HTTP redirect, ACME webroot, API authentication and blocked service endpoints.'

    $csrf = (Invoke-FixtureRequest '/backend/api/auth/csrf' | ConvertFrom-Json).token
    $bodyFile = Join-Path $private 'request.json'
    Write-PrivateFile $bodyFile (@{ username = 'admin'; password = $adminPassword } | ConvertTo-Json -Compress)
    $null = Invoke-FixtureRequest '/backend/api/auth/login' -BodyFile $bodyFile -Token $csrf
    if ([IO.File]::ReadAllText((Join-Path $private 'headers')) -notmatch 'doc-reader.session=.*[; ]secure[;\r\n]') { throw 'HTTPS session cookie is not Secure.' }
    $csrf = (Invoke-FixtureRequest '/backend/api/auth/csrf' | ConvertFrom-Json).token
    Write-PrivateFile $bodyFile '{"title":"HTTPS transport acceptance"}'
    $chat = Invoke-FixtureRequest '/backend/api/chats' -ExpectedStatus 201 -BodyFile $bodyFile -Token $csrf | ConvertFrom-Json
    if ([IO.File]::ReadAllText((Join-Path $private 'headers')) -notmatch "Location: https://localhost:$($script:httpsPort)/api/chats/") { throw 'The backend did not preserve the trusted HTTPS scheme.' }
    # The current chat message DTO has an existing ASP.NET record validation
    # metadata error (HTTP 500). Keep that business/API fix in its own card;
    # verify the same inference transport through the existing standalone API.
    $messagePath = '/backend/query'
    Write-PrivateFile $bodyFile (@{ prompt = ('x' * (2 * 1MB)); useDocuments = $false } | ConvertTo-Json -Compress)
    $reply = Invoke-FixtureRequest $messagePath -BodyFile $bodyFile -Token $csrf | ConvertFrom-Json
    if ($reply.answer -ne 'proxy-fixture-response') { throw 'Large request did not complete through the inference API.' }
    Write-PrivateFile $bodyFile (@{ prompt = ('x' * (17 * 1MB)); useDocuments = $false } | ConvertTo-Json -Compress)
    $null = Invoke-FixtureRequest $messagePath -ExpectedStatus 413 -BodyFile $bodyFile -Token $csrf
    Write-Host 'PASS: authenticated 2 MiB inference request completed; body above the configured 16 MiB limit rejected.'
    Write-PrivateFile $bodyFile '{"prompt":"proxy-delay","useDocuments":false}'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $reply = Invoke-FixtureRequest $messagePath -BodyFile $bodyFile -Token $csrf | ConvertFrom-Json
    $timer.Stop()
    if ($timer.Elapsed.TotalSeconds -lt 64 -or $reply.answer -ne 'proxy-fixture-response') { throw 'Delayed inference response was not verified.' }
    Write-Host 'PASS: inference response delayed by 65 seconds completed without a proxy timeout.'

    $replacement = Set-FixtureCertificate
    & docker @composeArgs exec -T frontend nginx -t >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Replacement TLS certificate validation failed.' }
    & docker @composeArgs exec -T frontend nginx -s reload >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Replacement TLS certificate reload failed.' }
    $observed = $null
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        $observed = Get-ServedFingerprint
        if ($observed -eq $replacement) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($replacement -eq $originalFingerprint -or $observed -ne $replacement) { throw 'Nginx did not present the replacement certificate.' }
    $null = Invoke-FixtureRequest '/'
    Write-Host 'PASS: certificate replaced and gracefully reloaded; new chain/hostname and fingerprint verified.'

    $internalAddresses = @{}
    foreach ($service in @('app', 'postgres', 'inference')) {
        $id = & docker @composeArgs ps -q $service
        $metadata = & docker inspect $id | ConvertFrom-Json
        if ($metadata[0].HostConfig.PortBindings -and @($metadata[0].HostConfig.PortBindings.PSObject.Properties).Count -gt 0) { throw "Internal service $service has a published port." }
        $networkName = switch ($service) { app { 'frontend' } postgres { 'database' } inference { 'egress' } }
        $internalAddresses[$service] = $metadata[0].NetworkSettings.Networks."${project}_$networkName".IPAddress
    }
    $frontendId = & docker @composeArgs ps -q frontend
    $boundaryProbe = 'if nc -z -w 2 ' + $internalAddresses.postgres + ' 5432 2>/dev/null; then exit 1; fi; if nc -z -w 2 ' + $internalAddresses.inference + ' 11434 2>/dev/null; then exit 1; fi; if nc -z -w 2 app 11434 2>/dev/null; then exit 1; fi; if nc -z -w 2 app 6333 2>/dev/null; then exit 1; fi'
    & docker exec $frontendId sh -c $boundaryProbe
    if ($LASTEXITCODE -ne 0) { throw 'Frontend reached a forbidden internal service port.' }
    $peerProbe = 'import socket; forbidden=[("' + $internalAddresses.app + '",8080),("' + $internalAddresses.postgres + '",5432),("' + $internalAddresses.inference + '",11434)]; reachable=[]; exec("for host,port in forbidden:\n try:\n  s=socket.create_connection((host,port),2); s.close(); reachable.append(host)\n except OSError: pass"); assert not reachable, reachable'
    & docker run --rm --network "${project}_edge" --entrypoint python certbot/certbot@sha256:f70ad0adbb7e117f0fe42a63c553f28ea451edabc0148757b6efcd9735acaa20 -c $peerProbe >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'An edge-network peer reached an internal service.' }
    Write-Host 'PASS: internal ports unpublished; ingress peer isolated; frontend cannot reach database/vector/inference ports.'
    & docker @composeArgs logs --no-color >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Could not capture disposable service logs.' }
    $scanDirectory = Join-Path $private 'values'
    [IO.Directory]::CreateDirectory($scanDirectory) > $null
    foreach ($name in @('postgres_password', 'initial_admin_password', 'chat_database')) {
        Copy-Item -LiteralPath (Join-Path $private $name) -Destination (Join-Path $scanDirectory $name)
    }
    & (Join-Path $PSScriptRoot 'check-secret-exposure.ps1') -SecretDirectory $scanDirectory -BuildLog $log
} finally {
    & docker @composeArgs logs --no-color >> $log 2>&1
    & docker @composeArgs down --volumes >> $log 2>&1
    if ($LASTEXITCODE -ne 0) { Write-Warning "Clean up the disposable $project using its private compose.json." }
    # Only files under this uniquely generated private fixture directory are removed.
    Get-ChildItem -LiteralPath $private -File -Recurse | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    $ca.Dispose()
    $caKey.Dispose()
}
Write-Host 'HTTPS verification complete; disposable resources removed. No global certificate trust settings were changed.'
