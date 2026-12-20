# Shared by Install-Bonobo.ps1, Restore-Bonobo.ps1 and Move-BonoboData.ps1: IIS lookups, taking a
# site offline, web.config settings and the data folder (docs/design/data-folder.md).

Set-StrictMode -Version 2
# A module has its own scope: the scripts' $ErrorActionPreference doesn't reach its functions.
$ErrorActionPreference = 'Stop'

$script:Appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'

# The first version that reads the DataFolder setting.  Older versions always use App_Data: started
# on data that has moved, they would find no database and create an empty one.
$DataFolderVersion = [version]'7.1.0'

# Program files in App_Data; everything else in it is runtime data.  Git-Windows7 is the bundled git
# for Windows before 10 (the application chooses at start-up, Configuration/BundledGit.cs).
$ProgramItems = @('Git', 'Git-Windows7', 'Web.config', '.gitconfig')

# Data folders an upgrade never changes, so upgrade backups leave them out.  CI holds job logs and
# artifacts, but also the CI variable key, which backups keep.
$BulkDataDirs = @('Repositories', 'Logs', 'Recovery', 'CI')
$CiKeyFile = 'CI\ci-variables.key'

# web.config app settings holding data paths (relative to the data folder unless full or ~).
$DataPathSettings = @('UserConfiguration', 'DefaultRepositoriesDirectory', 'RecoveryDataPath', 'LogDirectory', 'ActiveDirectoryBackendPath', 'CiDataPath')

# Settings an administrator may have changed, carried from the old web.config into the new one on
# upgrade (web.config is otherwise replaced).  INSTALL.md lists them too.
$CarriedSettings = @('DataFolder', 'UserConfiguration', 'DefaultRepositoriesDirectory', 'RecoveryDataPath', 'LogDirectory',
    'MembershipService', 'AuthenticationProvider', 'ImportWindowsAuthUsersAsAdmin',
    'ActiveDirectoryDefaultDomain', 'ActiveDirectoryBackendPath', 'ActiveDirectoryMemberGroupName',
    'ActiveDirectoryTeamMapping', 'ActiveDirectoryRoleMapping', 'FederationMetadataAddress', 'FederationRealm',
    'IsPushAuditEnabled', 'CiEnabled', 'CiDataPath')
$ConnectionStringName = 'BonoboGitServerContext'

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

# True on Windows 7, 8 and 8.1 and their servers: they get the bundled git in App_Data\Git-Windows7,
# later versions the one in App_Data\Git.  CurrentMajorVersionNumber exists from Windows 10 on
# (the application asks the same question, Configuration/BundledGit.cs).
function Test-BeforeWindows10 {
    $key = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name CurrentMajorVersionNumber -ErrorAction SilentlyContinue
    return -not $key
}

function Assert-Administrator {
    if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script as an administrator.'
    }
}

# True if the IIS application exists.  Asked for a path that isn't an application, appcmd answers
# with the application that would serve it (e.g. the site's root), so compare the names.
function Test-IisApp([string]$app) {
    $site, $path = $app.Split('/', 2)
    $name = "$site/" + $path
    $found = & $script:Appcmd list app "/app.name:$name" /text:app.name 2>$null
    return ($LASTEXITCODE -eq 0 -and $found -and $found.Trim() -eq $name)
}

function Get-PhysicalPath([string]$app) {
    if (-not (Test-IisApp $app)) { return $null }
    $site, $path = $app.Split('/', 2)
    $vdir = "$site/" + $(if ($path) { "$path/" } else { '' })
    $physical = & $script:Appcmd list vdir $vdir /text:physicalPath 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $physical) { return $null }
    return [Environment]::ExpandEnvironmentVariables($physical.Trim())
}

function Get-AppPool([string]$app) {
    $pool = & $script:Appcmd list app "/app.name:$app" /text:applicationPool 2>$null
    if ($pool) { return $pool.Trim() } else { return $null }
}

# The account an app pool runs as, for granting it access; $null for LocalSystem (it has access anyway).
function Get-PoolAccount([string]$pool) {
    if (-not $pool) { return $null }
    $identityType = & $script:Appcmd list apppool "/apppool.name:$pool" /text:processModel.identityType 2>$null
    switch ($identityType) {
        'ApplicationPoolIdentity' { return "IIS AppPool\$pool" }
        'NetworkService'          { return 'NT AUTHORITY\NETWORK SERVICE' }
        'LocalService'            { return 'NT AUTHORITY\LOCAL SERVICE' }
        'SpecificUser'            { return (& $script:Appcmd list apppool "/apppool.name:$pool" /text:processModel.userName 2>$null) }
        default                   { return $null }
    }
}

