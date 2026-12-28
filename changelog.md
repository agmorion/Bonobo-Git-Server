---
title: Changelog
description: Tracks changes and bug fixes between different versions of Bonobo Git Server for Windows
tags: [Changelog, Changes, Bug Fixes, Features]
---

## Version 7.6.0

### New features

* **Runners can be edited**: an Edit button on the Runners pages changes a runner's description, tags, maximum job time and whether it runs jobs without tags.  The runner keeps its token, so nothing changes on its machine; the new settings count from its next request for a job.  The same people who may pause or delete a runner may edit it.
* A runner with no tags that doesn't run jobs without tags could never take a job; the pages now refuse that combination.

## Version 7.5.0

### New features

* **Windows 7 SP1, 8.1 and Server 2008 R2 SP1 to 2012 R2** can run Bonobo again, for hobbyists and test machines.  **These versions of Windows get no security updates from Microsoft any more**: keeping up with cyber threats is no longer optional, so a server others can reach should run a supported Windows.  They need 64-bit Windows and Windows Management Framework 5.1 (PowerShell 5.1) installed first; see [deploy/INSTALL.md](deploy/INSTALL.md).
* .NET Framework 4.8 is enough again; 4.8.1 isn't needed (and isn't available for those versions).
* The package carries a second bundled git, MinGit 2.46.2 in `App_Data\Git-Windows7`, the last Git for Windows that runs on Windows 7 and 8 (the current one needs Windows 10).  The installers put only the git a machine can run on it: 2.46.2 on Windows before 10, the current one from Windows 10 on.
* **Job log size limit**: a new setting, "Longest job log (MB)" under CI/CD on the Settings page (default 100, at most 1024).  A job's output past it is discarded, a line in the log says where it was cut off, and the job carries on to its real result.  Until now a job (or anyone holding its job token) could grow its log without limit.

### Bug fixes

* The job page read the whole log file every 3 seconds while a job ran, for each person watching, and the plain-text log was built in memory.  The page now checks the log's length and reads only the end it shows, and the plain-text log is written a part at a time.
* The install, restore and move scripts said nothing useful on PowerShell 2.0 (an error about an empty path) and reported success.  They now stop with a message naming Windows Management Framework 5.1, and an exit code.  The MSI checks for PowerShell 5.1 before it starts.

## Version 7.4.1

### Bug fixes

* A push to the old address of a moved or renamed repository failed with "HTTP 404" (and so did a fetch or clone with anything to download), when git signed in with a password from a credential helper, as it usually does.  Git followed the redirect of its first request but sent the push itself to the old address.  The old address now works for fetches and pushes by anyone who may pull the repository, and a push through it shows the new address and the `git remote set-url` command to switch to it.  Others still find nothing at an old address.
* Renaming or moving a repository or group onto the old address of another repository took that address over without a warning, so the other repository's existing clones reached the wrong repository.  Renames and moves (including drag and drop) now refuse another repository's old address, as creating a repository there already did.
* Renaming a repository on its Edit page now needs the same right as moving it (Owner of its group); group Maintainers could rename a repository they couldn't move.
* Fetch and push requests must carry git's own content type, so a web page can no longer send a push on behalf of a signed-in user (cross-site request forgery).
* A malformed sign-in header on a git request answered with an error page that included internal details; it now answers 401.  Passwords with non-ASCII characters now work for git over HTTPS.
* CI pages opened with the id of a repository that doesn't exist answered with a server error instead of "not found".

### Compatibility issues

* Tools that send fetch or push requests without git's content type (`application/x-git-upload-pack-request`, `application/x-git-receive-pack-request`) are refused with 415.  git and gitlab-runner always send it.

## Version 7.4.0

### Compatibility issues

* Afrikaans (af-ZA) is no longer offered: it was never a real translation but a test file of accented English.  Installations set to it show English.
* "Show commit author avatar" in Settings now shows users' own pictures (matched by email address) and initials for other authors.  Pictures from gravatar.com have a setting of their own, "Use gravatar.com for other commit authors"; installations that showed gravatar.com pictures keep them.

### New features

