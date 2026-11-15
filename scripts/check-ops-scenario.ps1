#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('Install', 'Restore')] [string] $Phase,
    [Parameter(Mandatory)] [uri] $Api,
    [Parameter(Mandatory)] [string] $EvidenceDirectory,
    [Parameter(Mandatory)] [string] $AdminPasswordFile,
    [string] $AdminUsername = 'admin',
    [string] $Original = 'synthetic-report.txt'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module Microsoft.PowerShell.Utility
if ($Api.Scheme -ne 'http' -or $Api.Host -ne '127.0.0.1' -or $Api.AbsolutePath -ne '/' -or
    $Api.UserInfo -or $Api.Query -or $Api.Fragment) {
    throw 'Use the disposable drill API on http://127.0.0.1:<port>.'
}

. (Join-Path $PSScriptRoot 'private-files.ps1')
$evidence = [IO.Directory]::CreateDirectory($EvidenceDirectory).FullName
$baselinePath = Join-Path $evidence 'install.json'
$restorePath = Join-Path $evidence 'restore.json'
$passwordPath = Join-Path $evidence 'observer.password'
$file = Get-Item -LiteralPath $Original

function Request($Session, [string] $Path, [string] $Method = 'GET', $Body = $null, [int] $Status = 200) {
    $arguments = @{ Uri = [uri]::new($Api, $Path); WebSession = $Session; Method = $Method
        NoProxy = $true; MaximumRedirection = 0; TimeoutSec = 180; SkipHttpErrorCheck = $true }
    if ($null -ne $Body) {
        $arguments.ContentType = 'application/json'
        $arguments.Body = $Body | ConvertTo-Json -Depth 8 -Compress
    }
    $response = Invoke-WebRequest @arguments
    if ($response.StatusCode -ne $Status) {
        throw "$Method $Path returned HTTP $($response.StatusCode), expected $Status."
    }
    $response
}

function Login([string] $Username, [string] $Password) {
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $session.Headers['X-CSRF-TOKEN'] = (Request $session '/api/auth/csrf').Content | ConvertFrom-Json | Select-Object -ExpandProperty token
    $account = (Request $session '/api/auth/login' 'POST' @{ username = $Username; password = $Password }).Content | ConvertFrom-Json
    $session.Headers['X-CSRF-TOKEN'] = (Request $session '/api/auth/csrf').Content | ConvertFrom-Json | Select-Object -ExpandProperty token
    @{ Session = $session; Id = $account.id }
}

if ($Phase -eq 'Install') {
    if ((Test-Path -LiteralPath $baselinePath) -or (Test-Path -LiteralPath $passwordPath)) {
        throw 'Use a new evidence directory and a fresh install project.'
    }
} elseif (Test-Path -LiteralPath $restorePath) {
    throw 'Restore evidence already exists.'
}

$admin = Login $AdminUsername (Read-PrivateValue $AdminPasswordFile)
$session = $admin.Session
Request $session '/health/ready' | Out-Null

if ($Phase -eq 'Install') {
    $observerPassword = New-LocalPassword
    Write-PrivateFile $passwordPath $observerPassword
    Request $session '/api/users' 'POST' @{
        username = 'do12-observer'; password = $observerPassword; role = 'user'
    } 201 | Out-Null
    Request $session '/api/admin/settings' 'PUT' @{
        maxFileSizeBytes = 1048576; modelTimeoutSeconds = 120; maxConcurrentJobs = 1
    } | Out-Null
    $access = @{ userIds = @($admin.Id); groupIds = @() }
    $source = (Request $session '/api/admin/knowledge-sources' 'POST' @{
        name = 'DO-12 drill'; description = 'Synthetic recovery data'; isEnabled = $true; access = $access
    } 201).Content | ConvertFrom-Json
    $files = (Request $session '/api/admin/document-files').Content | ConvertFrom-Json
    $selected = @($files | Where-Object fileName -CEQ $file.Name)
    if ($selected.Count -ne 1) { throw 'Copy exactly one synthetic original into the drill library before starting this check.' }
    $document = (Request $session '/api/admin/documents' 'POST' @{
        sourceFileId = $selected[0].sourceFileId; knowledgeSourceIds = @($source.id); access = $access
    } 201).Content | ConvertFrom-Json
    $documentId = [guid] $document.document.id
    $chat = (Request $session '/api/chats' 'POST' @{ title = 'DO-12 restore drill' } 201).Content | ConvertFrom-Json
    $chatId = [guid] $chat.id
    Request $session "/api/chats/$chatId/messages" 'POST' @{
        prompt = 'Reply with OK.'; useDocuments = $false; contextTokens = 1024
    } | Out-Null
} else {
    $baseline = Get-Content -Raw -LiteralPath $baselinePath | ConvertFrom-Json
    $documentId = [guid] $baseline.documentId
    $chatId = [guid] $baseline.chatId
    $observerPassword = Read-PrivateValue $passwordPath
}

$observer = Login 'do12-observer' $observerPassword
$downloadPath = "/api/documents/$documentId/download"
$download = Request $session $downloadPath
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($download.RawContentStream.ToArray()))
if ($hash -cne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw 'Downloaded bytes differ from the synthetic original.' }
Request $observer.Session $downloadPath -Status 404 | Out-Null

$job = (Request $session "/api/admin/documents/$documentId/refresh" 'POST' -Status 202).Content | ConvertFrom-Json
$deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
do {
    $state = (Request $session "/api/jobs/$($job.id)").Content | ConvertFrom-Json
    if ($state.status -in @('succeeded', 'succeeded_with_warnings')) { break }
    if ($state.status -eq 'failed' -or [DateTimeOffset]::UtcNow -gt $deadline) {
        throw "Synthetic document indexing did not succeed. Job $($job.id) reported $($state.status)."
    }
    Start-Sleep -Seconds 2
} while ($true)
$query = (Request $session '/query' 'POST' @{
    prompt = 'According to the synthetic report, what mineral is present at test site DO12-GEO?'
    useDocuments = $true
}).Content | ConvertFrom-Json
if (-not $query.usedDocuments -or $query.answer -notmatch '\bquartz\b' -or
    $documentId -notin @($query.documentLinks | ForEach-Object documentId)) {
    throw 'The model did not answer with quartz and link the registered synthetic report.'
}

$messages = @((Request $session "/api/chats/$chatId/messages").Content | ConvertFrom-Json)
if ($messages.Count -ne 2) { throw 'The synthetic chat must have exactly two saved messages.' }
$settings = (Request $session '/api/admin/settings').Content | ConvertFrom-Json
if ($settings.maxFileSizeBytes -ne 1048576 -or $settings.modelTimeoutSeconds -ne 120 -or
    $settings.maxConcurrentJobs -ne 1) { throw 'The expected saved system settings were not returned.' }
$result = [ordered] @{
    adminId = $admin.Id; observerId = $observer.Id; chatId = $chatId; documentId = $documentId
    downloadSha256 = $hash; deniedDownloadStatus = 404
    chatSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes(($messages | ConvertTo-Json -Depth 12 -Compress -AsArray))))
    settings = $settings; grounding = 'quartz with document link'
}
if ($Phase -eq 'Restore') {
    $saved = $baseline | ConvertTo-Json -Depth 8 -Compress
    $actual = $result | ConvertTo-Json -Depth 8 -Compress
    if ($saved -cne $actual) { throw 'Restored account, document, settings, or chat evidence differs from the install baseline.' }
}
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $(if ($Phase -eq 'Install') { $baselinePath } else { $restorePath })
Write-Host "$Phase scenario passed."
