# Design: Access Tokens (7.3.0)

Two new kinds of token, one feature:

- **Personal access tokens**: a user makes a token on their profile and uses it as the password for git over HTTPS.  A token can do only what its owner can do, limited further to chosen operations (scopes), chosen groups or repositories, and a lifetime.
- **Runner registration tokens**: a token on an instance, group or repository Runners page that lets a runner register itself (`gitlab-runner register --registration-token`), as older runners do.  Today such runners must be configured by hand.

Decided with the user on 2026-12-04: version 7.3.0; v1 has personal access tokens (including push-to-create) and runner registration tokens; group and repository access tokens come later; a personal access token is the password and identifies the user; passwords keep working.

## Summary

| Question | Design |
|---|---|
| What a token is used for | git over HTTPS, as the password.  Never for signing in to the web pages. |
| User name | Anything.  The token identifies its owner; the typed name is ignored, as on GitLab (`git clone https://anything:bnpat_…@server/Bonobo/repo.git`). |
| What a request may do | Only what **all three** allow: the owner's rights at that moment, the token's scopes, and the token's resources. |
| Scopes in v1 | `read_repository`, `write_repository`, `create_repository` (see "Open questions" for `ci` and `manage_runners`). |
| Resources | All the owner's repositories; or chosen groups (with their subgroups); or chosen repositories. |
| Lifetime | Required.  Default 90 days; the longest is a system administrator setting (default 365 days). |
| Storage | SHA-256 hash only.  The token is shown once, when it is made. |
| Passwords | Unchanged: they still work for git.  New passwords may not start with `bnpat_`. |
| Registration tokens | One per instance, group or repository, made and reset on its Runners page.  It can do one thing: `POST api/v4/runners` for that level. |
| Active Directory mode | Personal access tokens work (owners are AD users, resources are repositories, since there are no groups).  Registration tokens work for the instance and for repositories. |

## Tokens in Bonobo

| Token | Prefix | Made by | Lets you |
|---|---|---|---|
| Personal access token (new) | `bnpat_` | its owner, on the profile | git as its owner, limited by scopes and resources |
| Runner registration token (new) | `bnrr_` | whoever manages that level's runners | register runners at that level |
| Runner authentication token | `glrt-` | a Runners page, or now registration | ask for jobs (existing) |
| Job token | `glcbt-` | Bonobo, for a running job | that job's clone, artifacts and reports (existing) |

Prefixes let people and secret scanners recognise a token in a log or a commit.  The registration token must not start with `glrt-`: newer runners treat a `glrt-` token as an authentication token.  New tokens use the existing generator (`CiTokens`): random bytes, at least 160 bits.

## Personal access tokens

### The rule

A request made with a token is allowed when:

1. the owner may do it now, by the existing roles (`RepositoryPermissionService`: Reporter pulls, Developer pushes, Maintainer creates in a group; system administrators everywhere), and
2. the token has the scope for it, and
3. the repository (or, for push-to-create, the group it is created in) is within the token's resources.

So a token never has more than its owner, and if the owner loses access, the token loses it at once.  Nothing about the owner's rights is copied into the token.

### Scopes

| Scope | Allows | Needs the owner to be |
|---|---|---|
| `read_repository` | clone, fetch, pull | Reporter |
| `write_repository` | push (includes `read_repository`) | Developer |
| `create_repository` | push-to-create, inside the token's resources | Maintainer on the group (or allowed to create top-level repositories) |

`create_repository` works only when push-to-create is switched on in Settings.  A token limited to chosen groups can create repositories (and missing subgroups) only inside those groups; only a token with "all my repositories" can create at the top level.  A token limited to chosen repositories can't create anything.

Not given to tokens: members and roles, moving, renaming and deleting, settings, users and teams, and anything only system administrators can do.  These stay behind a real sign-in on the web pages.

### Resources

- **All my repositories**: everything the owner can reach, now and later.
- **Chosen groups**: each group with its subgroups and all their repositories, including ones added later.  Stored by group id, so moving or renaming a group doesn't change what the token reaches.
- **Chosen repositories**: by id, so a moved or renamed repository stays reachable.

A deleted group or repository drops out of every token.  A token whose chosen resources are all gone reaches nothing; its page says so.

### Signing in with a token (git)

`GitAuthorizeAttribute.IsUserAuthorized`, before the password check:

- If the password starts with `bnpat_`, Bonobo finds the token by its hash.  If it is unknown, expired or its owner no longer exists, the request is refused (401) and the attempt is logged, with no fallback to a password check.
- Otherwise the identity is the **token's owner** (claims from `AuthenticationProvider.GetClaimsForUser(owner)`), plus a claim carrying the token's id.  The typed user name is ignored.  In Active Directory mode the AD password check is skipped; the owner must still be a known user.

The token's limits are then applied wherever git access is decided, through one check (`GitController.MayAccess`, extended like the existing CI job-token check):

- `SecureGetInfoRefs`, `SecureUploadPack` and **`SecureReceivePack`** (which today calls `HasPermission` directly, and must go through the same check);
- push-to-create (`PushToCreateService.TryCreate`, given the token's limits);
- old-path redirects (`RedirectTarget`): a token learns where a repository went only if the repository is within its resources.

Recorded as the owner: push audit notes (`refs/notes/pusher`), pipelines started by pushes, and the log.  The log also names the token (its id and name), never the token itself.

"Last used" (time and client address) is written at most once a minute per token, since one git command makes several requests.

### Pages

**Profile > Access tokens** (`Account/Tokens`), for the signed-in user:

- A list: name, scopes, resources, created, expires (with a "expires in N days" or "expired" mark), last used and from where; a **Revoke** button for each, and **Revoke all**.
- **New token**: name; expiry date (default 90 days, at most the setting); scope check boxes; resources (all my repositories / chosen groups / chosen repositories, with pickers that offer only what the user can reach).
- After creating, the token is shown once with a copy button and an example: `git clone https://<user>:<token>@server/Bonobo/<repository>.git`, and a hint that Windows' credential manager remembers it as a password.

**System administrators**: a user's page lists that user's tokens (without the secret) with Revoke; deleting a user deletes their tokens.

**Settings**: "Users may create personal access tokens" (default on; off stops existing tokens from working, without deleting them) and "Longest token lifetime (days)" (1 to 3650, default 365).

Expired tokens stay listed, marked expired, for 30 days, so their owner sees what stopped working; then they are deleted.

Changing a password doesn't revoke tokens (as on GitLab); the page offers "Revoke all".

### Passwords

Passwords are unchanged and keep working for git and for the web pages.  A new password starting with `bnpat_` is refused when it is set (profile, user pages, the default-password page), so a password can never be mistaken for a token.

## Runner registration tokens

### On the Runners pages

Each Runners page (instance: system administrators; group: group Owners; repository: repository Owners) gets a **Registration token** section:

- **Create** (or **Reset**, which replaces the old one): the token is shown once, with the command for an old runner: `gitlab-runner register --url https://server/Bonobo/ --registration-token bnrr_… --executor shell`.
- **Remove**: no registration at that level any more.  Runners already registered stay.

There is none until someone creates one, so nothing changes for anyone who doesn't need it.  Stored as a hash, like every other token; an old runner needs it only once, at registration.

### `POST api/v4/runners`

The route `api/v4/runners` is split by method: `DELETE` stays `Unregister`; `POST` is the new `Register`.

Request (gitlab-runner 12.5 and later): `token` (the registration token), `description`, `tag_list` (comma-separated), `run_untagged`, `locked`, `active`, `maximum_timeout`, `access_level`, `info` (name, version, revision, platform, architecture, executor, shell).

Bonobo:
- finds the registration token by hash; unknown: 403, as GitLab answers;
- creates a runner at the token's level: description, tags (lower-case), run untagged (as sent; when nothing is sent, true if there are no tags), paused if `active` is false, maximum timeout, `CreatedById` = the user who made the registration token, and what `info` reports;
- ignores `locked` (a Bonobo runner always belongs to exactly its level) and `access_level` (Bonobo has no protected branches);
- answers 201 with `id`, `token` (a new `glrt-` authentication token) and `token_expires_at: null`.

The runner then works exactly like one created on a page; `gitlab-runner unregister` (`DELETE runners`) removes it, as today.

### Fix in the same release

Bonobo answers every job update with a `Job-Status` header.  When the runner reports its own final failure, runner 12.5 reads the answering `Job-Status: failed` as "the server aborted the job" and logs "Submitting job to coordinator... aborted" (seen on Windows XP).  The header is left out of the answer when the job's state is exactly what the runner just reported; a cancel is still signalled.

## Data model

Update script `AddAccessTokens` (SQLite and SQL Server).

| Table | Holds | Notes |
|---|---|---|
| `AccessToken` | Id (64-bit, never reused), `User_Id`, name, token hash (unique), scopes (comma-separated names), resource kind (0 all, 1 groups, 2 repositories), created, expires at, last used at, last used address. | Deleted with its user. |
| `AccessTokenResource` | `AccessToken_Id`, and either `RepositoryGroup_Id` or `Repository_Id`. | Deleted with its token, group or repository. |
| `CiRegistrationToken` | Id, scope (0 instance, 1 group, 2 repository) with `RepositoryGroup_Id` or `Repository_Id`, token hash (unique), created, created by. | At most one per level; deleted with its group or repository. |

Times are UTC with kind `Unspecified`, as in the CI tables (System.Data.SQLite).  SQLite doesn't enforce foreign keys, so deleting a user, group or repository removes these rows with plain SQL first, as `CiCleanup` does.

## Not in v1

Group and repository access tokens (owned by a group or repository, through a bot member with a role); an API for scripts (`read_api`, `api`); a policy "git needs a token"; multi-factor authentication (backlog: with it, git over HTTPS would have to use tokens, since git can't answer a second factor); e-mail warnings before a token expires (Bonobo sends no e-mail).

## Decisions on the open questions (user, 2026-12-04)

1. **`ci` and `manage_runners`** are not in v1: Bonobo has no API yet, so a token with them would have nothing to do (pipelines are started, cancelled and retried on the web pages, which tokens can't use).  They arrive with the first API (for example `POST api/v4/user/runners`, which is how GitLab 16 lets a script create a runner with a token).
2. **Lifetimes**: default 90 days, longest 365 days by default (the Settings page changes the longest).
3. **Registration tokens are shown once** and stored as a hash, like every other token.

## Implementation notes

- `Security/AccessTokenService.cs`: scopes (`AccessTokenScopes`), settings, creating, `Authenticate`, `Reaches`, `Allows`, `AllowsCreate`, revoking.  `create_repository` includes `write_repository`, which includes `read_repository`.  Tokens are stored with the scopes their scopes include.  On the form (user's request, 2026-12-05), ticking a scope ticks and disables the scopes it includes; unticking it enables them again, still ticked, unless another ticked scope includes them (unticking `create_repository` leaves `write_repository` ticked and enabled, and `read_repository` ticked and disabled).  Browsers don't post disabled checkboxes, so the server adds the included scopes itself.
- `GitAuthorizeAttribute` signs a `bnpat_` password in as the token's owner, with a claim and an `HttpContext.Items` entry for the token; `GitController.MayAccess` applies it to clone, fetch and push, `RedirectTarget` to old paths, and `PushToCreateService.TryCreate` takes a `tokenAllows` check for the deepest existing group of the path.  When the owner may but the token may not, git shows a message naming the scope instead of asking for a password again.
- The example clone URL on the token page has the user name but not the token: git asks for the password, and a token written into a URL would be kept in `.git/config`.
- `Ci/CiService.Registration.cs` and `RunnerApiController.Register`; the route `api/v4/runners` is split by method (POST registers, DELETE unregisters).
- Strings: `Tokens_*`, `Ci_Registration_*`, `Settings_Global_AccessToken*`.

## Testing

- Unit tests: token generation and recognition, the scope and resource check (`AccessTokenTest`), password rules.
- `EFAccessTokenTest` on SQLite and SQL Server: create, find by hash, expiry, last-used throttling, cleanup with users, groups and repositories.
- Edge tests (`AccessTokenTests`):
  - clone with a token and any user name; push with `write_repository`; push refused with only `read_repository`;
  - a group-limited token reaches that group's subgroups and not its neighbours; a repository-limited token reaches only that repository, also after it is moved;
  - push-to-create inside a token's group, refused outside it and without the scope;
  - expired, revoked and switched-off tokens refused; a token as the password on the web sign-in page refused;
  - an owner who loses a role loses it through the token at once;
  - push audit records the owner, not the typed name.
- `CiRunnerTests`: registration over HTTP with a registration token (fields, level, the 403s), reset and remove.
- Real runners: `gitlab-runner register --registration-token` with 12.5.0 on Windows XP, and with the current runner if it still offers the flow; then a pipeline.
