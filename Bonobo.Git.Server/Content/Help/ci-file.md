# The CI file

A push to a branch or tag starts a **pipeline** when the pushed commit has a CI file: `.bonobo-ci.yml`, or `.gitlab-ci.yml` (if both are there, `.bonobo-ci.yml` is used).  The file is written like GitLab's `.gitlab-ci.yml`; this page lists what Bonobo understands.  The **Validate CI file** page (CI/CD in the left pane) checks a file and shows the pipeline it would make, without running anything.

Jobs run on **runners**: the standard `gitlab-runner` program on other machines, registered on a Runners page (instance, group or repository).  Bonobo never runs anything from a CI file itself.  Anyone who can push can change the CI file, and so run any command on the runners that take the repository's jobs.

## A first file

```yaml
stages: [build, test]

build:
  stage: build
  tags: [windows]
  script:
    - dotnet build
  artifacts:
    paths: [bin/]

test:
  stage: test
  tags: [windows]
  script:
    - dotnet test
```

A job without `stage` is in `test`.  The stages are `build`, `test` and `deploy` unless `stages` says otherwise; `.pre` and `.post` are always first and last.

## No pipeline

- Deleting a branch or tag starts nothing.
- A commit message with `[skip ci]` or `[ci skip]` starts nothing.
- `workflow: rules` can decide that a pipeline isn't created, and a pipeline isn't created when the rules leave no job (or only `.pre`/`.post` jobs).
- A file with errors gives a **failed** pipeline that lists them, with file and line; it never fails the push.

## Keywords

### At the top of the file

| Keyword | |
|---|---|
| `stages` | The stages, in order. |
| `variables` | Variables for every job (`value`, `description`, `expand: false`). |
| `default` | `before_script`, `after_script`, `tags`, `timeout`, `image`, `services`, `cache`, `retry`, `interruptible`, `artifacts`.  The old top-level `image`, `services`, `cache`, `before_script` and `after_script` work too. |
| `workflow` | `rules` (with `if`, `changes`, `exists`, `when`, `variables`). |
| `include` | Files of the same repository only: a path, `local:`, wildcards `*` and `**`, and `rules`.  Paths start at the repository root and end in `.yml` or `.yaml`. |
| Hidden jobs | Names starting with `.` are templates for `extends` and `!reference`, never run. |

YAML anchors (`&name`), aliases (`*name`) and merge keys (`<<:`) work, and so does `!reference [job, keyword]`.

### In a job

| Keyword | |
|---|---|
| `script`, `before_script`, `after_script` | The commands.  `after_script` runs even when the job failed or was cancelled. |
| `stage` | |
| `tags` | Only runners with all of these tags take the job.  A job without tags goes to runners that take untagged jobs. |
| `variables` | The job's own variables. |
| `when` | `on_success` (the default), `on_failure`, `always`, `manual` (waits for the Start button), `never`. |
| `allow_failure` | `true`, or `exit_codes: [...]`. |
| `needs` | Start as soon as these jobs have finished, instead of waiting for the earlier stages; `needs: []` starts at once.  `artifacts: false` and `optional: true` work. |
| `dependencies` | Download the artifacts of only these earlier jobs (`[]` for none). |
| `artifacts` | `paths`, `exclude`, `untracked`, `name`, `when`, `expire_in` (see below). |
| `cache` | Passed to the runner, which keeps the cache on its own machine (`key`, `key: files`, `paths`, `policy`, `when`, `untracked`). |
| `rules` | `if`, `changes`, `exists`, `when`, `allow_failure`, `variables`, `needs`; the first rule that matches decides. |
| `only` / `except` | `branches`, `tags`, `pushes`, `web`, `/regex/`, names, `variables`, `changes`, `refs`. |
| `extends` | One or more templates; maps are merged, everything else replaced. |
| `parallel` | `N` copies, or `matrix:` with one copy per combination; `CI_NODE_INDEX` and `CI_NODE_TOTAL` are set. |
| `retry` | `max` (up to 2), `when`, `exit_codes`. |
| `timeout` | At most the instance's longest job (Settings) and the runner's own limit. |
| `image`, `services` | Passed to the runner; they matter only for Docker and Kubernetes executors. |
| `inherit` | `default` and `variables`, `true`, `false` or a list. |

### Refused

