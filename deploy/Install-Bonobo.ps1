<#
.SYNOPSIS
    Installs or upgrades Bonobo Git Server in IIS from its Web Deploy package.

.DESCRIPTION
    Run this on the IIS server, as an administrator, from the folder that holds the package
    (Bonobo.Git.Server.zip) and BonoboSetup.psm1.  It needs Microsoft Web Deploy 3.6 or 4.0 (the
    core feature is enough).

    Runtime data (the database, config.xml, repositories, logs, CI files) lives in the data folder:
    the bonobo-data subfolder of the folder the web.config setting DataFolder names, or App_Data
    when it is empty.

    Fresh install: the IIS application is created if it doesn't exist, in an app pool of its own
    (see -AppPool).  The data goes in -DataFolder, by default
    "C:\ProgramData\Bonobo Git Server\<application>" ("...\<website>\<application>" outside the
    Default Web Site), a folder only SYSTEM, Administrators and the app pool's account can use.
    The default folder must not hold data yet; a folder given with -DataFolder may (its data is used).

    Upgrade: the application's files are made identical to the package.  Files the package doesn't
    have are removed, which also clears out an old precompiled installation (PrecompiledApp.config,
    bin\App_Web_*.dll).  Runtime data is never touched: a data folder outside the application isn't
    part of it, and in App_Data everything except the program files (App_Data\Git,
    App_Data\Git-Windows7, App_Data\Web.config, App_Data\.gitconfig) is protected.  web.config
    is replaced, but the data folder and the settings an administrator may have changed are carried
    over (DataFolder, the data paths, the connection string, membership and authentication, Active
    Directory, IsPushAuditEnabled, CiEnabled, CiDataPath).

    Before changing anything, the script backs up the program files, the database, config.xml and
    the CI variable key (not repositories, logs or artifacts, which upgrades never change), then asks
    Web Deploy for a preview and stops if the preview would delete anything protected.  While files
    are copied the site is offline.  An application with an app pool of its own has its pool stopped
    (IIS then answers 503 without Retry-After, so GitLab runners try again within a minute); one that
    shares its pool shows app_offline.htm instead, so the pool keeps running for the other
    applications (ASP.NET then answers with Retry-After: 3600, and runners wait an hour).  On the
    first request after an upgrade the application upgrades its own database.

    Upgrade with -DataFolder naming another folder: after the upgrade, and only if the site answers
    -Url, the data is moved there with Move-BonoboData.ps1 (asked first; -Force skips the question).

.PARAMETER Application
    The IIS application, as "Site/Path", e.g. "Default Web Site/git".

.PARAMETER Package
    The Web Deploy package.  Defaults to Bonobo.Git.Server.zip next to this script.

.PARAMETER DataFolder
    Fresh install: where the data goes (default "C:\ProgramData\Bonobo Git Server\<application>",
    see above; an empty string means App_Data).  The data goes in its bonobo-data subfolder; one that
    already holds data is used.  Upgrade: a different folder moves the data there after the
    upgrade (needs -Url).  A full path on a local drive, e.g. "D:\Bonobo Data\git" or "E:\".

.PARAMETER BackupFolder
    Where to back up first.  Defaults to "<application folder>.backup-<date-time>".

.PARAMETER NoBackup
    Skip the backup (not recommended for upgrades).

.PARAMETER KeepBackups
    After a successful upgrade, keep this many of the newest backups with the default name and
    remove older ones (default 3; 0 keeps all).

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

.PARAMETER Force
    Don't ask before moving the data.

.EXAMPLE
    .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Preview
    .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Url https://server.example.com/git/Home/LogOn
    .\Install-Bonobo.ps1 -Application "Default Web Site/git" -DataFolder "D:\Bonobo Data\git" -Url https://server.example.com/git/Home/LogOn
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Application,
    [string]$Package,
    [AllowEmptyString()][string]$DataFolder,
    [string]$BackupFolder,
    [switch]$NoBackup,
    [int]$KeepBackups = 3,
    [string]$AppPool,
    [string]$ApplicationFolder,
    [string]$Url,
    [switch]$Preview,
    [switch]$Force
)

