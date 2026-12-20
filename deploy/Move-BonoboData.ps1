<#
.SYNOPSIS
    Moves a Bonobo Git Server installation's data (database, settings, repositories, logs, CI files)
    to another folder, or back into App_Data.

.DESCRIPTION
    Run this on the IIS server, as an administrator.  Only installations of version 7.1.0 or later
    can be moved: older versions always look in App_Data and would start on an empty database.
    Upgrade first (Install-Bonobo.ps1, which can also call this script with -DataFolder).

    The script:
      1. checks the new folder is empty or doesn't exist, on a local drive with room for the data;
      2. takes the site offline (stops its app pool, or shows app_offline.htm in a shared pool);
      3. copies the data (not the program files App_Data\Git, Web.config, .gitconfig) and checks
         the copy by file count and size.  A folder it creates is readable only by SYSTEM,
         Administrators and the app pool's account; the app pool's account gets Modify;
      4. points the settings at the new folder: web.config DataFolder, and data paths in web.config
         and config.xml that pointed inside the old folder (e.g. ~\App_Data\Repositories);
      5. starts the site and requests -Url.  If that fails, the old settings are put back, the copy
         is removed and the site runs on its old data again;
      6. moves the old data aside, to "<application folder>.App_Data.moved-<date-time>" (or
         "<old folder>.moved-<date-time>"), for you to delete once you are satisfied.

.PARAMETER Application
    The IIS application, as "Site/Path", e.g. "Default Web Site/git".

.PARAMETER DataFolder
    The new data folder, a full path such as "D:\Bonobo Data\git" or "E:\"; the data goes in its
    bonobo-data subfolder, which must be empty or not exist.  Without it,
    "C:\ProgramData\Bonobo Git Server\<application>" ("...\<website>\<application>" outside the
    Default Web Site), as for fresh installs.  An empty string moves the data back into App_Data.

.PARAMETER Url
    A page of the site to request afterwards, e.g. https://server.example.com/git/Home/LogOn.

.PARAMETER Force
    Don't ask for confirmation.

.EXAMPLE
    .\Move-BonoboData.ps1 -Application "Default Web Site/git" -Url https://server.example.com/git/Home/LogOn
    .\Move-BonoboData.ps1 -Application "Default Web Site/git" -DataFolder "D:\Bonobo Data\git" -Url https://server.example.com/git/Home/LogOn
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Application,
    [AllowEmptyString()][string]$DataFolder,
    [Parameter(Mandatory = $true)][string]$Url,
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

Assert-Administrator
$physicalPath = Get-PhysicalPath $Application
if (-not $physicalPath -or -not (Test-Path (Join-Path $physicalPath 'Web.config'))) { throw "No Bonobo installation found for the IIS application '$Application'." }

$version = Get-BonoboVersion $physicalPath
if (-not $version -or $version -lt $DataFolderVersion) {
    throw "This installation is version $(if ($version) { $version } else { 'unknown' }).  Only $DataFolderVersion or later can keep its data outside App_Data: older versions would start on an empty database.  Upgrade first with Install-Bonobo.ps1 (which can move the data afterwards with -DataFolder)."
}

if (-not $PSBoundParameters.ContainsKey('DataFolder')) { $DataFolder = Get-DefaultDataFolder $Application }
$config = Read-WebConfig $physicalPath
$oldSetting = Get-AppSetting $config 'DataFolder'
$source = Resolve-DataFolder $oldSetting $physicalPath
$target = Resolve-DataFolder $DataFolder $physicalPath
$targetChosen = Resolve-ChosenFolder $DataFolder $physicalPath
$appData = Join-Path $physicalPath 'App_Data'
$targetIsAppData = Test-SamePath $target $appData
$sourceIsAppData = Test-SamePath $source $appData

if (Test-SamePath $source $target) {
    Write-Step "The data is already in $target; nothing to do."
    return
}

$items = @(Get-DataItems $source $physicalPath)
$size = Measure-DataItems $items
Assert-MoveTarget $source $target $physicalPath $size.Bytes
$connection = $config.SelectSingleNode("/configuration/connectionStrings/add[@name='$ConnectionStringName']")
if ($connection -and $connection.GetAttribute('connectionString') -match 'App_Data' -and $connection.GetAttribute('connectionString') -notmatch '\|DataDirectory\|') {
    throw "The connection string names an App_Data path directly; change it to use |DataDirectory| first: $($connection.GetAttribute('connectionString'))"
}

Write-Step "Application: $Application ($physicalPath, version $version)"
Write-Step ("Moving {0:N0} files, {1:N0} MB" -f $size.Files, ($size.Bytes / 1MB))
Write-Host "    from $source"
Write-Host "    to   $target"
Write-Host '    The site is offline while the data is copied.'
if (-not $Force) {
    if ((Read-Host 'Continue? [y/N]') -notmatch '^(y|yes)$') { Write-Host 'Cancelled; nothing was changed.'; return }
}

$account = Get-PoolAccount (Get-AppPool $Application)
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$webConfigFile = Join-Path $physicalPath 'Web.config'
$originalWebConfig = [IO.File]::ReadAllBytes($webConfigFile)
$copied = New-Object Collections.Generic.List[string]
$createdTarget = $false
$switched = $false

