# Installing and upgrading Bonobo Git Server

This folder contains:

| File | Purpose |
|---|---|
| `Bonobo.Git.Server-<version>.msi` | The application as a Windows Installer package (see "Installing with the MSI") |
| `Bonobo.Git.Server.zip` | The application, as a Microsoft Web Deploy package |
| `Install-Bonobo.ps1` | Installs it, or upgrades an existing installation |
| `Restore-Bonobo.ps1` | Puts an installation back to the backup made during an upgrade |
| `Move-BonoboData.ps1` | Moves an installation's data to another folder |
| `BonoboSetup.psm1` | Shared by the three scripts; keep it next to them |
| `VERSION.txt` | The version of this package |

## Requirements

- **64-bit** Windows 10/11 or Windows Server 2016 or later with IIS, including **ASP.NET 4.x** (the IIS feature is named "ASP.NET 4.8", also on 4.8.1).  Windows 7 SP1, 8.1 and Server 2008 R2 SP1 to 2012 R2 work too, but read [Windows 7, 8.1 and their servers](#windows-7-81-and-their-servers) first.
- **.NET Framework 4.8** or 4.8.1.
- For the scripts (not the MSI): **Microsoft Web Deploy 4.0 or 3.6.**  Download it from Microsoft (Download Center, "Web Deploy"); for 64-bit Windows use `webdeploy_amd64_en-US.msi`.  The core feature is enough: the remote agent and management service aren't needed.
- Windows PowerShell 5.1 (included in Windows 10 and later), run as an administrator.  The MSI needs it too: its setup steps are PowerShell scripts.
- An IIS app pool for .NET CLR v4.0, Integrated pipeline.

## Windows 7, 8.1 and their servers

**These versions of Windows no longer get security updates from Microsoft.**  A server that others can reach, and that holds your source code, should run a supported Windows.  Bonobo runs on these older versions for hobbyists and test machines; use them knowing the risk.

- **64-bit only:** the bundled git is 64-bit, so 32-bit Windows 7 and 8.1 can't run Bonobo.  The install script refuses them, and the MSI is 64-bit.

- **PowerShell 5.1:** Windows 7 comes with PowerShell 2.0 and 8.1 with 4.0, which can't run the setup.  Install Windows Management Framework 5.1 first, from https://www.microsoft.com/en-us/download/details.aspx?id=54616 (for Windows 7 SP1 and Server 2008 R2 SP1 64-bit: `Win7AndW2K8R2-KB3191566-x64.zip`), and restart.  The scripts and the MSI refuse to run without it and say so.
- **.NET Framework 4.8:** install it from Microsoft if Windows Update hasn't.  4.8.1 isn't available for these versions; Bonobo doesn't need it.
- **IIS:** on Windows 7 and Server 2008 R2 (IIS 7.5) the IIS feature is called just "ASP.NET".  If IIS was turned on after .NET Framework 4.8 was installed, register ASP.NET 4 with IIS: `%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -iru`.
- **Scripts:** Windows 7's default execution policy (Restricted) refuses to run any script, even after the upgrade to PowerShell 5.1.  Run them with `powershell -ExecutionPolicy Bypass -File .\Install-Bonobo.ps1 ...` (the MSI doesn't need this).
- **Web Deploy** (for the scripts): use 3.6 if 4.0 won't install.
- **Git:** Git for Windows 2.47 and later don't run on Windows 7 and 8, and 2.56 and later not on 8.1.  So the package carries two copies of MinGit: a current one in `App_Data\Git` and 2.46.2, the last for Windows 7, in `App_Data\Git-Windows7`.  The MSI and the install script put only one of them on a machine, the one it can run (and remove the other if an earlier installation left it), and Bonobo uses it by itself (the log's start-up lines say which git is used).  2.46.2 gets no more security fixes either.  After an in-place upgrade of Windows 7 to Windows 10, Bonobo keeps using 2.46.2 (it runs there too) until the next Bonobo upgrade installs the current git.  A `GitPath` you changed in `web.config` is used as it is.