# First, in PowerShell 2.0 terms: Windows 7's PowerShell 2.0 can't run the rest (nor set $PSScriptRoot).
if ($PSVersionTable.PSVersion -lt [version]'5.1') {
    [Console]::Error.WriteLine("This script needs Windows PowerShell 5.1; this is PowerShell $($PSVersionTable.PSVersion).  On Windows 7 SP1, 8.1, Server 2008 R2 SP1, 2012 and 2012 R2, install Windows Management Framework 5.1 from https://www.microsoft.com/en-us/download/details.aspx?id=54616 and restart, then run this script again.")
    # PowerShell 2.0 turns exit 1 in a [CmdletBinding()] script run with -File into exit code 0, so a
    # PowerShell started for this script ends the process itself; an interactive console stays open.
    if ([Environment]::CommandLine -like "*$($MyInvocation.MyCommand.Name)*") { [Environment]::Exit(1) }
    exit 1
}
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'BonoboSetup.psm1') -Force -DisableNameChecking
if (-not $Package) { $Package = Join-Path $PSScriptRoot 'Bonobo.Git.Server.zip' }
$dataFolderGiven = $PSBoundParameters.ContainsKey('DataFolder')

# ---- Runtime data in App_Data that an upgrade must never touch (regular expressions on the full path) ----
# Every folder and file in App_Data except the program files (Git, Git-Windows7, Web.config, .gitconfig).
$ProtectedDirs = '\\App_Data\\(?!Git(-Windows7)?($|\\))[^\\]+($|\\)'
$ProtectedFiles = '\\App_Data\\((?!Git(-Windows7)?\\)[^\\]+\\.*|(?!(Web\.config|\.gitconfig)$)[^\\]+)$'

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

# ---- Checks ----
Assert-Administrator
# Both bundled gits (and the MSI) are 64-bit; on 32-bit Windows the site would start but git never would.
if (-not [Environment]::Is64BitOperatingSystem) {
    throw 'Bonobo Git Server needs 64-bit Windows: its bundled git is 64-bit only.  This is 32-bit Windows.'
}
# web.config asks ASP.NET for 4.8 behaviour, so the site doesn't start on an older framework.
# 528040 is the lowest registry Release value of .NET Framework 4.8 (528049 on Windows 7 and 8.1,
# higher on newer Windows and with 4.8.1).
$ndp = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction SilentlyContinue
if (-not $ndp -or $ndp.Release -lt 528040) {
    throw '.NET Framework 4.8 is not installed.  Install it (or 4.8.1) from Microsoft (and restart if asked) first.'
}
$Package = (Resolve-Path $Package).Path
$msdeploy = Find-MsDeploy
$physicalPath = Get-PhysicalPath $Application
$isUpgrade = $physicalPath -and (Test-Path (Join-Path $physicalPath 'Web.config'))
# Windows Installer keeps a record of the files it installed; changed behind its back, its upgrades,
# repairs and uninstall would go wrong.
$msiApplication = Get-MsiApplication
if ($msiApplication -and $msiApplication.Trim('/') -eq $Application.Trim('/')) {
    throw "$Application was installed with the MSI (Bonobo.Git.Server-<version>.msi).  Upgrade it with a newer MSI, not with this script.  Nothing was changed."
}
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'

