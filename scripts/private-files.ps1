# Shared by local setup and credential maintenance. Never prints file contents.
function Protect-PrivatePath([string]$Path) {
    if ($env:OS -eq 'Windows_NT') {
        $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
        $system = [System.Security.Principal.SecurityIdentifier]::new('S-1-5-18')
        $isDirectory = [System.IO.Directory]::Exists($Path)
        # Modify only the DACL; a new security descriptor can request audit/owner
        # privileges that a normal Windows developer account does not possess.
        $acl = Get-Acl -LiteralPath $Path
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($existingRule in @($acl.Access)) { $acl.RemoveAccessRuleSpecific($existingRule) }
        foreach ($sid in @($identity, $system)) {
            $rule = if ($isDirectory) {
                [System.Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
            } else {
                [System.Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'Allow')
            }
            $acl.AddAccessRule($rule)
        }
        if ($PSVersionTable.PSEdition -eq 'Desktop') {
            if ($isDirectory) { [System.IO.Directory]::SetAccessControl($Path, $acl) }
            else { [System.IO.File]::SetAccessControl($Path, $acl) }
        } elseif ($isDirectory) {
            [System.IO.FileSystemAclExtensions]::SetAccessControl([System.IO.DirectoryInfo]::new($Path), $acl)
        } else {
            [System.IO.FileSystemAclExtensions]::SetAccessControl([System.IO.FileInfo]::new($Path), $acl)
        }
    } else {
        $mode = if ([System.IO.Directory]::Exists($Path)) { '700' } else { '600' }
        & chmod $mode -- $Path
        if ($LASTEXITCODE -ne 0) { throw 'Could not restrict private file permissions.' }
    }
}

function Write-PrivateFile([string]$Path, [string]$Contents) {
    # Apply access restrictions before any secret bytes are written.
    if (Test-Path -LiteralPath $Path) { Protect-PrivatePath $Path }
    $temporaryPath = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $stream = [System.IO.File]::Open($temporaryPath, [System.IO.FileMode]::CreateNew)
        $stream.Dispose()
        Protect-PrivatePath $temporaryPath
        [System.IO.File]::WriteAllText($temporaryPath, $Contents, [System.Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temporaryPath -Destination $Path -Force
    } finally {
        if (Test-Path -LiteralPath $temporaryPath) { Remove-Item -LiteralPath $temporaryPath -Force }
    }
}

function New-LocalPassword {
    $bytes = New-Object byte[] 24
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($bytes) } finally { $generator.Dispose() }
    return [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}

function Read-PrivateValue([string]$Path) {
    Protect-PrivatePath $Path
    $value = [System.IO.File]::ReadAllText($Path).TrimEnd([char[]]"`r`n")
    if ([string]::IsNullOrWhiteSpace($value) -or $value -match '[\r\n]') {
        throw 'A credential file is empty or contains embedded line breaks. Fill it locally before starting.'
    }
    return $value
}