Ignoring these would run something other than what the file says, so they make the pipeline fail with a message: `trigger`, `run`, `secrets`, `id_tokens`, job `inputs`, `only: kubernetes`, `changes: compare_to`, `exists: project`, `needs` with `project`, `pipeline`, `ref` or `parallel`, and `include` of anything but files of the same repository (`remote`, `template`, `project`, `component`, URLs).  Keywords Bonobo doesn't know are errors too, as in GitLab.

### Ignored, with a warning

These are about GitLab features Bonobo doesn't have: `environment`, `release`, `resource_group`, `coverage`, `interruptible`, `pages`, `manual_confirmation`, `hooks`, `dast_configuration`, `identity`, `artifacts: reports`, `expose_as`, `public`, `access`, `workflow: name`, `workflow: auto_cancel`.  `start_in` and `when: delayed` are ignored too: such a job starts at once.

## Rules

`if:` compares variables: `$VAR`, `${VAR}`, `==`, `!=`, `=~` and `!~` with `/pattern/` (flags `i`, `m`, `s`, `x`), `null`, quoted text, `&&` (before `||`) and parentheses.  Patterns are .NET regular expressions with a one-second limit; ordinary patterns behave as in GitLab.

`changes:` looks at the files changed by the push.  For a new branch or a tag Bonobo doesn't know them, and `changes:` matches, as in GitLab.

## Variables

Jobs get, in this order (a later one wins over an earlier one of the same name):

1. The predefined variables, as in GitLab: `CI`, `CI_PROJECT_PATH`, `CI_PROJECT_NAME`, `CI_PROJECT_URL`, `CI_REPOSITORY_URL`, `CI_DEFAULT_BRANCH`, `CI_COMMIT_SHA`, `CI_COMMIT_SHORT_SHA`, `CI_COMMIT_REF_NAME`, `CI_COMMIT_REF_SLUG`, `CI_COMMIT_BRANCH` or `CI_COMMIT_TAG`, `CI_COMMIT_MESSAGE`, `CI_COMMIT_TITLE`, `CI_COMMIT_AUTHOR`, `CI_PIPELINE_ID`, `CI_PIPELINE_SOURCE`, `CI_JOB_ID`, `CI_JOB_NAME`, `CI_JOB_STAGE`, `CI_JOB_TOKEN`, `CI_RUNNER_TAGS`, `GITLAB_USER_LOGIN`, and others.  `CI_PROJECT_ID` is a number made from the repository.
2. The file's variables: the top-level ones, then the job's.
3. The **CI variables** of the repository's groups, from the top group down, then the repository's own.  They are set on the CI variables pages (the repository's Pipelines tab, and the group page), by the repository's administrators and the group's Owners.

A CI variable can be **masked**: the runner hides its value in job logs (it must be at least 8 characters, on one line).  Masking doesn't stop someone who can push from reading the value in other ways.  A **file** variable is written to a file by the runner; the variable then holds the file's path.  Rules see the CI variables too.

The values are stored encrypted.  The key is on the server; a system administrator can export it on **Settings > CI variable key** to move Bonobo to another server.

## Artifacts

`artifacts: paths` makes the runner zip those files and upload them when the job ends (`when: on_success` by default; `on_failure`, `always`).  Later jobs of the pipeline download them: those in later stages get the artifacts of every earlier job, `dependencies` narrows that, and `needs` gets only those of the jobs it names.  The job page lists the files and lets anyone who may pull the repository download the archive or single files.

Artifacts are kept for `expire_in` (for example `2 days`, `1 week`, or `never`), or otherwise for the number of days set in Settings (30 by default).  The newest successful pipeline of each branch keeps its artifacts until a newer one replaces them.  An archive larger than the limit in Settings (100 MB by default) is refused, and the runner says so in the job log.

## Job tokens

Each running job gets a token (`CI_JOB_TOKEN`).  With it, git can fetch that repository (as the user `gitlab-ci-token`) while the job runs, and nothing else; the token ends with the job.

## Limits

- CI files larger than 1 MB aren't read; at most 150 included files, 100 levels of includes and nesting.
- At most 200 copies of a job through `parallel`.
- `retry` up to 2.
- A cancelled job stops when the runner next reports to Bonobo.  While a job prints nothing, the runner reports only every 30 seconds, so stopping it can take that long.
