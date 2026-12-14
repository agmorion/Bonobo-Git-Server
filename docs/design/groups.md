# Design: Groups and Subgroups

Repositories can be organised in groups and subgroups, with roles that are inherited down the tree, following GitLab's model.

## Summary

| Question | Design |
|---|---|
| Do groups appear in git URLs? | Yes, GitLab-style nested paths: `tools/build/scripts.git`.  Repositories outside any group keep their URLs. |
| Roles | Four roles: Reporter, Developer, Maintainer, Owner.  A role granted on a group is inherited by all subgroups and repositories below it. |
| Who creates top-level groups | System administrators, plus regular users when the setting "Allow users to create top-level groups" is on.  Owners of a group create its subgroups. |
| The old free-text repository "Group" label | Converted into real top-level groups on upgrade, then hidden in the UI. |
| Push-to-create | May create missing groups along the path, under the same rules as creating them by hand. |
| Moves and renames | Old git URLs redirect to the new location, so existing clones keep working. |
| Anonymous access | Stays a per-repository setting; group visibility is out of scope. |
| Active Directory mode | Groups are not supported there. |

## Concepts

- A **group** has a display name, a **path** (the URL and folder segment), a description, an optional icon and an optional parent group.  Nesting is limited to 20 levels, as in GitLab.
- A repository belongs to at most one group.  Its **full path** is its group's path chain plus its own name, e.g. `tools/build/scripts`.  Ungrouped repositories have a full path equal to their name.
- Within one parent (or the root), group paths and repository names share a single namespace, compared case-insensitively.  There can't be both a group `tools` and a repository `tools` at the same level, because both are folders on disk.
- Group paths use the same character rules as repository names (`[\w.-]`, not ending in `.`), and may not end in `.git`.
- A repository's or group's folder, including the repositories folder itself, is limited to 180 characters (`RepositoryPathResolver.MaxDirectoryLength`), checked before anything is created or moved: Windows paths are limited to 260 characters, and git needs about 65 more for its own files.

## Roles and permissions

| Role | Pull | Push | Administer repositories, create repositories in the group | Manage the group: settings, members, subgroups, moves, delete |
|---|:-:|:-:|:-:|:-:|
| Reporter | yes | | | |
| Developer | yes | yes | | |
| Maintainer | yes | yes | yes | |
| Owner | yes | yes | yes | yes |

- Users and teams can both be group members, each with a role.
- A user's effective role on a repository is the **highest** of:
  - their role on the repository's group or any group above it, directly or through a team;
  - the per-repository grants, which keep working unchanged: repository users and teams count as Developer, repository administrators (called Owners on the pages since 7.3) as Maintainer.
- A subgroup can raise a role but not lower one, as in GitLab.
- System administrators are Owner everywhere.
- A top-level group must keep at least one direct Owner; its creator becomes its Owner.
- Bonobo's existing permission levels map onto the roles: Pull is Reporter or higher, Push is Developer or higher, Administer is Maintainer or higher.  Managing a group needs Owner.
- Anonymous access stays a per-repository setting.  Group-level visibility (public/internal/private) is not part of this feature.
- A group is visible to a user who has a role on it or above it, or who can pull a repository somewhere inside it; the parents of visible groups are shown too.  Other groups answer 404.

`RepositoryPermissionService` computes the inherited roles (`GetGroupRole`, `HasGroupPermission`, `HasCreateTopLevelGroupPermission`).

## Data model

Tables (update scripts `AddRepositoryGroups` and `AddRepositoryGroupLogo` for SQLite and SQL Server):

```
RepositoryGroup
  Id            GUID  primary key
  Name          text  display name
  Path          text  URL/folder segment
  Description   text  nullable
  Logo          blob  nullable, PNG
  ParentId      GUID  nullable, references RepositoryGroup(Id)
  unique (ParentId, Path), case-insensitive

UserRepositoryGroup_Role   (Group_Id, User_Id, Role int)   unique (Group_Id, User_Id)
TeamRepositoryGroup_Role   (Group_Id, Team_Id, Role int)   unique (Group_Id, Team_Id)

RepositoryRedirect
  OldPath       text  full path the repository used to have; unique, case-insensitive
  Repository_Id GUID  references Repository(Id), deleted with the repository
  Created       datetime
```

Changes to `Repository`:

- A nullable `Group_Id` column.
- The globally unique `Name` constraint becomes unique per group, on (Group_Id, Name).  SQLite can't drop a constraint in place, so its update script rebuilds the table, as the older `AddGuidColumn` script does.
- SQL treats NULLs as distinct in unique constraints, so uniqueness among ungrouped repositories is also enforced in code.
- The old `Group` text column (the label) stays in the table, so the upgrade is non-destructive.

