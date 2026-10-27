function Get-DeploymentComposeArguments([switch]$Public, [switch]$Cpu) {
    $root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $arguments = @('compose', '--project-directory', $root, '--env-file', (Join-Path $root '.env'), '-p', 'doc-reader', '-f', (Join-Path $root 'compose.yaml'))
    if ($Public) {
        $publicSettings = Join-Path $root 'deploy/.env'
        if (-not (Test-Path -LiteralPath $publicSettings)) { throw 'Copy deploy/public.env.example to deploy/.env and fill the domain and ACME contact email.' }
        $arguments += @('--env-file', $publicSettings, '-f', (Join-Path $root 'deploy/compose.public.yaml'))
    }
    if ($Cpu) { $arguments += @('-f', (Join-Path $root 'deploy/compose.cpu.yaml')) }
    return $arguments
}

function Read-DeploymentConfiguration([string[]]$ComposeArguments) {
    $json = & docker @ComposeArguments config --format json 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'Invalid deployment settings. Check the environment template and required public domain.' }
    $configuration = ($json -join "`n") | ConvertFrom-Json
    $root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $privateRoot = Join-Path $root '.secrets'
    $tlsMount = $configuration.services.frontend.volumes | Where-Object target -eq '/etc/nginx/tls'
    $tlsPath = [System.IO.Path]::GetFullPath([string]$tlsMount.source)
    if (($tlsPath -eq $root -or $tlsPath.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) -and
        $tlsPath -ne $privateRoot -and -not $tlsPath.StartsWith($privateRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'TLS_DIRECTORY must be under .secrets or outside the repository so ACME account keys cannot enter a build context.'
    }
    return $configuration
}
