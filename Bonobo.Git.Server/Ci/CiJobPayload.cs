using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using LibGit2Sharp;
using Newtonsoft.Json.Linq;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// The job description sent to gitlab-runner in answer to jobs/request (the format confirmed
    /// against a real runner: docs/design/runners.md, "The runner interface").
    /// </summary>
    public static class CiJobPayload
    {
        public static readonly string[] FailureReasons =
        {
            "script_failure", "runner_system_failure", "job_execution_timeout", "unknown_failure",
            "stuck_or_timeout_failure", "runner_unsupported", "archived_failure", "unmet_prerequisites",
            "scheduler_failure", "data_integrity_failure"
        };

        /// <summary>
        /// A stable positive number for a repository (the runner wants a number; Bonobo's ids are GUIDs).
        /// Used for job_info.project_id and CI_PROJECT_ID.
        /// </summary>
        public static long ProjectNumber(Guid repositoryId)
        {
            return BitConverter.ToUInt32(repositoryId.ToByteArray(), 0) & 0x7fffffff;
        }

        /// <param name="ciVariables">The repository's and its groups' CI variables (CiService.VariablesForJob), decrypted.</param>
        /// <param name="dependencies">The earlier jobs whose artifacts this job downloads (CiService.Dependencies).</param>
        public static JObject Build(CiAssignment assignment, CiRunner runner, RepositoryModel repository, string repositoryPath,
            string repositoryDirectory, string serverUrl, IList<CiJobVariable> ciVariables = null, IList<CiDependency> dependencies = null)
        {
            var job = assignment.Job;
            var pipeline = assignment.Pipeline;
            var definition = JObject.Parse(job.Definition);
            var server = new Uri(serverUrl.TrimEnd('/') + "/");
            var baseUrl = serverUrl.TrimEnd('/');
            var repoUrl = server.Scheme + "://" + CiTokens.JobTokenUser + ":" + assignment.Token + "@" + server.Authority + server.AbsolutePath + repositoryPath + ".git";
            var projectUrl = baseUrl + "/" + repositoryPath;
            var name = repositoryPath.Split('/').Last();
            var slash = repositoryPath.LastIndexOf('/');
            var nameSpace = slash > 0 ? repositoryPath.Substring(0, slash) : "";

            // Commit details for the variables; the pipeline stored the message when it was made.
            string authorName = null, authorEmail = null, timestamp = null, defaultBranch = null;
            try
            {
                using (var git = new LibGit2Sharp.Repository(repositoryDirectory))
                {
                    var commit = git.Lookup<LibGit2Sharp.Commit>(pipeline.Sha);
                    if (commit != null)
                    {
                        authorName = commit.Author.Name;
                        authorEmail = commit.Author.Email;
                        timestamp = commit.Author.When.ToString("yyyy-MM-ddTHH:mm:sszzz");
                    }
                    defaultBranch = git.Head?.FriendlyName;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "CI: couldn't read commit {Sha} of {Repository}", pipeline.Sha, repositoryPath);
            }

            var variables = new JArray();
            Action<string, string, bool, bool> add = (key, value, isPublic, masked) =>
            {
                if (value != null) variables.Add(new JObject { ["key"] = key, ["value"] = value, ["public"] = isPublic, ["masked"] = masked });
            };

            // Predefined variables first: the runner lets later ones win, and the file's and the
            // repository's variables must win over these.
            var message = pipeline.CommitMessage ?? "";
            var title = message.Split('\n')[0].TrimEnd('\r');
            var description = message.Length > title.Length ? message.Substring(title.Length).TrimStart('\r', '\n') : "";
            var jobUrl = projectUrl + "/-/jobs/" + job.Id;
            add("CI", "true", true, false);
            add("GITLAB_CI", "true", true, false);
            add("CI_SERVER", "yes", true, false);
            add("CI_SERVER_NAME", "Bonobo", true, false);
            add("CI_SERVER_URL", baseUrl, true, false);
            add("CI_SERVER_HOST", server.Host, true, false);
            add("CI_SERVER_PORT", server.Port.ToString(), true, false);
            add("CI_SERVER_PROTOCOL", server.Scheme, true, false);
            add("CI_API_V4_URL", baseUrl + "/api/v4", true, false);
            add("CI_PROJECT_ID", ProjectNumber(repository.Id).ToString(), true, false);
            add("CI_PROJECT_NAME", name, true, false);
            add("CI_PROJECT_TITLE", repository.Name, true, false);
            add("CI_PROJECT_PATH", repositoryPath, true, false);
            add("CI_PROJECT_PATH_SLUG", CiContext.Slug(repositoryPath), true, false);
            add("CI_PROJECT_NAMESPACE", nameSpace, true, false);
            add("CI_PROJECT_ROOT_NAMESPACE", nameSpace.Split('/')[0], true, false);
            add("CI_PROJECT_URL", projectUrl, true, false);
            add("CI_PROJECT_VISIBILITY", repository.AnonymousAccess ? "public" : "private", true, false);
            add("CI_REPOSITORY_URL", repoUrl, false, false);
            add("CI_CONFIG_PATH", pipeline.CiFile, true, false);
            add("CI_DEFAULT_BRANCH", defaultBranch, true, false);
            add("CI_PIPELINE_ID", pipeline.Id.ToString(), true, false);
            add("CI_PIPELINE_IID", pipeline.Id.ToString(), true, false);
            add("CI_PIPELINE_SOURCE", pipeline.Source, true, false);
            add("CI_PIPELINE_URL", projectUrl + "/-/pipelines/" + pipeline.Id, true, false);
            add("CI_PIPELINE_CREATED_AT", pipeline.Created.ToString("yyyy-MM-ddTHH:mm:ssZ"), true, false);
            add("CI_COMMIT_SHA", pipeline.Sha, true, false);
            add("CI_COMMIT_SHORT_SHA", pipeline.Sha.Substring(0, Math.Min(8, pipeline.Sha.Length)), true, false);
            add("CI_COMMIT_BEFORE_SHA", pipeline.BeforeSha ?? new string('0', 40), true, false);
            add("CI_COMMIT_REF_NAME", pipeline.Ref, true, false);
            add("CI_COMMIT_REF_SLUG", CiContext.Slug(pipeline.Ref), true, false);
            add(pipeline.IsTag ? "CI_COMMIT_TAG" : "CI_COMMIT_BRANCH", pipeline.Ref, true, false);
            add("CI_COMMIT_MESSAGE", message, true, false);
            add("CI_COMMIT_TITLE", title, true, false);
            add("CI_COMMIT_DESCRIPTION", description, true, false);
            add("CI_COMMIT_AUTHOR", authorName == null ? null : authorName + " <" + authorEmail + ">", true, false);
            add("CI_COMMIT_TIMESTAMP", timestamp, true, false);
            add("CI_JOB_ID", job.Id.ToString(), true, false);
            add("CI_JOB_NAME", job.Name, true, false);
            add("CI_JOB_NAME_SLUG", CiContext.Slug(job.Name), true, false);
            add("CI_JOB_STAGE", job.Stage, true, false);
            add("CI_JOB_URL", jobUrl, true, false);
            add("CI_JOB_STARTED_AT", (job.Started ?? CiClock.UtcNow).ToString("yyyy-MM-ddTHH:mm:ssZ"), true, false);
            add("CI_JOB_TIMEOUT", job.TimeoutSeconds.ToString(), true, false);
            add("CI_JOB_TOKEN", assignment.Token, false, true);
            if (job.When == "manual") add("CI_JOB_MANUAL", "true", true, false);
            add("CI_RUNNER_ID", runner.Id.ToString(), true, false);
            add("CI_RUNNER_DESCRIPTION", runner.Description ?? "", true, false);
            add("CI_RUNNER_TAGS", new JArray(CiService.SplitTags(runner.Tags)).ToString(Newtonsoft.Json.Formatting.None), true, false);
            var user = job.UserName ?? pipeline.UserName;
            add("GITLAB_USER_LOGIN", user ?? "", true, false);
            add("GITLAB_USER_NAME", user ?? "", true, false);
            add("CI_REGISTRY", null, true, false);

            foreach (var v in definition["variables"] as JArray ?? new JArray())
            {
                var item = new JObject { ["key"] = v["key"], ["value"] = v["value"], ["public"] = true, ["masked"] = false };
                if ((bool?)v["raw"] == true) item["raw"] = true;
                variables.Add(item);
            }

            // CI variables of the groups and the repository come last: in GitLab they win over the file's.
            foreach (var v in ciVariables ?? new List<CiJobVariable>())
            {
                variables.Add(new JObject { ["key"] = v.Key, ["value"] = v.Value, ["public"] = false, ["masked"] = v.Masked, ["file"] = v.File });
            }

            var script = new JArray(((JArray)definition["before_script"]).Concat((JArray)definition["script"]));
            var steps = new JArray
            {
                new JObject { ["name"] = "script", ["script"] = script, ["timeout"] = job.TimeoutSeconds, ["when"] = "on_success", ["allow_failure"] = false }
            };
            var afterScript = definition["after_script"] as JArray;
            if (afterScript != null && afterScript.Count > 0)
            {
                steps.Add(new JObject { ["name"] = "after_script", ["script"] = afterScript, ["timeout"] = 300, ["when"] = "always", ["allow_failure"] = true });
            }

            var refspecs = pipeline.IsTag
                ? new JArray("+refs/tags/" + pipeline.Ref + ":refs/tags/" + pipeline.Ref)
                : new JArray("+refs/heads/" + pipeline.Ref + ":refs/remotes/origin/" + pipeline.Ref);

            return new JObject
            {
                ["id"] = job.Id,
                ["token"] = assignment.Token,
                ["allow_git_fetch"] = true,
                ["job_info"] = new JObject
                {
                    ["id"] = job.Id, ["name"] = job.Name, ["stage"] = job.Stage, ["tag_list"] = new JArray(CiService.SplitTags(job.Tags)),
                    ["project_id"] = ProjectNumber(repository.Id),
                    ["project_name"] = name, ["project_full_path"] = repositoryPath, ["pipeline_id"] = pipeline.Id,
                    ["time_in_queue_seconds"] = job.Queued.HasValue && job.Started.HasValue ? (job.Started.Value - job.Queued.Value).TotalSeconds : 0,
                },
                ["git_info"] = new JObject
                {
                    ["repo_url"] = repoUrl, ["ref"] = pipeline.Ref, ["sha"] = pipeline.Sha, ["before_sha"] = pipeline.BeforeSha ?? new string('0', 40),
                    ["ref_type"] = pipeline.IsTag ? "tag" : "branch", ["refspecs"] = refspecs, ["depth"] = 20,
                },
                ["runner_info"] = new JObject { ["timeout"] = job.TimeoutSeconds },
                ["variables"] = variables,
                ["steps"] = steps,
                ["image"] = definition["image"] as JObject ?? new JObject { ["name"] = "" },
                ["services"] = definition["services"] as JArray ?? new JArray(),
                ["artifacts"] = Artifacts(definition["artifacts"] as JObject),
                ["cache"] = Cache(definition["cache"] as JArray, repositoryDirectory, pipeline.Sha, job.Name, pipeline.Ref),
                ["credentials"] = new JArray(),
                ["dependencies"] = new JArray((dependencies ?? new List<CiDependency>()).Select(d => new JObject
                {
                    ["id"] = d.Job.Id,
                    ["name"] = d.Job.Name,
                    // The downloading job's own token: Bonobo lets a running job fetch the artifacts of its pipeline.
                    ["token"] = assignment.Token,
                    ["artifacts_file"] = new JObject { ["filename"] = d.Artifact.FileName, ["size"] = d.Artifact.Size },
                })),
                ["features"] = new JObject { ["trace_sections"] = true, ["failure_reasons"] = new JArray(FailureReasons) },
            };
        }

        /// <summary>
        /// artifacts: the one archive Bonobo keeps (zip), as the runner wants it (common/spec/spec.go,
        /// Artifact).  Nothing when the job has no paths (and doesn't ask for untracked files).
        /// expire_in is passed back with the upload; "never" keeps the archive.
        /// </summary>
        private static JArray Artifacts(JObject artifacts)
        {
            var result = new JArray();
            if (artifacts == null) return result;
            var paths = artifacts["paths"] as JArray ?? new JArray();
            var untracked = (bool?)artifacts["untracked"] == true;
            if (paths.Count == 0 && !untracked) return result;
            result.Add(new JObject
            {
                ["name"] = (string)artifacts["name"] ?? "artifacts",
                ["untracked"] = untracked,
                ["paths"] = paths,
                ["exclude"] = artifacts["exclude"] as JArray ?? new JArray(),
                ["when"] = (string)artifacts["when"] ?? "on_success",
                ["artifact_type"] = CiService.ArchiveType,
                ["artifact_format"] = "zip",
                ["expire_in"] = (bool?)artifacts["never"] == true ? "never" : (string)artifacts["expire_in"] ?? "",
            });
            return result;
        }

        /// <summary>
        /// cache: entries as the runner wants them.  key: files: is turned into a key here (GitLab does the
        /// same on the server): the prefix plus a hash of those files' contents at the pipeline's commit.
        /// </summary>
        private static JArray Cache(JArray caches, string repositoryDirectory, string sha, string jobName, string refName)
        {
            var result = new JArray();
            if (caches == null) return result;
            foreach (var cache in caches.OfType<JObject>())
            {
                var key = "default";
                var keyToken = cache["key"];
                if (keyToken is JObject)
                {
                    var files = (keyToken["files"] as JArray)?.Values<string>().ToList() ?? new List<string>();
                    var prefix = (string)keyToken["prefix"];
                    key = (prefix == null ? "" : prefix + "-") + FilesHash(repositoryDirectory, sha, files);
                }
                else if (keyToken != null && keyToken.Type != JTokenType.Null)
                {
                    key = ((string)keyToken).Replace("$CI_COMMIT_REF_SLUG", CiContext.Slug(refName)).Replace("$CI_JOB_NAME", jobName);
                }
                result.Add(new JObject
                {
                    ["key"] = key,
                    ["untracked"] = (bool?)cache["untracked"] ?? false,
                    ["policy"] = (string)cache["policy"] ?? "pull-push",
                    ["paths"] = cache["paths"] as JArray ?? new JArray(),
                    ["when"] = (string)cache["when"] ?? "on_success",
                    ["fallback_keys"] = cache["fallback_keys"] as JArray ?? new JArray(),
                });
            }
            return result;
        }

        private static string FilesHash(string repositoryDirectory, string sha, List<string> files)
        {
            try
            {
                using (var git = new LibGit2Sharp.Repository(repositoryDirectory))
                using (var hash = SHA256.Create())
                {
                    var commit = git.Lookup<LibGit2Sharp.Commit>(sha);
                    var text = new StringBuilder();
                    foreach (var file in files)
                    {
                        var entry = commit?[file.TrimStart('/')];
                        text.Append(file).Append('\0').Append(entry?.Target.Sha ?? "-").Append('\n');
                    }
                    return string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())).Take(20).Select(b => b.ToString("x2")));
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "CI: couldn't work out the cache key from files");
                return "default";
            }
        }
    }
}
