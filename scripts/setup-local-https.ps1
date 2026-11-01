#requires -Version 7.4
[CmdletBinding()]
param([switch]$Trust)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'deployment-settings.ps1')
. (Join-Path $PSScriptRoot 'private-files.ps1')
if ($Trust -and $env:OS -ne 'Windows_NT') {
    throw '-Trust supports the Windows current-user certificate store only.'
}
$configuration = Read-DeploymentConfiguration (Get-DeploymentComposeArguments)
$frontend = $configuration.services.frontend
if ($frontend.environment.PUBLIC_HOST -ne 'localhost') {
    throw 'This helper supports local localhost development only. Use docs/https.md for LAN/public certificates.'
}
$mount = $frontend.volumes | Where-Object target -eq '/etc/nginx/tls'
$directory = Join-Path $mount.source 'live/localhost'
$certificatePath = Join-Path $directory 'fullchain.pem'
$keyPath = Join-Path $directory 'privkey.pem'
[IO.Directory]::CreateDirectory($directory) | Out-Null
Protect-PrivatePath $directory

if ((Test-Path -LiteralPath $certificatePath) -or (Test-Path -LiteralPath $keyPath)) {
    if (-not ((Test-Path -LiteralPath $certificatePath) -and (Test-Path -LiteralPath $keyPath))) {
        throw 'Local TLS files are incomplete. Restore the matching certificate/key; existing files were not replaced.'
    }
    $existing = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPemFile($certificatePath, $keyPath)
    try {
        if (-not $existing.MatchesHostname('localhost', $false, $false) -or
            $existing.NotBefore.ToUniversalTime() -gt [DateTime]::UtcNow -or
            $existing.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow.AddDays(7)) {
            throw 'Local TLS certificate is invalid or expires within 7 days. Renew it explicitly; existing files were not replaced.'
        }
    } finally { $existing.Dispose() }
    Write-Host 'Reusing the existing localhost certificate and matching key.'
} else {
    $key = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=localhost', $key, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $san.AddDnsName('localhost')
        $san.AddIpAddress([Net.IPAddress]::Loopback)
        $san.AddIpAddress([Net.IPAddress]::IPv6Loopback)
        $request.CertificateExtensions.Add($san.Build())
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature -bor
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyEncipherment, $true))
        $usage = [Security.Cryptography.OidCollection]::new()
        $null = $usage.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage, $true))
        $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddYears(1))
        try {
            Write-PrivateFile $keyPath ($key.ExportPkcs8PrivateKeyPem() + "`n")
            Write-PrivateFile $certificatePath ($certificate.ExportCertificatePem() + "`n")
        } finally { $certificate.Dispose() }
    } finally { $key.Dispose() }
    Write-Host 'Created a localhost-only development certificate valid for one year.'
}

if ($Trust) {
    # Trust only this leaf certificate for the current user; never install its private key or a signing CA.
    $publicCertificate = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($certificatePath))
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('Root', 'CurrentUser')
    try {
        $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        $store.Add($publicCertificate)
        Write-Host 'Local certificate trusted in CurrentUser/Root. Windows may request confirmation.'
    } finally { $store.Dispose(); $publicCertificate.Dispose() }
} else {
    Write-Host 'OS trust was not changed. On Windows, rerun with -Trust to trust this local certificate.'
}
Write-Host "Open https://localhost:$($frontend.environment.PUBLIC_HTTPS_PORT)/ after rebuilding the frontend container."
