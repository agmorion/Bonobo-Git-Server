using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>
    /// Pipelines, jobs and instance runners (docs/design/runners.md, "Job logs and pages").  Seeing needs Pull on the
    /// repository (anonymous visitors too, for public repositories); starting, cancelling and retrying
    /// needs Push; runners are for system administrators.  Phase 4 adds repository and group runner
    /// pages, status icons on the repository pages and a live, coloured log.
    /// </summary>
    public partial class CiController
    {
        [Dependency]
        public CiService Ci { get; set; }

        private ActionResult NotVisible()
        {
            // Signed-out visitors are asked to sign in; others get the same answer as for something that doesn't exist.
            return User.Id() == Guid.Empty ? (ActionResult)new HttpUnauthorizedResult() : HttpNotFound();
        }

        private RepositoryModel Visible(Guid repositoryId)
        {
            var repository = RepositoryRepository.FindRepository(repositoryId);
            return repository != null && PermissionService.HasPermission(User.Id(), repository.Id, RepositoryAccessLevel.Pull) ? repository : null;
        }

        private bool MayAct(RepositoryModel repository)
        {
            return User.Id() != Guid.Empty && PermissionService.HasPermission(User.Id(), repository.Id, RepositoryAccessLevel.Push);
        }

        // ---- pipelines ----

        // Ci/Pipelines[?repository=group/name], or Ci/Pipelines/<repository id> (the repository's Pipelines tab)
        public ActionResult Pipelines(string repository = null, Guid? id = null)
        {
            var model = new CiPipelinesModel { Repository = repository };
            var permitted = PermissionService.GetAllPermittedRepositories(User.Id(), RepositoryAccessLevel.Pull).ToList();
            if (!string.IsNullOrEmpty(repository) || id.HasValue)
            {
                var one = id.HasValue ? RepositoryRepository.FindRepository(id.Value) : RepositoryRepository.GetRepository(repository.Trim('/'));
                if (one == null || permitted.All(r => r.Id != one.Id)) return NotVisible();
                permitted = new List<RepositoryModel> { one };
                model.Repository = PathResolver.GetFullPath(one);
                model.RepositoryId = one.Id;
                model.MayManageRunners = MayManageRepositoryRunners(one.Id);
            }
            var paths = permitted.ToDictionary(r => r.Id, r => PathResolver.GetFullPath(r));
            model.Pipelines = Ci.Pipelines(paths.Keys.ToList(), 100)
                .Select(p => new CiPipelineRow { Pipeline = p, RepositoryPath = paths[p.RepositoryId] }).ToList();
            return View(model);
        }

        // Ci/Pipeline/5
        public ActionResult Pipeline(long id)
        {
            var pipeline = Ci.Pipeline(id);
            var repository = pipeline == null ? null : Visible(pipeline.RepositoryId);
            if (repository == null) return NotVisible();
            return View(new CiPipelineModel
            {
                Pipeline = pipeline,
                RepositoryPath = PathResolver.GetFullPath(repository),
                Jobs = Ci.Jobs(id),
                MayAct = MayAct(repository),
            });
        }

        // Ci/Job/7[?raw=true]
        public ActionResult Job(long id, bool raw = false)
        {
            var job = Ci.Job(id);
            var pipeline = job == null ? null : Ci.Pipeline(job.PipelineId);
            var repository = pipeline == null ? null : Visible(pipeline.RepositoryId);
            if (repository == null) return NotVisible();
            if (raw)
            {
                Response.Headers["X-Content-Type-Options"] = "nosniff";   // job output must never be read as HTML
                Response.ContentType = "text/plain";
                Response.ContentEncoding = System.Text.Encoding.UTF8;
                Response.BufferOutput = false;
                using (var stream = CiFiles.OpenLog(id))
                {
                    // The writer gathers lines into 64 KB pieces: unbuffered, every Write would go to IIS on its own.
                    using (var output = new System.IO.StreamWriter(Response.OutputStream, new System.Text.UTF8Encoding(false), 65536, true))
                    {
                        if (stream != null) CiLog.WriteText(stream, output);
                    }
                }
                return new EmptyResult();
            }
            long logLength;
            var log = CiFiles.ReadLogTail(id, CiLog.TailBytes, out logLength);
            bool shortened;
            return View(new CiJobModel
            {
                Job = job,
                Pipeline = pipeline,
                RepositoryPath = PathResolver.GetFullPath(repository),
                Runner = job.RunnerId.HasValue ? Ci.Runner(job.RunnerId.Value) : null,
                LogHtml = CiLog.ToHtml(log, out shortened),
                LogShortened = shortened,
                LogLength = logLength,
                Artifacts = JobArtifacts(job),
                MayAct = MayAct(repository),
                Attempts = Ci.Jobs(job.PipelineId).Where(j => j.Name == job.Name).OrderBy(j => j.Id).ToList(),
            });
        }

        // Ci/JobLog/7?length=1234&status=running: what the job page asks every few seconds while the job runs.
        // The log comes back only when it has grown; a changed status makes the page reload itself.
        public ActionResult JobLog(long id, long length = -1, string status = null)
        {
            var job = Ci.Job(id);
            var pipeline = job == null ? null : Ci.Pipeline(job.PipelineId);
            var repository = pipeline == null ? null : Visible(pipeline.RepositoryId);
            if (repository == null) return NotVisible();
            Response.Cache.SetCacheability(System.Web.HttpCacheability.NoCache);
            // Only the file's length until the log has grown, then only its end.
            var current = CiFiles.LogLength(id);
            string html = null;
            var shortened = false;
            if (current != length)
            {
                var log = CiFiles.ReadLogTail(id, CiLog.TailBytes, out current);
                html = CiLog.ToHtml(log, out shortened);
            }
            // Json.NET, not Json(): MVC's JavaScriptSerializer refuses answers over 2 MB, and the HTML of a 1 MB log is more.
            return Content(Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                status = job.Status,
                canceling = job.CancelRequested && !CiStatus.IsFinished(job.Status),
                length = current,
                html,
                shortened,
            }), "application/json");
        }

        private ActionResult Act(long pipelineId, Action action, string returnTo)
        {
            var pipeline = Ci.Pipeline(pipelineId);
            var repository = pipeline == null ? null : Visible(pipeline.RepositoryId);
            if (repository == null) return NotVisible();
            if (!MayAct(repository)) return new HttpStatusCodeResult(HttpStatusCode.Forbidden);
            action();
            return Redirect(returnTo);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CancelPipeline(long id)
        {
            return Act(id, () => Ci.CancelPipeline(id), Url.Action("Pipeline", new { id }));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult CancelJob(long id)
        {
            var job = Ci.Job(id);
            if (job == null) return HttpNotFound();
            return Act(job.PipelineId, () => Ci.CancelJob(id), Url.Action("Job", new { id }));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult RetryJob(long id)
        {
            var job = Ci.Job(id);
            if (job == null) return HttpNotFound();
            CiJob retry = null;
            var result = Act(job.PipelineId, () => retry = Ci.RetryJob(id, User.Id() == Guid.Empty ? (Guid?)null : User.Id(), User.Username()), Url.Action("Job", new { id }));
            return retry != null ? Redirect(Url.Action("Job", new { id = retry.Id })) : result;
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult PlayJob(long id)
        {
            var job = Ci.Job(id);
            if (job == null) return HttpNotFound();
            return Act(job.PipelineId, () => Ci.PlayJob(id, User.Id(), User.Username()), Url.Action("Job", new { id }));
        }

        // ---- runners ----
        // Instance runners: system administrators (Ci/Runners, which lists every runner with what it belongs to).
        // Group runners: the group's Owners (Ci/Runners?groupId=...); they take jobs of its subgroups too.
        // Repository runners: the repository's administrators (Ci/Runners?repositoryId=...).

        // Not registered in Active Directory mode, which has no groups.
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        /// <summary>The ids of a group and the groups above it; empty without a group (or without groups at all).</summary>
        private List<Guid> GroupChain(Guid? groupId)
        {
            return groupId.HasValue && GroupRepository != null ? GroupRepository.GetAncestry(groupId.Value).Select(g => g.Id).ToList() : new List<Guid>();
        }

        private string ServerUrl
        {
            get { return Request.Url.GetLeftPart(UriPartial.Authority) + Request.ApplicationPath.TrimEnd('/'); }
        }

        private bool IsAdministrator
        {
            get { return User.IsInRole(Definitions.Roles.Administrator); }
        }

        private bool MayManageRepositoryRunners(Guid repositoryId)
        {
            return User.Id() != Guid.Empty && PermissionService.HasPermission(User.Id(), repositoryId, RepositoryAccessLevel.Administer);
        }

        private bool MayManageGroupRunners(Guid groupId)
        {
            return User.Id() != Guid.Empty && PermissionService.HasGroupPermission(User.Id(), groupId, GroupRole.Owner);
        }

        private bool MayManage(CiRunner runner)
        {
            switch (runner.Scope)
            {
                case CiRunnerScope.Repository: return runner.RepositoryId.HasValue && MayManageRepositoryRunners(runner.RepositoryId.Value);
                case CiRunnerScope.Group: return runner.RepositoryGroupId.HasValue && MayManageGroupRunners(runner.RepositoryGroupId.Value);
                default: return IsAdministrator;
            }
        }

        /// <summary>The runners page of an instance, group or repository, or null if the user may not manage it.</summary>
        private CiRunnersModel RunnersPage(Guid? repositoryId, Guid? groupId)
        {
            var all = Ci.Runners();
            var model = new CiRunnersModel { ServerUrl = ServerUrl, RepositoryId = repositoryId, GroupId = groupId };
            if (repositoryId.HasValue)
            {
                var repository = RepositoryRepository.FindRepository(repositoryId.Value);
                if (repository == null || !MayManageRepositoryRunners(repository.Id)) return null;
                var groups = GroupChain(repository.GroupId);
                model.Scope = CiRunnerScope.Repository;
                model.Name = PathResolver.GetFullPath(repository);
                model.Runners = all.Where(r => r.Scope == CiRunnerScope.Repository && r.RepositoryId == repository.Id).ToList();
                model.Inherited = all.Where(r => r.Scope == CiRunnerScope.Instance
                    || (r.Scope == CiRunnerScope.Group && r.RepositoryGroupId.HasValue && groups.Contains(r.RepositoryGroupId.Value))).ToList();
            }
            else if (groupId.HasValue)
            {
                var group = GroupRepository?.GetGroup(groupId.Value);
                if (group == null || !MayManageGroupRunners(group.Id)) return null;
                var parents = GroupRepository.GetAncestry(group.Id).Select(g => g.Id).Where(id => id != group.Id).ToList();
                model.Scope = CiRunnerScope.Group;
                model.Name = GroupRepository.GetFullPath(group.Id);
                model.Runners = all.Where(r => r.Scope == CiRunnerScope.Group && r.RepositoryGroupId == group.Id).ToList();
                model.Inherited = all.Where(r => r.Scope == CiRunnerScope.Instance
                    || (r.Scope == CiRunnerScope.Group && r.RepositoryGroupId.HasValue && parents.Contains(r.RepositoryGroupId.Value))).ToList();
            }
            else
            {
                if (!IsAdministrator) return null;
                model.Scope = CiRunnerScope.Instance;
                model.Runners = all;
                model.Inherited = new List<CiRunner>();
            }
            model.Registration = Ci.RegistrationToken(model.Scope, groupId, repositoryId);
            foreach (var runner in model.Runners.Concat(model.Inherited))
            {
                model.BelongsTo[runner.Id] = BelongsTo(runner);
                model.MayManage[runner.Id] = model.Runners.Contains(runner) && MayManage(runner);
            }
            return model;
        }

        private string BelongsTo(CiRunner runner)
        {
            if (runner.Scope == CiRunnerScope.Repository && runner.RepositoryId.HasValue)
            {
                var repository = RepositoryRepository.FindRepository(runner.RepositoryId.Value);
                return string.Format(Resources.Ci_Runners_ScopeRepository, repository == null ? "?" : PathResolver.GetFullPath(repository));
            }
            if (runner.Scope == CiRunnerScope.Group && runner.RepositoryGroupId.HasValue)
            {
                return string.Format(Resources.Ci_Runners_ScopeGroup, GroupRepository?.GetFullPath(runner.RepositoryGroupId.Value) ?? "?");
            }
            return Resources.Ci_Runners_ScopeInstance;
        }

        private ActionResult NotAllowed()
        {
            return RedirectToAction("Unauthorized", "Home");
        }

        // Ci/Runners, Ci/Runners?repositoryId=..., Ci/Runners?groupId=...
        [WebAuthorize]
        public ActionResult Runners(Guid? repositoryId = null, Guid? groupId = null)
        {
            var model = RunnersPage(repositoryId, groupId);
            return model == null ? NotAllowed() : View(model);
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult CreateRunner(string description, string tags, bool runUntagged = false, int? maximumTimeoutMinutes = null,
            Guid? repositoryId = null, Guid? groupId = null)
        {
            var page = RunnersPage(repositoryId, groupId);
            if (page == null) return NotAllowed();
            var error = CiService.RunnerError(new[] { tags }, runUntagged);
            if (error != null)
            {
                page.Form = new CiRunnerForm { Description = description, Tags = tags, RunUntagged = runUntagged, MaximumTimeoutMinutes = maximumTimeoutMinutes, Error = error };
                return View("Runners", page);
            }
            var scope = repositoryId.HasValue ? CiRunnerScope.Repository : groupId.HasValue ? CiRunnerScope.Group : CiRunnerScope.Instance;
            var created = Ci.CreateRunner(scope, groupId, repositoryId, description, new[] { tags }, runUntagged,
                Seconds(maximumTimeoutMinutes), User.Id());
            var model = RunnersPage(repositoryId, groupId);
            model.Created = created;
            return View("Runners", model);
        }

        private static int? Seconds(int? minutes)
        {
            return minutes.HasValue && minutes > 0 ? (int)Math.Min(minutes.Value * 60L, int.MaxValue) : (int?)null;
        }

        // A runner that registered itself can have a time that isn't whole minutes.
        private static int? Minutes(int? seconds)
        {
            return seconds.HasValue ? (int)((seconds.Value + 59L) / 60) : (int?)null;
        }

        // Ci/EditRunner/5; repositoryId or groupId say which runners page to go back to.
        [WebAuthorize]
        public ActionResult EditRunner(long id, Guid? repositoryId = null, Guid? groupId = null)
        {
            var runner = Ci.Runner(id);
            if (runner == null) return HttpNotFound();
            if (!MayManage(runner)) return NotAllowed();
            return View(new CiEditRunnerModel
            {
                Id = id,
                BelongsTo = BelongsTo(runner),
                RepositoryId = repositoryId,
                GroupId = groupId,
                Form = new CiRunnerForm
                {
                    Description = runner.Description,
                    Tags = string.Join(", ", CiService.SplitTags(runner.Tags)),
                    RunUntagged = runner.RunUntagged,
                    MaximumTimeoutMinutes = Minutes(runner.MaximumTimeout),
                },
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult EditRunner(long id, string description, string tags, bool runUntagged = false, int? maximumTimeoutMinutes = null,
            Guid? repositoryId = null, Guid? groupId = null)
        {
            var runner = Ci.Runner(id);
            if (runner == null) return HttpNotFound();
            if (!MayManage(runner)) return NotAllowed();
            var error = CiService.RunnerError(new[] { tags }, runUntagged);
            if (error != null)
            {
                return View(new CiEditRunnerModel
                {
                    Id = id,
                    BelongsTo = BelongsTo(runner),
                    RepositoryId = repositoryId,
                    GroupId = groupId,
                    Form = new CiRunnerForm { Description = description, Tags = tags, RunUntagged = runUntagged, MaximumTimeoutMinutes = maximumTimeoutMinutes, Error = error },
                });
            }
            // The form shows whole minutes: left as it was, the time keeps its seconds.
            var timeout = maximumTimeoutMinutes == Minutes(runner.MaximumTimeout) ? runner.MaximumTimeout : Seconds(maximumTimeoutMinutes);
            if (!Ci.UpdateRunner(id, description, new[] { tags }, runUntagged, timeout)) return HttpNotFound();
            Log.Information("CI: {User} changed runner {RunnerId}: tags '{Tags}', untagged jobs {RunUntagged}, maximum job time {Timeout} s",
                User.Username(), id, CiService.JoinTags(new[] { tags }), runUntagged, timeout);
            TempData["CiRunnerSaved"] = id;
            return RedirectToAction("Runners", new { repositoryId, groupId });
        }

        /// <summary>Makes (or replaces) the page's runner registration token and shows it once.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult ResetRegistrationToken(Guid? repositoryId = null, Guid? groupId = null)
        {
            var page = RunnersPage(repositoryId, groupId);
            if (page == null) return NotAllowed();
            var created = Ci.ResetRegistrationToken(page.Scope, groupId, repositoryId, User.Id());
            var model = RunnersPage(repositoryId, groupId);
            model.NewRegistration = created;
            return View("Runners", model);
        }

        /// <summary>Removes the page's runner registration token; runners registered with it stay.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult RemoveRegistrationToken(Guid? repositoryId = null, Guid? groupId = null)
        {
            var page = RunnersPage(repositoryId, groupId);
            if (page == null) return NotAllowed();
            Ci.RemoveRegistrationToken(page.Scope, groupId, repositoryId);
            return Redirect(Url.Action("Runners", new { repositoryId, groupId }) + "#registration");
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult DeleteRunner(long id, Guid? repositoryId = null, Guid? groupId = null)
        {
            var runner = Ci.Runner(id);
            if (runner == null) return HttpNotFound();
            if (!MayManage(runner)) return NotAllowed();
            Ci.DeleteRunner(id);
            return RedirectToAction("Runners", new { repositoryId, groupId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult PauseRunner(long id, bool paused, Guid? repositoryId = null, Guid? groupId = null)
        {
            var runner = Ci.Runner(id);
            if (runner == null) return HttpNotFound();
            if (!MayManage(runner)) return NotAllowed();
            Ci.SetPaused(id, paused);
            return RedirectToAction("Runners", new { repositoryId, groupId });
        }
    }

    public class CiPipelineRow
    {
        public CiPipeline Pipeline { get; set; }
        public string RepositoryPath { get; set; }
    }

    public class CiPipelinesModel
    {
        public string Repository { get; set; }
        public Guid? RepositoryId { get; set; }
        /// <summary>Whether to offer the repository's runners page.</summary>
        public bool MayManageRunners { get; set; }
        public List<CiPipelineRow> Pipelines { get; set; }
    }

    public class CiPipelineModel
    {
        public CiPipeline Pipeline { get; set; }
        public string RepositoryPath { get; set; }
        /// <summary>All jobs, retried ones included.</summary>
        public List<CiJob> Jobs { get; set; }
        public bool MayAct { get; set; }
    }

    public class CiJobModel
    {
        public CiJob Job { get; set; }
        public CiPipeline Pipeline { get; set; }
        public string RepositoryPath { get; set; }
        public CiRunner Runner { get; set; }
        /// <summary>The log as HTML (CiLog.ToHtml), and whether only its end is shown.</summary>
        public string LogHtml { get; set; }
        public bool LogShortened { get; set; }
        public long LogLength { get; set; }
        /// <summary>The job's artifacts, or null.</summary>
        public CiJobArtifacts Artifacts { get; set; }
        public bool MayAct { get; set; }
        /// <summary>Every attempt of this job (retries), oldest first.</summary>
        public List<CiJob> Attempts { get; set; }
    }

    /// <summary>One table of runners on a runners page (Views/Ci/_RunnerTable).</summary>
    public class CiRunnerTableModel
    {
        public CiRunnersModel Page { get; set; }
        public List<CiRunner> Runners { get; set; }
        /// <summary>Show what each runner belongs to.</summary>
        public bool ShowScope { get; set; }
        /// <summary>Offer edit, pause and delete (where the user may).</summary>
        public bool Actions { get; set; }
    }

    /// <summary>The settings of a new or existing runner as entered (Views/Ci/_RunnerFields).</summary>
    public class CiRunnerForm
    {
        public string Description { get; set; }
        public string Tags { get; set; }
        public bool RunUntagged { get; set; } = true;
        public int? MaximumTimeoutMinutes { get; set; }
        /// <summary>Why the settings weren't accepted, or null.</summary>
        public string Error { get; set; }
    }

    public class CiEditRunnerModel
    {
        public long Id { get; set; }
        public string BelongsTo { get; set; }
        /// <summary>The runners page to go back to (neither: the instance's).</summary>
        public Guid? RepositoryId { get; set; }
        public Guid? GroupId { get; set; }
        public CiRunnerForm Form { get; set; }
    }

    public class CiRunnersModel
    {
        /// <summary>The new runner form.</summary>
        public CiRunnerForm Form { get; set; } = new CiRunnerForm();
        /// <summary>Whose page this is: the instance, a group or a repository.</summary>
        public CiRunnerScope Scope { get; set; }
        public Guid? RepositoryId { get; set; }
        public Guid? GroupId { get; set; }
        /// <summary>The group's or repository's full path (not set for the instance).</summary>
        public string Name { get; set; }
        /// <summary>The runners managed here (on the instance page: every runner).</summary>
        public List<CiRunner> Runners { get; set; }
        /// <summary>Runners that also take jobs here but are managed elsewhere (instance and parent group runners).</summary>
        public List<CiRunner> Inherited { get; set; }
        /// <summary>By runner id: "Instance", "Group tools", "Repository tools/app".</summary>
        public Dictionary<long, string> BelongsTo { get; } = new Dictionary<long, string>();
        /// <summary>By runner id: whether this user may edit, pause and delete it here.</summary>
        public Dictionary<long, bool> MayManage { get; } = new Dictionary<long, bool>();
        public string ServerUrl { get; set; }
        /// <summary>Set right after a runner was created: its token is shown this once.</summary>
        public CiNewRunner Created { get; set; }
        /// <summary>The page's runner registration token (without its secret), or null.</summary>
        public CiRegistrationToken Registration { get; set; }
        /// <summary>Set right after a registration token was made: its secret is shown this once.</summary>
        public CiNewRegistrationToken NewRegistration { get; set; }
    }
}

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>Small formatting helpers for the CI pages.</summary>
    public static class CiFormat
    {
        public static string Title(string message)
        {
            var title = (message ?? "").Split('\n')[0].Trim();
            return title.Length > 80 ? title.Substring(0, 77) + "..." : title;
        }

        /// <summary>CI times are UTC.</summary>
        public static string Time(DateTime? time)
        {
            return time.HasValue ? time.Value.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "";
        }

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }

        public static string Duration(DateTime? started, DateTime? finished)
        {
            if (!started.HasValue) return "";
            var span = (finished ?? Bonobo.Git.Server.Data.CiClock.UtcNow) - started.Value;
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            return span.TotalHours >= 1
                ? string.Format("{0}h {1:00}m", (int)span.TotalHours, span.Minutes)
                : string.Format("{0}m {1:00}s", (int)span.TotalMinutes, span.Seconds);
        }
    }
}
