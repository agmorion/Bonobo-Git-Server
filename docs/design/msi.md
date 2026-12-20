# Design: Windows Installer (MSI) package

Status: implemented on branch `feature/msi`, version 7.2.0 (`Bonobo.Git.Server.Setup`); see "Results".

## Goal

A standard Windows Installer package, `Bonobo.Git.Server-<version>.msi`, that installs, upgrades, repairs and removes Bonobo Git Server the way administrators expect from Windows software:

- double-click, answer a few questions (website, application path, data folder), done;
- or unattended: `msiexec /i Bonobo.Git.Server-7.2.0.msi /qn BONOBO_PATH=git BONOBO_DATAFOLDER="D:\Bonobo Data"`;
- a newer MSI upgrades an installation made by an older one; Apps & Features (Programs and Features) lists it, with Repair and Uninstall;
- uninstalling removes the program and the IIS application, never the data.

The Web Deploy package and its scripts stay: they handle any number of installations on one server and are what the tests use (see decision 6).

## What the 7.1.0 data folder makes possible

Since 7.1.0 the application folder can hold only program files: the data lives in `<chosen folder>\bonobo-data`.  The MSI relies on this.  An MSI installation always keeps its data outside the application folder (default `C:\ProgramData\Bonobo Git Server\<application>`, as for fresh installs with `Install-Bonobo.ps1`), so Windows Installer can own, replace and remove every file in the application folder.  The one exception is `web.config`, which holds settings the administrator may have changed (below).

## Proposal

### Toolset

WiX Toolset v7 (the current major version), built as an MSBuild SDK project (`Bonobo.Git.Server.Setup\Bonobo.Git.Server.Setup.wixproj`, `<Project Sdk="WixToolset.Sdk/7.0.1">`).  The SDK comes from NuGet like the other packages; nothing is installed on the build machine.  A trial build showed that MSBuild 16 (VS 2019 Build Tools) builds WiX 7.0.1 projects; the EULA is accepted with the project property AcceptEula=wix7.

**Licence.**  The WiX source is MS-RL, and the MSIs it builds can be redistributed freely.  Since v6 the WiX binaries come with the Open Source Maintenance Fee EULA.  Under v7 (OSMF v1.1), organisations with less than US$10,000 annual gross revenue are exempt.  Above that, an organisation that builds with WiX is expected to pay a monthly fee to the WiX maintainers.  This project is exempt.  The fee would also apply to anyone above the threshold who builds the MSI from this project's source; installing the MSI is never affected.  The build accepts the EULA explicitly (`wix eula accept wix7`, or the matching MSBuild property), and INSTALL.md says so.

WiX v3.14 has no fee but has been out of security support since February 2025.  Not recommended.

### What the MSI does

**Checks before anything changes** (launch conditions, with a message saying what to do):
- run as an administrator (per-machine installation);
- IIS with ASP.NET 4.8 (Windows features IIS-WebServer and IIS-ASPNET45; on IIS 7.5, Windows 7 and Server 2008 R2, the ASP.NET feature, which has no ASPNET45 component);
- .NET Framework 4.8 (registry Release 528040 or later), the same check `Install-Bonobo.ps1` makes;
- Windows PowerShell 5.1 (registry `PowerShell\3\PowerShellEngine`), since the custom actions are PowerShell scripts; Windows 7 and 8.1 need Windows Management Framework 5.1.

Missing Windows features are reported, not installed: turning on IIS is a decision for the administrator.

**Bundled git:** the package holds two MinGit copies, each its own feature chosen by the Windows version (`CurrentMajorVersionNumber`, present from Windows 10 on): `Git` (current) from Windows 10 on, `GitWindows7` (2.46.2) before.  Nobody picks features, so `MajorUpgrade` has `MigrateFeatures="no"`: each upgrade chooses afresh, which brings the current git after an in-place upgrade of Windows.

**Questions** (a WixUI dialog sequence; each is also a property for unattended installs):

| Property | Meaning | Default |
|---|---|---|
| `BONOBO_SITE` | IIS website | `Default Web Site` |
| `BONOBO_PATH` | application path | `Bonobo` |
| `BONOBO_APPPOOL` | app pool (created if missing) | the application path's last part |
| `BONOBO_DATAFOLDER` | chosen data folder (data in its `bonobo-data`) | `C:\ProgramData\Bonobo Git Server\<application>` |
| `BONOBO_APPFOLDER` | program files | the site's folder plus the path, e.g. `C:\inetpub\wwwroot\Bonobo` |

