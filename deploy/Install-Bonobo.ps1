<#
.SYNOPSIS
    Installs or upgrades Bonobo Git Server in IIS from its Web Deploy package.

.DESCRIPTION
    Run this on the IIS server, as an administrator, from the folder that holds the package
    (Bonobo.Git.Server.zip).  It needs Microsoft Web Deploy 3.6 or 4.0 (the core feature is enough).

    Fresh install: the IIS application is created if it doesn't exist, in an app pool of its own
    (see -AppPool).
    Every install and upgrade grants the app pool's account Modify on App_Data, so Bonobo can
    rename, move and delete repository folders it didn't create itself.

    Upgrade: the application's files are made identical to the package.  Files the package doesn't
    have are removed, which also clears out an old precompiled installation (PrecompiledApp.config,
    bin\App_Web_*.dll).  Runtime data is never touched:
      - App_Data\Repositories, App_Data\Logs, App_Data\Recovery, App_Data\ADBackend, App_Data\CI (job logs and artifacts)
      - every file directly in App_Data (the database, config.xml, backups), except the two that
        ship with the package (App_Data\Web.config and App_Data\.gitconfig)
    The bundled git (App_Data\Git) is program files and is replaced.

    Before changing anything, the script copies the whole application folder to a backup folder,
    then asks Web Deploy for a preview and stops if the preview would delete anything protected.
    While files are copied the site is offline.  An application with an app pool of its own has its
    pool stopped (IIS then answers 503 without Retry-After, so GitLab runners try again within a
    minute); one that shares its pool shows app_offline.htm instead, so the pool keeps running for
    the other applications (ASP.NET then answers with Retry-After: 3600, and runners wait an hour).
    On the first request after an upgrade the application upgrades its own database.

.PARAMETER Application
    The IIS application, as "Site/Path", e.g. "Default Web Site/git".

.PARAMETER Package
    The Web Deploy package.  Defaults to Bonobo.Git.Server.zip next to this script.

.PARAMETER BackupFolder
    Where to copy the current application first.  Defaults to "<application folder>.backup-<date-time>".

.PARAMETER NoBackup
    Skip the backup (not recommended for upgrades).

.PARAMETER KeepBackups
    After a successful upgrade, keep this many of the newest backups with the default name and
    remove older ones (default 3; 0 keeps all).  Each backup is a full copy of the application
    folder, repositories included.

.PARAMETER AppPool
    Fresh install only: the app pool for the new application.  Defaults to the application's name
    (e.g. "git" for "Default Web Site/git"); it is created (.NET 4, integrated pipeline,
    ApplicationPoolIdentity) if it doesn't exist.  Ignored for upgrades.

.PARAMETER ApplicationFolder
    Fresh install only: the folder for the new application.  Defaults to the site's folder plus the
    application path (e.g. C:\inetpub\wwwroot\git).  Ignored for upgrades.

