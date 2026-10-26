[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'private-files.ps1')
$id = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$project = 'doc-reader-secret-check-' + $id
$workingDirectory = Join-Path $repoRoot ('.tools/' + $project)
[System.IO.Directory]::CreateDirectory($workingDirectory) | Out-Null
Protect-PrivatePath $workingDirectory
$secretDirectory = Join-Path $workingDirectory '.secrets'
[System.IO.Directory]::CreateDirectory($secretDirectory) | Out-Null
Protect-PrivatePath $secretDirectory
$oldPassword = New-LocalPassword
$newPassword = New-LocalPassword
$adminPassword = New-LocalPassword
foreach ($name in @('postgres_password', 'chat_database', 'initial_admin_password')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot "config/secrets/$name.example") -Destination (Join-Path $secretDirectory $name)
}
Write-PrivateFile (Join-Path $secretDirectory 'postgres_password') $oldPassword
Write-PrivateFile (Join-Path $secretDirectory 'old_password') $oldPassword
Write-PrivateFile (Join-Path $secretDirectory 'new_password') $newPassword
Write-PrivateFile (Join-Path $secretDirectory 'initial_admin_password') $adminPassword
$connectionPrefix = 'Host=postgres;Port=5432;Database=secretcheck;Username=secretcheck;Password='
Write-PrivateFile (Join-Path $secretDirectory 'chat_database') ($connectionPrefix + $oldPassword)
$fixture = Join-Path $workingDirectory 'compose.json'
$runtimeLog = Join-Path $workingDirectory 'runtime.log'
$compose = @{
    name = $project
    services = @{
        postgres = @{
            image = 'postgres:18-alpine@sha256:77f585114c32fbca283dc835b0596f4e52b51b4c6662d7810b2f4084f60a1873'
            environment = @{ POSTGRES_DB = 'secretcheck'; POSTGRES_USER = 'secretcheck'; POSTGRES_PASSWORD_FILE = '/run/secrets/postgres_password' }
            secrets = @('postgres_password', 'old_password', 'new_password')
            volumes = @('database:/var/lib/postgresql')
            healthcheck = @{ test = @('CMD-SHELL', 'pg_isready -U secretcheck -d secretcheck'); interval = '2s'; timeout = '3s'; retries = 30 }
        }
        app = @{
            image = 'doc-reader-app:latest'
            environment = @{
                ASPNETCORE_HTTP_PORTS = '8080'
                START_LOCAL_SERVICES = 'false'
                ConnectionStrings__ChatDatabase_FILE = '/run/secrets/chat_database'
                INITIAL_ADMIN_PASSWORD_FILE = '/run/secrets/initial_admin_password'
                INITIAL_ADMIN_USERNAME = 'admin'
                DataProtection__KeyPath = '/app/keys'
            }
            secrets = @('chat_database', 'initial_admin_password')
            depends_on = @{ postgres = @{ condition = 'service_healthy' } }
            ports = @('127.0.0.1::8080')
            healthcheck = @{ test = @('CMD', 'curl', '-fsS', 'http://127.0.0.1:8080/'); interval = '2s'; timeout = '3s'; retries = 30; start_period = '5s' }
        }
    }
    secrets = @{}
    volumes = @{ database = @{} }
}
foreach ($name in @('postgres_password', 'old_password', 'new_password', 'chat_database', 'initial_admin_password')) {
    $compose.secrets[$name] = @{ file = (Join-Path $secretDirectory $name) }
}
Write-PrivateFile $fixture ($compose | ConvertTo-Json -Depth 12)
$composeArgs = @('compose', '-f', $fixture, '-p', $project)

function Assert-DatabasePassword([string]$File, [bool]$ShouldSucceed) {
    $command = 'PGPASSWORD="$(cat /run/secrets/' + $File + ')" psql -h postgres -U secretcheck -d secretcheck --no-password -v ON_ERROR_STOP=1 -c "SELECT 1"'
    & docker @composeArgs exec -T postgres sh -c $command >> $runtimeLog 2>&1
    if (($LASTEXITCODE -eq 0) -ne $ShouldSucceed) { throw 'Fresh database password authentication did not match the expected result.' }
}
function Assert-BackendReady {
    $address = & docker @composeArgs port app 8080
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve disposable backend port.' }
    $response = Invoke-RestMethod ('http://' + $address.Trim() + '/')
    if ($response.service -ne 'doc-reader') { throw 'Disposable backend is not ready.' }
}
try {
    & docker @composeArgs up -d --wait --wait-timeout 120 >> $runtimeLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Disposable startup failed. Inspect the private runtime log.' }
    Assert-DatabasePassword 'postgres_password' $true
    Assert-DatabasePassword 'new_password' $false
    Assert-BackendReady
    Write-Host 'PASS: file-configured backend started, migrated and bootstrapped against the disposable database.'

    # Feed test-only SQL via stdin, never process arguments. Suppress server SQL
    # logging in this isolated session; production rotation uses psql \password.
    $sql = "SET log_statement='none'; SET log_min_duration_statement=-1; SET log_min_error_statement='panic'; ALTER ROLE secretcheck PASSWORD '$newPassword';"
    $sql | & docker @composeArgs exec -T postgres psql -U secretcheck -d secretcheck -v ON_ERROR_STOP=1 -f - >> $runtimeLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Disposable database password change failed.' }
    Write-PrivateFile (Join-Path $secretDirectory 'postgres_password') $newPassword
    Write-PrivateFile (Join-Path $secretDirectory 'chat_database') ($connectionPrefix + $newPassword)
    & docker @composeArgs up -d --force-recreate --wait --wait-timeout 120 >> $runtimeLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Disposable startup after rotation failed.' }
    Assert-DatabasePassword 'postgres_password' $true
    Assert-DatabasePassword 'old_password' $false
    Assert-BackendReady
    Write-Host 'PASS: new password accepted, old password rejected, backend ready after file replacement and recreation.'

    $containerIds = & docker @composeArgs ps -q
    $metadata = & docker inspect @containerIds
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect disposable service metadata.' }
    Write-PrivateFile (Join-Path $workingDirectory 'metadata.log') ($metadata -join "`n")
    & docker @composeArgs logs --no-color >> $runtimeLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Could not capture disposable runtime logs.' }
    & (Join-Path $PSScriptRoot 'check-secret-exposure.ps1') -SecretDirectory $secretDirectory -BuildLog @($runtimeLog, (Join-Path $workingDirectory 'metadata.log'))
} finally {
    # This standalone fixture has unique project-scoped resources, no external
    # volumes, and never includes the application's production Compose file.
    & docker @composeArgs down --volumes >> $runtimeLog 2>&1
    if ($LASTEXITCODE -ne 0) { Write-Warning "Clean up the disposable project $project manually using its private compose.json." }
    foreach ($file in Get-ChildItem -LiteralPath $secretDirectory -File) { Remove-Item -LiteralPath $file.FullName -Force }
}
Write-Host 'Disposable verification completed. Source files and existing application storage were not changed.'
