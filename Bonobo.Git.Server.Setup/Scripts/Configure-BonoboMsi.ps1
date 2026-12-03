# Run by the MSI from its Setup folder (docs/design/msi.md):
#
#   Configure  after the files are installed (custom action BonoboConfigure): writes web.config from
#              web.config.install with the settings carried from the old one, creates the app pool,
#              the IIS application and the data folder for a fresh installation, grants the pool's
#              account access, starts the site and requests it, and for a converted installation
#              whose data is still in App_Data moves the data to the data folder.
#   Uninstall  before the files are removed (BonoboUninstall): takes the site offline, removes the
#              IIS application and the app pool the installer made, and the files the MSI didn't
#              install itself (web.config...).  The data folder is never touched.
#
# Prepare-BonoboMsi.ps1 ran first and left its state in %windir%\Temp\bonobo-msi-state.json.
param(
    [string]$Step,
    [string]$Site,
    [string]$AppPath,
    [string]$AppFolder,
    [string]$AppPool,
    [string]$DataFolder,
    [string]$Url,
    # Tests only (BONOBO_TESTFAIL=1): fail at the very end, to test the rollback.
    [string]$TestFail
)
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$stateFile = Join-Path $env:windir 'Temp\bonobo-msi-state.json'
$registryKey = 'HKLM:\SOFTWARE\Bonobo Git Server'
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
$AppPath = $AppPath.Trim('/')
$application = "$Site/$AppPath"
$AppFolder = $AppFolder.TrimEnd('\')

function Say($text) { Write-Host "Bonobo: $text" }

function Save-State($state) { $state | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8 }

# A page of the site to request: -Url, or the sign-in page on the site's first http binding
# (localhost unless the binding names a host), or its first https binding (which must name the
# host its certificate is for).
function Get-SiteUrl {
    if ($Url) { return $Url }
    $bindings = "$(& $appcmd list site "/site.name:$Site" /text:bindings 2>$null)".Split(',')
    foreach ($scheme in 'http', 'https') {
        foreach ($binding in $bindings) {
            if ($binding -notmatch "^$scheme/([^:]*):(\d+):(.*)$") { continue }
            $port, $hostName = $Matches[2], $Matches[3]
            if (-not $hostName) { $hostName = if ($scheme -eq 'http') { 'localhost' } else { [Net.Dns]::GetHostEntry('').HostName } }
            $portText = if (($scheme -eq 'http' -and $port -eq '80') -or ($scheme -eq 'https' -and $port -eq '443')) { '' } else { ":$port" }
            return "${scheme}://$hostName$portText/$AppPath/Home/LogOn"
        }
    }
    return $null
}

# Requests the site.  An error page from the application fails the installation (and so rolls it
# back); not reaching it at all (a binding or certificate this script can't use) only warns.
function Test-Site([string]$address) {
    if (-not $address) { Say 'no http or https binding to check the site with'; return $false }
    try {
        $status = Test-BonoboSite $address
        return $status -eq 200
    } catch [Net.WebException] {
        $response = $_.Exception.Response
        if ($response -and [int]$response.StatusCode -ge 500) {
            throw "The site answered HTTP $([int]$response.StatusCode) at $address.  Its log is in the data folder's Logs folder."
        }
        Say "WARNING: couldn't check the site at $($address): $($_.Exception.Message)"
        Say 'Check it in a browser; give BONOBO_URL to have the installer check another address.'
        return $false
    }
}

function Write-WebConfig($state) {
    $install = Join-Path $AppFolder 'web.config.install'
    $config = Join-Path $AppFolder 'Web.config'
    $previous = Join-Path $AppFolder 'Web.config.previous'
    if ($state.Mode -eq 'Repair') {
        if (Test-Path -LiteralPath $config) { return }
        Say 'web.config was missing: writing a new one (settings from before are lost; check the Settings page)'
    }
    $state.WroteWebConfig = $true
    Save-State $state
    Copy-Item -LiteralPath $install -Destination $config -Force
    $xml = Read-WebConfig $AppFolder
    if (Test-Path -LiteralPath $previous) {
        $old = New-Object Xml.XmlDocument
        $old.Load($previous)
        Set-CarriedSettings $xml (Get-CarriedSettings $old)
    } else {
        $chosen = if ($DataFolder) { $DataFolder } else { Get-DefaultDataFolder $application }
        $chosen = Resolve-ChosenFolder $chosen $AppFolder
        $data = Resolve-DataFolder $chosen $AppFolder
        if ($data.StartsWith('\\')) { throw "The data folder must be on a local drive, not a network share ($data)." }
        if (-not $DataFolder -and @(Get-DataItems $data $AppFolder).Count -gt 0) {
            throw "The default data folder $data already holds data, perhaps another installation's.  To use that data, give it as the data folder (BONOBO_DATAFOLDER); otherwise choose another folder."
        }
        Say "data folder $chosen (the data is in $data)"
        Set-AppSetting $xml 'DataFolder' $chosen
    }
    Save-WebConfig $xml $AppFolder
}

# Upgrade backups: keep the newest three, as Install-Bonobo.ps1 does.  Only once everything has worked.
function Remove-OldBackups {
    $leaf = Split-Path -Leaf $AppFolder
    $pattern = '^' + [regex]::Escape($leaf) + '\.backup-\d{8}-\d{6}$'
    Get-ChildItem (Split-Path -Parent $AppFolder) -Directory | Where-Object { $_.Name -match $pattern } |
        Sort-Object Name -Descending | Select-Object -Skip 3 | ForEach-Object { Say "removing old backup $($_.FullName)"; Remove-Item $_.FullName -Recurse -Force }
}

function Invoke-Configure {
    if (-not (Test-Path -LiteralPath $stateFile)) { throw "The state file $stateFile is missing: the preparation step didn't run." }
    $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
    Say "$($state.Mode.ToLower()) of $application"
    Write-WebConfig $state

    if ($state.Mode -eq 'Fresh') {
        if (-not $AppPool) { $AppPool = ($AppPath -split '/')[-1] }
        & $appcmd list apppool "/apppool.name:$AppPool" 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) {
            & $appcmd add apppool "/name:$AppPool" /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Couldn't create the app pool '$AppPool'." }
            $state.CreatedPool = $AppPool
            Save-State $state
            Set-ItemProperty -Path $registryKey -Name 'CreatedAppPool' -Value $AppPool
            Say "created app pool '$AppPool' (.NET 4, integrated, ApplicationPoolIdentity)"
        }
        & $appcmd add app "/site.name:$Site" "/path:/$AppPath" "/physicalPath:$AppFolder" "/applicationPool:$AppPool" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Couldn't create the IIS application '$application'." }
        $state.CreatedApp = $true
        $state.Pool = $AppPool
        Save-State $state
        Say "created the IIS application $application"
    }

    # The data folder and permissions (Install-Bonobo.ps1 does the same).
    $account = Get-PoolAccount $state.Pool
    $data = Resolve-DataFolder (Get-AppSetting (Read-WebConfig $AppFolder) 'DataFolder') $AppFolder
    $appData = Join-Path $AppFolder 'App_Data'
    if (Test-SamePath $data $appData) { Grant-Modify $appData $account }
    else {
        Initialize-DataFolder $data $account | Out-Null
        Grant-Modify $appData $account
    }

    # Back online.
    if ($state.OfflineFile -and (Test-Path -LiteralPath $state.OfflineFile)) { Remove-Item -LiteralPath $state.OfflineFile -Force }
    if ($state.StoppedPool) { & $appcmd start apppool "/apppool.name:$($state.StoppedPool)" | Out-Null; Say "started app pool '$($state.StoppedPool)'" }
    $address = Get-SiteUrl
    $poolState = "$(& $appcmd list apppool "/apppool.name:$($state.Pool)" /text:state 2>$null)".Trim()
    if ($poolState -eq 'Stopped') {
        # It was stopped before the installation and stays so (Prepare-BonoboMsi.ps1).
        Say "app pool '$($state.Pool)' is stopped, so the site isn't checked"
        $answered = $false
    } else {
        $answered = Test-Site $address
    }

    # A converted installation's data moves out of App_Data: Windows Installer then owns every file
    # in the application folder.  Move-BonoboData.ps1 checks the site before and after, and goes back on failure.
    if ($state.Mode -eq 'Convert' -and (Test-SamePath $data $appData)) {
        $target = if ($DataFolder) { $DataFolder } else { Get-DefaultDataFolder $application }
        if ($answered) {
            Say "moving the data from App_Data to $target"
            # The upgrade itself has worked; a failed move (undone by the script) only warns.
            try {
                & (Join-Path $PSScriptRoot 'Move-BonoboData.ps1') -Application $application -DataFolder $target -Url $address -Force
            } catch {
                Say "WARNING: the data couldn't be moved and stays in $($appData): $($_.Exception.Message)"
            }
        } else {
            Say "WARNING: the data stays in $appData because the site couldn't be checked.  Move it later with Move-BonoboData.ps1 (in the Setup folder)."
        }
    }

    if ($TestFail -eq '1') { throw 'BONOBO_TESTFAIL=1: failing on purpose to test the rollback.' }
    Remove-OldBackups
    # Needed only to undo a failed installation; the backup has it too.
    $previous = Join-Path $AppFolder 'Web.config.previous'
    if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Force }
    if ($state.Backup) { Say "backup: $($state.Backup)" }
    Remove-Item -LiteralPath $stateFile -Force
    Say 'done'
}