.PARAMETER Url
    If given, the script requests this URL afterwards (e.g. https://server/git/Home/LogOn) and
    reports the HTTP status.  The first request also runs the database upgrade.

.PARAMETER Preview
    Show what would change, and stop.

.EXAMPLE
    .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Preview
    .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Url https://server.example.com/git/Home/LogOn
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Application,
    [string]$Package = (Join-Path $PSScriptRoot 'Bonobo.Git.Server.zip'),
    [string]$BackupFolder,
    [switch]$NoBackup,
    [int]$KeepBackups = 3,
    [string]$AppPool,
    [string]$ApplicationFolder,
    [string]$Url,
    [switch]$Preview
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

# ---- Runtime data that an upgrade must never touch (regular expressions on the full path) ----
# Folders below App_Data holding data, and every file directly in App_Data except the two that ship.
$ProtectedDirs = '\\App_Data\\(Repositories|Logs|Recovery|ADBackend|CI)($|\\)'
$ProtectedFiles = '\\App_Data\\((Repositories|Logs|Recovery|ADBackend|CI)\\.*|(?!(Web\.config|\.gitconfig)$)[^\\]+)$'

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

function Find-MsDeploy {
    foreach ($key in 'HKLM:\SOFTWARE\Microsoft\IIS Extensions\MSDeploy\3', 'HKLM:\SOFTWARE\Microsoft\IIS Extensions\MSDeploy\4') {
        $installPath = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallPath
        if ($installPath -and (Test-Path (Join-Path $installPath 'msdeploy.exe'))) { return (Join-Path $installPath 'msdeploy.exe') }
    }
    $default = 'C:\Program Files\IIS\Microsoft Web Deploy V3\msdeploy.exe'
    if (Test-Path $default) { return $default }
    throw 'Microsoft Web Deploy is not installed.  Install Web Deploy 4.0 (or 3.6) from Microsoft first.'
}

# Web Deploy can't parse an argument that PowerShell quoted because of a space, so the whole
# command line is passed as one string.
function Invoke-MsDeploy([string]$exe, [string]$arguments, [string]$logFile) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -NoNewWindow -Wait -PassThru `
        -RedirectStandardOutput $logFile -RedirectStandardError "$logFile.err"
    $output = @(Get-Content $logFile) + @(Get-Content "$logFile.err")
    if ($p.ExitCode -ne 0) {
        $output | Select-Object -Last 15 | ForEach-Object { Write-Host "    $_" }
        throw "Web Deploy failed (exit code $($p.ExitCode)); see $logFile"
    }
    return $output
}

# True if the IIS application exists.  Asked for a path that isn't an application, appcmd answers
# with the application that would serve it (e.g. the site's root), so compare the names.
function Test-IisApp([string]$app) {
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $site, $path = $app.Split('/', 2)
    $name = "$site/" + $path
    $found = & $appcmd list app "/app.name:$name" /text:app.name 2>$null
    return ($LASTEXITCODE -eq 0 -and $found -and $found.Trim() -eq $name)
}

function Get-PhysicalPath([string]$app) {
    if (-not (Test-IisApp $app)) { return $null }
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $site, $path = $app.Split('/', 2)
    $vdir = "$site/" + $(if ($path) { "$path/" } else { '' })
    $physical = & $appcmd list vdir $vdir /text:physicalPath 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $physical) { return $null }
    return [Environment]::ExpandEnvironmentVariables($physical.Trim())
}

# ---- Checks ----
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script as an administrator.'
}
# web.config asks ASP.NET for 4.8.1 behaviour, so the site doesn't start on an older framework.
# 533320 is the registry Release value of .NET Framework 4.8.1 (533325 on some Windows versions).
$ndp = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction SilentlyContinue
if (-not $ndp -or $ndp.Release -lt 533320) {
    throw '.NET Framework 4.8.1 is not installed.  Install it from Microsoft (and restart if asked) first.'
}
$Package = (Resolve-Path $Package).Path
$msdeploy = Find-MsDeploy
$physicalPath = Get-PhysicalPath $Application
$isUpgrade = $physicalPath -and (Test-Path (Join-Path $physicalPath 'Web.config'))

Write-Step "Package:     $Package"
Write-Step "Application: $Application"
if ($isUpgrade) {
    Write-Step "Upgrading the installation in $physicalPath"
    if (Test-Path (Join-Path $physicalPath 'PrecompiledApp.config')) {
        Write-Host '    This is a precompiled installation (e.g. the official 6.5.0 release); its compiled files will be removed.'
    }
} else {
    Write-Step 'Fresh installation'
    # Give the application its own app pool.  Left to Web Deploy, it would join the site's default
    # pool and share a worker process with whatever runs there, possibly another Bonobo with
    # different versions of the same native libraries.
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $site, $appPath = $Application.Split('/', 2)
    if (-not $appPath) { throw "Give the application as ""Site/Path"", e.g. ""Default Web Site/git""." }
    if (-not $AppPool) { $AppPool = ($appPath -split '/')[-1] }
    if (-not $ApplicationFolder) {
        $siteRoot = Get-PhysicalPath "$site/"
        if (-not $siteRoot) { throw "IIS site '$site' not found." }
        $ApplicationFolder = Join-Path $siteRoot ($appPath -replace '/', '\')
    }
    # appcmd prints "not found" errors on standard output, so go by its exit code.
    & $appcmd list apppool $AppPool 2>$null | Out-Null
    $poolExists = $LASTEXITCODE -eq 0
    $appExists = Test-IisApp $Application
    Write-Host "    Application folder: $ApplicationFolder"
    Write-Host ("    App pool: {0}{1}" -f $AppPool, $(if ($poolExists) { ' (exists)' } else { ' (new: .NET 4, integrated, ApplicationPoolIdentity)' }))
    if (-not $Preview) {
        if (-not $poolExists) {
            & $appcmd add apppool "/name:$AppPool" /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Couldn't create the app pool '$AppPool'." }
        }
        New-Item -ItemType Directory -Force $ApplicationFolder | Out-Null
        if (-not $appExists) {
            & $appcmd add app "/site.name:$site" "/path:/$appPath" "/physicalPath:$ApplicationFolder" "/applicationPool:$AppPool" | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Couldn't create the IIS application '$Application'." }
        }
        $physicalPath = $ApplicationFolder
    }
}

# TEMP isn't set in every session (e.g. over SSH); fall back to the Windows temp folder.
$tempRoot = if ($env:TEMP) { $env:TEMP } else { Join-Path $env:windir 'Temp' }
$logDir = Join-Path $tempRoot ('bonobo-install-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $logDir | Out-Null

$common = '-source:package="{0}" -dest:auto -setParam:name="IIS Web Application Name",value="{1}"' -f $Package, $Application
$skips = '-skip:objectName=dirPath,absolutePath="{0}" -skip:objectName=filePath,absolutePath="{1}"' -f $ProtectedDirs, $ProtectedFiles
# The package's createApp step would move the application into the site's default app pool (its
# app pool setting is empty); the application exists by now, created above or by the administrator.
# The package's setAcl step still grants Write on App_Data; Modify is added after the install.
$skips += ' -skip:objectName=createApp'
$syncArgs = "-verb:sync $common $skips -enableRule:AppOffline -retryAttempts:5 -retryInterval:2000"

# ---- Preview ----
Write-Step 'Previewing the changes'
$previewLines = Invoke-MsDeploy $msdeploy "$syncArgs -whatif" (Join-Path $logDir 'preview.log')
# Web Deploy reports e.g. "Info: Deleting file (Default Web Site/git\bin\Old.dll)." and
# "Info: Deleting directory (...)", and ends with "Total changes: N (a added, d deleted, u updated, ...)".
$deletions = @($previewLines | Where-Object { $_ -match '^Info: Deleting (file|directory|filePath|dirPath) \((.*)\)\.?$' } | ForEach-Object { $Matches[2] })
$total = $previewLines | Where-Object { $_ -match '^Total changes: \d+ \((\d+) added, (\d+) deleted, (\d+) updated' } | Select-Object -Last 1
if ($total -and $total -match '^Total changes: \d+ \((\d+) added, (\d+) deleted, (\d+) updated') {
    $adds, $deleted, $updates = [int]$Matches[1], [int]$Matches[2], [int]$Matches[3]
} else {
    $adds, $deleted, $updates = 0, 0, 0
}
Write-Host ("    {0} to add, {1} to update, {2} to remove" -f $adds, $updates, $deleted)
# Fail closed: if the deletions listed don't add up to Web Deploy's own total, the check below
# can't be trusted (for example after a change in Web Deploy's messages), so stop.
if ($deletions.Count -ne $deleted) {
    throw "Couldn't verify the preview: Web Deploy reports $deleted deletions but $($deletions.Count) were listed.  Nothing was changed; see $logDir\preview.log"
}

# Belt and braces: never go ahead if Web Deploy would remove protected data.
$dangerous = @($deletions | Where-Object { $_ -match $ProtectedDirs -or $_ -match $ProtectedFiles })
if ($dangerous.Count -gt 0) {
    $dangerous | Select-Object -First 10 | ForEach-Object { Write-Host "    would remove: $_" -ForegroundColor Red }
    throw "The preview would remove protected data ($($dangerous.Count) items).  Nothing was changed."
}
if ($Preview) {
    $deletions | Select-Object -First 40 | ForEach-Object { Write-Host "    remove: $_" }
    Write-Step "Preview only; nothing was changed.  Full preview: $logDir\preview.log"
    return
}

# ---- Backup ----
if ($isUpgrade -and -not $NoBackup) {
    if (-not $BackupFolder) { $BackupFolder = $physicalPath.TrimEnd('\') + '.backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
    $size = (Get-ChildItem $physicalPath -Recurse -Force -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    $drive = Get-PSDrive -Name (Split-Path -Qualifier $BackupFolder).TrimEnd(':')
    if ($drive.Free -lt $size * 1.1) {
        throw ("Not enough free space for the backup: {0:N0} MB needed, {1:N0} MB free on {2}:" -f ($size / 1MB), ($drive.Free / 1MB), $drive.Name)
    }
    Write-Step ("Backing up {0:N0} MB to {1}" -f ($size / 1MB), $BackupFolder)
    # /E copies everything; /COPY:DAT keeps data, attributes and timestamps.  Robocopy exit codes below 8 mean success.
    & robocopy $physicalPath $BackupFolder /E /COPY:DAT /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "The backup failed (robocopy exit code $LASTEXITCODE).  Nothing was changed." }
}

# ---- Take the site offline and release its files ----
$stoppedPool = $null
if ($isUpgrade) {
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $pool = (& $appcmd list app "/app.name:$Application" /text:applicationPool 2>$null)
    # @(...) around the whole if: assigning an if's result unwraps a one-item array, and strict mode has no .Count for a string.
    $poolApps = @(if ($pool) { & $appcmd list app "/apppool.name:$pool" /text:app.name 2>$null | Where-Object { $_ } })
    if ($pool -and $poolApps.Count -eq 1) {
        # The application has its own pool: stop it.  While a pool is stopped, IIS answers 503 without
        # a Retry-After header, and GitLab runners try again within a minute.  (With app_offline.htm,
        # ASP.NET answers 503 with Retry-After: 3600, and gitlab-runner obeys it: an hour without jobs.)
        # Stopping the pool also ends its worker process, which releases the native libraries.
        Write-Step "Taking the site offline: stopping its app pool '$pool'"
        & $appcmd stop apppool "/apppool.name:$pool" | Out-Null
        $stoppedPool = $pool
    } else {
        Write-Step 'Taking the site offline'
        Set-Content -Path (Join-Path $physicalPath 'app_offline.htm') -Value '<html><body><h1>Bonobo Git Server is being upgraded</h1><p>Please try again in a few minutes.</p></body></html>'
        # app_offline.htm unloads the application, but native libraries (libgit2, SQLite) stay loaded
        # in the worker process until it exits.  Recycling the app pool replaces the worker; with the
        # site offline, the new one doesn't load them.  Other applications in the same pool only see
        # an ordinary recycle.
        if ($pool) {
            Write-Host "    The app pool '$pool' is shared with other applications, so it keeps running and the site shows" -ForegroundColor Yellow
            Write-Host '    app_offline.htm.  Meanwhile ASP.NET answers with Retry-After: 3600, so GitLab runners of this site' -ForegroundColor Yellow
            Write-Host '    may wait up to an hour before asking for jobs again (restart them, or give the application its own pool).' -ForegroundColor Yellow
            Write-Step "Recycling app pool '$pool' so its worker process releases the native libraries"
            & $appcmd recycle apppool "/apppool.name:$pool" | Out-Null
        }
    }
    $locked = { param($file) try { [IO.File]::Open($file, 'Open', 'ReadWrite', 'None').Dispose(); $false } catch { $true } }
    $native = @(Get-ChildItem (Join-Path $physicalPath 'bin') -Recurse -Include 'git2-*.dll', 'SQLite.Interop.dll' -ErrorAction SilentlyContinue)
    $deadline = (Get-Date).AddSeconds(120)
    while (@($native | Where-Object { & $locked $_.FullName }).Count -gt 0) {
        if ((Get-Date) -gt $deadline) {
            if ($stoppedPool) {
                throw "The application's libraries are still in use after 2 minutes, although its app pool '$pool' is stopped.  Nothing was changed apart from that; start the pool again to bring the site back."
            }
            throw "The application's libraries are still in use after 2 minutes.  The site is offline; nothing was changed apart from that.  Stop the app pool '$pool', then run the script again (or delete app_offline.htm to bring the old version back)."
        }
        Start-Sleep -Seconds 2
    }
}

# ---- Install ----
Write-Step 'Installing'
try {
    $lines = Invoke-MsDeploy $msdeploy $syncArgs (Join-Path $logDir 'install.log')
} catch {
    Write-Host ''
    $how = if ($stoppedPool) { "its app pool '$stoppedPool' is stopped" } else { 'app_offline.htm' }
    Write-Host "The installation did not finish.  The site has been left offline ($how) on purpose," -ForegroundColor Red
    Write-Host 'because some files may already be new and others old.  Fix the problem and run the script again,' -ForegroundColor Red
    if ($BackupFolder) { Write-Host "or go back with: .\Restore-Bonobo.ps1 -Application `"$Application`" -BackupFolder `"$BackupFolder`"" -ForegroundColor Red }
    throw
}
$lines | Where-Object { $_ -match '^Total changes' } | ForEach-Object { Write-Host "    $_" }