The repository layer is `EFRepositoryGroupRepository` and `EFRepositoryRedirectRepository`.

## Git URLs, routing and storage

- Repositories live on disk at `<repositories folder>/<full path>`, e.g. `Repositories/tools/build/scripts`.  A group folder only contains subgroup and repository folders.
- `Git/RepositoryPathResolver.cs` is the only place that maps a repository to its full path and folder.  It rejects path segments that could leave the repositories folder.
- The git routes (`info/refs`, `git-upload-pack`, `git-receive-pack` and the bare `.git` URL) are catch-all routes constrained to paths ending in `.git` (`App_Start/GitRoute.cs`).  They are registered before the web routes, so `tools/myrepo.git` is never mistaken for a controller and action.  Web URLs of files and folders that happen to end in `.git` are not taken for git URLs.
- Repositories are looked up by full path; a bare name finds only a top-level repository.
- Web pages address repositories by GUID, so their URLs don't change when a repository moves.  Pages show the full path, with breadcrumbs linking to each parent group.
- `RepositorySynchronizer` (Rescan, and at start-up) walks group folders recursively and creates the groups it needs, without members.

### Push-to-create

`Git/PushToCreateService.cs` also creates any groups missing from the path, following the same rules as creating them by hand.  It stays behind the global "allow push to create" setting.  For a push to `a/b/c/repo.git`:

- Find the deepest group in the path that already exists.
- **No group exists, so `a` would be a new top-level group:** allowed if the user may create top-level groups.  The user becomes **Owner of `a`**, and so owns `b`, `c` and the repository by inheritance.
- **The deepest existing group is `a` or `a/b`:** creating subgroups needs **Owner** there, directly or inherited.  The new subgroups inherit that ownership; no extra grants are written.
- **The whole group path exists and only the repository is new:** needs **Maintainer** or higher on `c`.
- **An ungrouped repository at the root:** system administrator, or "allow users to create repositories".
- The push is refused, and nothing is created, if any segment collides with an existing repository name, a name is invalid, the depth limit would be exceeded, or the path is the old path of a moved repository (see below).  All checks run before anything is created.
- As before, creation happens when git first contacts the server.  If the push itself then fails, the empty repository and any new groups remain.

## Moving and renaming

`Git/RepositoryMoveService.cs` renames and moves repositories and groups.

- Permissions (as in GitLab; system administrators can always move):
  - Moving or changing the path of a **group** needs Owner on the group, and for a move also Owner on the new parent group (or permission to create top-level groups).  A group moved to the top level keeps the mover as Owner if it has no direct Owner.
  - Moving a **repository** needs Owner on its current group (for a top-level repository: the right to administer it) and Maintainer on the destination group (or permission to create top-level repositories), as GitLab's project transfer does.
  - Renaming a repository (Edit page) changes its git URL like a move, so it needs the same right as moving it: Owner on its group, or for a top-level repository the right to administer it.  Others see the name read-only.
- A group can't be moved below itself.
- The database changes first, so name clashes, depth, path length and cycles are checked before anything on disk is touched.  The folder is then moved; if that fails (for example, a file in it is open), the database change is undone.  A folder unknown to Bonobo in the way at the destination stops the move.
- A group can be deleted only when it is empty.

### Moving several items at once

On the Groups page and on group pages, repositories and subgroups can be selected (Ctrl/Shift+click, or checkboxes for touch and keyboard) and dragged onto another group or the top level, or moved with "Move selected..." and a destination picker.  `Git/BatchMoveService.cs`:

- Dragging a selected item carries the whole selection; an item inside a selected group moves with its group.
- Only items the user may move are draggable, and only allowed destinations highlight.  The rules are those of the single Move pages.
- One confirmation dialog lists every item with its old and new URL.
- The server checks the whole batch first (permissions, name clashes within the batch and at the destination, path length, a group into itself or its own subgroup) and moves nothing if any check fails.  Then it moves the items one by one with `RepositoryMoveService`, each move complete with folder, database and redirect.  An unexpected failure partway leaves the earlier moves done, and the result lists what moved and what didn't.

### Redirects from old paths

Existing clones keep working after a move or rename, as in GitLab.