Write-Step "Package:     $Package"
Write-Step "Application: $Application"
$moveTo = $null
if ($isUpgrade) {
    $oldVersion = Get-BonoboVersion $physicalPath
    Write-Step "Upgrading the installation in $physicalPath (version $(if ($oldVersion) { $oldVersion } else { 'unknown' }))"
    if (Test-Path (Join-Path $physicalPath 'PrecompiledApp.config')) {
        Write-Host '    This is a precompiled installation (e.g. the official 6.5.0 release); its compiled files will be removed.'
    }
    # Settings to carry into the new web.config, and where the data is now.
    $carried = Get-CarriedSettings (Read-WebConfig $physicalPath)
    $currentData = Resolve-DataFolder $(if ($carried.AppSettings.Contains('DataFolder')) { $carried.AppSettings['DataFolder'] } else { '' }) $physicalPath
    Write-Host "    Data folder: $currentData"
    if ($dataFolderGiven) {
        $target = Resolve-DataFolder $DataFolder $physicalPath
        if (-not (Test-SamePath $target $currentData)) {
            if (-not $Url) { throw '-DataFolder moves the data after the upgrade, which needs -Url to check the site before and after the move.  Nothing was changed.' }
            $moveSize = Measure-DataItems (Get-DataItems $currentData $physicalPath)
            Assert-MoveTarget $currentData $target $physicalPath $moveSize.Bytes
            $moveTo = $target
            # What Move-BonoboData.ps1 is given: the chosen folder (it adds bonobo-data itself), or '' for App_Data.
            $moveSetting = if ([string]::IsNullOrWhiteSpace($DataFolder)) { '' } else { Resolve-ChosenFolder $DataFolder $physicalPath }
            Write-Host ("    After the upgrade, the data ({0:N0} files, {1:N0} MB) moves to {2}" -f $moveSize.Files, ($moveSize.Bytes / 1MB), $target)
        }
    }
} else {
    Write-Step 'Fresh installation'
    # Give the application its own app pool.  Left to Web Deploy, it would join the site's default
    # pool and share a worker process with whatever runs there, possibly another Bonobo with
    # different versions of the same native libraries.
    $site, $appPath = $Application.Split('/', 2)
    if (-not $appPath) { throw "Give the application as ""Site/Path"", e.g. ""Default Web Site/git""." }
    $leaf = ($appPath -split '/')[-1]
    if (-not $AppPool) { $AppPool = $leaf }
    if (-not $ApplicationFolder) {
        $siteRoot = Get-PhysicalPath "$site/"
        if (-not $siteRoot) { throw "IIS site '$site' not found." }
        $ApplicationFolder = Join-Path $siteRoot ($appPath -replace '/', '\')
    }
    if (-not $dataFolderGiven) { $DataFolder = Get-DefaultDataFolder $Application }
    $newData = Resolve-DataFolder $DataFolder $ApplicationFolder
    if ($newData.StartsWith('\\')) { throw "The data folder must be on a local drive, not a network share ($newData)." }
    $carried = [pscustomobject]@{ AppSettings = [ordered]@{ DataFolder = $(if ([string]::IsNullOrWhiteSpace($DataFolder)) { '' } else { Resolve-ChosenFolder $DataFolder $ApplicationFolder }) }; ConnectionString = $null; ProviderName = $null }
    # appcmd prints "not found" errors on standard output, so go by its exit code.
    & $appcmd list apppool $AppPool 2>$null | Out-Null
    $poolExists = $LASTEXITCODE -eq 0
    $appExists = Test-IisApp $Application
    Write-Host "    Application folder: $ApplicationFolder"
    Write-Host "    Data folder: $(Resolve-ChosenFolder $DataFolder $ApplicationFolder)"
    if (-not [string]::IsNullOrWhiteSpace($DataFolder)) { Write-Host "    The data goes in its subfolder $newData" }
    if (@(Get-DataItems $newData $ApplicationFolder).Count -gt 0) {
        # Taken over only when asked for by name: the default folder may belong to another installation.
        if (-not $dataFolderGiven) {
            throw "The default data folder $newData already holds data, perhaps another installation's.  To use that data, give it with -DataFolder; otherwise choose another folder.  Nothing was changed."
        }
        Write-Host '    The data folder already holds data; the new installation will use it.' -ForegroundColor Yellow
    }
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
        if (-not (Test-SamePath $newData (Join-Path $physicalPath 'App_Data'))) {
            Initialize-DataFolder $newData (Get-PoolAccount (Get-AppPool $Application)) | Out-Null
        }
    }
}

