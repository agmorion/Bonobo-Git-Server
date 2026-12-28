# Design: Runners and Pipelines (CI/CD)

A push to a Bonobo repository that contains a CI file starts a **pipeline**: a set of **jobs**, grouped in **stages**, that run shell scripts on a **runner**.  The runner is the standard, unmodified GitLab Runner program (`gitlab-runner`), registered with Bonobo instead of with a GitLab server.  Bonobo shows pipelines, live job logs and artifacts on its pages.

The scope is deliberately limited: the shell executor, and the commonly used part of the GitLab CI file format.  It is not a clone of GitLab CI.  What a CI file may contain is described for users on the help page `Ci/Help` (`Content/Help/ci-file.md`).

## Licensing and naming

- GitLab Runner is MIT-licensed, and so is GitLab's open-source edition.  Bonobo doesn't include or copy any GitLab code.  It implements the HTTP interface the runner calls, written from the runner's documented behaviour and from observing real requests.
- GitLab's documentation is CC BY-SA; Bonobo's documentation describes the supported keywords in its own words.
- "GitLab" is a trademark.  The feature is called **CI/CD** or **Pipelines** in Bonobo.  Pages say "works with GitLab Runner" (a factual compatibility statement), never "GitLab CI", and use no GitLab logos.

## Summary

| Question | Design |
|---|---|
| CI file | `.bonobo-ci.yml` or `.gitlab-ci.yml` at the repository root.  If a commit has both, `.bonobo-ci.yml` is used.  The GitLab name is accepted because existing repositories already have that file, for example ones mirrored to a GitLab server. |
| Runner program | Standard `gitlab-runner` (tested with 19.6.1), registered with an authentication token created on a Bonobo page: `gitlab-runner register --url https://server.example.com/Bonobo --token <token>`.  The old registration-token flow is deprecated by GitLab and isn't supported. |
| Executors | **Shell**, tested with PowerShell 7 (`pwsh`) on Windows and `bash` on Linux.  `image` and `services` are passed through, so the Docker executor would probably work, but it isn't tested or promised. |
| Where scripts run | Only on runners.  Bonobo never executes CI file content itself. |
| Pipeline triggers | A push: one pipeline per branch or tag pushed.  Not for deletions, and not when the commit message contains `[skip ci]` or `[ci skip]`.  Retries and manual jobs are started on the pages.  There are no schedules or merge request pipelines (Bonobo has no merge requests). |
| Runner scope | Instance runners (system administrators), group runners (group Owners) and repository runners (repository Owners), as in GitLab. |
| Data | Pipelines, jobs, runners, CI variables and artifact records in the database; job logs and artifact files in `App_Data\CI`. |
| Keywords | Ignoring a keyword that would make the pipeline run something different from what the author wrote is an error (for example `trigger`, `include` from other repositories).  Keywords about GitLab features Bonobo doesn't have (`environment`, `release`, ...) are ignored with a warning. |
| Active Directory mode | Instance and repository runners work; there are no groups in that mode, so no group runners or variables. |

## Concepts

- **Pipeline**: created for one commit of one repository: the commit, the branch or tag, the source (push, web), who started it, its status, the CI file used, errors and warnings, and when it was created, started and finished.
- **Job**: one entry of the CI file with its stage, steps (`before_script` + `script`, and `after_script`), variables, tags, `when`, `allow_failure`, artifacts, cache, timeout and retries.  Its status is created, pending, running, success, failed, canceled, skipped or manual.  A retry is a new job; the old one stays.
- **Runner**: a registered `gitlab-runner` with its description, scope, tags, "run untagged jobs", paused, maximum timeout, and what it last reported (contact time, version, platform, executor, shell, address).
- **Job token**: random, created when a runner takes the job, valid only while the job runs.  It lets the runner clone that repository, download the artifacts of earlier jobs in the same pipeline, and report status and log for that job.  It grants nothing else.
- **CI variable**: a key and value set on a repository or group (inherited down the groups), optionally **masked** (hidden in the log by the runner) and either a value or a **file** (the runner writes the value to a temporary file and sets the variable to its path).

