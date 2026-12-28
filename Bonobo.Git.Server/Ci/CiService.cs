using System;
using System.Collections.Generic;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>A runner just created, with its token (shown once, then only its hash is kept).</summary>
    public sealed class CiNewRunner
    {
        public CiRunner Runner { get; internal set; }
        public string Token { get; internal set; }
    }

    /// <summary>What a runner reports about itself when it asks for work.</summary>
    public sealed class CiRunnerInfo
    {
        public string Version, Platform, Architecture, Executor, Shell, IpAddress, SystemId;
    }

    /// <summary>A job handed to a runner, with the job token (only here in clear).</summary>
    public sealed class CiAssignment
    {
        public CiJob Job { get; internal set; }
        public CiPipeline Pipeline { get; internal set; }
        public string Token { get; internal set; }
    }

    /// <summary>What a push (or later the Run pipeline button) asks to create.</summary>
    public sealed class CiPipelineRequest
    {
        public Guid RepositoryId;
        public string Sha, BeforeSha, Ref, Source = "push", CiFile, CommitMessage, UserName;
        public bool IsTag;
        public Guid? UserId;
        /// <summary>The jobs to create; null when <see cref="Errors"/> say why the pipeline fails at once.</summary>
        public CiPlan Plan;
        public List<CiMessage> Errors = new List<CiMessage>();
        public List<CiMessage> Warnings = new List<CiMessage>();
    }

    /// <summary>
    /// Pipelines, jobs and runners in the database, and the scheduling rules of docs/design/runners.md:
    /// jobs of a stage start when the earlier stages are done (or, with needs, when the jobs they need are),
    /// on_success/on_failure/always/manual decide what happens after a failure, and the pipeline's status
    /// follows its jobs.  Every change goes through one lock: Bonobo runs in one worker process, and the
    /// conditional update that hands out jobs also protects against a second one.
    /// </summary>
    public partial class CiService
    {
        private static readonly object Sync = new object();
        private static DateTime _lastMaintenance = DateTime.MinValue;
        private static DateTime _lastArtifactExpiry = DateTime.MinValue;

        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        /// <summary>The current time as the CI tables store it (tests replace it).</summary>
        public Func<DateTime> Now { get; set; } = () => CiClock.UtcNow;

        // ---- runners ----------------------------------------------------------------------

        public CiNewRunner CreateRunner(CiRunnerScope scope, Guid? groupId, Guid? repositoryId, string description,
            IEnumerable<string> tags, bool runUntagged, int? maximumTimeout, Guid? createdBy)
        {
            if (scope == CiRunnerScope.Group && !groupId.HasValue) throw new ArgumentException("A group runner needs a group");
            if (scope == CiRunnerScope.Repository && !repositoryId.HasValue) throw new ArgumentException("A repository runner needs a repository");
            var token = CiTokens.NewRunnerToken();
            var runner = new CiRunner
            {
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                TokenHash = CiTokens.Hash(token),
                Scope = scope,
                RepositoryGroupId = scope == CiRunnerScope.Group ? groupId : null,
                RepositoryId = scope == CiRunnerScope.Repository ? repositoryId : null,
                Tags = JoinTags(tags),
                RunUntagged = runUntagged,
                MaximumTimeout = maximumTimeout,
                CreatedById = createdBy,
                Created = Now(),
            };
            using (var db = CreateContext())
            {
                db.CiRunners.Add(runner);
                db.SaveChanges();
            }
            return new CiNewRunner { Runner = runner, Token = token };
        }

        /// <summary>Why a runner can't have these settings, or null if it can.</summary>
        public static string RunnerError(IEnumerable<string> tags, bool runUntagged)
        {
            return !runUntagged && JoinTags(tags).Length == 0 ? Resources.Ci_Runners_NoJobs : null;
        }

        /// <summary>
        /// Changes a runner's settings; its token, scope and jobs stay.  They count from the runner's next
        /// request for a job.  False if the runner doesn't exist.
        /// </summary>
        public bool UpdateRunner(long id, string description, IEnumerable<string> tags, bool runUntagged, int? maximumTimeout)
        {
            using (var db = CreateContext())
            {
                var runner = db.CiRunners.FirstOrDefault(r => r.Id == id);
                if (runner == null) return false;
                runner.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
                runner.Tags = JoinTags(tags);
                runner.RunUntagged = runUntagged;
                runner.MaximumTimeout = maximumTimeout;
                db.SaveChanges();
                return true;
            }
        }

        public static string JoinTags(IEnumerable<string> tags)
        {
            return string.Join(",", (tags ?? Enumerable.Empty<string>())
                .SelectMany(t => (t ?? "").Split(','))
                .Select(t => t.Trim().ToLowerInvariant())
                .Where(t => t.Length > 0)
                .Distinct());
        }

        public static List<string> SplitTags(string tags)
        {
            return string.IsNullOrEmpty(tags) ? new List<string>() : tags.Split(',').ToList();
        }

        public CiRunner FindRunner(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            var hash = CiTokens.Hash(token);
            using (var db = CreateContext())
            {
                return db.CiRunners.FirstOrDefault(r => r.TokenHash == hash);
            }
        }

        public CiRunner Runner(long id)
        {
            using (var db = CreateContext())
            {
                return db.CiRunners.FirstOrDefault(r => r.Id == id);
            }
        }

        public List<CiRunner> Runners()
        {
            using (var db = CreateContext())
            {
                return db.CiRunners.OrderBy(r => r.Id).ToList();
            }
        }

        public void RecordContact(long runnerId, CiRunnerInfo info)
        {
            using (var db = CreateContext())
            {
                var runner = db.CiRunners.FirstOrDefault(r => r.Id == runnerId);
                if (runner == null) return;
                runner.ContactedAt = Now();
                if (info != null)
                {
                    runner.Version = Cut(info.Version ?? runner.Version, 50);
                    runner.Platform = Cut(info.Platform ?? runner.Platform, 50);
                    runner.Architecture = Cut(info.Architecture ?? runner.Architecture, 50);
                    runner.Executor = Cut(info.Executor ?? runner.Executor, 50);
                    runner.Shell = Cut(info.Shell ?? runner.Shell, 50);
                    runner.IpAddress = Cut(info.IpAddress ?? runner.IpAddress, 45);
                    runner.SystemId = Cut(info.SystemId ?? runner.SystemId, 100);
                }
                db.SaveChanges();
            }
        }

        private static string Cut(string value, int length)
        {
            return value == null || value.Length <= length ? value : value.Substring(0, length);
        }

        /// <summary>gitlab-runner unregister: the runner stays (it was created on a page), but it is no longer in contact.</summary>
        public void ForgetManager(long runnerId)
        {
            using (var db = CreateContext())
            {
                var runner = db.CiRunners.FirstOrDefault(r => r.Id == runnerId);
                if (runner == null) return;
                runner.SystemId = null;
                runner.ContactedAt = null;
                db.SaveChanges();
            }
        }

        public bool DeleteRunner(long id)
        {
            using (var db = CreateContext())
            {
                var runner = db.CiRunners.FirstOrDefault(r => r.Id == id);
                if (runner == null) return false;
                db.CiRunners.Remove(runner);
                db.SaveChanges();
                return true;
            }
        }

        public void SetPaused(long id, bool paused)
        {
            using (var db = CreateContext())
            {
                var runner = db.CiRunners.FirstOrDefault(r => r.Id == id);
                if (runner == null) return;
                runner.Paused = paused;
                db.SaveChanges();
            }
        }

        // ---- reading ----------------------------------------------------------------------

        public CiPipeline Pipeline(long id)
        {
            using (var db = CreateContext())
            {
                return db.CiPipelines.FirstOrDefault(p => p.Id == id);
            }
        }

        /// <summary>The newest pipelines of the given repositories (all of them when null).</summary>
        public List<CiPipeline> Pipelines(ICollection<Guid> repositoryIds, int take = 50)
        {
            using (var db = CreateContext())
            {
                var query = db.CiPipelines.AsQueryable();
                if (repositoryIds != null) query = query.Where(p => repositoryIds.Contains(p.RepositoryId));
                return query.OrderByDescending(p => p.Id).Take(take).ToList();
            }
        }

        /// <summary>The newest pipeline of each of these commits that has one (for status icons), by commit id.</summary>
        public Dictionary<string, CiPipeline> LatestPipelinesForCommits(Guid repositoryId, ICollection<string> shas)
        {
            if (shas == null || shas.Count == 0) return new Dictionary<string, CiPipeline>();
            using (var db = CreateContext())
            {
                var ids = db.CiPipelines.Where(p => p.RepositoryId == repositoryId && shas.Contains(p.Sha))
                    .GroupBy(p => p.Sha).Select(g => g.Max(p => p.Id)).ToList();
                return db.CiPipelines.Where(p => ids.Contains(p.Id)).ToList().ToDictionary(p => p.Sha, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// The newest pipeline of every branch and tag of the repository that has one, keyed by
        /// <see cref="RefKey"/>.  (Two queries whatever the number of references: newest ids, then those rows.)
        /// </summary>
        public Dictionary<string, CiPipeline> LatestPipelinesForRefs(Guid repositoryId)
        {
            using (var db = CreateContext())
            {
                var ids = db.CiPipelines.Where(p => p.RepositoryId == repositoryId)
                    .GroupBy(p => new { p.IsTag, p.Ref }).Select(g => g.Max(p => p.Id)).ToList();
                return db.CiPipelines.Where(p => ids.Contains(p.Id)).ToList().ToDictionary(p => RefKey(p.Ref, p.IsTag));
            }
        }

        public static string RefKey(string reference, bool isTag)
        {
            return (isTag ? "tag:" : "branch:") + reference;
        }

        /// <summary>The pipeline's jobs, retried ones included, in stage order.</summary>
        public List<CiJob> Jobs(long pipelineId)
        {
            using (var db = CreateContext())
            {
                return db.CiJobs.Where(j => j.PipelineId == pipelineId).OrderBy(j => j.StageIndex).ThenBy(j => j.Id).ToList();
            }
        }

        public CiJob Job(long id)
        {
            using (var db = CreateContext())
            {
                return db.CiJobs.FirstOrDefault(j => j.Id == id);
            }
        }

        /// <summary>The running job a job token belongs to, with its pipeline; null if the token is unknown or the job is over.</summary>
        public CiJob RunningJobByToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            var hash = CiTokens.Hash(token);
            using (var db = CreateContext())
            {
                return db.CiJobs.Include("Pipeline").FirstOrDefault(j => j.TokenHash == hash && j.Status == CiStatus.Running);
            }
        }

        // ---- creating pipelines -----------------------------------------------------------

        public CiPipeline CreatePipeline(CiPipelineRequest request)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var now = Now();
                    var pipeline = new CiPipeline
                    {
                        RepositoryId = request.RepositoryId,
                        Sha = request.Sha,
                        BeforeSha = request.BeforeSha,
                        Ref = request.Ref,
                        IsTag = request.IsTag,
                        Source = request.Source,
                        UserId = request.UserId,
                        UserName = request.UserName,
                        CiFile = request.CiFile,
                        CommitMessage = request.CommitMessage,
                        Warnings = request.Warnings.Count == 0 ? null : string.Join("\n", request.Warnings.Select(w => w.ToString())),
                        Status = CiStatus.Created,
                        Created = now,
                    };
                    var errors = request.Errors.ToList();
                    if (request.Plan != null) errors.AddRange(request.Plan.Errors);
                    if (errors.Count > 0 || request.Plan == null || !request.Plan.Created)
                    {
                        pipeline.Status = CiStatus.Failed;
                        pipeline.Error = errors.Count > 0 ? string.Join("\n", errors.Select(e => e.ToString())) : request.Plan?.Reason ?? "no jobs";
                        pipeline.Finished = now;
                        db.CiPipelines.Add(pipeline);
                        db.SaveChanges();
                        return pipeline;
                    }
                    db.CiPipelines.Add(pipeline);
                    db.SaveChanges();
                    foreach (var planned in request.Plan.Jobs)
                    {
                        db.CiJobs.Add(NewJob(pipeline.Id, planned, now));
                    }
                    db.SaveChanges();
                    Process(db, pipeline.Id);
                    return pipeline;
                }
            }
        }

        private static CiJob NewJob(long pipelineId, CiPlannedJob planned, DateTime now)
        {
            var job = planned.Job;
            var timeout = (int)Math.Min(job.TimeoutSeconds ?? CiSettings.MaximumJobTimeoutSeconds, CiSettings.MaximumJobTimeoutSeconds);
            var definition = new JObject
            {
                ["file"] = job.File,
                ["line"] = job.Line,
                ["before_script"] = new JArray(job.BeforeScript),
                ["script"] = new JArray(job.Script),
                ["after_script"] = new JArray(job.AfterScript),
                ["variables"] = new JArray(planned.Variables.Select(v => new JObject { ["key"] = v.Key, ["value"] = v.Value, ["raw"] = !v.Expand })),
                ["allow_failure_exit_codes"] = new JArray(job.AllowFailureExitCodes),
                // TimeoutSeconds is lowered to the runner's maximum when a runner takes the job; retries start from this.
                ["timeout"] = timeout,
            };
            if (job.Retry != null && job.Retry.Max > 0)
            {
                definition["retry"] = new JObject { ["max"] = job.Retry.Max, ["when"] = new JArray(job.Retry.When), ["exit_codes"] = new JArray(job.Retry.ExitCodes) };
            }
            if (job.Artifacts != null)
            {
                var a = job.Artifacts;
                definition["artifacts"] = new JObject
                {
                    ["name"] = a.Name, ["paths"] = new JArray(a.Paths), ["exclude"] = new JArray(a.Exclude), ["when"] = a.When,
                    ["expire_in"] = a.ExpireIn, ["never"] = a.Never, ["untracked"] = a.Untracked,
                };
            }
            if (planned.Dependencies != null) definition["dependencies"] = new JArray(planned.Dependencies);
            if (job.Cache != null) definition["cache"] = job.Cache;
            if (job.Image != null) definition["image"] = job.Image;
            if (job.Services != null) definition["services"] = job.Services;

            return new CiJob
            {
                PipelineId = pipelineId,
                Name = job.Name.Length > 255 ? job.Name.Substring(0, 255) : job.Name,
                Stage = job.Stage,
                StageIndex = job.StageIndex,
                Status = CiStatus.Created,
                When = planned.When,
                AllowFailure = planned.AllowFailure,
                Tags = JoinTags(job.Tags),
                Needs = planned.Needs == null ? null : JsonConvert.SerializeObject(planned.Needs.Select(n => new { job = n.Job, artifacts = n.Artifacts, optional = n.Optional })),
                Definition = definition.ToString(Formatting.None),
                TimeoutSeconds = timeout,
                Created = now,
            };
        }

        // ---- scheduling -------------------------------------------------------------------

        private sealed class Need
        {
            [JsonProperty("job")] public string Job { get; set; }
            [JsonProperty("artifacts")] public bool Artifacts { get; set; }
            [JsonProperty("optional")] public bool Optional { get; set; }
        }

        public static List<string> NeededJobs(CiJob job)
        {
            return job.Needs == null ? null : JsonConvert.DeserializeObject<List<Need>>(job.Needs).Select(n => n.Job).ToList();
        }

        /// <summary>A job that has failed in a way that counts against later jobs and the pipeline.</summary>
        private static bool FailedHard(CiJob job)
        {
            return (job.Status == CiStatus.Failed && !job.AllowFailure) || job.Status == CiStatus.Canceled;
        }

        /// <summary>
        /// Moves created jobs on (pending, manual or skipped) as far as the finished jobs allow, then
        /// sets the pipeline's status.  Call inside the lock.
        /// </summary>
        private void Process(BonoboGitServerContext db, long pipelineId)
        {
            var pipeline = db.CiPipelines.First(p => p.Id == pipelineId);
            var jobs = db.CiJobs.Where(j => j.PipelineId == pipelineId && !j.Retried).ToList();
            var now = Now();
            bool changed;
            do
            {
                changed = false;
                foreach (var job in jobs.Where(j => j.Status == CiStatus.Created))
                {
                    var needs = NeededJobs(job);
                    List<CiJob> before;
                    if (needs != null)
                    {
                        before = jobs.Where(o => needs.Contains(o.Name)).ToList();
                        // A needed job counts once it has finished; a manual one blocks until someone starts it.
                        if (before.Any(o => !CiStatus.IsFinished(o.Status))) continue;
                    }
                    else
                    {
                        before = jobs.Where(o => o.StageIndex < job.StageIndex).ToList();
                        // Earlier stages must be finished; a manual job that may fail doesn't hold them up.
                        if (before.Any(o => !CiStatus.IsFinished(o.Status) && !(o.Status == CiStatus.Manual && o.AllowFailure))) continue;
                    }
                    var failed = before.Any(FailedHard);
                    string next;
                    switch (job.When)
                    {
                        case "on_failure": next = failed ? CiStatus.Pending : CiStatus.Skipped; break;
                        case "always": next = CiStatus.Pending; break;
                        case "manual": next = failed ? CiStatus.Skipped : CiStatus.Manual; break;
                        default: next = failed ? CiStatus.Skipped : CiStatus.Pending; break;
                    }
                    job.Status = next;
                    if (next == CiStatus.Pending) job.Queued = now;
                    changed = true;
                }
            } while (changed);

            UpdatePipelineStatus(pipeline, jobs, now);
            db.SaveChanges();
        }

        private static void UpdatePipelineStatus(CiPipeline pipeline, List<CiJob> jobs, DateTime now)
        {
            string status;
            if (jobs.Count == 0)
            {
                status = pipeline.Status == CiStatus.Created ? CiStatus.Failed : pipeline.Status;
            }
            else if (jobs.Any(j => j.Status == CiStatus.Running))
            {
                status = CiStatus.Running;
            }
            else if (jobs.Any(j => j.Status == CiStatus.Pending))
            {
                status = pipeline.Started.HasValue ? CiStatus.Running : CiStatus.Pending;
            }
            else if (jobs.Any(j => j.Status == CiStatus.Created) || jobs.Any(j => j.Status == CiStatus.Manual && !j.AllowFailure))
            {
                status = CiStatus.Manual;   // waiting for someone to start a manual job
            }
            else if (jobs.All(j => j.Status == CiStatus.Manual))
            {
                status = CiStatus.Manual;
            }
            else if (jobs.Any(j => j.Status == CiStatus.Canceled))
            {
                status = CiStatus.Canceled;
            }
            else if (jobs.Any(j => j.Status == CiStatus.Failed && !j.AllowFailure))
            {
                status = CiStatus.Failed;
            }
            else
            {
                status = jobs.Any(j => j.Status == CiStatus.Success || j.Status == CiStatus.Failed) ? CiStatus.Success : CiStatus.Skipped;
            }
            if (status == CiStatus.Running && !pipeline.Started.HasValue) pipeline.Started = now;
            if (CiStatus.IsFinished(status))
            {
                if (!pipeline.Finished.HasValue || !CiStatus.IsFinished(pipeline.Status)) pipeline.Finished = now;
            }
            else
            {
                pipeline.Finished = null;
            }
            pipeline.Status = status;
        }

        private void ProcessPipelines(BonoboGitServerContext db, IEnumerable<long> pipelineIds)
        {
            foreach (var id in pipelineIds.Distinct().ToList())
            {
                Process(db, id);
            }
        }

        /// <summary>Whether a runner may take a job of this repository, by scope.</summary>
        private static bool InScope(CiRunner runner, Guid repositoryId, Dictionary<Guid, Guid?> repositoryGroups, Dictionary<Guid, Guid?> groupParents)
        {
            switch (runner.Scope)
            {
                case CiRunnerScope.Instance: return true;
                case CiRunnerScope.Repository: return runner.RepositoryId == repositoryId;
                default:
                    Guid? group;
                    repositoryGroups.TryGetValue(repositoryId, out group);
                    for (var depth = 0; group.HasValue && depth < 100; depth++)
                    {
                        if (group == runner.RepositoryGroupId) return true;
                        Guid? parent;
                        groupParents.TryGetValue(group.Value, out parent);
                        group = parent;
                    }
                    return false;
            }
        }

        public static bool TagsMatch(CiRunner runner, string jobTags)
        {
            var wanted = SplitTags(jobTags);
            if (wanted.Count == 0) return runner.RunUntagged;
            var offered = SplitTags(runner.Tags);
            return wanted.All(offered.Contains);
        }

        /// <summary>Hands the oldest pending job this runner may run to it; null if there is none.</summary>
        public CiAssignment AssignJob(CiRunner runner)
        {
            if (runner.Paused) return null;
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var candidates = db.CiJobs.Where(j => j.Status == CiStatus.Pending).OrderBy(j => j.Id).Take(500)
                        .Select(j => new { Job = j, j.Pipeline.RepositoryId }).ToList();
                    if (candidates.Count == 0) return null;
                    Dictionary<Guid, Guid?> repositoryGroups = null, groupParents = null;
                    if (runner.Scope == CiRunnerScope.Group)
                    {
                        var ids = candidates.Select(c => c.RepositoryId).Distinct().ToList();
                        repositoryGroups = db.Repositories.Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id, r => r.GroupId);
                        groupParents = db.RepositoryGroups.ToDictionary(g => g.Id, g => g.ParentId);
                    }
                    foreach (var candidate in candidates)
                    {
                        var job = candidate.Job;
                        if (!InScope(runner, candidate.RepositoryId, repositoryGroups, groupParents) || !TagsMatch(runner, job.Tags)) continue;
                        var token = CiTokens.NewJobToken();
                        var now = Now();
                        var timeout = runner.MaximumTimeout.HasValue ? Math.Min(job.TimeoutSeconds, runner.MaximumTimeout.Value) : job.TimeoutSeconds;
                        var taken = db.Database.ExecuteSqlCommand(
                            "UPDATE CiJob SET Status = 'running', Runner_Id = {0}, TokenHash = {1}, Started = {2}, ContactedAt = {2}, TimeoutSeconds = {3} WHERE Id = {4} AND Status = 'pending'",
                            runner.Id, CiTokens.Hash(token), now, timeout, job.Id);
                        if (taken != 1) continue;
                        // Job numbers are never reused, so a log already there is from an earlier database.
                        CiFiles.DeleteJobFiles(new[] { job.Id });
                        db.Entry(job).Reload();
                        Process(db, job.PipelineId);
                        var pipeline = db.CiPipelines.First(p => p.Id == job.PipelineId);
                        Log.Information("CI: job {JobId} ({JobName}) of pipeline {PipelineId} given to runner {RunnerId}", job.Id, job.Name, job.PipelineId, runner.Id);
                        return new CiAssignment { Job = job, Pipeline = pipeline, Token = token };
                    }
                    return null;
                }
            }
        }

        /// <summary>The status to send the runner in the Job-Status header.</summary>
        public static string StatusForRunner(CiJob job)
        {
            return job.Status == CiStatus.Running && job.CancelRequested ? "canceling" : job.Status;
        }

        /// <summary>The runner's PUT jobs/:id.  Returns the job as it now is.</summary>
        public CiJob UpdateJob(long jobId, string state, int? exitCode, string failureReason)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var job = db.CiJobs.First(j => j.Id == jobId);
                    if (job.Status != CiStatus.Running) return job;
                    var now = Now();
                    job.ContactedAt = now;
                    if (state == CiStatus.Success || state == CiStatus.Failed)
                    {
                        Finish(db, job, state, exitCode, state == CiStatus.Failed ? failureReason ?? "unknown_failure" : null, now);
                        db.SaveChanges();
                        Process(db, job.PipelineId);
                    }
                    else
                    {
                        db.SaveChanges();
                    }
                    return job;
                }
            }
        }

        private void Finish(BonoboGitServerContext db, CiJob job, string state, int? exitCode, string failureReason, DateTime now)
        {
            job.ExitCode = exitCode;
            job.FailureReason = failureReason;
            job.Finished = now;
            job.TokenHash = null;
            if (job.CancelRequested)
            {
                job.Status = CiStatus.Canceled;
                return;
            }
            job.Status = state;
            if (state != CiStatus.Failed) return;
            var definition = JObject.Parse(job.Definition);
            var allowed = definition["allow_failure_exit_codes"]?.Values<int>().ToList() ?? new List<int>();
            if (exitCode.HasValue && allowed.Contains(exitCode.Value))
            {
                job.AllowFailure = true;
            }
            var retry = definition["retry"] as JObject;
            if (retry != null && ShouldRetry(db, job, retry))
            {
                db.CiJobs.Add(RetryOf(job, null, null, now));
                job.Retried = true;
            }
        }

        private static bool ShouldRetry(BonoboGitServerContext db, CiJob job, JObject retry)
        {
            var max = (int?)retry["max"] ?? 0;
            var attempts = 1;
            var previous = job.RetryOfId;
            while (previous.HasValue && attempts <= max)
            {
                attempts++;
                var id = previous.Value;
                previous = db.CiJobs.Where(j => j.Id == id).Select(j => j.RetryOfId).FirstOrDefault();
            }
            if (attempts > max) return false;
            var when = retry["when"]?.Values<string>().ToList() ?? new List<string>();
            var codes = retry["exit_codes"]?.Values<int>().ToList() ?? new List<int>();
            var reasonMatches = when.Count == 0 || when.Contains("always") || when.Contains(job.FailureReason);
            var codeMatches = codes.Count == 0 || (job.ExitCode.HasValue && codes.Contains(job.ExitCode.Value));
            return reasonMatches && codeMatches;
        }

        /// <summary>The job's timeout before any runner lowered it, within the instance's longest job.</summary>
        private static int JobTimeout(CiJob job)
        {
            int? own = null;
            try
            {
                own = (int?)JObject.Parse(job.Definition)["timeout"];
            }
            catch (JsonException)
            {
            }
            return Math.Min(own ?? job.TimeoutSeconds, CiSettings.MaximumJobTimeoutSeconds);
        }

        private static CiJob RetryOf(CiJob job, Guid? userId, string userName, DateTime now)
        {
            return new CiJob
            {
                PipelineId = job.PipelineId,
                Name = job.Name,
                Stage = job.Stage,
                StageIndex = job.StageIndex,
                Status = CiStatus.Pending,
                When = job.When,
                AllowFailure = job.AllowFailure && JObject.Parse(job.Definition)["allow_failure_exit_codes"]?.Any() != true ? job.AllowFailure : false,
                Tags = job.Tags,
                Needs = job.Needs,
                Definition = job.Definition,
                TimeoutSeconds = JobTimeout(job),
                RetryOfId = job.Id,
                UserId = userId,
                UserName = userName,
                Created = now,
                Queued = now,
            };
        }

        /// <summary>Notes that the runner is still working on the job (log updates).</summary>
        public void Touch(long jobId, long traceLength)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var job = db.CiJobs.FirstOrDefault(j => j.Id == jobId);
                    if (job == null) return;
                    job.ContactedAt = Now();
                    job.TraceLength = traceLength;
                    db.SaveChanges();
                }
            }
        }

        // ---- people's actions ---------------------------------------------------------------

        /// <summary>Cancels every job of the pipeline that hasn't finished.</summary>
        public void CancelPipeline(long pipelineId)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    foreach (var job in db.CiJobs.Where(j => j.PipelineId == pipelineId && !j.Retried).ToList())
                    {
                        Cancel(job);
                    }
                    db.SaveChanges();
                    Process(db, pipelineId);
                }
            }
        }

        public bool CancelJob(long jobId)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var job = db.CiJobs.FirstOrDefault(j => j.Id == jobId);
                    if (job == null || CiStatus.IsFinished(job.Status)) return false;
                    Cancel(job);
                    db.SaveChanges();
                    Process(db, job.PipelineId);
                    return true;
                }
            }
        }

        private void Cancel(CiJob job)
        {
            if (job.Status == CiStatus.Running)
            {
                job.CancelRequested = true;   // the runner hears "canceling" in its next answer and stops
            }
            else if (!CiStatus.IsFinished(job.Status))
            {
                job.Status = CiStatus.Canceled;
                job.Finished = Now();
            }
        }

        /// <summary>Runs a finished job again as a new job; later jobs that were skipped because of it get another chance.</summary>
        public CiJob RetryJob(long jobId, Guid? userId, string userName)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var job = db.CiJobs.FirstOrDefault(j => j.Id == jobId);
                    if (job == null || job.Retried || !CiStatus.IsFinished(job.Status) || job.Status == CiStatus.Skipped) return null;
                    var now = Now();
                    var copy = RetryOf(job, userId, userName, now);
                    job.Retried = true;
                    db.CiJobs.Add(copy);
                    foreach (var later in db.CiJobs.Where(j => j.PipelineId == job.PipelineId && !j.Retried && j.Status == CiStatus.Skipped).ToList())
                    {
                        later.Status = CiStatus.Created;
                    }
                    db.SaveChanges();
                    Process(db, job.PipelineId);
                    return copy;
                }
            }
        }

        /// <summary>Starts a manual job.</summary>
        public bool PlayJob(long jobId, Guid? userId, string userName)
        {
            lock (Sync)
            {
                using (var db = CreateContext())
                {
                    var job = db.CiJobs.FirstOrDefault(j => j.Id == jobId);
                    if (job == null || job.Status != CiStatus.Manual) return false;
                    job.Status = CiStatus.Pending;
                    job.Queued = Now();
                    job.UserId = userId;
                    job.UserName = userName;
                    db.SaveChanges();
                    Process(db, job.PipelineId);
                    return true;
                }
            }
        }

        // ---- housekeeping ---------------------------------------------------------------------

        /// <summary>
        /// Fails jobs that ran too long, that the runner stopped reporting on, and pending jobs no runner
        /// took in time.  Runs when runners ask for work (at most every 30 seconds), so nothing depends on
        /// a background thread, which IIS would stop with an idle application.
        /// </summary>
        public void Maintain(bool force = false)
        {
            var now = Now();
            lock (Sync)
            {
                if (!force && now - _lastMaintenance < TimeSpan.FromSeconds(30)) return;
                _lastMaintenance = now;
                if (force || now - _lastArtifactExpiry > TimeSpan.FromHours(1))
                {
                    _lastArtifactExpiry = now;
                    try
                    {
                        ExpireArtifacts();
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "CI: deleting expired artifacts failed");
                    }
                }
                using (var db = CreateContext())
                {
                    var stuckBefore = now - CiSettings.StuckAfter;
                    var touched = new List<long>();
                    foreach (var job in db.CiJobs.Where(j => j.Status == CiStatus.Running).ToList())
                    {
                        string reason = null;
                        if (job.ContactedAt.HasValue && job.ContactedAt.Value < stuckBefore)
                        {
                            reason = "stuck_or_timeout_failure";
                        }
                        else if (job.Started.HasValue && job.Started.Value.AddSeconds(job.TimeoutSeconds) + TimeSpan.FromMinutes(5) < now)
                        {
                            reason = "job_execution_timeout";
                        }
                        if (reason == null) continue;
                        Log.Warning("CI: job {JobId} failed by Bonobo: {Reason}", job.Id, reason);
                        Finish(db, job, CiStatus.Failed, null, reason, now);
                        touched.Add(job.PipelineId);
                    }
                    var pendingBefore = now - CiSettings.PendingAtMost;
                    foreach (var job in db.CiJobs.Where(j => j.Status == CiStatus.Pending && j.Queued < pendingBefore).ToList())
                    {
                        Log.Warning("CI: job {JobId} failed by Bonobo: no runner took it", job.Id);
                        job.Status = CiStatus.Failed;
                        job.FailureReason = "stuck_or_timeout_failure";
                        job.Finished = now;
                        touched.Add(job.PipelineId);
                    }
                    if (touched.Count == 0) return;
                    db.SaveChanges();
                    ProcessPipelines(db, touched);
                }
            }
        }
    }
}