- Each move or rename records the old full path of **every repository it affects** (one for a repository, all repositories below it for a group) in `RepositoryRedirect`, pointing at the repository's id.  A repository moved several times therefore redirects from every old path straight to its current one, with no chains.  A path that becomes live again (moved away and back) loses its redirect.
- **Git requests:** when a `.git` path doesn't match an existing repository but matches a redirect, the server answers the first request (`info/refs`) with a 301 to the current path.  Git follows it, but sends the rest of the clone, fetch or push to the new URL (printing `warning: redirecting to <new url>`) only when the redirect was its very first answer: an anonymous request, or a password in the URL.  When git signs in after a 401 with a password from a credential helper, which is how pushes usually sign in, it sends the pack requests (`git-upload-pack`, `git-receive-pack`) to the old path anyway.  So the pack requests for an old path are served by the moved repository, with the same permission checks and push hooks as at its current path, and a push through an old path shows the new URL and the `git remote set-url` command (side-band messages, printed by git as `remote: ...`).
- **Permissions:** the redirect is only revealed to users who may pull the repository (anonymous users too, for public repositories).  Everyone else gets the same answer as for a path that never existed, so a redirect never leaks a private repository's new location.
- **Order of lookup:** an existing repository at that path, then a redirect, then push-to-create.  A push to an old path by someone who may see the repository goes into the moved repository.
- **Reusing an old path:** push-to-create refuses old paths, with a git error that explains how to proceed (an Owner of the moved repository removes the old path, or push elsewhere); the repository isn't named.  The web Create and Clone pages refuse old paths too; system administrators get a warning naming the repository and may take the path over, which removes the redirect.  Renames and moves (single, group and batch) refuse another repository's old path for everyone; a repository may go back to its own old path.  To reuse such a path, remove it from the other repository's old paths first.
- **Web pages** address repositories by id and need no redirects.  A repository's Detail page lists its old paths; removing one needs the same permission as moving the repository.  Deleting a repository deletes its redirects.

## Converting the old "Group" label

`Data/Update/GroupLabelConverter.cs` runs at start-up, after the database upgrade and before the folder scan:

1. Labels are compared case-insensitively.  Each label uses a top-level group with that name or path if one exists and nobody has a role on it (so conversion never gives anyone access); otherwise a new group is made, named after the label's most used spelling, with a path made from it (`tools/2024 & co!` becomes `tools-2024-co`; a clash adds `-2`, `-3`, ...).
2. Each labelled repository is moved into its group like any other move, so its folder moves and its old git URL redirects.
3. The label is cleared and the conversion written to the log, so a repository later moved back to the top level isn't converted again.

Group memberships are not inferred: repositories keep their per-repository users, teams and administrators, so nobody gains or loses access.  The step is idempotent; a repository that can't be moved keeps its label and is retried at the next start.  In Active Directory mode labels stay as they were.

## User interface

- **Groups** in the left pane: an expandable tree of the groups the user can see, with their subgroups and repositories.
- **Group page:** breadcrumbs, subgroups, repositories, members and their roles (inherited roles listed).  Owners edit members, create subgroups, edit the name, path, description and icon, move and delete.  Maintainers create repositories.  Links to the group's runners and CI variables (see [runners.md](runners.md)).
- **Repository Create and Clone:** a group picker with the top level (if allowed) and the groups where the user is Maintainer or higher.  The free-text label field is gone (kept hidden).
- **Repository list:** one list sorted by full path; the "Go to repository" menu is grouped by group path.
- **Breadcrumbs** on every group page and every repository page (detail, tree, blob, commits and so on), e.g. `Groups › tools › build › scripts`, continuing into the folder path on file pages.  Top-level repositories show `Repositories › name`.
- **Settings:** "Allow users to create top-level groups" next to "Allow users to create repositories".

### Group icons and repository logos

Group icons and repository logos share one set of rules (`Helpers/LogoImage.cs`), based on GitLab's avatar rules:

- At most 1 MiB, checked before decoding.
- PNG, JPG/JPEG, GIF, BMP, TIFF and ICO.  WebP is left out (.NET Framework can't decode it), and SVG is refused because it can carry scripts.
- The content is checked by decoding it as an image, not by its extension.
- Larger images are scaled down to fit within 192×192, keeping their aspect ratio; smaller ones are not enlarged.  Stored as PNG and displayed smaller where needed.
- Groups without an icon show a generated placeholder: a coloured square with the group's first letter.
- Existing repository logos uploaded under the old rules are left as they are.

## Active Directory mode

Bonobo's optional Active Directory membership mode keeps repositories and teams in its own file-based store (`ADRepositoryRepository`, `ADTeamRepository`) instead of the database.  Groups are implemented for the database (EF) backend only; in AD mode they are unavailable and the UI hides them.  The database backend is the default.

## Testing

Tests run on both SQLite and SQL Server (LocalDB): `EFRepositoryGroupRepositoryTest`, `EFGroupPermissionServiceTest`, `EFNestedRepositoryTest` (nested storage, moves, redirects, batch moves including a failure partway), `RepositoryGroupsUpgradeTest`, plus `RepositoryPathResolverTest`, `GitRouteTest` and `LogoImageTest`.

`RepositoryGroupsUpgradeTest` builds a database with every update script that came before `AddRepositoryGroups` (what an existing installation has), adds data with plain SQL, then upgrades.  The same approach suits testing later schema changes against existing data.