All tokens are stored only as SHA-256 hashes and shown once when created.

## The runner interface

Paths are under `<Bonobo URL>/api/v4/`.  The runner adds `/api/v4/` to the URL it was registered with, so Bonobo in an IIS application works like GitLab under a relative URL.  `Controllers/RunnerApiController.cs`.

| Request | Purpose | Authentication |
|---|---|---|
| `POST runners/verify` | Registration, and later checks that the token is still valid.  Answer 200 with `id`, `token`, `token_expires_at: null`; 403 if the token is unknown. | runner token (`RUNNER-TOKEN` header and `token` in the body) |
| `DELETE runners/managers` | `gitlab-runner unregister` for tokens created on a page (with `token` and `system_id`).  The runner stays on the page with no contact. | runner token |
| `POST jobs/request` | The runner asks for work every few seconds.  201 with a job, or 204.  No long polling (the runner prints a harmless warning about it at start-up). | runner token |
| `PUT jobs/:id` | Status updates (running, success, failed, with `exit_code`, `failure_reason`, and `output.checksum`/`bytesize`).  A cancel is signalled in the answer's `Job-Status` header. | job token (`JOB-TOKEN`) |
| `PATCH jobs/:id/trace` | Appends to the job log (`Content-Range: start-end`, end inclusive, no unit).  202 with `Range: 0-<length>`; 416 with the current length when the runner is out of step. | job token |
| `POST jobs/:id/artifacts` | Uploads the job's artifacts (multipart, field `file`, chunked).  413 with a JSON message over the size limit, which the runner prints. | job token |
| `GET jobs/:id/artifacts` | A later job of the same pipeline downloads an earlier job's artifacts. | job token |

