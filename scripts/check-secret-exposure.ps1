[CmdletBinding()]
param(
    [string]$SecretDirectory = (Join-Path $PSScriptRoot '../.secrets'),
    [string]$FrontendDirectory = (Join-Path $PSScriptRoot '../ds-client/dist'),
    [string[]]$BuildLog = @(),
    [switch]$RequireFrontend,
    [switch]$IncludeHistory
)
$ErrorActionPreference = 'Stop'
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$needles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
if (-not (Test-Path -LiteralPath $SecretDirectory -PathType Container)) { throw 'Secret directory is missing; a known-secret scan requires the local credential files.' }
foreach ($file in Get-ChildItem -LiteralPath $SecretDirectory -File) {
    $value = [System.IO.File]::ReadAllText($file.FullName).TrimEnd([char[]]"`r`n")
    if ($value.Length -eq 0) { continue }
    $null = $needles.Add($value)
    $null = $needles.Add([Uri]::EscapeDataString($value))
    $null = $needles.Add([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($value)))
}
if ($needles.Count -eq 0) { throw 'No populated secrets were found; refusing to report an empty scan as successful.' }
function Assert-NoSecret([string]$Label, [string]$Contents) {
    foreach ($needle in $needles) {
        if ($Contents.Contains($needle)) { throw "Known secret detected in $Label. Contents suppressed." }
    }
    if ($Contents -match '-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----' -or
        $Contents -match '\b(?:AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{36})\b') {
        throw "Credential pattern detected in $Label. Contents suppressed."
    }
}
Push-Location $repoRoot
try {
    $files = @(& git ls-files --cached --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Could not enumerate Git input files.' }
    foreach ($file in $files) {
        if ($file -match '(^|/)(\.secrets/|\.env(?:\.|$))' -and $file -notmatch '\.env\.example$' -or
            $file -match '\.(pfx|p12|key|pem)$') { throw "Private configuration file would enter Git: $file" }
        $path = Join-Path $repoRoot $file
        if (Test-Path -LiteralPath $path -PathType Leaf) { Assert-NoSecret $file ([System.IO.File]::ReadAllText($path)) }
    }
    if ($IncludeHistory) {
        $history = & git log --all -p --format= --no-ext-diff --no-textconv
        if ($LASTEXITCODE -ne 0) { throw 'Could not inspect Git history.' }
        Assert-NoSecret 'Git history' ($history -join "`n")
    }
    if ($RequireFrontend -and -not (Test-Path -LiteralPath $FrontendDirectory -PathType Container)) { throw 'Build the frontend before scanning its bundle.' }
    if (Test-Path -LiteralPath $FrontendDirectory -PathType Container) {
        $assets = @(Get-ChildItem -LiteralPath $FrontendDirectory -File -Recurse)
        if ($RequireFrontend -and $assets.Count -eq 0) { throw 'Frontend output is empty.' }
        foreach ($file in $assets) { Assert-NoSecret 'frontend output' ([System.IO.File]::ReadAllText($file.FullName)) }
    }
    foreach ($path in $BuildLog) {
        Assert-NoSecret 'build log' ([System.IO.File]::ReadAllText((Resolve-Path -LiteralPath $path)))
    }
} finally { Pop-Location }
Write-Host 'PASS: no supplied local secrets or supported credential patterns found in the checked inputs.'