function Invoke-Uninstall {
    $found = & $appcmd list app "/app.name:$application" /text:app.name 2>$null
    if ($LASTEXITCODE -eq 0 -and $found -and $found.Trim() -eq $application) {
        $data = Resolve-DataFolder (Get-AppSetting (Read-WebConfig $AppFolder) 'DataFolder') $AppFolder
        $pool = Get-AppPool $application
        $siteState = Stop-BonoboSite $application $AppFolder 'being removed' -Offline
        & $appcmd delete app "/app.name:$application" | Out-Null
        Say "removed the IIS application $application"
        $created = (Get-ItemProperty -Path $registryKey -Name 'CreatedAppPool' -ErrorAction SilentlyContinue)
        if ($created -and $created.CreatedAppPool -eq $pool -and @(& $appcmd list app "/apppool.name:$pool" 2>$null | Where-Object { $_ }).Count -eq 0) {
            & $appcmd delete apppool "/apppool.name:$pool" | Out-Null
            Say "removed the app pool $pool"
        } else {
            # A pool the installer didn't create stays, running as before.
            Start-BonoboSite $siteState
        }
        Say "the data stays in $data"
    }
    foreach ($name in 'Web.config', 'Web.config.previous', 'app_offline.htm') {
        $path = Join-Path $AppFolder $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    Remove-ItemProperty -Path $registryKey -Name 'CreatedAppPool' -ErrorAction SilentlyContinue
}

# Everything the setup scripts say also goes to this log: an interactive installation writes no
# Windows Installer log, and its error screen points here.
$setupLog = Join-Path (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Bonobo Git Server') 'setup.log'
New-Item -ItemType Directory -Force (Split-Path -Parent $setupLog) | Out-Null
Start-Transcript -Path $setupLog -Append | Out-Null
$code = 0
try {
    Import-Module (Join-Path $PSScriptRoot 'BonoboSetup.psm1') -Force -DisableNameChecking
    switch ($Step) {
        'Configure' { Invoke-Configure }
        'Uninstall' { Invoke-Uninstall }
        default     { throw "Unknown step '$Step'." }
    }
} catch {
    Write-Host "Bonobo: ERROR: $($_.Exception.Message)"
    $code = 1
}
Stop-Transcript | Out-Null
exit $code