## The data folder

Everything Bonobo stores while it runs (the database, `config.xml` with the Settings page's values, the repositories, logs and CI job logs, artifacts and variable key) is kept in its **data folder**: the folder the `DataFolder` setting in `web.config` names, shown on the Settings page.  The data itself goes in that folder's `bonobo-data` subfolder, so it never mixes with other files there (on the root of a drive, say) and can be backed up, moved or deleted as one folder.  Empty means `App_Data` in the application folder, used as it is, where versions before 7.1 kept everything.  The application folder itself then holds only program files, which upgrades replace.

- Fresh installations put their data in `C:\ProgramData\Bonobo Git Server\<application>` (for example `...\git` for "Default Web Site/git"), unless `-DataFolder` says otherwise.  Applications of other websites get `...\<website>\<application>`, and nested applications keep their whole path (`...\teamA\git` for "Default Web Site/teamA/git"), so no two applications share a folder.  The root of a drive (`E:\`) can be chosen too; the data is then in `E:\bonobo-data`.
- Existing installations keep their data in `App_Data` until it is moved (see "Moving the data").
- To back up an installation, back up its `bonobo-data` folder (and the repository directory, if Settings points it elsewhere), plus an export of the CI variable key (see "Moving to another server").

## Installing with the MSI

`Bonobo.Git.Server-<version>.msi` installs, upgrades, repairs and removes Bonobo like other Windows software, and doesn't need Web Deploy.  One installation per server can be made with the MSI; further installations on the same server use the scripts (see "Fresh installation" below).

**Installing.**  Run the MSI as an administrator.  It asks for:

| Question | Property | If left empty |
|---|---|---|
| IIS website | `BONOBO_SITE` | `Default Web Site` |
| Application path | `BONOBO_PATH` | `Bonobo` |
| App pool | `BONOBO_APPPOOL` | the path's last part; created if it doesn't exist |
| Program folder | `BONOBO_APPFOLDER` | `C:\inetpub\wwwroot\<path>` |
| Data folder | `BONOBO_DATAFOLDER` | `C:\ProgramData\Bonobo Git Server\<path>` (the data goes in its `bonobo-data` subfolder) |

For an unattended installation, give the answers as properties:

```
msiexec /i Bonobo.Git.Server-<version>.msi /qn /l*v install.log BONOBO_PATH=git
```

A summary page then shows what will be installed, with the defaults filled in, before the installation starts.

The installer stops before changing anything if IIS, ASP.NET 4.8 in IIS, .NET Framework 4.8 or Windows PowerShell 5.1 is missing.  At the end it requests the sign-in page (on the site's first http binding, or its first https binding with a host name; `BONOBO_URL=https://yourserver/git/Home/LogOn` names another address).  If the site answers with an error, the installation is undone.  Then sign in as `admin` with password `admin` and change the password straight away.

If the installation stops with an error, everything is put back as it was, and the reason is in `C:\ProgramData\Bonobo Git Server\setup.log` (the last line starting with "Bonobo: ERROR"): the setup steps write everything they do there, also for unattended installations.

The data folder is set up as described under "The data folder".  The default folder must not hold data yet; to reuse data, for example from a removed installation, name its folder as the data folder.

**An existing installation** (made with `Install-Bonobo.ps1`, or the official 6.5.0 release): run the MSI with that installation's website and path.  It backs the installation up, replaces its program files and from then on is its installer.  If the data is still in `App_Data`, it moves to the data folder afterwards (with `Move-BonoboData.ps1`, which goes back if the site doesn't start).  If the application isn't in `C:\inetpub\wwwroot\<path>`, give its folder as the program folder.  From then on, upgrade it with the MSI; `Install-Bonobo.ps1` refuses to change it.

**Upgrading.**  Run the newer MSI.  It uses the website, path and folders chosen at installation, backs up as `Install-Bonobo.ps1` does (`<folder>.backup-<date-time>`, the newest 3 are kept), and replaces `web.config` keeping the same settings the script keeps (see "Upgrading").  The site is offline while the files are replaced.

**Repairing** (Programs and Features > Repair) puts back missing or damaged program files and leaves `web.config` alone.  Windows keeps only a copy of the MSI without its files, so a repair needs the installed version's MSI file where it was installed from: keep it in a permanent place, not a temporary folder.  If it has moved, repair from the file directly:

```
msiexec /i Bonobo.Git.Server-<installed version>.msi REINSTALL=ALL REINSTALLMODE=vomus
```

**Going back** to the backup an upgrade made works as for script installations, with `Restore-Bonobo.ps1` from `C:\Program Files\Bonobo Git Server\Setup` (see "Going back").  Windows still lists the newer version afterwards, and a repair would put the newer files back; the next upgrade with a newer MSI puts that right.

**Removing** (Apps & Features > Bonobo Git Server > Uninstall) removes the program files, the IIS application, and the app pool if the MSI created it and no other application uses it.  The data folder and the backups are never removed.

The scripts for moving the data and going back to a backup are installed in `C:\Program Files\Bonobo Git Server\Setup`.

## Fresh installation

1. Create an app pool for Bonobo (recommended: its own pool, e.g. "Bonobo", .NET CLR v4.0, Integrated).
2. Copy this folder to the server and open an administrator PowerShell in it.
3. Run, choosing the site and path for the new application:

   ```powershell
   .\Install-Bonobo.ps1 -Application "Default Web Site/Bonobo"
   ```

   The application is created if it doesn't exist, in an app pool of its own named after it (`-AppPool` chooses another name) and in a folder named after it below the site's folder (`-ApplicationFolder` chooses another).  To set things up differently, create the application in IIS Manager first, then run the script.

   The data goes in `C:\ProgramData\Bonobo Git Server\<application>`, or in `-DataFolder "D:\Bonobo Data\git"` (a full path on a local drive; `-DataFolder ""` keeps it in `App_Data`).  A data folder the script creates can be used only by SYSTEM, Administrators and the app pool's account, which gets Modify permission on it and on `App_Data`.  The default folder must not hold data yet (it might be another installation's); to reuse data, for example from a removed installation, name its folder with `-DataFolder`.