The installation remembers these in the registry (`HKLM\SOFTWARE\Bonobo Git Server`), and upgrades and repairs reuse them without asking again.

**Files.**  The MSI installs the same files as the Web Deploy package (the build harvests `PackageTmp`, including `App_Data\Git`, `App_Data\Web.config` and `App_Data\.gitconfig`), plus the deploy scripts and the module in a `Setup` subfolder for later moves and restores.  MinGit is about 1,000 files.  WiX v7 has no Heat (its file harvester), so a small build step writes the component list from the package folder.

**IIS and permissions.**  Done by custom actions that call the existing `BonoboSetup.psm1` functions, through `powershell.exe -File`, deferred and running as SYSTEM.  These functions already create the app pool and application, create and secure the data folder, and grant the pool's account Modify.  The WiX IIS extension isn't used.  It duplicates what the scripts already do, and it has historically needed IIS 6 Metabase Compatibility.  One code path then sets up IIS for both packages.

**web.config.**  Windows Installer never overwrites an unversioned file the administrator has modified, so a plain web.config component would keep stale binding redirects after an upgrade.  The MSI therefore installs the new file as `web.config.install`.  A custom action then writes `web.config` from it, carrying the administrator's settings over from the old one.  This is the same carried-settings list as `Install-Bonobo.ps1` (`Get-CarriedSettings` and `Set-CarriedSettings` in the module, shared by both packages).  The old file is kept as `web.config.previous` until the installation has succeeded (a rollback puts it back).

**Upgrades.**  `MajorUpgrade` with a fixed UpgradeCode.  The old version is removed after the new one is installed (`afterInstallExecute`), so files that didn't change stay in place and the data is never touched.  (Removing the old version first isn't possible here: Windows Installer refuses `RemoveExistingProducts` after a deferred custom action in the same script, and the site must be taken offline by one before any file changes.)  Before the files change, the site is stopped the way `Install-Bonobo.ps1` does it: the app pool is stopped when the application has a pool of its own, otherwise `app_offline.htm` is shown.  The application upgrades its own database on the first request, as now.  A small backup (program files, database, config.xml, CI key) is taken first, like the script's.  A failed installation rolls back the files, and the backup covers anything else.

**Uninstall.**  Removes the program files, the IIS application, and the app pool if the MSI created it and nothing else uses it.  The data folder is never removed.  The final dialog, and the log for `/qn`, say where it is.  Installing again with the same data folder picks the data up.

**Repair** reinstalls missing or damaged program files and leaves `web.config` alone.

### Version

Windows Installer compares only the first three fields of ProductVersion, so the MSI's ProductVersion is `Major.Minor.Build`: 7.2.0 build 1250 becomes ProductVersion 7.2.1250.  The commit count only grows, so upgrades order correctly.  The file name and Apps & Features show the full version, 7.2.0.1250.

### Existing installations (Web Deploy, or the official 6.5.0)

Running the MSI with `BONOBO_SITE`/`BONOBO_PATH` naming an existing Bonobo application converts it:

1. it backs up, as for an upgrade;
2. it installs over the existing folder; files the MSI doesn't own are removed afterwards (precompiled 6.5.0 leftovers, old files from Web Deploy), with the same protected-data check as the script;
3. if the data is still in `App_Data`, it moves it to the data folder (`Move-BonoboData.ps1`, which since 7.1.0 is safe and rolls back on failure);
4. from then on Windows Installer owns the installation.

A 6.5.0 installation is upgraded first (the database upgrade and label conversion need 7.x running) and moved afterwards, as `Install-Bonobo.ps1 -DataFolder` does.

### Building

`deploy/build-package.sh` builds the MSI after the Web Deploy package and puts it in the release folder beside it (`dist/Bonobo.Git.Server-<version>/Bonobo.Git.Server-<version>.msi`).  `.bonobo-ci.yml` gets a job that keeps it as an artifact.