if (-not $physicalPath) { $physicalPath = Get-PhysicalPath $Application }
# Web Deploy normally removes app_offline.htm itself; make sure the site isn't left offline.
$offline = Join-Path $physicalPath 'app_offline.htm'
if (Test-Path $offline) { Remove-Item $offline -Force }
if ($stoppedPool) {
    Write-Step "Starting app pool '$stoppedPool'"
    & (Join-Path $env:windir 'System32\inetsrv\appcmd.exe') start apppool "/apppool.name:$stoppedPool" | Out-Null
}

# ---- App_Data permissions ----
# Bonobo creates, renames, moves and deletes repository folders.  Web Deploy's setAcl only grants
# Write, which doesn't include deleting or renaming, so folders that Bonobo didn't create itself
# (copied in and found by Rescan, or restored from a backup) couldn't be moved or deleted.  Grant
# the app pool's account Modify on App_Data, inherited by everything below it.
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
$pool = (& $appcmd list app "/app.name:$Application" /text:applicationPool 2>$null)
if ($pool) {
    $identityType = (& $appcmd list apppool "/apppool.name:$pool" /text:processModel.identityType 2>$null)
    $account = switch ($identityType) {
        'ApplicationPoolIdentity' { "IIS AppPool\$pool" }
        'NetworkService'          { 'NT AUTHORITY\NETWORK SERVICE' }
        'LocalService'            { 'NT AUTHORITY\LOCAL SERVICE' }
        'SpecificUser'            { (& $appcmd list apppool "/apppool.name:$pool" /text:processModel.userName 2>$null) }
        default                   { $null }   # LocalSystem can already do everything
    }
    if ($account) {
        $appData = Join-Path $physicalPath 'App_Data'
        Write-Step "Granting '$account' Modify on App_Data"
        $output = & icacls $appData /grant "${account}:(OI)(CI)M" /Q /C 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Host "    icacls failed: $output" -ForegroundColor Yellow
            Write-Host "    Grant '$account' Modify on $appData by hand; without it, moving or deleting repositories can fail." -ForegroundColor Yellow
        }
    }
}