# TEMP isn't set in every session (e.g. over SSH); fall back to the Windows temp folder.
$tempRoot = if ($env:TEMP) { $env:TEMP } else { Join-Path $env:windir 'Temp' }
$logDir = Join-Path $tempRoot ('bonobo-install-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $logDir | Out-Null

$common = '-source:package="{0}" -dest:auto -setParam:name="IIS Web Application Name",value="{1}"' -f $Package, $Application
$skips = '-skip:objectName=dirPath,absolutePath="{0}" -skip:objectName=filePath,absolutePath="{1}"' -f $ProtectedDirs, $ProtectedFiles
# The script's own app_offline.htm stays until the new web.config has its settings.
$skips += ' -skip:objectName=filePath,absolutePath="\\app_offline\.htm$"'
# The package's createApp step would move the application into the site's default app pool (its
# app pool setting is empty); the application exists by now, created above or by the administrator.
# The package's setAcl step still grants Write on App_Data; Modify is added after the install.
$skips += ' -skip:objectName=createApp'
# The package carries two gits; each Windows gets only the one it can run (App_Data\Git from
# Windows 10 on, App_Data\Git-Windows7 before).  A copy of the other one that an earlier
# installation left is removed after the files are copied.
$unneededGit = if (Test-BeforeWindows10) { 'Git' } else { 'Git-Windows7' }
$skips += (' -skip:objectName=dirPath,absolutePath="\\App_Data\\{0}($|\\)" -skip:objectName=filePath,absolutePath="\\App_Data\\{0}\\"' -f $unneededGit)
$syncArgs = "-verb:sync $common $skips -retryAttempts:5 -retryInterval:2000"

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

# ---- Confirm the move ----
if ($moveTo -and -not $Force) {
    Write-Host ''
    Write-Host "After the upgrade the data moves from $currentData to $moveTo."
    Write-Host 'The site is offline during the copy.'
    if ((Read-Host 'Continue with the upgrade and the move? [y/N]') -notmatch '^(y|yes)$') { Write-Host 'Cancelled; nothing was changed.'; return }
}

# ---- Backup ----
# The program files, plus the database, config.xml, the CI variable key and the Active Directory
# store: what an upgrade can change.  Repositories, logs, recovery files and CI logs and artifacts
# aren't copied; upgrades never touch them.
if ($isUpgrade -and -not $NoBackup) {
    if (-not $BackupFolder) { $BackupFolder = $physicalPath.TrimEnd('\') + '.backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
    $appData = Join-Path $physicalPath 'App_Data'
    $bulk = @($BulkDataDirs | ForEach-Object { Join-Path $appData $_ })
    $external = -not (Test-SamePath $currentData $appData)
    $parts = @(Get-ChildItem -LiteralPath $physicalPath -Force | Where-Object { $_.Name -ne 'App_Data' }) +
             @(Get-ChildItem -LiteralPath $appData -Force -ErrorAction SilentlyContinue | Where-Object { $BulkDataDirs -notcontains $_.Name })
    if ($external) {
        $parts += @(Get-ChildItem -LiteralPath $currentData -Force -ErrorAction SilentlyContinue | Where-Object { -not $_.PSIsContainer -or $_.Name -eq 'ADBackend' })
    }
    $size = (Measure-DataItems $parts).Bytes
    $drive = Get-PSDrive -Name (Split-Path -Qualifier $BackupFolder).TrimEnd(':')
    if ($drive.Free -lt $size * 1.1) {
        throw ("Not enough free space for the backup: {0:N0} MB needed, {1:N0} MB free on {2}:" -f ($size / 1MB), ($drive.Free / 1MB), $drive.Name)
    }
    Write-Step ("Backing up {0:N0} MB to {1} (program files, database, settings, CI variable key)" -f ($size / 1MB), $BackupFolder)
    # /E copies everything; /COPY:DAT keeps data, attributes and timestamps.  Robocopy exit codes below 8 mean success.
    & robocopy $physicalPath $BackupFolder /E /COPY:DAT /XD $bulk /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "The backup failed (robocopy exit code $LASTEXITCODE).  Nothing was changed." }
    # The data of an external data folder goes in the backup's DataFolder subfolder.
    $dataBackup = if ($external) { Join-Path $BackupFolder 'DataFolder' } else { Join-Path $BackupFolder 'App_Data' }
    if ($external) {
        & robocopy $currentData $dataBackup /COPY:DAT /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "The backup of the data folder failed (robocopy exit code $LASTEXITCODE).  Nothing was changed." }
        if (Test-Path (Join-Path $currentData 'ADBackend')) {
            & robocopy (Join-Path $currentData 'ADBackend') (Join-Path $dataBackup 'ADBackend') /E /COPY:DAT /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "The backup of the data folder failed (robocopy exit code $LASTEXITCODE).  Nothing was changed." }
        }
    }
    # The key is where CiDataPath says (CI in the data folder by default); the backup keeps it as CI\ci-variables.key.
    $key = Get-CiKeyFile $carried.AppSettings['CiDataPath'] $currentData $physicalPath
    if (Test-Path -LiteralPath $key) {
        New-Item -ItemType Directory -Force (Join-Path $dataBackup 'CI') | Out-Null
        Copy-Item -LiteralPath $key -Destination (Join-Path $dataBackup $CiKeyFile) -Force
    }
}

