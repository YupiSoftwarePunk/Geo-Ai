#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputArchive,
    [string] $Ref = 'HEAD',
    [switch] $IncludeVerificationReport,
    [string] $VerificationReportPath,
    [string] $ComponentInventoryPath,
    [switch] $IncludeSource
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($IncludeVerificationReport -and $VerificationReportPath) {
    throw 'Select either the checked-in historical report or an explicit report path.'
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$revision = git -C $repo rev-parse --verify --end-of-options "$Ref^{commit}"
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputArchive)
if ([IO.Path]::GetExtension($destination) -ine '.zip' -or (Test-Path -LiteralPath $destination)) {
    throw 'Choose a new .zip path for the operations kit.'
}

# Only these tracked inputs are eligible for export. Runtime secrets, model
# weights, database contents, and document originals are provisioned separately.
$files = @(
    '.config/dotnet-tools.json', '.env.example', 'README.md', 'compose.yaml', 'setup-local.ps1'
    'config/secrets/chat_database.example', 'config/secrets/initial_admin_password.example'
    'config/secrets/postgres_password.example', 'config/secrets/inference_token.example'
    'config/secrets/nas_credentials.example', 'config/secrets/tls_password.example'
    'deploy/compose.cpu.yaml', 'deploy/compose.debug.yaml', 'deploy/compose.public.yaml'
    'deploy/compose.tls.yaml', 'deploy/compose.nas.yaml', 'deploy/compose.vllm.yaml', 'deploy/compose.embedding.yaml'
    'deploy/public.env.example', 'deploy/vllm.env.example', 'deploy/embedding.env.example'
    'deploy/VllmDeployment.md', 'deploy/EmbeddingDeployment.md', 'deploy/model.lock.json'
    'deploy/embedding-model.lock.json', 'deploy/qwen-model.LICENSE.txt'
    'deploy/nas/check-library.sh', 'deploy/nas/doc-reader-nas.service'
    'deploy/postgres/doc-reader-postgres-backup.service', 'deploy/postgres/doc-reader-postgres-backup.timer'
    'deploy/postgres/postgres-backup.env.example', 'deploy/postgres/postgres.sh'
    'docs/https.md', 'docs/nas.md', 'docs/secrets.md', 'docs/diagnostics.md'
    'docs/postgres-backup.md', 'docs/release-build.md', 'docs/release-rollout.md', 'docs/load-pilot.md'
    'doc-reader/.env.example', 'doc-reader/README.md', 'doc-reader/OpenApi/Api.md'
    'doc-reader/Dockerfile', 'doc-reader/packages.lock.json', 'doc-reader.Domain/packages.lock.json'
    'doc-reader.Application/packages.lock.json', 'doc-reader.Infrastructure/packages.lock.json'
    'doc-reader.Infrastructure/Persistence/README.md', 'doc-reader.Infrastructure/Documents/README.md'
    'doc-reader.Application/DTO/README.md', 'doc-reader/healthcheck.sh'
    'ds-client/nginx/10-validate-settings.sh', 'ds-client/nginx/backend-proxy.conf.template'
    'ds-client/nginx/default.conf.template'
    'ds-client/Dockerfile', 'ds-client/package-lock.json'
    'scripts/build-release.ps1', 'scripts/deployment-settings.ps1', 'scripts/private-files.ps1'
    'scripts/manage-certificate.ps1', 'scripts/setup-local-https.ps1', 'scripts/collect-diagnostics.ps1'
    'scripts/start-vllm.py', 'scripts/prepare-model.py', 'scripts/verify-model-lock.py'
    'scripts/check-vllm-server.py', 'scripts/probe-vllm.py', 'scripts/qdrant-health.sh'
    'scripts/prepare-embedding-model.py', 'scripts/verify-embedding-model.py'
    'scripts/embedding-gateway.py', 'scripts/verify-tei-backend.sh', 'scripts/run-load-pilot.py'
)
$migrations = @(git -C $repo ls-tree -r --name-only $revision -- doc-reader.Infrastructure/Persistence/Migrations |
    Where-Object { $_ -cmatch '^doc-reader\.Infrastructure/Persistence/Migrations/[A-Za-z0-9_.]+\.cs$' })
