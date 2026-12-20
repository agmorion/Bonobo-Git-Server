Bonobo Git Server
==============================================

Bonobo Git Server is a git server for Windows and IIS, written in ASP.NET MVC: it hosts git repositories over HTTP(S), with users, teams and permissions managed on its web pages.

It was created by **Jakub Chodounský** and the contributors of the original project, [jakubgarfield/Bonobo-Git-Server](https://github.com/jakubgarfield/Bonobo-Git-Server), and is published under the MIT license (see [license.md](license.md)); all credit for Bonobo itself goes to them.  For the original project and its history, see [bonobogitserver.com](https://bonobogitserver.com).

This branch extends Bonobo 6.5 into version 7.  The extensions were developed by Claude, Anthropic's AI assistant (using Claude Code), with Jesse Beach.  It is not an official release of the original project.


What version 7 adds
-----------------------------------------------

* **Groups and subgroups**: repositories organised in nested groups with GitLab-style URLs (`group/subgroup/repo.git`) and inherited roles (Reporter, Developer, Maintainer, Owner); moving and renaming, also by drag and drop, with old git URLs redirecting so existing clones keep working.  The old repository labels are converted into groups on upgrade.  Design: [docs/design/groups.md](docs/design/groups.md).
* **CI/CD with GitLab Runner**: pipelines from `.bonobo-ci.yml` or `.gitlab-ci.yml`, run by the standard `gitlab-runner` program (shell executor); instance, group and repository runners, live job logs, encrypted CI variables and artifacts.  Design: [docs/design/runners.md](docs/design/runners.md).
* **Personal access tokens**: passwords for git that are limited to chosen scopes (read, write, create by push), groups or repositories, and expire; and runner registration tokens for runners that register themselves.  Design: [docs/design/access-tokens.md](docs/design/access-tokens.md).
* **User pictures**: a picture of your own (or your initials) next to your name and your commits, without an outside service.
* **15 languages besides English**, complete: Czech, Danish, German, Spanish, French, Italian, Japanese, Polish, Brazilian Portuguese, Russian, Swedish, Turkish and Chinese (Simplified and Traditional); the browser's language is used unless Settings name one.
* **README files** rendered as GitHub-style markdown in every folder.
* **A refreshed interface**: a wide-screen layout with a left navigation pane, light and dark themes, per-user text sizes, tab width and wrapping, and line numbers in the file view.
* **Installing and upgrading** with a Windows Installer package (MSI), or a Web Deploy package and PowerShell scripts; both back up first and never touch repositories or the database ([deploy/INSTALL.md](deploy/INSTALL.md)).
* **Security and maintenance**: the admin account must change its default password, a current bundled git (MinGit), .NET Framework 4.8, NuGet packages upgraded past known vulnerabilities, and many fixes.


Prerequisites
-----------------------------------------------

* Windows 10/11 or Windows Server 2016 or later with IIS, including the IIS feature **ASP.NET 4.8** (Windows keeps that name with .NET 4.8.1).  Windows 7 SP1, 8.1 and Server 2008 R2 SP1 to 2012 R2 work too, with Windows Management Framework 5.1 installed first; they get no security updates from Microsoft, so see [deploy/INSTALL.md](deploy/INSTALL.md) before using one.
* **.NET Framework 4.8** or 4.8.1.
* Windows PowerShell 5.1, for the MSI and the install script, and **Microsoft Web Deploy** 3.6 or 4.0 (the core feature is enough) for the install script; the MSI doesn't need Web Deploy.


Installation and upgrades
-----------------------------------------------

Build the release package (see "Building from source"): `deploy/build-package.sh` makes a folder with the MSI, the Web Deploy package, `Install-Bonobo.ps1`, `Restore-Bonobo.ps1` and [INSTALL.md](deploy/INSTALL.md), which describes everything below in detail.

* **With the MSI:** run `Bonobo.Git.Server-<version>.msi` as an administrator and choose the website, application path and data folder (or `msiexec /i Bonobo.Git.Server-<version>.msi /qn BONOBO_PATH=git`).  A newer MSI upgrades the installation; uninstalling keeps the data.  It can also take over an existing installation.  One MSI installation per server; use the scripts for more.

* **Fresh installation:** in an administrator PowerShell on the server, run `.\Install-Bonobo.ps1 -Application "Default Web Site/Bonobo"`.  It creates the IIS application in an app pool of its own and gives that pool's account access to the data folder.
* **Upgrading**, including from Bonobo 6.5: run the same command with the existing application's name.  The script backs the installation up, takes the site offline, replaces the program files, keeps repositories, the database and settings, and checks that the site answers.  The database is upgraded automatically at the first request.  `Restore-Bonobo.ps1` goes back to the backup.
* Then browse to the application, for example `http://localhost/Bonobo`.  The first sign-in is username **admin**, password **admin**, and Bonobo asks for a new password before anything else.

Before upgrading an existing installation, read [changelog.md](changelog.md) and INSTALL.md's "What an upgrade from 6.5.0 changes".


Building from source
-----------------------------------------------

You need Visual Studio 2019 or its Build Tools, with the "Web development build tools" workload and the .NET Framework 4.8 targeting pack (the projects compile against 4.8, the version the server needs).

The NuGet packages the projects use are **not** in the repository: only their lists (`packages.config`) are.  A fresh clone must restore them before it builds, which downloads the listed versions from nuget.org into `packages/`.  Visual Studio restores them by itself when you build in the IDE; on the command line, run the restore first:

```
MSBuild Bonobo.Git.Server.sln -t:restore -p:RestorePackagesConfig=true
MSBuild Bonobo.Git.Server.sln -p:Configuration=Release
```

Without the restore, the build stops with "This project references NuGet package(s) that are missing on this computer".  The first build also downloads MinGit (the git that Bonobo bundles) and a portable git used by the tests, so it needs internet access.

The MSI is built by `deploy/build-package.sh` from the Web Deploy package's files, with the WiX Toolset v7 project `Bonobo.Git.Server.Setup` (WiX comes from NuGet).  WiX v7 is used under its Open Source Maintenance Fee EULA, which the project accepts for its builds: organisations with more than US$10,000 annual revenue that build the MSI are expected to pay the fee to the WiX maintainers (https://wixtoolset.org/osmf/).  Installing the MSI is not affected.

The version is `Major.Minor.Revision.Build`: the first three come from `BonoboVersion` in `Bonobo.Git.Server/Bonobo.Build.targets`, and the build number is the number of commits in the history being built.

Tests:

* Unit tests are in `Bonobo.Git.Server.Test` (the SQL Server variants need SQL Server Express LocalDB).  `.bonobo-ci.yml` shows the whole build and test run as Bonobo's own CI runs it.
* End-to-end tests drive an installed copy in headless Microsoft Edge: `deploy/test-edge.sh` (settings in `deploy/local.env`, see `deploy/local.env.example`).


Frequently Asked Questions
-----------------------------------------------

#### How to clone a repository?

* Open the repository's page.
* Copy its git URL.
    * It looks like `http://servername/Bonobo/projectname.git`, or `http://servername/Bonobo/group/projectname.git` for a repository in a group.
* Run `git clone` with that URL.

#### How do I use git without my own password?

* Click your name at the top right, then **Access tokens**.
* Make a token with the scopes and repositories it needs and an expiry date, and copy it (it is shown once).
* Use it as the password when git asks for one; the user name can be anything.

#### How do I set my picture?

* Click your name at the top right, then **Profile**.
* Under **Picture**, choose an image (PNG, JPG, GIF, BMP, TIFF or ICO, up to 1 MiB) and click **Upload picture**.
* It also appears next to commits made with the email address of your profile.

#### How do I change my password?

* Click your name at the top right, then **Profile**.
* Enter the new password and its confirmation.
* Save.

#### How to back up data?

* Back up the **data folder**: it holds the database, the settings, the repositories, the CI logs and artifacts.  **Settings** shows where it is: `C:\ProgramData\Bonobo Git Server\<application>\bonobo-data` for installations made with version 7.1 or later, `App_Data` in the application folder for older ones until their data is moved ([deploy/INSTALL.md](deploy/INSTALL.md), "Moving the data").
* If the repository directory is outside the data folder, back it up as well.
* If you use CI variables, export their key (Settings, "CI variable key") and keep it with the backup: the key file is protected for the computer it was made on.

#### How to change the repositories folder?

* Sign in as a system administrator and open **Settings**.
* Set **Repository Directory** (an absolute path such as `D:\Repositories` works).
    * The folder must exist, and the app pool's account needs Modify permission on it.
    * Existing repositories aren't moved: stop the app pool, copy them, then change the setting.
* Save.

#### Can I allow anonymous access to a repository?

* Edit the repository (or do this when creating it).
* Check **Anonymous**.
* Save.

To allow anonymous push as well:

* Sign in as a system administrator and open **Settings**.
* Check **Allow push for anonymous repositories**.
* Save.

#### I'd like to use git hooks to restrict access. How do I get the web user's name?

Bonobo provides the following environment variables:

* `AUTH_USER`: The username used to login. Empty if it was an anonymous operation (clone/push/pull)
* `REMOTE_USER`: Same as `AUTH_USER`
* `AUTH_USER_TEAMS`: A comma-separated list containing all the teams the user belongs to. Commas in teams name are escaped with a backslash. Backslashes are also escaped with a `\`. Example: Teams 'Editors\ Architects', 'Programmers,Testers' will become `Editors\\ Architects,Programmers\,Testers`.
* `AUTH_USER_ROLES`: A comma-separated list containing all the roles the user belongs to. Commas in roles are escaped with a backslash. Backslashes are also escaped with a `\`.
* `AUTH_USER_DISPLAYNAME`: Given Name + Surname if available. Else the username.

**Beware that due to the way HTTP basic authentication works, if anonymous operations (push/pull) are enabled the variables above will always be empty!**
