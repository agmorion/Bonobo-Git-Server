# Installing and upgrading Bonobo Git Server

This folder contains:

| File | Purpose |
|---|---|
| `Bonobo.Git.Server.zip` | The application, as a Microsoft Web Deploy package |
| `Install-Bonobo.ps1` | Installs it, or upgrades an existing installation |
| `Restore-Bonobo.ps1` | Puts an installation back to the backup made during an upgrade |
| `VERSION.txt` | The version of this package |

## Requirements

- Windows Server or Windows 10/11 with IIS, including **ASP.NET 4.x** (the IIS feature is named "ASP.NET 4.8", also on 4.8.1).
- **.NET Framework 4.8.1**.
- **Microsoft Web Deploy 4.0 or 3.6.**  Download it from Microsoft (Download Center, "Web Deploy"); for 64-bit Windows use `webdeploy_amd64_en-US.msi`.  The core feature is enough: the remote agent and management service aren't needed.
- PowerShell 5.1 (included in Windows), run as an administrator.
- An IIS app pool for .NET CLR v4.0, Integrated pipeline.

## Fresh installation

1. Create an app pool for Bonobo (recommended: its own pool, e.g. "Bonobo", .NET CLR v4.0, Integrated).
2. Copy this folder to the server and open an administrator PowerShell in it.
3. Run, choosing the site and path for the new application:

   ```powershell
   .\Install-Bonobo.ps1 -Application "Default Web Site/Bonobo"
   ```

   The application is created if it doesn't exist, in an app pool of its own named after it (`-AppPool` chooses another name) and in a folder named after it below the site's folder (`-ApplicationFolder` chooses another).  The app pool's account gets Modify permission on `App_Data`.  To set things up differently, create the application in IIS Manager first, then run the script.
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
   1. **Backs up** the whole application folder, including the database and repositories, to `<folder>.backup-<date-time>`, after checking there is enough disk space.
   2. **Checks** a preview of the changes and stops, changing nothing, if anything protected would be removed.
   3. **Takes the site offline** while it copies files.  If the application has an app pool of its own (as every installation made by this script has), the pool is stopped and started again afterwards.  If the pool is shared with other applications, the site shows `app_offline.htm` instead and the pool is recycled once so the old program releases its files; the other applications restart briefly but aren't stopped.

      This matters for CI: while `app_offline.htm` is up, ASP.NET answers every request with `Retry-After: 3600`, and GitLab runners obey it, so they ask for no jobs for an hour after the upgrade (restart them to end the wait).  A stopped pool answers without `Retry-After`, and runners carry on within a minute.  So give Bonobo an app pool of its own if runners use it.
   4. **Makes the program files identical to the package**: it updates changed files and removes files that are no longer part of the application.  For example, the precompiled files of an official release (`PrecompiledApp.config`, `bin\App_Web_*.dll`) are removed, because this version isn't precompiled.
   5. **Never touches runtime data:** `App_Data\Repositories`, `App_Data\Logs`, `App_Data\Recovery`, `App_Data\ADBackend`, `App_Data\CI` (job logs and artifacts), and every file directly in `App_Data` (the database, `config.xml`, backups) except `App_Data\Web.config` and `App_Data\.gitconfig`, which belong to the program.  The bundled git in `App_Data\Git` is program files and is updated.
   6. **Grants the app pool's account Modify on `App_Data`**, inherited by everything in it, so Bonobo can rename, move and delete repository folders, including ones it didn't create itself (for example repositories copied in and found by Rescan).  Existing permissions are kept; this only adds to them.
   7. **Requests the sign-in page** if `-Url` is given.  The first request after an upgrade upgrades the database; it takes longer than usual.
   8. **Removes old backups,** keeping the newest three made with the default name (`-KeepBackups 5` keeps five, `-KeepBackups 0` keeps all).  A backup is a full copy, repositories included, so each one takes as much space as the installation.  Backups you named yourself with `-BackupFolder` are never removed.

3. **Check** the site: sign in (everyone signs in once more after an upgrade from 6.5.0), open a few repositories, and look at `App_Data\Logs` for errors.

### What an upgrade from 6.5.0 changes

- **Database:** new tables for groups and redirects are added and the repository table is rebuilt (repository names become unique per group).  No data is lost.
- **Repository labels become groups:** each repository that has the old free-text "Group" label moves into a top-level group named after the label.  Its folder moves, its git URL becomes `<server>/<group>/<name>.git`, and the old URL keeps working (git is redirected and prints a warning).  Nobody gains or loses access: the new groups have no members.  Repositories without a label don't change.
- **Sign-in:** everyone signs in once more (the sign-in cookie is now named per IIS application).
- **Git:** the bundled git is replaced by a current Git for Windows (MinGit 64-bit, in `App_Data\Git`); 6.5.0 shipped git 1.9.5 from 2014.  Clients don't notice the difference.  `web.config` points to the new location, `App_Data\Git\cmd\git.exe`.
- **web.config** is replaced by this version's.  If you changed settings in the old one (for example `MembershipService`, `AuthenticationProvider`, the connection string or `GitServerPath`), apply them to the new one after the upgrade.  The backup folder has the old file.

### Files you added to the application folder

The upgrade removes files that aren't part of the application, outside the protected `App_Data` data.  If you put files of your own there, for example a custom style sheet or logo referenced in Settings, copy them back from the backup folder afterwards, or keep them outside the application folder.

## Going back

```powershell
.\Restore-Bonobo.ps1 -Application "Default Web Site/git" -BackupFolder "C:\inetpub\wwwroot\git.backup-20261123-101500"
```

This makes the application folder identical to the backup, data included.  Anything changed since the backup, including pushes to repositories, is lost; the script asks before it starts.

## Moving to another server

CI variable values are encrypted with a key that is kept in `App_Data\CI\ci-variables.key`, protected by Windows for that one computer: copied to another computer, the file can't be opened.  Move the key with Bonobo's own export:

1. On the old server, sign in as a system administrator and open **Settings > CI variable key**.  Under **Export the key**, enter your password and save the file it downloads (`bonobo-ci-variables.key`).  Keep it secret: with it, anyone holding a copy of the database can read the CI variables.
2. Install Bonobo on the new server (see "Fresh installation"), stop its app pool, and copy the data over: the database and `config.xml` from `App_Data`, `App_Data\Repositories`, and `App_Data\CI` (job logs and artifacts; the key file in it is of no use there and is replaced in step 4).
3. Start the app pool and sign in as a system administrator.
4. Open **Settings > CI variable key**, choose the exported file under **Import a key**, and enter your password.  The import is refused if the key can't read the variables in the database, so a wrong file can't do harm.  The page then says how many variables the key reads.
5. Delete the exported file, or keep it somewhere safe as a backup of the key.

Without the key, the variables show as unreadable on their pages and jobs that use them fail with a message saying so; setting them again on the new server also works.

The backups the installer makes (`<folder>.backup-<time>`) include the key, so restoring a backup on the same computer needs nothing more.

## Removing Bonobo

Remove the application in IIS Manager, then delete its folder.  Keep `App_Data` (or at least `App_Data\Repositories` and the database) if you might want the data again, and export the CI variable key first (see "Moving to another server") if the CI variables matter.
