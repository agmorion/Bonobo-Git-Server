# Design: Data folder outside the application folder

Status: approved; branch `feature/data-folder`, version 7.1.0.

## Goal

All of an installation's runtime data in one folder that can be anywhere (another volume, a backed-up share of the server's disks), separate from the program files.  The application folder then holds only what the package installs, so upgrades, and later an MSI, can replace it wholesale without stepping around user data.

Today runtime data and program files are mixed in `App_Data`:

| In `App_Data` today | Kind |
|---|---|
| `Bonobo.Git.Server.db` (SQLite, through `|DataDirectory|`) | data |
| `config.xml` (the Settings page) | data |
| `Repositories\` (setting `DefaultRepositoriesDirectory`, then config.xml) | data |
| `Logs\`, `Recovery\`, `ADBackend\`, `CI\` (job logs, artifacts, `ci-variables.key`) | data |
| `Git\` (the bundled MinGit), `Web.config`, `.gitconfig` (`GitHomePath`) | program |

Each data path is already a separate web.config setting (`UserConfiguration`, `DefaultRepositoriesDirectory`, `RecoveryDataPath`, `LogDirectory`, `ActiveDirectoryBackendPath`, `CiDataPath`), except the SQLite database, and the Repositories path the Settings page stores in config.xml.  But web.config is replaced by every upgrade, so changes to these settings are lost.

## Proposal

- One setting, **`DataFolder`** (web.config app setting).  Empty means `~\App_Data`, exactly as today, so existing installations keep working unchanged until they are moved.
- Every data path that isn't absolute resolves against the data folder: the shipped defaults become `config.xml`, `Repositories`, `Logs`, `Recovery`, `ADBackend`, `CI`; values starting with `~` stay relative to the application, so existing config.xml values (`~\App_Data\Repositories`) keep meaning what they meant.  `|DataDirectory|` (the SQLite database) is set to the data folder at start-up, before anything opens the database.
- Program files stay in the application: `App_Data\Git`, `App_Data\Web.config`, and `App_Data\.gitconfig`.
- The Settings page and the diagnostics page show the data folder.

### Keeping the location across upgrades

`Install-Bonobo.ps1` reads `DataFolder` from the installed web.config before upgrading and writes it into the new one afterwards (the backup keeps the old file).  The MSI will do the same with a remembered property.

### Moving an existing installation

`Move-BonoboData.ps1 -Application <app> [-DataFolder <path>]`, run as an administrator on the server; without `-DataFolder` the data goes to the default folder of a fresh installation (below).  The web pages only show the location: the site can't move a database it holds open, and its account has no rights to create or secure folders elsewhere.

Only an installation of 7.1.0 or later can be moved, since older versions don't read `DataFolder`: started on moved data, they would find no database, create an empty one, and offer the default admin password.  The script reads the installed version (`bin\Bonobo.Git.Server.dll`) first and otherwise stops, saying to upgrade first.

1. Checks the destination is empty or doesn't exist, and that the volume has room.
2. Stops the app pool (the database and native libraries must be released).
3. Copies the runtime data (robocopy, keeping file times), grants the pool's account Modify on the new folder, and checks the copy (file count and size).  The program files (`Git`, `.gitconfig`) aren't copied.
4. Rewrites config.xml's repository path if it pointed inside the old data folder (`~\App_Data\Repositories` becomes `Repositories`).
5. Sets `DataFolder`, starts the pool, requests the sign-in page.
6. Moves the old data items aside into `App_Data.moved-<date>` (next to the application folder; the program files stay in `App_Data`), for the administrator to delete once satisfied.

If a step before 5 fails, `DataFolder` isn't changed, the copy is removed, and the site is started again on its old data.  An empty `-DataFolder` moves the data back into `App_Data`.

The CI variable key is protected for the machine, so moving within one server keeps it readable.  Moving to another server is the existing procedure in INSTALL.md.

### Upgrading and moving in one run

`Install-Bonobo.ps1 -DataFolder <path>` on an existing installation whose data is elsewhere upgrades first and moves afterwards:

1. The upgrade, as without `-DataFolder`, with the data where it is; the site must answer afterwards.  If it fails, nothing has moved and the backup restores it as usual.
2. The move, by `Move-BonoboData.ps1`, now running a version that reads `DataFolder`, whatever version the installation started from (6.5.0 included).  If it fails, the site keeps running the new version on its old data.

Before the move the script shows the data's size and the destination and asks for confirmation (the site is offline during the copy); `-Force` skips the question, for unattended runs and later the MSI.

`Restore-Bonobo.ps1` refuses to put back a backup older than 7.1.0 while the data is outside `App_Data`, since that version couldn't find it, and says to move the data back first (`Move-BonoboData.ps1` with an empty `-DataFolder`).

### Upgrade backups

With data outside, an upgrade's backup no longer has to copy repositories (today /git's is about 780 MB each time).  Proposed: the program files plus the database, `config.xml` and the CI key (the things an upgrade can change); not repositories, logs or artifacts, which upgrades never touch.  `Restore-Bonobo.ps1` puts the database and config.xml back too.

### Fresh installs

`Install-Bonobo.ps1 -DataFolder <path>` for a new installation; without it, `C:\ProgramData\Bonobo Git Server\<application>` for the Default Web Site and `...\<website>\<application>` for other websites (each installation is a separate application, and two websites may have applications with the same name); a nested application keeps its whole path (`teamA\git`).  The default folder must not hold data yet; a folder named with `-DataFolder` may, and its data is used (reinstalling over kept data).

## Decisions

1. The location is kept in web.config (`DataFolder`) and carried across upgrades by the install script (and later the MSI).
2. Fresh installs put their data in `C:\ProgramData\Bonobo Git Server\<application>` (`...\<website>\<application>` outside the Default Web Site) unless `-DataFolder` says otherwise; `Move-BonoboData.ps1` uses the same default.  Existing data in the default folder is refused; data in a folder named explicitly is used.  Existing installations stay in `App_Data` until they are moved.
3. Upgrade backups hold the program files plus the database, `config.xml` and the CI variable key; repositories, logs and artifacts are not copied.
4. The install script also carries over a fixed list of web.config settings an administrator may have changed: the connection string, membership and authentication mode, the Active Directory settings, push auditing and the CI switch (the exact list is in `Install-Bonobo.ps1` and INSTALL.md).
5. Moving is done by `Move-BonoboData.ps1`, on its own or called by `Install-Bonobo.ps1 -DataFolder` after an upgrade (upgrade first, then move, with a confirmation that `-Force` skips); not by the web pages.  Installations older than 7.1.0 are never moved, and a backup older than 7.1.0 isn't restored over moved data.  INSTALL.md also describes the steps by hand.
6. The data is kept in a `bonobo-data` subfolder of the folder `DataFolder` names (lower case), never directly in it: the chosen folder may be the root of a drive, with Windows' own folders, or hold other files, and one subfolder can be backed up, moved or deleted on its own.  The Settings page shows the chosen folder.  An empty `DataFolder` still means `App_Data`, used as it is.

## Testing

- Unit tests for path resolution (absolute, data-folder-relative, `~`), on both database providers where the database is involved.
- The Edge tests run against BonoboE2E with an external data folder.
- On BonoboPlus: move its data to another volume, upgrade, restore, and check repositories, CI logs, artifacts, CI variables and the database.
- /git is moved only with the user's go-ahead.