$state = Stop-BonoboSite $Application $physicalPath 'moving its data' -Offline
try {
    # ---- Copy ----
    if ($targetIsAppData) {
        Grant-Modify $target $account
    } else {
        $createdTarget = Initialize-DataFolder $target $account
    }
    # Measured again now that the site is offline: until then it was still writing (its log, at least).
    $items = @(Get-DataItems $source $physicalPath)
    $size = Measure-DataItems $items
    Write-Step 'Copying'
    foreach ($item in $items) {
        $destination = Join-Path $target $item.Name
        $copied.Add($destination)
        # /COPY:DAT keeps data, attributes and timestamps; the copies inherit the new folder's permissions.
        if ($item.PSIsContainer) {
            & robocopy $item.FullName $destination /E /COPY:DAT /DCOPY:T /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
        } else {
            & robocopy $source $target $item.Name /COPY:DAT /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
        }
        if ($LASTEXITCODE -ge 8) { throw "Copying $($item.FullName) failed (robocopy exit code $LASTEXITCODE)." }
    }
    $copy = Measure-DataItems @($copied | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-Item -LiteralPath $_ -Force })
    if ($copy.Files -ne $size.Files -or $copy.Bytes -ne $size.Bytes) {
        throw ("The copy doesn't match: {0} files, {1} bytes copied; {2} files, {3} bytes in the data." -f $copy.Files, $copy.Bytes, $size.Files, $size.Bytes)
    }
    Write-Host ("    {0:N0} files, {1:N0} MB copied and checked" -f $copy.Files, ($copy.Bytes / 1MB))
    # Robocopy gives the destination the source folder's attributes; copying from the root of a drive
    # (System and Hidden) made the data folder invisible in Explorer.
    $folder = Get-Item -LiteralPath $target -Force
    if ($folder.Attributes -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)) {
        $folder.Attributes = $folder.Attributes -band -bnot ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)
    }

    # ---- Settings ----
    Write-Step 'Pointing the settings at the new folder'
    foreach ($key in $DataPathSettings) {
        $value = Get-AppSetting $config $key
        if ($null -eq $value) { continue }
        $new = Convert-DataPath $value $source $physicalPath
        if ($new -ne $value) { Write-Host "    web.config: $key = $new"; Set-AppSetting $config $key $new }
    }
    # The setting names the chosen folder; the application adds the bonobo-data subfolder.
    Set-AppSetting $config 'DataFolder' $(if ($targetIsAppData) { '' } else { $targetChosen })
    Write-Host "    web.config: DataFolder = $(if ($targetIsAppData) { '(empty: App_Data)' } else { $targetChosen })"
    Update-RepositoryPath (Get-UserConfigFile $config $target $physicalPath) $source $physicalPath
    # Nothing may still point into the old folder, which is about to be moved aside.
    $repositories = Get-RepositoryDirectory $config $target $physicalPath
    if (Test-Inside $repositories $source) {
        throw "The repository directory would still be $repositories, inside the old data folder."
    }
    Write-Host "    Repository directory: $repositories"
    Save-WebConfig $config $physicalPath
    $switched = $true

    # ---- Start and check ----
    Start-BonoboSite $state
    $status = Test-BonoboSite $Url
    if ($status -ne 200) { throw "The site answered HTTP $status." }
} catch {
    $failure = $_
    Write-Host ''
    Write-Host "The move failed: $($failure.Exception.Message)" -ForegroundColor Red
    Write-Host 'Going back to the old data folder.' -ForegroundColor Red
    if ($switched) {
        $state = Stop-BonoboSite $Application $physicalPath 'moving its data' -Offline
        [IO.File]::WriteAllBytes($webConfigFile, $originalWebConfig)
    }
    foreach ($path in $copied) { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue }
    if ($createdTarget) { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }
    Start-BonoboSite $state
    Write-Host "The site uses $source again; nothing else was changed." -ForegroundColor Red
    throw $failure
}

# The application logs the data folder it uses at start-up.
$logDir = Get-AppSetting $config 'LogDirectory'
$logDir = if (-not $logDir) { Join-Path $target 'Logs' } elseif (Test-FullPath $logDir) { $logDir } elseif ($logDir.StartsWith('~')) { Join-Path $physicalPath $logDir.TrimStart('~') } else { Join-Path $target $logDir }
$log = Get-ChildItem $logDir -Filter 'log-*.txt' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($log -and (Select-String -LiteralPath $log.FullName -SimpleMatch "Data folder: ""$target""" -Quiet)) {
    Write-Host "    The application reports its data folder as $target"
} else {
    Write-Host "    Couldn't confirm the data folder from the application's log ($logDir); check the Settings page." -ForegroundColor Yellow
}

# ---- Old data aside ----
# App_Data and the root of a drive can't be renamed, so their items move into a new folder.
$sourceIsRoot = Test-DriveRoot $source
$aside = if ($sourceIsAppData) { $physicalPath.TrimEnd('\') + ".App_Data.moved-$stamp" }
         elseif ($sourceIsRoot) { Join-Path $source "Bonobo data.moved-$stamp" }
         else { $source.TrimEnd('\') + ".moved-$stamp" }
Write-Step "Moving the old data aside to $aside"
$left = @()
if ($sourceIsAppData -or $sourceIsRoot) {
    New-Item -ItemType Directory -Force $aside | Out-Null
    foreach ($item in $items) {
        try { Move-Item -LiteralPath $item.FullName -Destination (Join-Path $aside $item.Name) -Force } catch { $left += $item.FullName }
    }
} else {
    try { Rename-Item -LiteralPath $source -NewName (Split-Path -Leaf $aside) } catch { $left += $source }
}
if ($left.Count -gt 0) {
    Write-Host "    Couldn't move aside: $($left -join ', '); the copy in $target is the one in use." -ForegroundColor Yellow
}

Write-Step 'Done'
Write-Host "    Data folder: $(if ($targetIsAppData) { $target } else { "$targetChosen (the data is in $target)" })"
Write-Host "    The old data is in $aside; delete it once you are satisfied."
