# Run by the MSI before it changes any files (custom action BonoboPrepare), and again if the
# installation fails (BonoboRollback).  The MSI's own scripts aren't on disk yet at that point, so
# this one is self-contained: the build embeds it in the MSI (docs/design/msi.md).
#
#   Prepare   works out what the installation is (fresh, upgrade of an MSI installation, conversion
#             of a Web Deploy installation, repair), checks it can go ahead, backs up, takes the
#             site offline, and for a conversion removes the old program files (the MSI wouldn't
#             replace files it didn't install).  Writes what it did to a state file for
#             Configure-BonoboMsi.ps1 and for Rollback.
#   Offline   (rollback, before Windows Installer takes its files back) takes the site offline again
#             if Configure had started it: files in use can't be removed, only renamed.
#   Rollback  puts things back as they were: program files from the backup (conversion),
#             web.config, IIS changes made by Configure, and the site running again.
param(
    [string]$Step,
    [string]$Site,
    [string]$AppPath,
    [string]$AppFolder,
    [string]$Installed,
    [string]$Upgrading,
    [string]$DataFolder
)
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
$stateFile = Join-Path $env:windir 'Temp\bonobo-msi-state.json'
$programItems = @('Git', 'Git-Windows7', 'Web.config', '.gitconfig')
$bulkDataDirs = @('Repositories', 'Logs', 'Recovery', 'CI')
$AppPath = $AppPath.Trim('/')
$application = "$Site/$AppPath"
$AppFolder = $AppFolder.TrimEnd('\')

function Say($text) { Write-Host "Bonobo: $text" }

function Get-IisApp {
    $found = & $appcmd list app "/app.name:$application" /text:app.name 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $found -or $found.Trim() -ne $application) { return $null }
    $physical = & $appcmd list vdir "$application/" /text:physicalPath 2>$null
    $pool = & $appcmd list app "/app.name:$application" /text:applicationPool 2>$null
    return [pscustomobject]@{
        Folder = [Environment]::ExpandEnvironmentVariables("$physical".Trim()).TrimEnd('\')
        Pool = "$pool".Trim()
    }
}

function Save-State($state) { $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8 }

function Get-DataFolder([string]$folder) {
    # The folder holding the data: <DataFolder>\bonobo-data, or App_Data when DataFolder is empty.
    $config = Join-Path $folder 'Web.config'
    if (-not (Test-Path -LiteralPath $config)) { return Join-Path $folder 'App_Data' }
    $xml = New-Object Xml.XmlDocument
    $xml.Load($config)
    $node = $xml.SelectSingleNode("/configuration/appSettings/add[@key='DataFolder']")
    $value = if ($node) { $node.GetAttribute('value') } else { '' }
    if ([string]::IsNullOrWhiteSpace($value)) { return Join-Path $folder 'App_Data' }
    return Join-Path $value.TrimEnd('\') 'bonobo-data'
}

function Stop-Site($state) {
    $apps = @(& $appcmd list app "/apppool.name:$($state.Pool)" /text:app.name 2>$null | Where-Object { $_ })
    $offline = Join-Path $AppFolder 'app_offline.htm'
    Set-Content -LiteralPath $offline -Value '<html><body><h1>Bonobo Git Server is being updated</h1><p>Please try again in a few minutes.</p></body></html>'
    $state.OfflineFile = $offline
    if ($state.Pool -and $apps.Count -eq 1) {
        # Only a pool that was running is started again afterwards; a stopped one stays stopped.
        $running = "$(& $appcmd list apppool "/apppool.name:$($state.Pool)" /text:state 2>$null)".Trim() -ne 'Stopped'
        if ($running) {
            Say "stopping app pool '$($state.Pool)'"
            & $appcmd stop apppool "/apppool.name:$($state.Pool)" | Out-Null
            $state.StoppedPool = $state.Pool
        } else {
            Say "app pool '$($state.Pool)' is stopped and stays stopped"
        }
    } elseif ($state.Pool) {
        # A shared pool keeps running for the other applications; recycling releases the native libraries.
        Say "app pool '$($state.Pool)' is shared: showing app_offline.htm and recycling it"
        & $appcmd recycle apppool "/apppool.name:$($state.Pool)" | Out-Null
    }
    Save-State $state
    # ASP.NET's compiler server (bin\roslyn\VBCSCompiler.exe) outlives the worker process for a while and holds its files.
    $roslyn = (Join-Path $AppFolder 'bin\roslyn\').ToLowerInvariant()
    Get-CimInstance Win32_Process -Filter "Name = 'VBCSCompiler.exe'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.ToLowerInvariant().StartsWith($roslyn) } |
        ForEach-Object { Say "ending the compiler server (process $($_.ProcessId))"; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $native = @(Get-ChildItem (Join-Path $AppFolder 'bin') -Recurse -Include 'git2-*.dll', 'SQLite.Interop.dll' -ErrorAction SilentlyContinue)
    $deadline = (Get-Date).AddSeconds(120)
    foreach ($file in $native) {
        while ($true) {
            try { [IO.File]::Open($file.FullName, 'Open', 'ReadWrite', 'None').Dispose(); break } catch { }
            if ((Get-Date) -gt $deadline) { throw "$($file.FullName) is still in use after 2 minutes." }
            Start-Sleep -Seconds 2
        }
    }
}

function Invoke-Robocopy([string[]]$arguments, [string]$what) {
    & robocopy @arguments /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "$what failed (robocopy exit code $LASTEXITCODE)." }
}

function Backup-Installation($state) {
    $backup = $AppFolder + '.backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    $appData = Join-Path $AppFolder 'App_Data'
    $data = Get-DataFolder $AppFolder
    $external = $data.TrimEnd('\') -ne $appData
    Say "backing up the program files, database and settings to $backup"
    $exclude = @($bulkDataDirs | ForEach-Object { Join-Path $appData $_ })
    Invoke-Robocopy (@($AppFolder, $backup, '/E', '/COPY:DAT', '/XD') + $exclude + @('/XF', 'app_offline.htm')) 'The backup'
    if ($external -and (Test-Path -LiteralPath $data)) {
        $dataBackup = Join-Path $backup 'DataFolder'
        Invoke-Robocopy @($data, $dataBackup, '/COPY:DAT') 'The backup of the data folder'
        if (Test-Path (Join-Path $data 'ADBackend')) { Invoke-Robocopy @((Join-Path $data 'ADBackend'), (Join-Path $dataBackup 'ADBackend'), '/E', '/COPY:DAT') 'The backup of the data folder' }
        $key = Join-Path $data 'CI\ci-variables.key'
        if (Test-Path -LiteralPath $key) {
            New-Item -ItemType Directory -Force (Join-Path $dataBackup 'CI') | Out-Null
            Copy-Item -LiteralPath $key -Destination (Join-Path $dataBackup 'CI') -Force
        }
    }
    $state.Backup = $backup
    Save-State $state
}

# Program files of an installation the MSI didn't make: everything except the data in App_Data.
function Remove-OldProgramFiles {
    Say 'removing the old program files (the backup has them)'
    foreach ($item in Get-ChildItem -LiteralPath $AppFolder -Force) {
        if ($item.Name -in 'App_Data', 'app_offline.htm', 'Web.config.previous') { continue }
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
    foreach ($name in $programItems) {
        $path = Join-Path $AppFolder "App_Data\$name"
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
}

function Invoke-Prepare {
    if (-not $AppPath) { throw 'The application path is empty: give BONOBO_PATH, e.g. BONOBO_PATH=git.' }
    if ($AppFolder -match '/') { throw "The application folder '$AppFolder' isn't a valid folder; for an application path with several parts, give BONOBO_APPFOLDER." }
    if (Test-Path -LiteralPath $stateFile) { Remove-Item -LiteralPath $stateFile -Force }
    $siteFound = & $appcmd list site "/site.name:$Site" /text:name 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $siteFound) { throw "The IIS website '$Site' doesn't exist." }
    $app = Get-IisApp
    $mode = if ($Installed) { 'Repair' } elseif ($Upgrading) { 'Upgrade' } elseif ($app) { 'Convert' } else { 'Fresh' }
    $state = [pscustomobject]@{ Mode = $mode; Pool = $null; StoppedPool = $null; OfflineFile = $null; Backup = $null
                                RemovedProgramFiles = $false; CreatedApp = $false; CreatedPool = $null; WebConfigSaved = $false
                                WroteWebConfig = $false }
    Say "$mode of $application in $AppFolder"
    if ($app) {
        if ($app.Folder -ne $AppFolder) {
            throw "The IIS application $application is in $($app.Folder), not in $AppFolder.  Run the installation again with BONOBO_APPFOLDER=""$($app.Folder)"" (or choose that folder in the dialog).  Nothing was changed."
        }
        $state.Pool = $app.Pool
        if (-not (Test-Path -LiteralPath (Join-Path $AppFolder 'bin\Bonobo.Git.Server.dll')) -and $mode -ne 'Repair') {
            throw "The IIS application $application exists but isn't a Bonobo Git Server installation.  Choose another application path.  Nothing was changed."
        }
    } elseif ($mode -ne 'Fresh') {
        throw "The IIS application $application doesn't exist any more.  Uninstall Bonobo Git Server and install it again (the data folder is kept)."
    } elseif ((Test-Path -LiteralPath $AppFolder) -and @(Get-ChildItem -LiteralPath $AppFolder -Force).Count -gt 0) {
        throw "The folder $AppFolder isn't empty.  Choose another application folder (BONOBO_APPFOLDER) or empty it.  Nothing was changed."
    }
    if ($mode -eq 'Fresh' -and -not $DataFolder) {
        # The default data folder (as Get-DefaultDataFolder in BonoboSetup.psm1) must not hold data: it
        # might be another installation's.  Data in a folder named on purpose is used.
        $default = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Bonobo Git Server'
        if ($Site -ne 'Default Web Site') { $default = Join-Path $default $Site }
        $default = Join-Path $default ($AppPath -replace '/', '\')
        $data = Join-Path $default 'bonobo-data'
        if ((Test-Path -LiteralPath $data) -and @(Get-ChildItem -LiteralPath $data -Force).Count -gt 0) {
            throw "The default data folder $default already holds data in its bonobo-data subfolder, perhaps another installation's.  To use that data, enter $default as the data folder (BONOBO_DATAFOLDER); otherwise choose another application path or data folder.  Nothing was changed."
        }
    }
    Save-State $state
    if (-not $app) { return }

    if ($mode -in 'Upgrade', 'Convert') { Backup-Installation $state }
    Stop-Site $state
    $config = Join-Path $AppFolder 'Web.config'
    if ($mode -ne 'Repair' -and (Test-Path -LiteralPath $config)) {
        Copy-Item -LiteralPath $config -Destination (Join-Path $AppFolder 'Web.config.previous') -Force
        $state.WebConfigSaved = $true
        Save-State $state
    }
    if ($mode -eq 'Convert') {
        $state.RemovedProgramFiles = $true
        Save-State $state
        Remove-OldProgramFiles
    }
}

function Invoke-Offline {
    if (-not (Test-Path -LiteralPath $stateFile)) { return }
    $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
    if (-not (Test-Path -LiteralPath $AppFolder)) { return }
    Say 'taking the site offline before the files are put back'
    $stopped = $state.StoppedPool
    Stop-Site $state
    # Stop-Site records the pool it stopped now; Rollback starts it only if it was running before
    # (a pool the installer created is removed instead).
    if ($state.CreatedPool -or ($state.Mode -eq 'Fresh')) { $state.StoppedPool = $stopped }
    Save-State $state
}

function Invoke-Rollback {
    if (-not (Test-Path -LiteralPath $stateFile)) { Say 'nothing to undo'; return }
    $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
    Say "undoing the $($state.Mode.ToLower()) of $application"
    if ($state.CreatedApp) {
        & $appcmd delete app "/app.name:$application" | Out-Null
        Say "removed the IIS application $application"
    }
    if ($state.CreatedPool) {
        & $appcmd delete apppool "/apppool.name:$($state.CreatedPool)" | Out-Null
        Say "removed the app pool $($state.CreatedPool)"
    }
    if ($state.RemovedProgramFiles -and $state.Backup -and (Test-Path -LiteralPath $state.Backup)) {
        Say "restoring the old program files from $($state.Backup)"
        Invoke-Robocopy @($state.Backup, $AppFolder, '/E', '/COPY:DAT', '/XD', (Join-Path $state.Backup 'DataFolder')) 'Restoring the program files'
    }
    if ($state.OfflineFile -and (Test-Path -LiteralPath $state.OfflineFile)) { Remove-Item -LiteralPath $state.OfflineFile -Force }
    $previous = Join-Path $AppFolder 'Web.config.previous'
    if ($state.WebConfigSaved -and (Test-Path -LiteralPath $previous)) {
        Move-Item -LiteralPath $previous -Destination (Join-Path $AppFolder 'Web.config') -Force
    } elseif ($state.Mode -eq 'Fresh' -and $state.WroteWebConfig) {
        # Not one of the MSI's files, so its own rollback leaves it; then the folder is empty again.
        $config = Join-Path $AppFolder 'Web.config'
        if (Test-Path -LiteralPath $config) { Remove-Item -LiteralPath $config -Force }
        if ((Test-Path -LiteralPath $AppFolder) -and @(Get-ChildItem -LiteralPath $AppFolder -Force).Count -eq 0) { Remove-Item -LiteralPath $AppFolder -Force }
    }
    if ($state.StoppedPool) { & $appcmd start apppool "/apppool.name:$($state.StoppedPool)" | Out-Null; Say "started app pool '$($state.StoppedPool)'" }
    Remove-Item -LiteralPath $stateFile -Force
}

# Everything the setup scripts say also goes to this log: an interactive installation writes no
# Windows Installer log, and its error screen points here.
$setupLog = Join-Path (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Bonobo Git Server') 'setup.log'
New-Item -ItemType Directory -Force (Split-Path -Parent $setupLog) | Out-Null
Start-Transcript -Path $setupLog -Append | Out-Null
$code = 0
try {
    switch ($Step) {
        'Prepare'  { Invoke-Prepare }
        'Offline'  { Invoke-Offline }
        'Rollback' { Invoke-Rollback }
        default    { throw "Unknown step '$Step'." }
    }
} catch {
    Write-Host "Bonobo: ERROR: $($_.Exception.Message)"
    $code = 1
}
Stop-Transcript | Out-Null
exit $code