# The IIS application the MSI installed ("Site/Path"), or $null.  The MSI remembers it in the registry
# (Bonobo.Git.Server.Setup, docs/design/msi.md); only one MSI installation per server.
function Get-MsiApplication {
    $remembered = Get-ItemProperty 'HKLM:\SOFTWARE\Bonobo Git Server' -ErrorAction SilentlyContinue
    if (-not $remembered -or -not ($remembered.PSObject.Properties.Name -contains 'Site') -or -not ($remembered.PSObject.Properties.Name -contains 'Path')) { return $null }
    return "$($remembered.Site)/$($remembered.Path.Trim('/'))"
}

# The version of the application in a folder (an installation or a backup), from bin\Bonobo.Git.Server.dll.
function Get-BonoboVersion([string]$folder) {
    $dll = Join-Path $folder 'bin\Bonobo.Git.Server.dll'
    if (-not (Test-Path $dll)) { return $null }
    return [Reflection.AssemblyName]::GetAssemblyName($dll).Version
}

# ---- Taking the site offline ----

# Stops the application's app pool if it has one of its own (IIS then answers 503 without
# Retry-After, so GitLab runners try again within a minute); otherwise shows app_offline.htm and
# recycles the shared pool so its worker releases the native libraries.  -Offline also writes
# app_offline.htm when the pool is stopped, for steps that start the pool before the site may serve.
# Returns what to undo with Start-BonoboSite.
function Stop-BonoboSite([string]$Application, [string]$PhysicalPath, [string]$Message, [switch]$Offline) {
    $pool = Get-AppPool $Application
    # @(...) around the whole if: assigning an if's result unwraps a one-item array.
    $poolApps = @(if ($pool) { & $script:Appcmd list app "/apppool.name:$pool" /text:app.name 2>$null | Where-Object { $_ } })
    $state = [pscustomobject]@{ Pool = $pool; StoppedPool = $null; OfflineFile = $null }
    $offlineFile = Join-Path $PhysicalPath 'app_offline.htm'
    if ($pool -and $poolApps.Count -eq 1) {
        Write-Step "Taking the site offline: stopping its app pool '$pool'"
        & $script:Appcmd stop apppool "/apppool.name:$pool" | Out-Null
        $state.StoppedPool = $pool
        if ($Offline) {
            Set-Content -Path $offlineFile -Value "<html><body><h1>Bonobo Git Server: $Message</h1><p>Please try again in a few minutes.</p></body></html>"
            $state.OfflineFile = $offlineFile
        }
    } else {
        Write-Step 'Taking the site offline'
        Set-Content -Path $offlineFile -Value "<html><body><h1>Bonobo Git Server: $Message</h1><p>Please try again in a few minutes.</p></body></html>"
        $state.OfflineFile = $offlineFile
        # app_offline.htm unloads the application, but native libraries (libgit2, SQLite) stay loaded in
        # the worker process until it exits; recycling replaces the worker.
        if ($pool) {
            Write-Host "    The app pool '$pool' is shared with other applications, so it keeps running and the site shows" -ForegroundColor Yellow
            Write-Host '    app_offline.htm.  Meanwhile ASP.NET answers with Retry-After: 3600, so GitLab runners of this site' -ForegroundColor Yellow
            Write-Host '    may wait up to an hour before asking for jobs again (restart them, or give the application its own pool).' -ForegroundColor Yellow
            Write-Step "Recycling app pool '$pool' so its worker process releases the native libraries"
            & $script:Appcmd recycle apppool "/apppool.name:$pool" | Out-Null
        }
    }
    Wait-FilesReleased $PhysicalPath $state
    return $state
}