# ---- Check ----
if ($Url) {
    Write-Step "Requesting $Url (the first request upgrades the database; this can take a while)"
    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 300
        Write-Host "    HTTP $($response.StatusCode)"
    } catch {
        Write-Host "    The request failed: $($_.Exception.Message)" -ForegroundColor Yellow
        Write-Host "    Check $physicalPath\App_Data\Logs."
    }
}

# ---- Old backups ----
# Keep the newest $KeepBackups backups made with the default name ("<application folder>.backup-<date-time>").
# Backups given another name with -BackupFolder are left alone.
if ($KeepBackups -gt 0 -and $physicalPath) {
    $leaf = Split-Path -Leaf $physicalPath.TrimEnd('\')
    $pattern = '^' + [regex]::Escape($leaf) + '\.backup-\d{8}-\d{6}$'
    $old = @(Get-ChildItem (Split-Path -Parent $physicalPath.TrimEnd('\')) -Directory |
            Where-Object { $_.Name -match $pattern -and (Test-Path (Join-Path $_.FullName 'Web.config')) } |
            Sort-Object Name -Descending | Select-Object -Skip $KeepBackups)
    foreach ($dir in $old) {
        Write-Step "Removing old backup $($dir.FullName)"
        Remove-Item $dir.FullName -Recurse -Force
    }
}

Write-Step 'Done'
if ($BackupFolder -and (Test-Path $BackupFolder)) {
    Write-Host "    Backup: $BackupFolder"
    Write-Host "    To go back: .\Restore-Bonobo.ps1 -Application `"$Application`" -BackupFolder `"$BackupFolder`""
}
Write-Host "    Logs: $logDir"