4. Open the site and sign in as `admin` with password `admin`.  **Change that password straight away.**

## Upgrading

This works for installations of the official Bonobo 6.5.0 release and for earlier builds of this version.  Older releases haven't been tested; upgrade them to 6.5.0 first.

1. **Preview** what will change; nothing is modified:

   ```powershell
   .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Preview
   ```

2. **Upgrade:**

   ```powershell
   .\Install-Bonobo.ps1 -Application "Default Web Site/git" -Url https://yourserver/git/Home/LogOn
   ```

   The script:
   1. **Backs up** the program files, the database, `config.xml`, the CI variable key and the Active Directory store to `<folder>.backup-<date-time>`, after checking there is enough disk space.  Repositories, logs and CI job logs and artifacts aren't copied: upgrades never change them.
   2. **Checks** a preview of the changes and stops, changing nothing, if anything protected would be removed.
   3. **Takes the site offline** while it copies files.  If the application has an app pool of its own (as every installation made by this script has), the pool is stopped and started again afterwards.  If the pool is shared with other applications, the site shows `app_offline.htm` instead and the pool is recycled once so the old program releases its files; the other applications restart briefly but aren't stopped.

      This matters for CI: while `app_offline.htm` is up, ASP.NET answers every request with `Retry-After: 3600`, and GitLab runners obey it, so they ask for no jobs for an hour after the upgrade (restart them to end the wait).  A stopped pool answers without `Retry-After`, and runners carry on within a minute.  So give Bonobo an app pool of its own if runners use it.
   4. **Makes the program files identical to the package**: it updates changed files and removes files that are no longer part of the application.  For example, the precompiled files of an official release (`PrecompiledApp.config`, `bin\App_Web_*.dll`) are removed, because this version isn't precompiled.
   5. **Never touches runtime data:** a data folder outside the application isn't part of the upgrade at all, and in `App_Data` everything is protected except the program files: `App_Data\Git` (the bundled git), `App_Data\Web.config` and `App_Data\.gitconfig`, which are updated.
   6. **Keeps your settings:** `web.config` is replaced by the new version's, with these settings carried over from the old one: `DataFolder`, the data paths `UserConfiguration`, `DefaultRepositoriesDirectory`, `RecoveryDataPath` and `LogDirectory`, the `BonoboGitServerContext` connection string, `MembershipService`, `AuthenticationProvider`, `ImportWindowsAuthUsersAsAdmin`, the `ActiveDirectory*` settings, `FederationMetadataAddress`, `FederationRealm`, `IsPushAuditEnabled`, `CiEnabled` and `CiDataPath`.  The site stays offline until they are in place.  Other changes you made to `web.config` have to be made again; the backup has the old file.
   7. **Grants the app pool's account Modify on `App_Data`** and the data folder, inherited by everything in it, so Bonobo can rename, move and delete repository folders, including ones it didn't create itself (for example repositories copied in and found by Rescan).  Existing permissions are kept; this only adds to them.
   8. **Requests the sign-in page** if `-Url` is given.  The first request after an upgrade upgrades the database; it takes longer than usual.
   9. **Removes old backups,** keeping the newest three made with the default name (`-KeepBackups 5` keeps five, `-KeepBackups 0` keeps all).  Backups you named yourself with `-BackupFolder` are never removed.  (Backups made by versions before 7.1 are full copies, repositories included.)