* Translations: all 15 languages now have every string of the pages, including groups, CI/CD, appearance, access tokens and pictures, and strings whose English changed were translated again.  These translations were made with AI assistance; corrections from native speakers are welcome (docs/design/translations.md lists the terms used).  Italian, which was in the code but never built, is now included.
* Settings has a new first language choice, "Each visitor's browser language" (the default for new installations): the browser's language finds its translation (de, de-AT and de-DE all get German).  Before, the browser's language was never matched, and saving Settings fixed the language for everyone; installations that saved Settings keep their language until it is changed.  Settings offers only the languages that exist, by their own names.
* About page (the footer, or the menu on your name): the installed version and the commit it was built from, the credits, the MIT license, and the third-party components with their licenses (THIRD-PARTY-NOTICES.md), including the bundled git (GPL-2.0) and where its source is.  System administrators also see the .NET runtime, the database and the data folder.
* Push auditing is a setting: Settings has "Allow push auditing", which used to be `IsPushAuditEnabled` in `web.config` only.  Repositories still choose it with Audit Pushes on their Edit page, which is now always shown and says when auditing is switched off.  Installations that set `IsPushAuditEnabled` keep auditing; once Settings are saved, the Settings page decides.
* User pictures: users can upload a picture on their profile (Picture section); system administrators can set or remove anyone's.  It is shown as a circle in the top bar, on profiles, in the Users list, among group and team members and a repository's users and Owners, next to commits and tags made with the user's email address, and next to who started a pipeline.  Users without a picture get their initials.  Pictures follow the rules of group icons: at most 1 MiB, scaled down to 192×192.
* Job and pipeline pages keep their title, status, buttons (Play, Retry, Cancel) and the links back to the pipeline and the repository's pipelines at the top of the window while a long log scrolls.  The footer stays at the bottom of the window on every page (both scroll normally on narrow screens).
* The footer links to version 7 on GitHub (its releases) as well as to the original project, now labelled "Original on GitHub".

## Version 7.3.0

### Compatibility issues

* A new password can't start with `bnpat_`, the prefix of personal access tokens (git treats such a password as a token).  Existing passwords are unaffected.
* A CI job token (`gitlab-ci-token`) can no longer push, even to a repository that allows anonymous push: pushes now go through the same check as clones, and a job token only fetches.

### New features

* Personal access tokens (your name at the top right > Access tokens): passwords for git over HTTPS that can do only what their scopes allow (`read_repository`, `write_repository`, `create_repository` for push-to-create), only in chosen groups (with their subgroups) or repositories, and only until they expire.  A token identifies its owner whatever user name is typed, never signs in to the web pages, and never does more than its owner can at that moment.  Tokens are shown once and stored as hashes; their page shows when and from where each was last used, and they can be revoked one by one or all at once.  System administrators see and revoke any user's tokens.  Settings: tokens on or off, and the longest lifetime (365 days by default).
* Clearer names for roles: a repository's administrators are now called its **Owners** (as for groups), and the site-wide Administrator role is shown as **System administrator**.  Only the names on the pages changed; nobody gains or loses access.
* Your name at the top right opens a menu of your own pages: Profile, Appearance (now a page of its own instead of part of the profile), Access tokens and Sign Out.
* Runner registration tokens: each Runners page (instance, group, repository) can make one, so runners that register themselves (`gitlab-runner register --registration-token`, as older versions such as 12.5 do) are created at that level.

### Bug fixes