**Signing.**  An unsigned MSI makes Windows show "Unknown publisher" and SmartScreen warnings.  Signing needs a code-signing certificate.  An internal CA certificate works only on machines that trust it, and a public one costs money and is tied to an identity.  The build will sign when a certificate is configured (a thumbprint in the environment) and otherwise leave the MSI unsigned.

## Decisions

1. WiX v7, with its maintenance-fee EULA (this project is under the threshold).
2. If MSBuild 16 can't build WiX v7, VS 2022 Build Tools may be installed on the build machine.
3. One MSI installation per server; further installations on the same server use the Web Deploy package.
4. Program files in the IIS site's folder (`C:\inetpub\wwwroot\<path>`).
5. Existing installations are converted in place, with App_Data data moved to the data folder.
6. The Web Deploy package and its scripts stay, alongside the MSI.

## Testing

On the test server, with a throwaway application (not `/git`, `BonoboPlus` or `BonoboE2E`):

- fresh install with the dialogs and with `/qn`; sign in, create, push and clone;
- upgrade MSI to MSI (a second build); data, settings and a hand-edited web.config setting survive;
- conversion of a Web Deploy installation, with the data in App_Data and with it already outside;
- repair after deleting a program file; uninstall (data kept), then install again on the same data;
- a failed installation (forced by a custom action test switch) rolls back and the site still runs;
- the Edge tests against the MSI installation (`deploy/test-edge.sh --msi`).

## Results

How it was built, where it differs from the proposal above:

- **Custom actions** are WiX's `WixQuietExec` running Windows PowerShell as SYSTEM.  `Prepare-BonoboMsi.ps1` must run before the MSI's files exist, so the build embeds it in the command line (base64); it has three steps: Prepare (before the files), Offline (a rollback action that takes the site offline again before Windows Installer takes its files back; files in use can only be renamed) and Rollback.  `Configure-BonoboMsi.ps1` runs from the installed Setup folder with `BonoboSetup.psm1` (Configure after the files, Uninstall before they are removed).  They pass state in `%windir%\Temp\bonobo-msi-state.json`.
- **Upgrade order:** `afterInstallExecute` was needed anyway: Windows Installer refuses `RemoveExistingProducts` after a deferred custom action in the same script (error 2613).
- **Program files** are harvested with WiX's `Files` element; their place in the package only fixes the generated component GUIDs, and `SetDirectory` moves them to `BONOBO_APPFOLDER`.  The web project's `App_Data\Repositories` placeholder is left out.
- **Conversion** removes the old program files after the backup (Windows Installer doesn't replace files it didn't install that look modified) and puts them back from the backup if the installation fails.
- **Uninstall** starts again an app pool it stopped but didn't create, and removes the application's folders only if they are empty.
- `Install-Bonobo.ps1` refuses an application the MSI manages (registry `HKLM\SOFTWARE\Bonobo Git Server`).
- Taking a site offline also ends ASP.NET's compiler server (`bin\roslyn\VBCSCompiler.exe`), which outlives the worker process and held files during rollbacks.
- `BONOBO_TESTFAIL=1` (tests only) fails the installation at its end.
- **Dialogs:** a summary page after the questions shows the values the empty fields stand for, worked out with Windows Installer's own conditions (no compiled custom action); the Ready, maintenance and error screens name the IIS application and folder (`Strings.wxl`), and Programs and Features' Comments too.  Checks that need the server (data already in the default folder, an existing application elsewhere) run in the first step, before any file changes.
- **Setup log:** an interactive installation writes no Windows Installer log, so the setup scripts keep a transcript in `C:\ProgramData\Bonobo Git Server\setup.log`, and the error screen points to it.
- A stopped app pool stays stopped through upgrades and repairs (the site isn't checked then).

Tested on the test server: fresh unattended installation, MSI-to-MSI upgrade (a hand-edited setting and the data kept), repair, uninstall (data kept) and installing again on that data (refused for the default folder, used when named), conversion of a Web Deploy installation with its data in App_Data (moved to the data folder) and with it outside, forced failures rolling back an upgrade and a conversion to identical files, `Restore-Bonobo.ps1` on an MSI installation followed by a repair, and the Edge tests (85 of 85) on an installation converted by the MSI (`deploy/test-edge.sh --msi`).  Repair needs the installed version's MSI file under its original name, or `msiexec /i <msi> REINSTALL=ALL REINSTALLMODE=vomus`.
