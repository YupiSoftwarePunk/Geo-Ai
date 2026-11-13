#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Builder,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $Ref = 'HEAD'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$revision = git -C $repository rev-parse --verify --end-of-options "$Ref^{commit}"
$epoch = [long](git -C $repository show -s --format=%ct $revision)
$created = [DateTimeOffset]::FromUnixTimeSeconds($epoch).UtcDateTime.ToString(
    'yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
$version = "git-$revision"
$platform = 'linux/amd64'

$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) {
    throw "Release output already exists: $destination"
}

# A release must use a revision that contains the pinned build recipe.
git -C $repository cat-file -e "${revision}:scripts/build-release.ps1"
$buildx = (docker buildx version).Trim()
$builderDetails = (docker buildx inspect --builder $Builder --bootstrap) -join "`n"
$buildKit = [regex]::Matches($builderDetails, '(?m)^BuildKit(?: version)?:[ \t]*(\S+)')
$buildKitImage = [regex]::Match($builderDetails, '(?m)^Driver Options:[^\r\n]*\bimage="([^"\s]+@sha256:[0-9a-f]{64})"')
if ($builderDetails -notmatch '(?m)^Driver:[ \t]+docker-container[ \t]*$' -or $buildKit.Count -ne 1) {
    throw 'Use a single-node docker-container builder for release exports.'
}
if (-not $buildKitImage.Success) {
    throw 'Configure the release builder with a digest-pinned BuildKit image.'
}

$parent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)).FullName
$scratch = Join-Path $parent ('.doc-reader-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null

try {
    $source = Join-Path $scratch 'source'
    $bundle = Join-Path $scratch 'bundle'
    New-Item -ItemType Directory -Path $source, $bundle | Out-Null
    $sourceTar = Join-Path $scratch 'source.tar'
    git -C $repository archive --format=tar "--output=$sourceTar" $revision
    tar -xf $sourceTar -C $source
    Remove-Item -LiteralPath $sourceTar

    $images = @(
        @{ Service = 'app'; Component = 'backend'; Context = '.'; Dockerfile = 'doc-reader/Dockerfile' }
        @{ Service = 'frontend'; Component = 'frontend'; Context = 'ds-client'; Dockerfile = 'ds-client/Dockerfile' }
    )
    $manifest = [ordered]@{
        schemaVersion = 1
        version = $version
        revision = $revision
        sourceDateEpoch = $epoch
        platform = $platform
        buildx = $buildx
        buildKit = $buildKit[0].Groups[1].Value
        buildKitImage = $buildKitImage.Groups[1].Value
        images = [ordered]@{}
    }
    $compose = @('services:')

    Push-Location -LiteralPath $bundle
    try {
        foreach ($image in $images) {
            $tag = "doc-reader-$($image.Component):$version"
            $archive = "$($image.Component).tar"
            $metadataPath = Join-Path $scratch "$($image.Component).json"
            docker buildx build --builder $Builder --platform $platform `
                --file (Join-Path $source $image.Dockerfile) --tag $tag `
                --label "org.opencontainers.image.version=$version" `
                --label "org.opencontainers.image.revision=$revision" `
                --label "org.opencontainers.image.created=$created" `
                --build-arg "SOURCE_DATE_EPOCH=$epoch" --provenance=false --sbom=false `
                --metadata-file $metadataPath --output "type=docker,dest=$archive,rewrite-timestamp=true" `
                (Join-Path $source $image.Context)

            $metadata = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json -AsHashtable
            $configDigest = $metadata['containerimage.config.digest']
            $manifestDigest = $metadata['containerimage.digest']
            if ($configDigest -cnotmatch '^sha256:[0-9a-f]{64}$' -or
                $manifestDigest -cnotmatch '^sha256:[0-9a-f]{64}$') {
                throw "BuildKit did not report valid image digests for $tag"
            }

            $manifest.images[$image.Service] = [ordered]@{
                tag = $tag
                configDigest = $configDigest
                manifestDigest = $manifestDigest
                archive = $archive
                archiveSha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
            }
            $compose += @("  $($image.Service):", "    image: $tag", "    platform: $platform",
                '    build: !reset null', '    pull_policy: never')
        }

        $compose | Set-Content -LiteralPath 'compose.release.yaml' -Encoding utf8
        $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath 'release.json' -Encoding utf8
    }
    finally {
        Pop-Location
    }

    [IO.Directory]::Move($bundle, $destination)
    Write-Host "Release $version written to $destination"
}
finally {
    $scratchDirectory = Get-Item -LiteralPath $scratch -Force
    if ($scratchDirectory.Parent.FullName -eq $parent -and
        $scratchDirectory.Name -cmatch '^\.doc-reader-build-[0-9a-f]{32}$' -and
        -not ($scratchDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $scratchDirectory.FullName -Recurse -Force
    }
}