# ---- Take the site offline and release its files ----
# app_offline.htm stays until the new web.config has the carried settings, so no request starts the
# new version on the wrong data folder.
if ($isUpgrade) {
    $siteState = Stop-BonoboSite $Application $physicalPath 'being upgraded' -Offline
} else {
    $offlineFile = Join-Path $physicalPath 'app_offline.htm'
    Set-Content -Path $offlineFile -Value '<html><body><h1>Bonobo Git Server is being installed</h1><p>Please try again in a few minutes.</p></body></html>'
    $siteState = [pscustomobject]@{ Pool = (Get-AppPool $Application); StoppedPool = $null; OfflineFile = $offlineFile }
}

# ---- Install ----
Write-Step 'Installing'
try {
    $lines = Invoke-MsDeploy $msdeploy $syncArgs (Join-Path $logDir 'install.log')
    $lines | Where-Object { $_ -match '^Total changes' } | ForEach-Object { Write-Host "    $_" }
    $otherGit = Join-Path $physicalPath "App_Data\$unneededGit"
    if (Test-Path -LiteralPath $otherGit) {
        Write-Host "    removing App_Data\$unneededGit (this Windows can't use it or doesn't need it)"
        Remove-Item -LiteralPath $otherGit -Recurse -Force
    }
    Write-Step 'Settings'
    $config = Read-WebConfig $physicalPath
    Set-CarriedSettings $config $carried
    Save-WebConfig $config $physicalPath
} catch {
    Write-Host ''
    $how = if ($siteState.StoppedPool) { "its app pool '$($siteState.StoppedPool)' is stopped" } else { 'app_offline.htm' }
    Write-Host "The installation did not finish.  The site has been left offline ($how) on purpose," -ForegroundColor Red
    Write-Host 'because some files may already be new and others old.  Fix the problem and run the script again,' -ForegroundColor Red
    if ($BackupFolder) { Write-Host "or go back with: .\Restore-Bonobo.ps1 -Application `"$Application`" -BackupFolder `"$BackupFolder`"" -ForegroundColor Red }
    throw
}
Start-BonoboSite $siteState

# ---- Permissions ----
# Bonobo creates, renames, moves and deletes repository folders.  Web Deploy's setAcl only grants
# Write, which doesn't include deleting or renaming, so folders that Bonobo didn't create itself
# (copied in and found by Rescan, or restored from a backup) couldn't be moved or deleted.  Grant
# the app pool's account Modify on App_Data and the data folder, inherited by everything below.
$account = Get-PoolAccount (Get-AppPool $Application)
Grant-Modify (Join-Path $physicalPath 'App_Data') $account
$dataNow = Resolve-DataFolder (Get-AppSetting (Read-WebConfig $physicalPath) 'DataFolder') $physicalPath
if (-not (Test-SamePath $dataNow (Join-Path $physicalPath 'App_Data')) -and (Test-Path $dataNow)) {
    Grant-Modify $dataNow $account
}

# ---- Check ----
$answered = $false
if ($Url) {
    try {
        $answered = (Test-BonoboSite $Url) -eq 200
    } catch {
        Write-Host "    The request failed: $($_.Exception.Message)" -ForegroundColor Yellow
        Write-Host "    Check the logs in $dataNow\Logs."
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

Write-Step $(if ($isUpgrade) { 'Upgrade done' } else { 'Installation done' })
if ($BackupFolder -and (Test-Path $BackupFolder)) {
    Write-Host "    Backup: $BackupFolder"
    Write-Host "    To go back: .\Restore-Bonobo.ps1 -Application `"$Application`" -BackupFolder `"$BackupFolder`""
}
Write-Host "    Logs: $logDir"

# ---- Move the data ----
# Only now: the new version reads DataFolder, whatever version the installation started from.
if ($moveTo) {
    if (-not $answered) {
        Write-Host ''
        Write-Host "The site didn't answer $Url after the upgrade, so the data was not moved." -ForegroundColor Red
        Write-Host "Once the site works, move it with: .\Move-BonoboData.ps1 -Application `"$Application`" -DataFolder `"$moveSetting`" -Url $Url" -ForegroundColor Red
        exit 1
    }
    Write-Host ''
    & (Join-Path $PSScriptRoot 'Move-BonoboData.ps1') -Application $Application -DataFolder $moveSetting -Url $Url -Force
}
