#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Kit,
    [Parameter(Mandatory)] [string[]] $CredentialFile,
    [string] $ReleaseDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$needles = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($path in $CredentialFile) {
    $value = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path).Path).Trim()
    if ($value.Length -lt 8) { throw 'Provide populated credential files for known-value checks.' }
    $null = $needles.Add($value)
    $null = $needles.Add([uri]::EscapeDataString($value))
    $null = $needles.Add([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($value)))
    $null = $needles.Add(($value | ConvertTo-Json -Compress).Trim('"'))
}

function Assert-CleanContent([string] $Label, [string] $Contents) {
    foreach ($needle in $needles) {
        if ($Contents.Contains($needle, [StringComparison]::Ordinal)) {
            throw "Known credential in $Label. Contents suppressed."
        }
    }
    if ($Contents -match '-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----' -or
        $Contents -cmatch '\b(?:AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{30,}|glpat-[A-Za-z0-9_-]{20,}|AGE-SECRET-KEY-1[0-9A-Z]{58})\b') {
        throw "Credential pattern in $Label. Contents suppressed."
    }
}

function Read-Entry([IO.Compression.ZipArchiveEntry] $Entry) {
    $reader = [IO.StreamReader]::new($Entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Check-Archive([IO.Compression.ZipArchive] $Archive, [string] $SourceEntry = '') {
    foreach ($entry in $Archive.Entries | Where-Object Name) {
        $name = $entry.FullName
        if ($name -eq $SourceEntry) { continue }
        Assert-CleanContent 'archive entry name' $name
        if (($name -match '(?i)(^|[/\\])(?:\.secrets|\.keys|\.env)(?:[/\\]|$|\.)' -and
            $name -notmatch '(?i)\.env\.example$') -or
            $name -match '(?i)\.(?:pem|key|pfx|p12|age|dump|backup|kdbx|sqlite)$') {
            throw "Private or runtime artifact path in archive: $name"
        }
        if ($name -match '(?i)^config/secrets/(?![^/]+\.example$)') {
            throw "Non-template credential path in archive: $name"
        }
        Assert-CleanContent $name (Read-Entry $entry)
    }
}

$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Kit).Path)
try {
    $manifest = Read-Entry ($archive.GetEntry('kit.json')) | ConvertFrom-Json -AsHashtable
    $sourceName = $manifest['sourceArchive']
    Check-Archive $archive $sourceName
    if ($sourceName) {
        $source = $archive.GetEntry($sourceName)
        $stream = $source.Open()
        try {
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
            if ($hash -ine $manifest.sourceArchiveSha256) { throw 'Packaged source checksum mismatch.' }
        } finally { $stream.Dispose() }
        $stream = $source.Open()
        try {
            $nested = [IO.Compression.ZipArchive]::new($stream)
            try { Check-Archive $nested } finally { $nested.Dispose() }
        } finally { $stream.Dispose() }
    }
} finally { $archive.Dispose() }

if ($ReleaseDirectory) {
    $release = Get-Content -Raw -LiteralPath (Join-Path $ReleaseDirectory 'release.json') | ConvertFrom-Json -AsHashtable
    if ($release.revision -cne $manifest.sourceRevision -or $release.version -cne $manifest.expectedImageBundleVersion) {
        throw 'The image bundle revision does not match the kit.'
    }
    foreach ($service in @('app', 'frontend')) {
        $image = $release.images[$service]
        $imageId = docker image inspect --format '{{.Id}}' $image.tag
        if ($imageId -cnotin @($image.configDigest, $image.manifestDigest)) { throw "Imported $service image ID mismatch." }
        $config = docker image inspect --format '{{json .Config}}' $image.tag
        Assert-CleanContent "$service image configuration" ($config -join "`n")
    }
}
Write-Host 'No supplied credentials or supported credential patterns found in the checked inputs.'
