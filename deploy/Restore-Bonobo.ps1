<#
.SYNOPSIS
    Puts a Bonobo Git Server installation back to a backup made by Install-Bonobo.ps1.

.DESCRIPTION
    Makes the application folder identical to the backup folder: program files, database,
    settings and repositories.  Anything changed since the backup is lost, including pushes to
    repositories, so the script asks before it starts (use -Force to skip the question).
    The site shows "offline" while files are copied.

.PARAMETER Application
    The IIS application, as "Site/Path", e.g. "Default Web Site/git".

.PARAMETER BackupFolder
    The backup folder that Install-Bonobo.ps1 reported.

.EXAMPLE
    .\Restore-Bonobo.ps1 -Application "Default Web Site/git" -BackupFolder "C:\inetpub\wwwroot\git.backup-20261123-101500"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Application,
    [Parameter(Mandatory = $true)][string]$BackupFolder,
    [switch]$Force
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script as an administrator.'
}
if (-not (Test-Path (Join-Path $BackupFolder 'Web.config'))) {
    throw "$BackupFolder doesn't look like a Bonobo backup (no Web.config)."
}

$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
$site, $path = $Application.Split('/', 2)
# Asked for a path that isn't an application, appcmd answers with the application that would
# serve it (e.g. the site's root), so check the name first.
$found = & $appcmd list app "/app.name:$site/$path" /text:app.name 2>$null
if ($LASTEXITCODE -ne 0 -or -not $found -or $found.Trim() -ne "$site/$path") { throw "IIS application '$Application' not found." }
$physical =& $appcmd list vdir ("$site/" + $(if ($path) { "$path/" } else { '' })) /text:physicalPath 2>$null
if ($LASTEXITCODE -ne 0 -or -not $physical) { throw "IIS application '$Application' not found." }
$physical = [Environment]::ExpandEnvironmentVariables($physical.Trim())

Write-Host "This makes $physical identical to $BackupFolder."
Write-Host 'Everything changed since the backup is lost, including pushes to repositories.' -ForegroundColor Yellow
if (-not $Force) {
    if ((Read-Host 'Type YES to continue') -ne 'YES') { Write-Host 'Cancelled; nothing was changed.'; return }
}

# Take the site offline, then mirror the backup.  An application with an app pool of its own has its
# pool stopped: IIS then answers 503 without Retry-After, and GitLab runners try again within a minute
# (ASP.NET's answer for app_offline.htm says Retry-After: 3600, which makes them wait an hour).  One
# that shares its pool shows app_offline.htm, which Robocopy /MIR is told to leave alone, so the site
# stays offline until the copy is done.
$offline = Join-Path $physical 'app_offline.htm'
$pool = (& $appcmd list app "/app.name:$Application" /text:applicationPool 2>$null)
# @(...) around the whole if: assigning an if's result unwraps a one-item array, and strict mode has no .Count for a string.
$poolApps = @(if ($pool) { & $appcmd list app "/apppool.name:$pool" /text:app.name 2>$null | Where-Object { $_ } })
$stoppedPool = $null
if ($pool -and $poolApps.Count -eq 1) {
    Write-Host "Stopping the app pool '$pool' while the files are restored."
    & $appcmd stop apppool "/apppool.name:$pool" | Out-Null
    $stoppedPool = $pool
} else {
    Set-Content -Path $offline -Value '<html><body><h1>Bonobo Git Server is being restored</h1><p>Please try again in a few minutes.</p></body></html>'
    # Native libraries (libgit2, SQLite) stay loaded in the worker process after the application
    # unloads; recycle the app pool so they are released, and wait until they are.
    if ($pool) {
        Write-Host "Recycling app pool '$pool' so its worker process releases the application's files."
        & $appcmd recycle apppool "/apppool.name:$pool" | Out-Null
    }
}
$native = @(Get-ChildItem (Join-Path $physical 'bin') -Recurse -Include 'git2-*.dll', 'SQLite.Interop.dll' -ErrorAction SilentlyContinue)
$deadline = (Get-Date).AddSeconds(120)
while (@($native | Where-Object { try { [IO.File]::Open($_.FullName, 'Open', 'ReadWrite', 'None').Dispose(); $false } catch { $true } }).Count -gt 0) {
    if ((Get-Date) -gt $deadline) { throw "The application's files are still in use after 2 minutes.  The site is offline; stop the app pool '$pool' and run the script again." }
    Start-Sleep -Seconds 2
}
try {
    & robocopy $BackupFolder $physical /MIR /COPY:DAT /R:5 /W:2 /XF app_offline.htm /NFL /NDL /NJH /NP
    if ($LASTEXITCODE -ge 8) { throw "Restore failed (robocopy exit code $LASTEXITCODE).  The site is still offline; fix the problem and run the script again." }
} finally {
    if ($LASTEXITCODE -lt 8) {
        Remove-Item $offline -Force -ErrorAction SilentlyContinue
        if ($stoppedPool) { & $appcmd start apppool "/apppool.name:$stoppedPool" | Out-Null }
    }
}
Write-Host 'Restored.'