The job description (`Ci/CiJobPayload.cs`) carries `id`, `token`, `allow_git_fetch`, `job_info` (including `tag_list` and a numeric `project_id` made from the repository's id), `git_info` (`repo_url` with `gitlab-ci-token:<job token>@`, `ref`, `ref_type`, `sha`, `before_sha`, `refspecs`, `depth`), `runner_info.timeout`, `variables` (`key`, `value`, `public`, `masked`, `file`), `steps` (`script` and `after_script` with `timeout`, `when`, `allow_failure`), `image`, `services`, `artifacts`, `cache`, `dependencies` and `features` (`trace_sections`, `failure_reasons`).

Git: `GitAuthorizeAttribute` accepts the user name `gitlab-ci-token` with a running job's token for pulling that job's repository (checked by repository id), and nothing else.

Predefined variables: `CI`, `GITLAB_CI`, `CI_SERVER_URL`, `CI_PROJECT_ID`, `CI_PROJECT_PATH`, `CI_PROJECT_NAME`, `CI_COMMIT_SHA`, `CI_COMMIT_SHORT_SHA`, `CI_COMMIT_REF_NAME`, `CI_COMMIT_BRANCH` or `CI_COMMIT_TAG`, `CI_COMMIT_MESSAGE`, `CI_DEFAULT_BRANCH`, `CI_PIPELINE_ID`, `CI_PIPELINE_SOURCE`, `CI_JOB_ID`, `CI_JOB_NAME`, `CI_JOB_STAGE`, `CI_JOB_TOKEN`, `CI_REPOSITORY_URL`, `CI_NODE_INDEX`/`CI_NODE_TOTAL` for parallel jobs, and `GITLAB_USER_LOGIN`; the runner adds `CI_PROJECT_DIR` and others of its own.

### Runner behaviour worth knowing

- **Log format** (runner 19): each line starts with a timestamp and a stream (`2026-01-01T03:47:09.382832Z 00O `, `00O+` continuing the previous line); section markers are `section_start:<time>:<name>` + CR + `ESC[0K`; colours are ANSI SGR codes.
- **Cancelling a silent job** can't be made faster from the server.  The runner learns about a cancel only from the answer to its own requests; while a job prints nothing it contacts the server only every `forceSendInterval`, which is at least 30 seconds whatever the server asks (`MinTraceForceSendInterval` in the runner's `network/trace.go`).  GitLab has the same delay.  The job page says so while a cancel waits.  A cancelled job still runs its `after_script`.
- **Retry-After**: the runner obeys `Retry-After` with no upper limit.  While `app_offline.htm` is present ASP.NET answers 503 with `Retry-After: 3600`, so runners would stop asking for work for an hour after an upgrade.  `Install-Bonobo.ps1` therefore stops the application's own app pool during an upgrade instead (IIS then answers 503 without the header).
- **Linux shell executor**: start the runner from `bash`, or with `SHLVL=1`.  If its SHLVL is 0 (`sh -c`, or `bash -c` exec'ing the runner), the job's login shell runs at level 1 and Ubuntu's `~/.bash_logout` runs `clear_console`, which fails without a terminal and fails every job in "prepare environment".  The bash script stops at the first failing command.
- **Private CA**: a runner that doesn't trust the server's CA system-wide needs `--tls-ca-file` at registration; the runner also hands it to git.
- **Windows**: `timeout` in Git Bash doesn't stop `gitlab-runner.exe`; use `taskkill`.
- The runner shows `job_url` as `<server>/<repository path>/-/jobs/<id>`.

## The CI file

Code in `Ci/Config/`: `CiYaml` (YAML into nodes that keep file and line), `CiConfigReader` (the file into jobs), `CiPlanner` (the jobs one branch or tag gets), `CiExpression` (`rules:if`), `CiPatterns` (durations and file patterns), `CiConfig` (the model).  YAML is read with YamlDotNet's parser only, so anchors, aliases and merge keys are handled by Bonobo and every value keeps its line.

Order of processing, as in GitLab: YAML, `include`, `extends`, `!reference`, defaults (`default:` and the old top-level `image`, `services`, `cache`, `before_script`, `after_script`; `inherit`), job keywords, `parallel`, then checks of stages, `needs` and `dependencies`.  `CiPlanner` then applies `workflow:rules`, `rules` or `only`/`except` for one ref and checks that every need and dependency is still in the pipeline.

Supported:

- Top level: `stages` (default build, test, deploy, plus `.pre` and `.post`), `variables`, `default`, `workflow: rules`, hidden jobs (names starting with `.`).
- Jobs: `stage`, `script`, `before_script`, `after_script`, `variables`, `tags`, `when` (`on_success`, `on_failure`, `always`, `manual`), `allow_failure` (with `exit_codes`), `timeout`, `extends`, `dependencies`, `needs` (with `artifacts: false` and `optional`), `artifacts` (`paths`, `exclude`, `name`, `when`, `untracked`, `expire_in`), `cache` (including `key: files:`), `retry` (a number up to 2, or `max`, `when`, `exit_codes`), `parallel: N` and `parallel: matrix`, `image`, `services`, `rules`, `only`/`except`, `inherit`.
- `include`: local files only (a string or `local:`), with `*` and `**` wildcards (sorted) and `rules:` (`if`, `changes`, `exists`).  Paths are from the repository root and must end in `.yml` or `.yaml`; `.` and `..` are refused.  At most 150 files, 100 levels; a file included twice is read once.
- `extends`: up to 11 levels, several templates in order, merged like GitLab (hashes deeply, everything else replaced); circles are errors.  `!reference`: up to 10 levels; lists inside `script`, `rules` and other lists are flattened.
- `rules`: the first matching rule wins; `when: never` or no match leaves the job out; a rule without `when` uses the job's.  `allow_failure` defaults to true only for a job-level `when: manual`.  Rule `variables` and `needs` apply to the job.  `changes:` matches when the changed files aren't known (a new branch, a tag, the Validate page), as in GitLab.
- `if:` expressions: `$VAR`, `${VAR}`, `==`, `!=`, `=~`, `!~`, `null`, quoted strings, `/pattern/` with `i`, `m`, `s`, `x`, a variable holding a pattern, `&&` before `||`, parentheses.  .NET regular expressions with a one-second limit (GitLab uses RE2, which has no backreferences; ordinary patterns behave the same).
- Variables seen by rules, lowest first: predefined, the file's global variables (with `$references` expanded), the workflow rule's, the job's, then the groups' and repository's CI variables.
- `only`/`except`: `branches`, `tags`, `pushes`, `web`, `/regex/`, exact names and `name@group/repository`; other sources (`api`, `schedules`, `merge_requests`, ...) never match.  Without rules, only or except, a job runs for branches and tags.
- `parallel: N` names copies `job 1/N` to `job N/N`; `parallel: matrix` names them `job: [value, value]` and sets the variables; at most 200 copies.  `needs: [job]` on a parallel job needs every copy.

YAML details: read as YAML 1.1, as GitLab does (`yes`, `no`, `on`, `off` are booleans; quoted text never is).  Numbers in variables keep the text as written (`1.10` stays `1.10`).  A key written twice gives a warning and the last one wins.  Aliases are limited to 200,000 values once expanded and nesting to 100 levels.  Only the `!reference` tag is accepted.  Files with more than one YAML document, or a `spec:` header (inputs), are errors.  CI files over 1 MB aren't read.

Errors (ignoring them would run something different): `trigger`, `run`, `secrets`, `id_tokens`, job `inputs`, `only:kubernetes`, `changes:compare_to`, `exists:project`, `needs` with `project`, `pipeline`, `ref` or `parallel`, `include` of anything but local files, and unknown keywords (as in GitLab).

Ignored with a warning: `environment`, `release`, `resource_group`, `coverage`, `interruptible`, `pages`, `manual_confirmation`, `hooks`, `dast_configuration`, `identity`, `start_in` and `when: delayed` (the job starts at once), `artifacts:reports`, `expose_as`, `public`, `access`, `workflow:name`, `workflow:auto_cancel`.

No pipeline is created when workflow rules say so, when no job is left, or when only `.pre`/`.post` jobs are left.  A need or dependency that the rules left out is an error unless it is `optional`.  Every problem becomes a message with file and line; an unexpected exception becomes a message too and is logged, so a CI file can never break a push or a page.

**Validate page** (`Ci/Validate`, signed-in users): choose a repository you may pull and a branch or tag, paste a file, or both.  A pasted file is checked as if committed on that ref, so its local includes come from there.  It shows errors and warnings with file and line, the files read, and the pipeline as stage columns with a box per job.  CI variables are not used there, since rule results could hint at their values.

## How pushes start pipelines

The receive-pack hooks run for every push (push auditing is one hook among them, with its own setting).  After a successful push, `Ci/CiPushHook.cs` makes one pipeline per branch or tag pushed: not for deletions, other references (notes), refused ref updates, `[skip ci]`, commits without a CI file, or when the rules leave nothing to run.  Annotated tags use their commit.  The files changed by the push (old to new commit) feed `changes:` rules.  A file with errors gives a failed pipeline that lists them.  Nothing here can fail a push: errors are logged.

## Scheduling

`Ci/CiService.cs`:

- A job without `needs` waits until every job of the earlier stages has finished (a manual job that may fail doesn't hold others up); a job with `needs` waits only for those jobs, whatever its stage.
- Then `on_success` runs if nothing before it failed (failed and not allowed to, or canceled), `on_failure` only if something did, `always` in any case, and `manual` waits for its Start button; otherwise the job is skipped.
- `jobs/request` gets the oldest pending job whose repository is in the runner's scope (instance; group including subgroups; repository) and whose tags are all among the runner's (untagged jobs only for runners that take them); paused runners get nothing.  The job is handed out with one conditional update (pending to running only if still pending), so two runners can never get the same job.
- Timeout: the job's own `timeout:` or 1 hour, at most the setting "Longest job (minutes)" and at most the runner's maximum.  Retries start from the job's own timeout, not one lowered by an earlier runner.
- Finishing: `allow_failure: exit_codes` is applied; `retry:` makes a new job when `max`, `when` and `exit_codes` allow; a job cancelled while running ends as canceled when the runner reports back.  Retrying a job by hand resets the skipped jobs after it.
- Housekeeping runs when runners ask for work (at most every 30 seconds), so nothing depends on background threads (IIS stops idle applications): running jobs not heard from for 10 minutes fail as stuck, jobs past their timeout plus 5 minutes fail, pending jobs no runner took for 24 hours fail, and (hourly) expired artifacts are deleted.
- The pipeline's status follows its jobs: pending before the first starts, running while any job runs, manual while it waits for someone, then canceled, failed or passed.

## CI variables and their encryption

- Set on repository pages (Owners) and group pages (Owners).  Names as GitLab allows them (letters, digits, `_`).  Masked values need at least 8 characters on one line (the runner can only hide what it finds in the log) and aren't shown again: saving a masked variable with an empty value keeps the value.  The page also lists, read-only, the variables of the groups above.
- Jobs get the groups' variables from the top down, then the repository's, after the file's variables, so a name set lower down wins, as in GitLab.
- Values are encrypted (`Ci/CiSecrets.cs`): AES-256-CBC with HMAC-SHA256 (encrypt then authenticate; .NET Framework 4.8 has no AES-GCM), keys derived from one random 32-byte key, stored as `v1:` + base64.  The key is created when the first variable is saved, in `App_Data\CI\ci-variables.key`, protected with DPAPI for the machine (works under ApplicationPoolIdentity), so a copy of the file alone is useless on another computer.
- `Ci/Key` (system administrators, linked from Settings): export the key with the password asked again (logged as a warning), and import it (refused unless it decrypts every stored value).  `deploy/INSTALL.md` describes moving a server: export the key, copy the data, import the key.
- A job whose variables can't be decrypted fails before it starts (`data_integrity_failure`) with the reason at the top of its log; the variables page shows such values as unreadable.
- Anyone who can push can change the CI file and so print variables in ways the runner can't mask, and run any command on the runners that take the repository's jobs.  The pages say so where runners and variables are added; runner machines must be trusted by everyone with push access.

## Artifacts

- The runner uploads to `App_Data\CI\artifacts\<job>\artifacts.zip`, streamed with its SHA-256.  An archive over "Largest artifacts (MB)" (default 100, at most 2047) is refused with 413; the rest of the upload is read first, since answering early looks like a broken connection to the client.  web.config gives `api/v4/jobs` a 2 GB request limit so that Bonobo, not IIS, decides.
- Dependencies as in GitLab: with `needs`, the named jobs (not with `artifacts: false`); otherwise the earlier stages, narrowed by `dependencies:`; the newest attempt of each, only those with an archive.
- Kept for `expire_in` (or `never`), otherwise "Keep artifacts (days)" (default 30).  The artifacts of each branch's newest successful pipeline are kept past their expiry until a newer successful pipeline of that branch replaces them, as in GitLab.  Deleting a repository deletes its artifacts.
- The job page shows the archive (size, file count, when it goes or that it is kept) and its files, each downloadable from the archive.  Zip entries are read by name and never become file paths.

## Job logs and pages

- Logs are files in `App_Data\CI\logs\<job id>.log` (the setting `CiDataPath` moves the CI folder).  `Install-Bonobo.ps1` protects `App_Data\CI` like the other runtime data.
- A log is kept up to "Longest job log (MB)" (default 100, at most 1024).  The part that crosses it is cut there and followed by a line saying so (in English, like the runner's own messages); everything after is read and discarded, and still answered with 202, so the runner carries on and the job ends with its real result.  The note comes with the first output that doesn't fit, also when the log was exactly full or the limit was lowered below its length.  The runner counts every byte it sent (`CiJob.TraceLength`); once the log is cut off (marked by `<job id>.log.cut`), that count, not the file's length, is where the next part must start, so a 416 never sends the runner past what it has written (runner 12.5 then loops for ever in its final log update).  Bonobo's own messages (a job that can't start) aren't limited.
- `Ci/CiLog.cs` parses a log once (prefixes, continued lines, section markers, carriage returns, SGR colours: bold, italic, underline, 16 colours as classes, 256 colours and RGB inline); `ToText` (the plain-text link) and `ToHtml` (the page) are views of it.  Each line is a numbered row; each section is a `<details>` showing its duration, closed when the section asked for `collapsed=true`.  Logs over 1 MB are shown from about 1 MB before the end (the plain-text log has everything); only that end of the file is read.  The plain-text log is converted and sent a part at a time (1 MB, cut after a line end), so it is never all in memory; a line a newer runner continued on its next line isn't joined across parts.  Section times too large for a number are read as 0.
- While a job runs, the job page polls `Ci/JobLog/<id>?length=<known>` every 3 seconds and gets the new HTML only when the log grew (an unchanged log costs a look at the file's length); opened or closed sections stay that way, the view follows the end of the log if it was there, and a status change reloads the page.  The answer is written with Json.NET (MVC's serializer refuses answers over 2 MB).
- The plain-text log and artifact downloads carry `X-Content-Type-Options: nosniff`, so content from a job is never treated as a page of the site.
- Pages: CI/CD in the left pane (Pipelines, Validate CI file, Runners for system administrators); a repository's Pipelines tab; a pipeline page (stage columns, Start, Retry and Cancel for people who may push, the file's errors and warnings); a job page (facts, attempts, buttons, the log, artifacts); status icons next to commits on the commit list and commit page, next to branches and tags in the branch switcher, and the default branch's latest pipeline on the repository's front page.
- Runner pages: `Ci/Runners` (system administrators: instance runners, and every runner with what it belongs to), `Ci/Runners?groupId=` (group Owners) and `Ci/Runners?repositoryId=` (repository Owners, which includes Maintainers and Owners of its groups).  Creating a runner shows its token and the register commands once.  `Ci/EditRunner/<id>`, for whoever may pause or delete the runner, changes its description, tags, run untagged and maximum timeout; the token stays, and the settings count from its next job request.  The pages refuse a runner with neither tags nor untagged jobs, which could never take a job.  Group and repository pages also list, read-only, the runners that take their jobs from above.

## Permissions

| Action | Who |
|---|---|
| See pipelines, jobs, logs and artifacts | Anyone who may pull the repository (anonymous visitors on public repositories too) |
| Run, cancel, retry, start manual jobs | Anyone who may push (Developer and above) |
| Repository CI variables and runners | Repository Owners (and group Maintainers and above) |
| Group CI variables and runners | Group Owners |
| Instance runners, CI settings, the CI variable key | System administrators |

## Settings

On the Settings page under CI/CD, stored in `config.xml`: "Run pipelines" (off: pushes start no pipelines, runners get no jobs and repository pages show no CI; pipelines and runners are kept), "Longest job (minutes)" (1 to 10080, default 60), "Longest job log (MB)" (1 to 1024, default 100), "Largest artifacts (MB)" and "Keep artifacts (days)".  The web.config app setting `CiEnabled=false` switches CI off whatever the page says.

## Data model

Update scripts `AddCi` and `AddCiVariableType` (SQLite and SQL Server); entities and mappings in `Data/CiData.cs`.

| Table | Holds | Notes |
|---|---|---|
| `CiRunner` | Description, token hash (unique), scope (0 instance, 1 group, 2 repository) with `RepositoryGroup_Id` or `Repository_Id`, tags, run untagged, paused, maximum timeout, creator, and what it last reported (contact time, version, platform, architecture, executor, shell, IP address, system id). | Deleted with its repository or group. |
| `CiPipeline` | Repository, commit (`Sha`, `BeforeSha`), ref and whether it is a tag, source, user, status, CI file used, error (with line), warnings, commit message, times. | Indexed by repository and id, and by repository and commit. |
| `CiJob` | Pipeline, name, stage and stage index, status, `when`, allow failure, tags, `needs` (JSON, null for stage order), definition (JSON: steps, variables, artifacts, dependencies, cache, image, services, retry, timeout), timeout, runner, job token hash, exit code, failure reason, log length, cancel requested, retry of / retried, who started it, times. | `Runner_Id` has no foreign key, so a job keeps the number of a runner that was removed.  Indexed by pipeline and by status. |
| `CiVariable` | Repository or group, key, encrypted value, masked, variable type (value or file), times. | Keys unique per repository and per group, case-sensitive on both providers (SQL Server collation `Latin1_General_CS_AS`). |
| `CiArtifact` | Job, file type, download name, size, SHA-256, created, expires at. | The file is in `App_Data\CI`. |

- Ids of runners, pipelines and jobs are 64-bit and never reused (`AUTOINCREMENT`, `IDENTITY`): logs and artifacts are files named after them, and `CI_PIPELINE_ID` / `CI_JOB_ID` must not repeat.
- Times are UTC and come from `CiClock.UtcNow`: System.Data.SQLite turns a value of kind `Utc` into local time when reading it back, so times are stored with kind `Unspecified`.
- Statuses are stored as the strings runners and GitLab use (`CiStatus`).
- SQLite doesn't enforce foreign keys, so `CiCleanup` deletes a repository's or group's CI rows with plain SQL before the repository or group is deleted, and its log and artifact files.  SQL Server refuses two cascade paths to one table, so only Repository > CiPipeline > CiJob > CiArtifact and the direct repository and group references cascade.

## Not supported

`include` from other repositories, URLs, templates or components; `trigger` (child and multi-project pipelines); environments and deployments; `resource_group`; releases; merge request pipelines; scheduled pipelines; protected branches or variables; a limit on the total disk space of artifacts (each archive is limited, and expiry removes them).

## Testing

- Unit tests: `CiConfigReaderTest`, `CiExpressionTest` (including reading from a real git commit), `CiPipelineFactoryTest` (real git commits), `CiLogTest`, `CiSecretsTest`, `CiMultipartTest`, and `EFCiDataTest` and `EFCiServiceTest` on SQLite and SQL Server (scheduling, the conditional hand-out, variables, dependencies, expiry).
- Edge tests: `CiPageTests` (Validate page) and `CiRunnerTests`, where the test plays the runner over HTTP (registration, requests, logs, cancelling, the job token's limits with git, permissions, a broken file, the live log, status icons, runner pages, variables, artifacts and their limits, the key page).  `ARealRunnerRunsAPipeline` uses the real `gitlab-runner run-single` on the computer running the tests: `deploy/test-edge.sh` sets `BONOBO_E2E_RUNNER` when it finds `~/gitlab-runner/gitlab-runner.exe`; without it the test is inconclusive.
- Bonobo builds itself: `.bonobo-ci.yml` at the repository root (named so that GitLab servers this repository is also pushed to don't run it) restores the NuGet packages, builds the solution with VS 2019 Build Tools and runs the unit tests on a Windows runner with the tags `windows` and `vs2019`; the build passes `Bonobo.Git.Server.Test/bin/Release/` to the test stage as artifacts, keeps MinGit in the runner's cache, and keeps the test results (trx) as artifacts.  A clean checkout needs the NuGet restore, since the packages aren't in the repository.