function Wait-FilesReleased([string]$PhysicalPath, $state) {
    # ASP.NET's compiler server (bin\roslyn\VBCSCompiler.exe) outlives the worker process for a while and holds its files.
    $roslyn = (Join-Path $PhysicalPath 'bin\roslyn\').ToLowerInvariant()
    Get-CimInstance Win32_Process -Filter "Name = 'VBCSCompiler.exe'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.ToLowerInvariant().StartsWith($roslyn) } |
        ForEach-Object { Write-Host "    Ending the compiler server (process $($_.ProcessId))"; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $locked = { param($file) try { [IO.File]::Open($file, 'Open', 'ReadWrite', 'None').Dispose(); $false } catch { $true } }
    $native = @(Get-ChildItem (Join-Path $PhysicalPath 'bin') -Recurse -Include 'git2-*.dll', 'SQLite.Interop.dll' -ErrorAction SilentlyContinue)
    $deadline = (Get-Date).AddSeconds(120)
    while (@($native | Where-Object { & $locked $_.FullName }).Count -gt 0) {
        if ((Get-Date) -gt $deadline) {
            if ($state.StoppedPool) {
                throw "The application's libraries are still in use after 2 minutes, although its app pool '$($state.Pool)' is stopped.  Nothing was changed apart from that; start the pool again to bring the site back."
            }
            throw "The application's libraries are still in use after 2 minutes.  The site is offline; nothing was changed apart from that.  Stop the app pool '$($state.Pool)', then run the script again (or delete app_offline.htm to bring the site back)."
        }
        Start-Sleep -Seconds 2
    }
}

function Start-BonoboSite($state) {
    if ($state.OfflineFile -and (Test-Path $state.OfflineFile)) { Remove-Item $state.OfflineFile -Force }
    if ($state.StoppedPool) {
        Write-Step "Starting app pool '$($state.StoppedPool)'"
        & $script:Appcmd start apppool "/apppool.name:$($state.StoppedPool)" | Out-Null
    }
}

# Requests a page of the site; returns the HTTP status, or throws with the reason.
function Test-BonoboSite([string]$Url) {
    Write-Step "Requesting $Url (the first request after a change can take a while)"
    $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 300
    Write-Host "    HTTP $($response.StatusCode)"
    return $response.StatusCode
}

# ---- web.config ----

function Read-WebConfig([string]$PhysicalPath) {
    $file = Join-Path $PhysicalPath 'Web.config'
    $xml = New-Object Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.Load($file)
    return $xml
}

function Save-WebConfig([xml]$xml, [string]$PhysicalPath) {
    $xml.Save((Join-Path $PhysicalPath 'Web.config'))
}

function Get-AppSetting([xml]$xml, [string]$key) {
    $node = $xml.SelectSingleNode("/configuration/appSettings/add[@key='$key']")
    if ($node) { return $node.GetAttribute('value') } else { return $null }
}

function Set-AppSetting([xml]$xml, [string]$key, [string]$value) {
    $node = $xml.SelectSingleNode("/configuration/appSettings/add[@key='$key']")
    if (-not $node) {
        $settings = $xml.SelectSingleNode('/configuration/appSettings')
        $node = $xml.CreateElement('add')
        $node.SetAttribute('key', $key)
        # On a line of its own, before the closing tag's indentation.
        $last = $settings.LastChild
        if ($last -and $last.NodeType -eq [Xml.XmlNodeType]::Whitespace) {
            $settings.InsertBefore($xml.CreateWhitespace("`r`n    "), $last) | Out-Null
            $settings.InsertBefore($node, $last) | Out-Null
        } else {
            $settings.AppendChild($node) | Out-Null
        }
    }
    $node.SetAttribute('value', $value)
}

# The settings to carry into a new web.config: a hashtable of app settings, plus the connection string.
function Get-CarriedSettings([xml]$xml) {
    $settings = [ordered]@{}
    foreach ($key in $CarriedSettings) {
        $value = Get-AppSetting $xml $key
        if ($null -ne $value) { $settings[$key] = $value }
    }
    $connection = $xml.SelectSingleNode("/configuration/connectionStrings/add[@name='$ConnectionStringName']")
    $result = [pscustomobject]@{ AppSettings = $settings; ConnectionString = $null; ProviderName = $null }
    if ($connection) {
        $result.ConnectionString = $connection.GetAttribute('connectionString')
        $result.ProviderName = $connection.GetAttribute('providerName')
    }
    return $result
}

function Set-CarriedSettings([xml]$xml, $carried) {
    foreach ($key in $carried.AppSettings.Keys) {
        if ((Get-AppSetting $xml $key) -ne $carried.AppSettings[$key]) {
            Write-Host "    web.config: $key = $($carried.AppSettings[$key])"
            Set-AppSetting $xml $key $carried.AppSettings[$key]
        }
    }
    if ($carried.ConnectionString) {
        $connection = $xml.SelectSingleNode("/configuration/connectionStrings/add[@name='$ConnectionStringName']")
        if ($connection -and ($connection.GetAttribute('connectionString') -ne $carried.ConnectionString -or $connection.GetAttribute('providerName') -ne $carried.ProviderName)) {
            Write-Host '    web.config: connection string kept from the old web.config'
            $connection.SetAttribute('connectionString', $carried.ConnectionString)
            $connection.SetAttribute('providerName', $carried.ProviderName)
        }
    }
}

# ---- The data folder ----

function Test-FullPath([string]$path) {
    return $path -match '^[A-Za-z]:[\\/]' -or $path.StartsWith('\\')
}

# The default data folder of an IIS application: "C:\ProgramData\Bonobo Git Server\<application path>"
# for the Default Web Site, "...\<website>\<application path>" for other websites, so no two
# applications share a folder (teamA/git becomes ...\teamA\git).
function Get-DefaultDataFolder([string]$Application) {
    $site, $appPath = $Application.Split('/', 2)
    $relative = if ($appPath) { $appPath.Trim('/') -replace '/', '\' } else { '' }
    if (-not $relative) { throw "Give the application as ""Site/Path"", e.g. ""Default Web Site/git""." }
    # Not $env:ProgramData: environment variables like it are empty in some sessions (e.g. over SSH).
    $root = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Bonobo Git Server'
    if ($site -ne 'Default Web Site') { $root = Join-Path $root $site }
    return Join-Path $root $relative
}

# A full path without a trailing backslash, except for the root of a drive, which keeps it: "E:" alone
# would mean the current folder of drive E.
function Format-FolderPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    if ($full.Length -gt 3 -or $full.StartsWith('\\')) { $full = $full.TrimEnd('\') }
    return $full
}

# The folder path with exactly one trailing backslash, for prefix tests.
function Get-FolderPrefix([string]$path) {
    return (Format-FolderPath $path).TrimEnd('\') + '\'
}

function Test-DriveRoot([string]$path) {
    return (Format-FolderPath $path) -match '^[A-Za-z]:\\$'
}

# The CI variable key, from the CiDataPath setting (default CI in the data folder), as Ci/CiSupport.cs works it out.
function Get-CiKeyFile([string]$CiDataPath, [string]$DataFolder, [string]$PhysicalPath) {
    $ci = if ([string]::IsNullOrWhiteSpace($CiDataPath)) { 'CI' } else { $CiDataPath.Trim() }
    if ($ci.StartsWith('~')) { $ci = Join-Path $PhysicalPath $ci.TrimStart('~').TrimStart('\', '/') }
    elseif (-not (Test-FullPath $ci)) { $ci = Join-Path $DataFolder $ci }
    return Join-Path $ci 'ci-variables.key'
}

# The data of a chosen data folder is in this subfolder, so it never mixes with other files there.
$DataSubfolder = 'bonobo-data'

# The folder holding the data for a DataFolder value, as the application works it out
# (Configuration/DataFolder.cs): App_Data when it is empty, otherwise <chosen folder>\bonobo-data.
function Resolve-DataFolder([string]$value, [string]$PhysicalPath) {
    $chosen = Resolve-ChosenFolder $value $PhysicalPath
    if ([string]::IsNullOrWhiteSpace($value)) { return $chosen }
    return Join-Path $chosen $DataSubfolder
}

# The full path of the folder a DataFolder value names (what the Settings page shows), or App_Data.
function Resolve-ChosenFolder([string]$value, [string]$PhysicalPath) {
    $appData = Join-Path $PhysicalPath 'App_Data'
    if ([string]::IsNullOrWhiteSpace($value)) { return $appData }
    $value = [Environment]::ExpandEnvironmentVariables($value.Trim())
    if ($value.StartsWith('~')) { return [IO.Path]::GetFullPath((Join-Path $PhysicalPath $value.TrimStart('~').TrimStart('\', '/'))) }
    if (-not (Test-FullPath $value)) { throw "The data folder must be a full path, such as D:\Bonobo Data\git, not ""$value""." }
    return Format-FolderPath $value
}

function Test-SamePath([string]$a, [string]$b) {
    return [string]::Equals((Get-FolderPrefix $a), (Get-FolderPrefix $b), [StringComparison]::OrdinalIgnoreCase)
}

function Test-Inside([string]$path, [string]$folder) {
    return (Get-FolderPrefix $path).StartsWith((Get-FolderPrefix $folder), [StringComparison]::OrdinalIgnoreCase)
}

# Folders Windows keeps at the root of every drive; never data.
$DriveRootSystemItems = @('System Volume Information', '$RECYCLE.BIN')

# The runtime data in a data folder: everything in it, except the program files when it is App_Data
# and Windows' own folders when it is the root of a drive.
function Get-DataItems([string]$folder, [string]$PhysicalPath) {
    if (-not (Test-Path -LiteralPath $folder)) { return @() }
    $isAppData = Test-SamePath $folder (Join-Path $PhysicalPath 'App_Data')
    $isRoot = Test-DriveRoot $folder
    return @(Get-ChildItem -LiteralPath $folder -Force | Where-Object {
        -not ($isAppData -and $ProgramItems -contains $_.Name) -and -not ($isRoot -and $DriveRootSystemItems -contains $_.Name) })
}

function Measure-DataItems($items) {
    $files = 0; $bytes = 0
    foreach ($item in $items) {
        if ($item.PSIsContainer) {
            # Counted by hand: Measure-Object of an empty folder has no Count or Sum under strict mode.
            foreach ($file in @(Get-ChildItem -LiteralPath $item.FullName -Recurse -Force -File -ErrorAction SilentlyContinue)) {
                $files += 1; $bytes += $file.Length
            }
        } else {
            $files += 1; $bytes += $item.Length
        }
    }
    return [pscustomobject]@{ Files = $files; Bytes = [int64]$bytes }
}

# Checks a move can go ahead; throws with the reason.  Changes nothing.
function Assert-MoveTarget([string]$Source, [string]$Target, [string]$PhysicalPath, [int64]$Bytes) {
    if ($Target.StartsWith('\\')) {
        throw "The data folder must be on a local drive, not a network share ($Target): the SQLite database and git need a local disk."
    }
    if ((Test-Inside $Target $Source) -or (Test-Inside $Source $Target)) {
        throw "The new data folder $Target and the current one $Source contain one another."
    }
    $targetIsAppData = Test-SamePath $Target (Join-Path $PhysicalPath 'App_Data')
    if (-not $targetIsAppData -and (Test-Inside $Target $PhysicalPath)) {
        throw "The data folder can't be inside the application folder ($PhysicalPath), apart from App_Data: upgrades replace that folder."
    }
    if (Test-Path $Target) {
        $existing = @(Get-DataItems $Target $PhysicalPath)
        if ($existing.Count -gt 0) {
            throw "$Target already holds files ($(($existing | Select-Object -First 3 | ForEach-Object Name) -join ', ')...).  Choose an empty or new folder."
        }
    }
    $qualifier = Split-Path -Qualifier $Target
    $drive = Get-PSDrive -Name $qualifier.TrimEnd(':') -ErrorAction SilentlyContinue
    if (-not $drive) { throw "Drive $qualifier not found." }
    if ($drive.Free -lt $Bytes * 1.05 + 100MB) {
        throw ("Not enough free space on {0}: {1:N0} MB needed, {2:N0} MB free." -f $qualifier, ($Bytes / 1MB), ($drive.Free / 1MB))
    }
}

# Creates a data folder that only SYSTEM, Administrators and the app pool's account can use (under
# ProgramData everyone could otherwise read it).  An existing folder keeps its permissions; the
# account is added.  Returns $true if the folder was created.
function Initialize-DataFolder([string]$Path, [string]$Account) {
    $created = $false
    if (-not (Test-Path $Path)) {
        New-Item -ItemType Directory -Force $Path | Out-Null
        $created = $true
        # *S-1-5-18 is SYSTEM, *S-1-5-32-544 Administrators (SIDs work in any Windows language).
        $output = & icacls $Path /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /Q 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Couldn't set the permissions of $($Path): $output" }
    }
    Grant-Modify $Path $Account
    return $created
}

# Grants an account Modify on a folder, inherited by everything below it.
function Grant-Modify([string]$Path, [string]$Account) {
    if (-not $Account) { return }
    Write-Step "Granting '$Account' Modify on $Path"
    # Under 'Stop', stderr from a native command is a terminating error; a failed grant only warns.
    $output = try { & icacls $Path /grant "${Account}:(OI)(CI)M" /Q /C 2>&1 } catch { $_.Exception.Message }
    if ($LASTEXITCODE -ne 0 -or $output -match 'Failed processing [1-9]') {
        Write-Host "    icacls failed: $output" -ForegroundColor Yellow
        Write-Host "    Grant '$Account' Modify on $Path by hand; without it Bonobo can't write its data." -ForegroundColor Yellow
    }
}

# A data path value made relative to the new data folder, if it pointed inside the old one
# (~\App_Data\Repositories or a full path); otherwise unchanged.
function Convert-DataPath([string]$value, [string]$OldFolder, [string]$PhysicalPath) {
    if ([string]::IsNullOrWhiteSpace($value)) { return $value }
    $full = $null
    if ($value.StartsWith('~')) { $full = [IO.Path]::GetFullPath((Join-Path $PhysicalPath $value.TrimStart('~').TrimStart('\', '/'))) }
    elseif (Test-FullPath $value) { $full = [IO.Path]::GetFullPath($value) }
    if (-not $full) { return $value }
    if (Test-SamePath $full $OldFolder) { return '.' }
    if (Test-Inside $full $OldFolder) { return $full.Substring((Get-FolderPrefix $OldFolder).Length).TrimEnd('\') }
    return $value
}

# Makes config.xml's repository directory relative to the data folder if it pointed inside the old
# one (as ~\App_Data\Repositories does).
function Update-RepositoryPath([string]$UserConfigFile, [string]$OldFolder, [string]$PhysicalPath) {
    if (-not (Test-Path $UserConfigFile)) { return }
    $settings = New-Object Xml.XmlDocument
    $settings.PreserveWhitespace = $true
    $settings.Load($UserConfigFile)
    # The Settings page's "Repository Directory" (UserConfiguration.RepositoryPath, stored as <Repositories>).
    $node = $settings.SelectSingleNode('/*/Repositories')
    if (-not $node) { return }
    $new = Convert-DataPath $node.InnerText $OldFolder $PhysicalPath
    if ($new -ne $node.InnerText) {
        Write-Host "    config.xml: repository directory = $new"
        $node.InnerText = $new
        $settings.Save($UserConfigFile)
    }
}

# The full path of the repository directory, as the application works it out: config.xml's
# <Repositories>, or web.config's DefaultRepositoriesDirectory when config.xml has none.
function Get-RepositoryDirectory([xml]$WebConfig, [string]$DataFolder, [string]$PhysicalPath) {
    $value = $null
    $file = Get-UserConfigFile $WebConfig $DataFolder $PhysicalPath
    if (Test-Path $file) {
        $settings = New-Object Xml.XmlDocument
        $settings.Load($file)
        $node = $settings.SelectSingleNode('/*/Repositories')
        if ($node) { $value = $node.InnerText }
    }
    if ([string]::IsNullOrWhiteSpace($value)) { $value = Get-AppSetting $WebConfig 'DefaultRepositoriesDirectory' }
    if ([string]::IsNullOrWhiteSpace($value)) { $value = 'Repositories' }
    if (Test-FullPath $value) { return $value }
    if ($value.StartsWith('~')) { return [IO.Path]::GetFullPath((Join-Path $PhysicalPath $value.TrimStart('~').TrimStart('\', '/'))) }
    return [IO.Path]::GetFullPath((Join-Path $DataFolder $value))
}

# The full path of config.xml, from the UserConfiguration setting.
function Get-UserConfigFile([xml]$xml, [string]$DataFolder, [string]$PhysicalPath) {
    $value = Get-AppSetting $xml 'UserConfiguration'
    if (-not $value) { $value = 'config.xml' }
    if (Test-FullPath $value) { return $value }
    if ($value.StartsWith('~')) { return Join-Path $PhysicalPath $value.TrimStart('~').TrimStart('\', '/') }
    return Join-Path $DataFolder $value
}

Export-ModuleMember -Function * -Variable DataSubfolder, DriveRootSystemItems, DataFolderVersion, ProgramItems, BulkDataDirs, CiKeyFile, DataPathSettings, CarriedSettings, ConnectionStringName