if ($migrations.Count -eq 0) { throw 'The selected revision has no EF migration sources.' }
$files += $migrations
# Keep older release references exportable while including the handoff
# materials compiled with revisions that contain them.
$handoffFiles = @(
    'docs/operations-drill.md', 'docs/customer-administration.md', 'docs/handoff-review.md'
    'doc-reader.Infrastructure/Configuration/ModelAndStorage.md'
    'doc-reader.Infrastructure/Documents/Reindexing.md'
    'doc-reader.Infrastructure/Persistence/DocumentFragments.md'
    'doc-reader.Application/Authorization/ObjectAuthorizationAcceptance.md'
    'doc-reader.Application/Services/UserAdministration.md'
    'doc-reader.Application/Services/AgentConfigurationAcceptance.md'
    'doc-reader.Application/Services/ChatHistory.md'
    'doc-reader.Application/DTO/Errors/README.md', 'doc-reader.Application/DTO/Pagination/README.md'
    'doc-reader.Tests/README.md'
    'doc-reader/OpenApi/README.md', 'doc-reader/OpenApi/PlannedApi.md'
    'doc-reader.Tests/Fixtures/HTTP/README.md'
    'scripts/check-ops-scenario.ps1', 'scripts/check-handoff-secrets.ps1'
)
$files += @(git -C $repo ls-tree -r --name-only $revision -- @handoffFiles)

$guide = Join-Path $repo 'docs/operations-kit.md'
$parent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)).FullName
$temporary = Join-Path $parent ('.doc-reader-kit-' + [guid]::NewGuid().ToString('N') + '.zip')
$sourceArchive = [IO.Path]::ChangeExtension($temporary, '.source.zip')
try {
    git -C $repo archive --format=zip "--output=$temporary" $revision -- @files
    $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $entries = @($zip.Entries | Where-Object Name | ForEach-Object FullName)
        if (Compare-Object -ReferenceObject ($files | Sort-Object) -DifferenceObject ($entries | Sort-Object)) {
            throw 'The Git archive did not contain exactly the expected kit files.'
        }
        foreach ($template in $zip.Entries | Where-Object { $_.FullName -like 'config/secrets/*.example' }) {
            if ($template.Length -eq 0) { continue }
            if ($template.FullName -ceq 'config/secrets/nas_credentials.example') {
                $reader = [IO.StreamReader]::new($template.Open())
                try { $content = $reader.ReadToEnd() }
                finally { $reader.Dispose() }
                if ($content -cmatch '\A(?:[ \t]*(?:username|password|domain)=[ \t]*(?:\r?\n|$)|[ \t]*\r?\n)*\z') {
                    continue
                }
            }
            throw "Secret placeholder contains a value: $($template.FullName)"
        }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $guide, 'docs/operations-kit.md') | Out-Null
        $manifest = [ordered]@{
            schemaVersion = 1
            sourceRevision = $revision
            expectedImageBundleVersion = "git-$revision"
            installationGuide = 'docs/operations-kit.md'
            guideSha256 = (Get-FileHash -LiteralPath $guide -Algorithm SHA256).Hash.ToLowerInvariant()
            migrationCount = @($migrations | Where-Object { $_ -cmatch '/\d{14}_[A-Za-z0-9_]+\.cs$' }).Count
        }
        if ($IncludeSource) {
            git -C $repo archive --format=zip "--output=$sourceArchive" $revision
            $sourceEntry = 'doc-reader-source.zip'
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $sourceArchive, $sourceEntry, [IO.Compression.CompressionLevel]::NoCompression) | Out-Null
            $manifest.sourceArchive = $sourceEntry
            $manifest.sourceArchiveSha256 = (Get-FileHash -LiteralPath $sourceArchive -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        if ($ComponentInventoryPath) {
            $inventoryEntry = 'docs/component-inventory.csv'
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $ComponentInventoryPath, $inventoryEntry) | Out-Null
            $manifest.componentInventory = $inventoryEntry
            $manifest.componentInventorySha256 = (Get-FileHash -LiteralPath $ComponentInventoryPath -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        if ($IncludeVerificationReport -or $VerificationReportPath) {
            $report = if ($VerificationReportPath) { $VerificationReportPath } else {
                Join-Path $repo 'docs/operations-kit-verification.md'
            }
            if (-not (Select-String -LiteralPath $report -Pattern "\bgit-$revision\b" -Quiet -CaseSensitive)) {
                throw 'The installation verification report is for a different release revision.'
            }
            $reportEntry = 'docs/operations-kit-verification.md'
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $report, $reportEntry) | Out-Null
            $manifest.verificationReport = $reportEntry
            $manifest.verificationReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        $writer = [IO.StreamWriter]::new($zip.CreateEntry('kit.json').Open())
        try { $writer.WriteLine(($manifest | ConvertTo-Json)) }
        finally { $writer.Dispose() }
    }
    finally { $zip.Dispose() }
    [IO.File]::Move($temporary, $destination)
    Write-Host "Operations kit written to $destination"
}
finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    if (Test-Path -LiteralPath $sourceArchive) { Remove-Item -LiteralPath $sourceArchive }
}