3. **Check** the site: sign in (everyone signs in once more after an upgrade from 6.5.0), open a few repositories, and look at the `Logs` folder in the data folder for errors.

To upgrade and move the data out of `App_Data` in one go, add `-DataFolder` (see "Moving the data").

### What an upgrade from 6.5.0 changes

- **Database:** new tables for groups and redirects are added and the repository table is rebuilt (repository names become unique per group).  No data is lost.
- **Repository labels become groups:** each repository that has the old free-text "Group" label moves into a top-level group named after the label.  Its folder moves, its git URL becomes `<server>/<group>/<name>.git`, and the old URL keeps working (git is redirected and prints a warning).  Nobody gains or loses access: the new groups have no members.  Repositories without a label don't change.
- **Sign-in:** everyone signs in once more (the sign-in cookie is now named per IIS application).
- **Git:** the bundled git is replaced by a current Git for Windows (MinGit 64-bit, in `App_Data\Git`); 6.5.0 shipped git 1.9.5 from 2014.  Clients don't notice the difference.  `web.config` points to the new location, `App_Data\Git\cmd\git.exe`.
- **web.config** is replaced by this version's, keeping the settings listed above.  If you changed others in the old one (for example `GitServerPath`), apply them to the new one after the upgrade.  The backup folder has the old file.
- **Data** stays in `App_Data`; move it afterwards if you like (see "Moving the data").

### Files you added to the application folder

The upgrade removes files that aren't part of the application, outside the protected `App_Data` data.  If you put files of your own there, for example a custom style sheet or logo referenced in Settings, copy them back from the backup folder afterwards, or keep them outside the application folder.

## Moving the data

Run as an administrator on the server:

```powershell
.\Move-BonoboData.ps1 -Application "Default Web Site/git" -Url https://yourserver/git/Home/LogOn
```

This moves the data to the default folder, the same as a fresh installation's (`C:\ProgramData\Bonobo Git Server\git` here).  Add `-DataFolder "D:\Bonobo Data\git"` to choose another.

The script shows how much data there is and asks before it starts (`-Force` skips the question).  It:

1. checks the new folder is empty or doesn't exist, on a local drive (not a network share) with room for the data, and outside the application folder;
2. takes the site offline, as an upgrade does;
3. copies the data (not the program files `App_Data\Git`, `Web.config`, `.gitconfig`) and checks the copy by file count and size.  A folder it creates can be used only by SYSTEM, Administrators and the app pool's account;
4. sets `DataFolder` in `web.config`, and makes repository and data paths that pointed inside the old folder (such as `~\App_Data\Repositories` in `config.xml`) relative to the new one;
5. starts the site and requests `-Url`.  If anything up to here fails, the old settings are put back, the copy is removed, and the site runs on its old data again;
6. moves the old data aside, to `<application folder>.App_Data.moved-<date-time>` (or `<old folder>.moved-<date-time>`).  Delete it once you are satisfied.

`-DataFolder ""` moves the data back into `App_Data`.

Only installations of version 7.1 or later can be moved: older versions always look in `App_Data` and would start on an empty database.  To move an older installation, upgrade and move in one run:

```powershell
.\Install-Bonobo.ps1 -Application "Default Web Site/git" -DataFolder "D:\Bonobo Data\git" -Url https://yourserver/git/Home/LogOn
```

This asks first, upgrades with the data where it is, and moves it only if the upgraded site answers `-Url`.  If the upgrade fails, nothing has moved; if the move fails, the site runs the new version on its old data.

**By hand:** stop the app pool; copy everything in the data folder except `App_Data\Git`, `App_Data\Web.config` and `App_Data\.gitconfig` to the new folder's `bonobo-data` subfolder; give the app pool's account (e.g. `IIS AppPool\git`) Modify permission on it; set `<add key="DataFolder" value="D:\Bonobo Data\git" />` in `web.config` (the copy goes in `D:\Bonobo Data\git\bonobo-data`); if `config.xml` says `<Repositories>~\App_Data\Repositories</Repositories>`, change it to `Repositories`; start the app pool and check the Settings page.

## Going back

```powershell
.\Restore-Bonobo.ps1 -Application "Default Web Site/git" -BackupFolder "C:\inetpub\wwwroot\git.backup-20261123-101500"
```

This puts back the program files, the database, `config.xml`, the CI variable key and the Active Directory store from the backup, into the installation's current data folder even if the data has moved since.  Changes to the database since the backup (users, settings, pipelines) are lost; the script asks before it starts.  Repositories, logs and CI files are left as they are; repositories created since the backup are found again at start-up.

A backup made by a version before 7.1 can't be restored while the data is outside `App_Data` (that version couldn't find it); move the data back first with `Move-BonoboData.ps1 -DataFolder ""`.

## Moving to another server

CI variable values are encrypted with a key that is kept in `CI\ci-variables.key` in the data folder, protected by Windows for that one computer: copied to another computer, the file can't be opened.  Move the key with Bonobo's own export:

1. On the old server, sign in as a system administrator and open **Settings > CI variable key**.  Under **Export the key**, enter your password and save the file it downloads (`bonobo-ci-variables.key`).  Keep it secret: with it, anyone holding a copy of the database can read the CI variables.
2. Install Bonobo on the new server (see "Fresh installation"), stop its app pool, and copy the data over from the old data folder to the new one: the database, `config.xml`, `Repositories`, and `CI` (job logs and artifacts; the key file in it is of no use there and is replaced in step 4).
3. Start the app pool and sign in as a system administrator.
4. Open **Settings > CI variable key**, choose the exported file under **Import a key**, and enter your password.  The import is refused if the key can't read the variables in the database, so a wrong file can't do harm.  The page then says how many variables the key reads.
5. Delete the exported file, or keep it somewhere safe as a backup of the key.

Without the key, the variables show as unreadable on their pages and jobs that use them fail with a message saying so; setting them again on the new server also works.

The backups the installer makes (`<folder>.backup-<time>`) include the key, so restoring a backup on the same computer needs nothing more.  Moving the data to another folder on the same computer doesn't affect the key either.

## Removing Bonobo

An installation made with the MSI: uninstall it in Apps & Features (see "Installing with the MSI").  Otherwise, remove the application in IIS Manager, then delete its folder.  Keep the data folder (or at least the repositories and the database) if you might want the data again; a new installation given the same `-DataFolder` uses it, and export the CI variable key first (see "Moving to another server") if the CI variables matter.
