[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Issue', 'Renew', 'Check')][string]$Action,
    [string]$Email,
    [switch]$AcceptTerms,
    [switch]$Staging,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
if ($Staging -and $Action -ne 'Issue') { throw '-Staging is only valid with -Action Issue. Use -Action Renew -DryRun to rehearse renewal.' }
if ($DryRun -and $Action -ne 'Renew') { throw '-DryRun is only valid with -Action Renew.' }
. (Join-Path $PSScriptRoot 'deployment-settings.ps1')
. (Join-Path $PSScriptRoot 'private-files.ps1')
$composeArgs = Get-DeploymentComposeArguments -Public
$composeArgs += @('--profile', 'certificates')
$config = Read-DeploymentConfiguration $composeArgs
$domain = [string]$config.services.frontend.environment.PUBLIC_HOST
if ($domain -notmatch '^(?=.{1,253}$)(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]*[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$') {
    throw 'PUBLIC_HOST must be the real DNS domain controlled by this deployment.'
}
$tlsMount = $config.services.frontend.volumes | Where-Object target -eq '/etc/nginx/tls'
$tlsDirectory = [string]$tlsMount.source
[System.IO.Directory]::CreateDirectory($tlsDirectory) | Out-Null
Protect-PrivatePath $tlsDirectory
if ($Action -eq 'Issue') {
    if (-not $AcceptTerms) { throw 'Review the certificate authority terms linked in docs/https.md, then pass -AcceptTerms to authorize issuance.' }
    if ([string]::IsNullOrWhiteSpace($Email)) { $Email = [string]$config.services.certbot.environment.ACME_EMAIL }
    if ([string]::IsNullOrWhiteSpace($Email)) { throw 'Supply -Email with the certificate contact address.' }
    # Standalone issuance works before any TLS certificate exists. Port 80 and
    # DNS must reach this host; the normal frontend must not be using port 80.
    $certbotArgs = @('certonly', '--standalone', '--preferred-challenges', 'http', '--cert-name', $domain, '--domain', $domain, '--email', $Email, '--agree-tos', '--non-interactive', '--keep-until-expiring')
    if ($Staging) {
        # Staging must never replace the production lineage used by Nginx.
        $certbotArgs += @('--staging', '--config-dir', '/etc/letsencrypt/staging', '--work-dir', '/var/lib/letsencrypt/staging', '--logs-dir', '/var/log/letsencrypt/staging')
    }
    & docker @composeArgs run --rm --service-ports certbot @certbotArgs
    if ($LASTEXITCODE -ne 0) { throw 'Certificate issuance failed. Verify domain ownership, DNS and inbound port 80. No application services were started.' }
    if ($Staging) { Write-Host 'Staging issuance succeeded in a separate staging directory. It is not used by production Nginx.' }
    else { Write-Host 'Production certificate issued. Start the HTTPS deployment using start.ps1 -Public.' }
    return
}
if ($Action -eq 'Renew') {
    # No service ports: the running Nginx serves validation tokens from the
    # shared webroot, so renewal does not interrupt HTTPS traffic.
    $renewArguments = @('renew', '--webroot', '--webroot-path', '/var/www/acme', '--non-interactive')
    if ($DryRun) { $renewArguments += '--dry-run' }
    & docker @composeArgs run --rm certbot @renewArguments
    if ($LASTEXITCODE -ne 0) { throw 'Certificate renewal failed. The existing Nginx workers were not reloaded.' }
    if ($DryRun) { Write-Host 'ACME renewal rehearsal passed. Live certificates and Nginx workers were not changed.'; return }
    & docker @composeArgs exec -T frontend nginx -t
    if ($LASTEXITCODE -ne 0) { throw 'Renewed certificate/configuration validation failed. Existing workers continue serving the previously loaded certificate.' }
    & docker @composeArgs exec -T frontend nginx -s reload
    if ($LASTEXITCODE -ne 0) { throw 'Nginx certificate reload failed.' }
}
# Full system-trust and hostname verification; never use curl -k.
$curl = if (Get-Command curl.exe -ErrorAction SilentlyContinue) { 'curl.exe' } else { 'curl' }
$nullDevice = if ($env:OS -eq 'Windows_NT') { 'NUL' } else { '/dev/null' }
& $curl --fail --silent --show-error --max-time 30 --output $nullDevice "https://$domain/"
if ($LASTEXITCODE -ne 0) { throw 'Public HTTPS verification failed. Check DNS, certificate chain, hostname, expiration and gateway routing.' }
Write-Host 'Public HTTPS certificate and hostname verification succeeded.'
