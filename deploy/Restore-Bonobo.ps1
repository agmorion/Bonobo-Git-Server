<#
.SYNOPSIS
    Puts a Bonobo Git Server installation back to a backup made by Install-Bonobo.ps1.

.DESCRIPTION
    Puts back the program files (the application folder is made identical to the backup's), the
    database, config.xml, the CI variable key and the Active Directory store.  Repositories, logs,
    recovery files and CI logs and artifacts are left as they are: upgrades never change them, and
    backups made since 7.1.0 don't hold them.  (Older backups do; their copies aren't used.)

    The data goes back into the installation's current data folder, wherever it was when the
    backup was made, and web.config keeps pointing there.  A backup older than 7.1.0 can't be
    restored while the data is outside App_Data, because that version would look for it in App_Data
    and start on an empty database: move the data back first (Move-BonoboData.ps1 -DataFolder "").

    Changes to the database since the backup (new users, settings, CI pipelines...) are lost, so the
    script asks before it starts (use -Force to skip the question).  Repositories pushed since the
    backup stay; the application finds any that the restored database doesn't know at start-up.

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
if (-not (Test-Path (Join-Path $BackupFolder 'Web.config'))) {
    throw "$BackupFolder doesn't look like a Bonobo backup (no Web.config)."
}
$BackupFolder = (Resolve-Path $BackupFolder).Path.TrimEnd('\')
$physical = Get-PhysicalPath $Application
if (-not $physical -or -not (Test-Path (Join-Path $physical 'Web.config'))) { throw "No Bonobo installation found for the IIS application '$Application'." }

# Where the data is now, and where it is in the backup.
$current = Read-WebConfig $physical
$dataSetting = Get-AppSetting $current 'DataFolder'
$dataFolder = Resolve-DataFolder $dataSetting $physical
$appData = Join-Path $physical 'App_Data'
$external = -not (Test-SamePath $dataFolder $appData)
$backupVersion = Get-BonoboVersion $BackupFolder
if ($external -and (-not $backupVersion -or $backupVersion -lt $DataFolderVersion)) {
    throw "The backup is version $(if ($backupVersion) { $backupVersion } else { 'unknown' }), which can't use a data folder outside App_Data, and this installation's data is in $dataFolder.  Restored, it would start on an empty database.  Move the data back first: .\Move-BonoboData.ps1 -Application `"$Application`" -DataFolder `"`" -Url <sign-in page>.  Nothing was changed."
}
$backupData = if (Test-Path (Join-Path $BackupFolder 'DataFolder')) { Join-Path $BackupFolder 'DataFolder' } else { Join-Path $BackupFolder 'App_Data' }

Write-Host "This puts back the program files of $physical from $BackupFolder (version $backupVersion),"
Write-Host "and the database, config.xml, CI variable key and Active Directory store into $dataFolder."
Write-Host 'Changes to the database since the backup are lost.  Repositories, logs and CI files are kept.' -ForegroundColor Yellow
if (-not $Force) {
    if ((Read-Host 'Type YES to continue') -ne 'YES') { Write-Host 'Cancelled; nothing was changed.'; return }
}

$state = Stop-BonoboSite $Application $physical 'being restored' -Offline
$restored = $false
try {
    # ---- Program files ----
    # Mirror the backup, leaving out data: the bulk data folders and the files directly in App_Data
    # (the data step below puts back the ones that belong there), and the backup's DataFolder subfolder.
    # Robocopy neither copies nor deletes what it is told to exclude.
    $excludeDirs = @(Join-Path $BackupFolder 'DataFolder')
    foreach ($root in $BackupFolder, $physical) {
        foreach ($name in @($BulkDataDirs) + 'ADBackend') { $excludeDirs += Join-Path $root "App_Data\$name" }
    }
    $excludeFiles = @('app_offline.htm')
    foreach ($root in $BackupFolder, $physical) {
        $excludeFiles += @(Get-ChildItem -LiteralPath (Join-Path $root 'App_Data') -Force -File -ErrorAction SilentlyContinue |
            Where-Object { $ProgramItems -notcontains $_.Name } | ForEach-Object { $_.FullName })
    }
    Write-Step 'Restoring the program files'
    & robocopy $BackupFolder $physical /MIR /COPY:DAT /R:5 /W:2 /XD $excludeDirs /XF $excludeFiles /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Restoring the program files failed (robocopy exit code $LASTEXITCODE)." }

    # ---- Data ----
    Write-Step "Restoring the database and settings into $dataFolder"
    New-Item -ItemType Directory -Force $dataFolder | Out-Null
    $files = @(Get-ChildItem -LiteralPath $backupData -Force -File -ErrorAction SilentlyContinue | Where-Object { $ProgramItems -notcontains $_.Name })
    foreach ($file in $files) {
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $dataFolder $file.Name) -Force
        Write-Host "    $($file.Name)"
    }
    if (Test-Path (Join-Path $backupData 'ADBackend')) {
        & robocopy (Join-Path $backupData 'ADBackend') (Join-Path $dataFolder 'ADBackend') /MIR /COPY:DAT /R:5 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Restoring the Active Directory store failed (robocopy exit code $LASTEXITCODE)." }
        Write-Host '    ADBackend'
    }
    # ---- Keep pointing at the data ----
    # The restored web.config is the backup's; the data may have moved since.
    $restoredConfig = Read-WebConfig $physical
    $backupDataFolder = Resolve-DataFolder (Get-AppSetting $restoredConfig 'DataFolder') $physical
    if (-not (Test-SamePath $backupDataFolder $dataFolder)) {
        Write-Host "    web.config: DataFolder = $dataSetting"
        Set-AppSetting $restoredConfig 'DataFolder' $(if ($external) { $dataSetting } else { '' })
        foreach ($key in $DataPathSettings) {
            $value = Get-AppSetting $restoredConfig $key
            if ($null -eq $value) { continue }
            $new = Convert-DataPath $value $backupDataFolder $physical
            if ($new -ne $value) { Write-Host "    web.config: $key = $new"; Set-AppSetting $restoredConfig $key $new }
        }
        Save-WebConfig $restoredConfig $physical
        Update-RepositoryPath (Get-UserConfigFile $restoredConfig $dataFolder $physical) $backupDataFolder $physical
    }

    # The CI variable key goes where the restored web.config's CiDataPath points.
    $key = Join-Path $backupData $CiKeyFile
    if (Test-Path -LiteralPath $key) {
        $keyTarget = Get-CiKeyFile (Get-AppSetting $restoredConfig 'CiDataPath') $dataFolder $physical
        New-Item -ItemType Directory -Force (Split-Path -Parent $keyTarget) | Out-Null
        Copy-Item -LiteralPath $key -Destination $keyTarget -Force
        Write-Host "    $keyTarget"
    }
    $restored = $true
} finally {
    if ($restored) {
        Start-BonoboSite $state
    } else {
        Write-Host 'The restore did not finish; the site has been left offline.  Fix the problem and run the script again.' -ForegroundColor Red
    }
}
Write-Step 'Restored.'