* Hover text and hints that no longer matched what Bonobo does were corrected (push-to-create, who may create repositories, anonymous push, the CI key's location, length limits and others), and two Settings checkboxes got hints of their own, one saying that commit author pictures come from gravatar.com.
* Browsers filled the saved sign-in password into the profile's New Password field (and into the new user form), because the password fields didn't say what they were for.  They now do, and the profile says the password fields can be left empty.
* After a runner reported a job's final state, Bonobo's answer repeated it in `Job-Status`, which gitlab-runner 12.5 logged as "Submitting job to coordinator... aborted".

## Version 7.2.0

### Compatibility issues

* An installation made or taken over by the MSI is upgraded with newer MSIs; `Install-Bonobo.ps1` refuses to change it.  Only one installation per server can be made with the MSI.

### New features

* A Windows Installer package, `Bonobo.Git.Server-<version>.msi`, installs, upgrades, repairs and removes Bonobo, interactively or unattended (`msiexec /qn` with properties such as `BONOBO_PATH`).  It sets up IIS and the data folder as `Install-Bonobo.ps1` does, takes over existing installations (moving data out of `App_Data`), and never removes the data.  The Web Deploy package and scripts remain for further installations on the same server.

### Bug fixes

* Upgrades and data moves end ASP.NET's compiler server (`bin\roslyn\VBCSCompiler.exe`) together with the site; it could keep its files in use for minutes.

## Version 7.1.0

### Compatibility issues

* The data (database, settings, repositories, logs, CI files) can live outside the application folder: the `bonobo-data` subfolder of the folder named by the new `web.config` setting `DataFolder`, empty for `App_Data` as before.  Fresh installations use `C:\ProgramData\Bonobo Git Server\<application>\bonobo-data`; existing ones keep `App_Data` until they are moved.
* The data paths in `web.config` (`UserConfiguration`, `DefaultRepositoriesDirectory`, `RecoveryDataPath`, `LogDirectory`, `ActiveDirectoryBackendPath`, `CiDataPath`) are relative to the data folder unless they are full paths; values starting with `~` still mean the application folder.
* Upgrades keep `DataFolder`, the data paths, and the settings an administrator may have changed (connection string, membership and authentication, Active Directory, push auditing, CI); other `web.config` changes must still be applied again.
* Upgrade backups no longer copy repositories, logs or CI logs and artifacts, and `Restore-Bonobo.ps1` leaves them as they are (it puts back the program files, database, settings and CI variable key).
* The install scripts need `BonoboSetup.psm1` next to them.

### New features

* `Move-BonoboData.ps1` moves an installation's data to another folder, checking the copy and going back if the site doesn't start; `Install-Bonobo.ps1 -DataFolder` upgrades and then moves.
* Settings and the diagnostics page show the data folder.
* A repository's default branch: the first branch pushed into a new repository becomes the default (main or master if pushed together with others), as in GitLab, instead of a "master" that may never exist; the repository's Edit page can change it; the repository browser opens on an existing branch if the default is missing.

### Bug fixes

* The Clone page offers the groups it can clone into (it always cloned to the top level), and only users who can see the source repository may open it.
* A missing folder, file or commit, and Blame on a binary file, answer "not found" instead of an error page; so does a download of a missing folder.
* The Tags page no longer fails on a tag of another tag or of a file, and its pages show 10 tags each instead of all of them.
* The language switch and Windows sign-in only return to addresses on the site, so their links can't send people elsewhere.
* Changing the repository directory on the Settings page no longer stops git requests until the site restarts.
* Saving a repository's Edit page while a push is running no longer shows an error page after the save.
* A drive root (`E:\`) can be chosen as the data folder (the data goes in `E:\bonobo-data`); an invalid `DataFolder` is written to the log in `App_Data\Logs`; nested applications get their own default data folder; backups and restores find the CI variable key where `CiDataPath` says.

## Version 7.0.0

**30 November 2026**

A continuation of Bonobo 6.5 by Jesse Beach, developed with the help of Claude (Anthropic).  The readme lists what it adds; [deploy/INSTALL.md](deploy/INSTALL.md) describes installing and upgrading.

### Compatibility issues

* Requires .NET Framework 4.8.1.
* Installed and upgraded with the Web Deploy package and `Install-Bonobo.ps1` instead of copying files.  An upgrade replaces `web.config`: settings changed in the old one must be applied again (the upgrade's backup has the old file).
* Repositories with the old free-text "Group" label are moved into top-level groups named after the label, so their git URLs change; the old URLs keep working through redirects.
* Everyone signs in once more: the sign-in cookie is now named per IIS application.
* While the admin account still has the password "admin", Bonobo asks for a new one before anything else.

### New features

* Groups and subgroups with inherited roles, GitLab-style nested git URLs, moves and renames with redirects, drag and drop.
* CI/CD with GitLab Runner: pipelines, runners, live logs, CI variables, artifacts.
* GitHub-style markdown for README files in every folder.
* Wide-screen layout, light and dark themes, per-user text sizes, tab width and wrapping, line numbers in the file view.

### Bugfixes and other improvements

* Push auditing works again; DotNetZip removed; NuGet packages upgraded past known vulnerabilities; a current bundled git (MinGit).
* File and folder views no longer fail on folders and missing files; raw images are served with their type.
* End-to-end tests in headless Microsoft Edge replace the Selenium tests.

## Version 6.5.0

**17 April 2019**

### Security

This is an important security release which addresses two vulnerabilities, and users should upgrade immediately, 
particularly if they permit anonymous or low-trust users access to any repository.  

AD users who have been avoiding 6.2.2 or later versions because of problems introduced in that release
should be safe to upgrade to this version, which removes that particular troublesome feature.

We are grateful to the team at flab.cesnet.cz for the responsible disclosure of the vulnerabilities addressed by this release. 

### Bugfixes

* Sanitise service name in calls to Git services (CVE-2019-11217)
* Prevent non-admin users maninpulating role membership (CVE-2019-11218)

## Version 6.4.0

**13 November 2017 (unreleased)**

### Bugfixes

* Removed #710 feature introduced in 6.2.2 as it has proved unreliable

### Other improvements 

* Added IE-Edge meta tag #740 @CatStarwind

## Version 6.3.0

**5 September 2017**

### Features

* Allow named users to browse anonymous repos for which they don't have
  explicit permission #708
* Allow custom CSS files #705

### Bugfixes

* Fix regression in 6.2.2 for certain domain configurations #731/#733

### Other improvements 

* Update compiler used for pages #702

## Version 6.2.2

**28 August 2017**

### Features

* Allow anonymous users to browse repos without credentials where permitted #710 / @jeffgaroutte

### Bugfixes

* Don't unescape Git passwords/usernames unnecessarily #704
* Improvements to AD domain handling #706

### Other improvements 

* Enable README display for all folders #713
* Turkish translation improvements #722

## Version 6.2.1

**22 May 2017**

This is identical to 6.2.0, but with corrected version numbering in the appveyor build.

## Version 6.2.0

**15 May 2017**

### Features

* Broader search for AD domain #683
* Reintroduce ActiveDirectoryDefaultDomain configuration item (helps #683)

### Bugfixes

* Revert Jwt library to v4.x to repair ADFS login #681
* Reintroduce ActiveDirectoryDefaultDomain configuration item #685

### Other improvements 

* Permissions for unknown Windows users are set more sensibly when using internal membership #687
* pt-BR translation improvements #678
* All logging now moved to new app_data\logs files

## Version 6.1

**12 April 2017**

### Features

* Enhanced logging - daily rotating log files written to App_Data\Logs, log level controllable in Web.Config

### Bugfixes

* Fix problem with Git authentication with using the Windows Auth + EF Membership approach #668
* Don't throw exception if GitAuth token doesn't contain colon #664

### Other improvements 

* Improved French translation #670
* Updated libgit2sharp #650
* Updated CommonMark #651

## Version 6.0.0

**29 March 2017**

### Compatibility issues

* This version adds column to several tables in the database. This makes it
incompatible with previous versions of Bonobo. **Please ensure that you have a 
backup of your App_Data folder before you update.**

### Features

* A new global option allows a repository to be created by pushing at a non-existent repo name #504
* Repositories do not need to have an explicit repository administator #505
* Allow push for anonymous user can now be set on a per repo basis
* Repository details screen now has copy-to-clipboard buttons for Git URLs #453
* 'Rescan' button on Repository index screen allows new file-system repos to be discovered without restarting application #454
* *.ts and *.json formatting support for file display #455
* New diagnostic page at /home/diagnostics to help with support
* Claims names are now more consistent with typical ADFS usage #488
* Added following environment variables: `AUTH_USER_TEAMS`, `AUTH_USER_ROLES`, and `AUTH_USER_DISPLAYNAME`. See the FAQ for more information. #495
* The linkify option for commit messages can now be set on a per repo basis
* Verifies that username, repository and team names are unique as you type them
* Verifies as you type regex entered for linkification
* Added icons to repository listing indicating anonymous push/pull status

### Bugfixes

* NullReferenceException in EFRepositoryPermissionService HasPermission  #441
* Inconsistent repo name case-sensitivity (now consistently case-insensitve) #443
* Correct error reported to Git clients for access to non-existent repo #447
* Bonobo can start enough to allow access to settings if git directory is mis-configured #451
* Bonobo doesn't run on systems with particular machine.config RoleManager settings #486
* The repository logo was not visible in all views
* Fixed inability to browse folders in branches other then master #541

### Code improvements

* Addition of automated test framework for testing web application
* Rework of repository permissions Code #492
* Abort startup if `BinaryGUID=False` is not set in Sqlite connections. 
* Improved exception handling in GitController #444
* Upgrade all web.config files to MVC5 #457
* Password salt now randomly generated at password update #462
* Resharper settings provided so that Resharper suggested style matches project #465
* UserModel and User entity class name properties made more consistent #470
* Far fewer catch-all claueses silently swallowing exceptions
* Updated jQuery and associated js code to 1.12.4 #586


## Version 5.2

**17 March 2016**

### Security

This is an important security release adding a CSRF protection to POST actions in the app. Also, it fixes a token validation on password reset function and adds the CSRF protection there as well.

* add form antiforgery protection - Will Dean


## Version 5.1.1

**12 January 2016**

### Bug Fixes

* add Sqlite.Interop.dll to the project so it is part of the release

## Version 5.1

**11 January 2016**

### Features

* display general and personal repository URL as links - padremortius
* add Danish translation - larshg
* add Italian translation - Andrea Capigiri
* improve Japanese translation - mattn
* improve Chinese translation - StarryLibra
* improve French translation - latop2604
* Active Directory updates - Matt Bodily
	* use nested groups for permissions
	* allow logging in without specifying the AD domain (should use the default for all AD look-ups if one is not specified)
	* update so username at login is not case sensitive when retrieving roles
* External links functionality - kabongsteve
* increase repository logo quality by using PNG - mischalandwehr

### Bug Fixes

* exporting correct user environment variable for AD - BIPrc
* removing confidence requirement for file type - larshg
* fixed subfolder application redirection to root - Alex Moran
* fix error when changing URL - Alex Moran
* prevent repository buttons breaking - mischalandwehr
* fix multiple tags support - kabongsteve

### Code improvements

* install SQLite from nuget - padremortius
* start using MediaTypeMap - padremortius
* improve .gitignore - n.kochnev

## Version 5.0.1

**5 November 2015**

### Features

* add go to repository after creation - erdemyavuzyildiz

## Bug Fixes

* ADRepository username handling - larshg
* cookie authentication issue fix - bogusz
* don't strip domain in AD membership service - larshg
* fix teams and AD - larshg
* fix team deletation - BurhanEyimaya


## Version 5.0.0

**22 October 2015**

This is a major release as Ollienator simplified and consolidated authorization and also added new providers, but your current web.config could be out of date and might need an update. Check out the new docs and update your web.config accordingly.

### Features

* major rework of authentication and authorization - ollienator
* simplification of Active Directory integration (no need to run 2 servers) - ollienator
* authentication through OWIN and ADFS - ollienator
* updated nuget packages and libgit2sharp - amonomen
* client based culture and brazil translation - darioajr
* msysgit update 1.9.5 - larshg
* remove origin branch after cloning - latop2604
* allow relative repository path - lhko
* better error handling - matt-17

### Bug fixes

* improved detection of windows-1252 encoding - larshg
* fix typo errors - isaksson
* using UI date time format - crowar
* fix compile error:x64/SQLite.Interop.dll not found - myh


## Version 4.0.0

**11 Jun 2015**

### Features

* can run on Azure Website
* email check supports new long tld - restartz
* authenticated user name available on push - kholme2
* add logo to repository - sansys
* remove default port from repository view - ivanstus
* add file info (line count, size) - lkho

### Bug fixes

* fix incorrect encoding in blob preview - colinniu
* improved project infrastructure - robbforce
* fix bug with edit/view non-domain users with enabled domain integration - padremortius
* fix problem with not possible edit/delete account with domain authorization - padremortius
* fix errors in highlight.js - padremortius
* fix git clone depth 1 - silvanperego

## Version 3.6.0

**2 Apr 2015**

### Features

* new commit message format - alexkuznetsov
* french translation - glacasa
* show personalised URL - sansys
* added support for grouping repositories - lennardf1989
* minimize group - sansys
* link to commited changes - spoiledtechie

### Bug fixes

* fixed history and blame page - igoryk-zp
* fixed back link - igoryk-zp
* fixed russian translation - sansys

## Version 3.5.0

**19 Feb 2015**

### Features

* Remember me checkbox - whosa
* zh-HK, zh-CHT translation and improved encoding - lkho
* Improved commit layout - whosa
* Repository allows dot and underscore in the name - mbedded
* Convert tabs into spaces in blob and commit view - jafp
* Enable password reset - kengibous
* Add tags to commit view - heringeidaniel

### Bug fixes

* Fix #207 Remove the home variable from process info before adding it
* Rescuing from IdentityNotMap Exception for Windows Authentication - jshepler
* Fix to allow email addresses as users names, Issue #163 #158 - kengibous
* zh-TW improved - tooto


## Version 3.4.3

**14 Dec 2014**

### Features

* Display readme.md in repository browser - kengibous

### Bug Fixes

* Fix broken download link for files - latop2604


## Version 3.4.2

**11 Dec 2014**

### Features

* Support for large files and large repos - kfarnung
* Displaying markdown in repo browser - kengibous

### Bug Fixes

* Disabling post commit auditing as it causes problems with certain clients - stanshillis

## Version 3.4.1

**2 Dec 2014**

### Bug fixes

* Made commit details parsing more robust for ReceivePackHook - kfarnung

## Version 3.4

**30 Nov 2014**

### Features

* Post commit hook - stanshillis
* Commit auditing (username recording) - stashillis
* Keep selected branch on all pages - stanshillis
* Polish translation - Bartlomiej Kaminski
* History view for files - Igor Nakonechnyi
* Assembly version displayed in footer - Kyle Engibous
* Display avatar in commits page - Igor Nakonechnyi
* Blame for file - Igor Nakonechnyi

### Bug Fixes

* Disallow special characters for repository name - Matthias


## Version 3.3

**22 Aug 2014**

### Features

* Clone button for repositories in web management UI - latop2604
* Support for custom title, logo, additional footer message - OttoNull
* Add Active Directory group / Team synchronization - Louis-Charles Levasseur
* Add audit logging of login success or failure - dnadle

### Bug Fixes

* Add missing french translation keys - latop2604
* Add backwards compatible upgrade of method to store hashed passwords - embix
* Fix crash when repo contain GitLink node - latop2604
* Added generic message, if commit message is null or empty - SeitzDev
* Fix #133 JSON body displayed when going back in repository view
*

## Version 3.2

**19 May 2014**

### Features

* Repository browser performance improvement
* Asynchronnous load of commit messages in browser
* Better English localization
* Improved deployment process
* Nuget cleanup


### Bug Fixes

* Fixed #102 Create Team button is missing for Windows Authentication mode
* Fixed #104 Missing highlight.pack.js
* Fixed #117 Split commit messages


<hr />

## Version 3.1

**27 March 2014**

### Features

* zh-TW Traditional Chinese Translation added - [doggy8088](https://github.com/doggy8088)

### Bug Fixes

* Fix German Localization - [AliveDevil](https://github.com/AliveDevil)
* Fixed dissapearing menu
* Fixed CSS Virtual Path (#99 and #100) - [kfarnung](https://github.com/kfarnung)


<hr />

## Version 3.0

**18 March 2014**

### Features

* Major redesign
* Diff view for files
* Short SHA in commit view
* Changed lines added to commits

### Bug Fixes

* Fix #93 Browsing cshtml extensions 
* Fix #94 Wrong date display for different locale



<hr />

## Version 2.1

**3 March 2014**

### Features

* RAW file display
* Scanning for existing repositories
* Select a default language in settings section
* Efficient working with streams
* Swedish localization - [JLedel](https://github.com/JLedel)
* Russian localization - grigoryev
* Spanish localization - [AHTA](https://github.com/AHTA)
* Download repository as ZIP - [Rémy de Sérésin](https://github.com/latop2604)

### Bug Fixes

* Fixed a problem viewing files with '+' or '&' in the path
* Fixed a problem viewing branches and tags with '/' in the name
* Fixed missing label for team members when creating team
* Tweaked English strings


<hr />


## Version 2.0.1

**30 August 2013**

### Features

* Displaying current username in Windows Authentication mode

### Bug Fixes

* Fixed the problem with repository view for normal users in Windows Authentication mode


<hr />



## Version 2.0

**25 August 2013**

### Features

* Windows Authentication Support
* Spanish Translation

### Bug Fixes

* Usernames are normalized to invariant lowercase.
* Fix text in Chinese translation


### Compatibility Issues

* Converts all the usernames to lowercase. 
	* Keep that in mind while logging
	* Only ASCII chars are supported even for existing usernames, if you have other characters in your username it is recommended to create a new user.


<hr />


## Version 1.3.0 

**30 June 2013**

### Features

* Gitsharp removed
* Switched to libgit2
* Tag support added
* Improved repository browser - blog support and faster navigation

### Bug Fixes

* Enable repository browser view  of ASP.NET special folders
* Enable repository browser view of any extension
* Fix a crash issue if there is not master branch - [Yubo Xie](https://github.com/xieyubo)
* Fix a crash if user browses an empty repository - [Yubo Xie](https://github.com/xieyubo)
* Fixing incorrect hint place - [TheBlueSky](https://github.com/TheBlueSky)

<hr />


## Version 1.2.0

**30 May 2013**

### Features 

* Replaced multiselects with the checkbox lists - Mark N
* Turkish translation - [zafer06](https://github.com/zafer06)
* One URL for secure and anonymous access - [Aimeast](https://github.com/Aimeast)
* Default settings file is created automatically when not exists - [Aimeast](https://github.com/Aimeast)
* Default database is created automatically when not exists - [Aimeast](https://github.com/Aimeast)
* EF 5.0 code first introduction - [Aimeast](https://github.com/Aimeast)
* Switched to ASP.NET MVC 4 and .NET 4.5
* Nuget packages used for external dependencies
* Allow to pass username and password from URL
* Removed git.aspx from URL
* Settings must be set before the first use
* Git logo added

### Bug Fixes

* Changing password for normal user
* Display large binary files
* Hashing password with proper encoding - [Aimeast](https://github.com/Aimeast)
* Max allowed content length set to 4MB
* Page width set to 980px - [Aimeast](https://github.com/Aimeast)
* Fixed integration with TeamCity - [micchickenburger](https://github.com/micchickenburger)

### Compatibility Issues

* Password is not compatible with the previous version due to encoding change.
    * For fixing this issue please use [sqlite administrator](http://sqliteadmin.orbmu2k.de/), open the database file located in App_Data and change your record in the table User and set the field Password to *0CC52C6751CC92916C138D8D714F003486BF8516933815DFC11D6C3E36894BFA044F97651E1F3EEBA26CDA928FB32DE0869F6ACFB787D5A33DACBA76D34473A3* which means *admin*.
    * You can run this sql statement `UPDATE User SET Password = '0CC52C6751CC92916C138D8D714F003486BF8516933815DFC11D6C3E36894BFA044F97651E1F3EEBA26CDA928FB32DE0869F6ACFB787D5A33DACBA76D34473A3' WHERE Username = 'YOUR USERNAME'`
* Database name changed from Bonobo.Git.Server.Release.db to Bonobo.Git.Server.db
    * Go to App_Data folder and rename the file
* Windows Server 2003 is not supported because of the ASP.NET MVC 4.5 and .NET 4.5 versions
    * IIS 7+ and .NET 4.5 and ASP.NET MVC 4.5 is required to run Bonobo Git Server

<hr />


## Version 1.1.0

**9 October 2011**

### Features 

* Administrator can create new user accounts
* Settings
    * Disable anonymous user registration (by default user registration is disabled and only administrator can create new users)
	* Disable creation repository by users (by default only administrator can create new repositories)
* Confirmation for Team, User and Repository removals
    * Security hole with delete on GET removed
* Download link for text based files in repository browser
* Chinese translation added
* Japanese translation added
* Reasonable states returned to git client if authentication failed or if repository does not exists

### Bug Fixes

* Fixed issue with UserConfiguration (config.xml) was invalid after overwriting  with custom values
* MaxRequestLength extended to 100MB for large file upload
* RequestLimit for IIS 7 extended to 100MB for large file upload
* Fixed redirecting from Create actions
* Fixed URL redirecting after Create and Delete actions
* Favicon application error fixed
* Fixed FormsAuthentication redirect call after basic authentication returns 401(and fire up runtime exception)
* Fixed repository delete with read only files
