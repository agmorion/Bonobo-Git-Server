using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Web;
using System.Text;
using System.Web.Mvc;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>
    /// The HTTP interface gitlab-runner calls (under /api/v4): docs/design/runners.md, "The runner interface".
    /// Runners authenticate with their token (created on the Runners page), jobs with their job token.
    /// </summary>
    public class RunnerApiController : Controller
    {
        [Dependency]
        public CiService Ci { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }
        // Not registered in Active Directory mode, which has no groups.
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        private JObject _body;

        private JObject Body
        {
            get
            {
                if (_body == null)
                {
                    try
                    {
                        Request.InputStream.Position = 0;
                        var text = new StreamReader(Request.InputStream, Encoding.UTF8).ReadToEnd();
                        _body = string.IsNullOrWhiteSpace(text) ? new JObject() : JObject.Parse(text);
                    }
                    catch (JsonException)
                    {
                        _body = new JObject();
                    }
                }
                return _body;
            }
        }

        private CiRunner Runner()
        {
            return Ci.FindRunner(Request.Headers["RUNNER-TOKEN"] ?? (string)Body["token"]);
        }

        private static ActionResult Status(HttpStatusCode status)
        {
            return new HttpStatusCodeResult(status);
        }

        private string BaseUrl
        {
            get { return Request.Url.GetLeftPart(UriPartial.Authority) + Request.ApplicationPath.TrimEnd('/'); }
        }

        // POST runners/verify
        [HttpPost]
        public ActionResult Verify()
        {
            var runner = Runner();
            if (runner == null)
            {
                Log.Warning("Runner API: verify with an unknown token from {Address}", Request.UserHostAddress);
                return Status(HttpStatusCode.Forbidden);
            }
            Ci.RecordContact(runner.Id, new CiRunnerInfo { IpAddress = Request.UserHostAddress, SystemId = (string)Body["system_id"] });
            return new JsonContentResult(HttpStatusCode.OK, new { id = runner.Id, token = (string)Body["token"] ?? Request.Headers["RUNNER-TOKEN"], token_expires_at = (DateTime?)null });
        }

        // DELETE runners/managers: gitlab-runner unregister.  The runner was created on a page and stays there.
        [HttpDelete]
        public ActionResult UnregisterManager()
        {
            var runner = Runner();
            if (runner == null) return Status(HttpStatusCode.Forbidden);
            Ci.ForgetManager(runner.Id);
            return Status(HttpStatusCode.NoContent);
        }

        // POST runners: a runner registers itself with a registration token (gitlab-runner register
        // --registration-token, the older way; docs/design/access-tokens.md).  The runner is created at
        // the token's level, as if on that level's Runners page.
        [HttpPost]
        public ActionResult Register()
        {
            var registration = Ci.FindRegistrationToken((string)Body["token"]);
            if (registration == null)
            {
                Log.Warning("Runner API: registration with an unknown token from {Address}", Request.UserHostAddress);
                return Status(HttpStatusCode.Forbidden);
            }
            var info = Body["info"] as JObject;
            var created = Ci.RegisterRunner(registration, new CiRegistrationRequest
            {
                Description = (string)Body["description"],
                Tags = TagList(Body["tag_list"]),
                RunUntagged = Flag(Body["run_untagged"]),
                Paused = Flag(Body["paused"]) == true || Flag(Body["active"]) == false,
                MaximumTimeout = Number(Body["maximum_timeout"]),
                Info = new CiRunnerInfo
                {
                    Version = (string)info?["version"],
                    Platform = (string)info?["platform"],
                    Architecture = (string)info?["architecture"],
                    Executor = (string)info?["executor"],
                    Shell = (string)info?["shell"],
                    IpAddress = Request.UserHostAddress,
                },
            });
            return new JsonContentResult(HttpStatusCode.Created, new { id = created.Runner.Id, token = created.Token, token_expires_at = (DateTime?)null });
        }

        /// <summary>tag_list as a comma-separated string (gitlab-runner) or an array.</summary>
        private static IEnumerable<string> TagList(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return Enumerable.Empty<string>();
            if (value.Type == JTokenType.Array) return value.Select(t => (string)t);
            return new[] { (string)value };
        }

        private static bool? Flag(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type == JTokenType.Boolean) return (bool)value;
            bool parsed;
            return bool.TryParse((string)value, out parsed) ? parsed : (bool?)null;
        }

        private static int? Number(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type == JTokenType.Integer) return (int)value;
            int parsed;
            return int.TryParse((string)value, out parsed) ? parsed : (int?)null;
        }

        // DELETE runners: the older way to unregister, which removes the runner.
        [HttpDelete]
        public ActionResult Unregister()
        {
            var runner = Runner();
            if (runner == null) return Status(HttpStatusCode.Forbidden);
            Ci.DeleteRunner(runner.Id);
            return Status(HttpStatusCode.NoContent);
        }

        // POST jobs/request
        [HttpPost]
        public ActionResult RequestJob()
        {
            var runner = Runner();
            if (runner == null) return Status(HttpStatusCode.Forbidden);
            var info = Body["info"] as JObject;
            Ci.RecordContact(runner.Id, new CiRunnerInfo
            {
                Version = (string)info?["version"],
                Platform = (string)info?["platform"],
                Architecture = (string)info?["architecture"],
                Executor = (string)info?["executor"],
                Shell = (string)info?["shell"],
                IpAddress = Request.UserHostAddress,
                SystemId = (string)Body["system_id"],
            });
            if (!CiSettings.Enabled) return Status(HttpStatusCode.NoContent);
            try
            {
                Ci.Maintain();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "CI: maintenance failed");
            }

            var assignment = Ci.AssignJob(runner);
            if (assignment == null) return Status(HttpStatusCode.NoContent);
            try
            {
                var repository = RepositoryRepository.GetRepository(assignment.Pipeline.RepositoryId);
                var groups = repository.GroupId.HasValue && GroupRepository != null ? GroupRepository.GetAncestry(repository.GroupId.Value).Select(g => g.Id).ToList() : new List<Guid>();
                List<CiJobVariable> variables;
                try
                {
                    variables = Ci.VariablesForJob(repository.Id, groups);
                }
                catch (CiSecrets.UnreadableException ex)
                {
                    // Running without the variable could do the wrong thing quietly; fail and say why.
                    Log.Warning("CI: job {JobId} not started: {Message}", assignment.Job.Id, ex.Message);
                    CiFiles.AppendLog(assignment.Job.Id, 0, Encoding.UTF8.GetBytes("\u001b[31;1mERROR: " + ex.Message + "\u001b[0m\n"));
                    Ci.UpdateJob(assignment.Job.Id, CiStatus.Failed, null, "data_integrity_failure");
                    return Status(HttpStatusCode.NoContent);
                }
                var payload = CiJobPayload.Build(assignment, runner, repository, PathResolver.GetFullPath(repository),
                    PathResolver.GetDirectory(repository), BaseUrl, variables, Ci.Dependencies(assignment.Job));
                return new JsonContentResult(HttpStatusCode.Created, payload);
            }
            catch (Exception ex)
            {
                // The job is already running; fail it rather than leave it for the stuck check.
                Log.Error(ex, "CI: couldn't describe job {JobId} to the runner", assignment.Job.Id);
                Ci.UpdateJob(assignment.Job.Id, CiStatus.Failed, null, "runner_system_failure");
                return Status(HttpStatusCode.NoContent);
            }
        }

        private CiJob JobFor(long id)
        {
            var job = Ci.RunningJobByToken(Request.Headers["JOB-TOKEN"] ?? (string)Body["token"]);
            return job != null && job.Id == id ? job : null;
        }

        /// <param name="reported">The state the runner just reported, if any.  When the job is now exactly
        /// in that final state, Job-Status is left out: runner 12.5 reads "failed" in the answer to its own
        /// failure report as "the server aborted the job" and logs it as such.</param>
        private void AddJobState(CiJob job, string reported = null)
        {
            var status = CiService.StatusForRunner(job);
            if (!(reported != null && CiStatus.IsFinished(reported) && status == reported))
            {
                Response.AddHeader("Job-Status", status);
            }
            Response.AddHeader("X-GitLab-Trace-Update-Interval", CiSettings.TraceUpdateIntervalSeconds.ToString());
        }

        // PUT jobs/:id
        [HttpPut]
        public ActionResult UpdateJob(long id)
        {
            var job = JobFor(id);
            if (job == null) return Status(HttpStatusCode.Forbidden);
            var state = (string)Body["state"];
            var updated = Ci.UpdateJob(id, state, (int?)Body["exit_code"], (string)Body["failure_reason"]);
            if (state == CiStatus.Success || state == CiStatus.Failed)
            {
                Log.Information("CI: job {JobId} reported {State} (exit code {ExitCode}), now {Status}", id, state, (int?)Body["exit_code"], updated.Status);
            }
            AddJobState(updated, state);
            return Status(HttpStatusCode.OK);
        }

        // PATCH jobs/:id/trace
        [AcceptVerbs("PATCH")]
        public ActionResult PatchTrace(long id)
        {
            var job = JobFor(id);
            if (job == null) return Status(HttpStatusCode.Forbidden);
            // Content-Range: "start-end", end inclusive, no "bytes" unit
            var range = (Request.Headers["Content-Range"] ?? "").Split('-');
            long start;
            if (range.Length != 2 || !long.TryParse(range[0], out start))
            {
                return Status(HttpStatusCode.BadRequest);
            }
            // Keep only what may still fit in the log (CiSettings.MaximumLogBytes), but count everything the runner sent.
            var maximum = CiSettings.MaximumLogBytes;
            var room = Math.Max(0, maximum - CiFiles.LogLength(id));
            var data = new MemoryStream();
            long received = 0;
            var buffer = new byte[81920];
            Request.InputStream.Position = 0;
            int n;
            while ((n = Request.InputStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                var keep = (int)Math.Max(0, Math.Min(n, room - data.Length));
                if (keep > 0) data.Write(buffer, 0, keep);
                received += n;
            }
            var length = CiFiles.AppendRunnerLog(id, start, data.ToArray(), received, job.TraceLength, maximum);
            if (length < 0)
            {
                Response.AddHeader("Range", "0-" + CiFiles.ExpectedOffset(id, job.TraceLength));
                AddJobState(job);
                return Status(HttpStatusCode.RequestedRangeNotSatisfiable);
            }
            Ci.Touch(id, length);
            Response.AddHeader("Range", "0-" + length);
            AddJobState(Ci.Job(id));
            return Status(HttpStatusCode.Accepted);
        }

        // POST jobs/:id/artifacts?artifact_format=zip&artifact_type=archive&expire_in=...
        // multipart/form-data with the field "file", usually chunked (gitlab-runner network/gitlab.go).
        // No action parameters: binding them could read the body as a form before it is streamed here.
        // No [HttpPost]: it looks for X-HTTP-Method-Override in the form, which reads the whole body.
        // The route (RunnerUploadArtifacts) takes only POST.
        public ActionResult UploadArtifacts()
        {
            long id;
            if (!long.TryParse(RouteData.Values["id"] as string, out id)) return Status(HttpStatusCode.NotFound);
            var job = Ci.RunningJobByToken(Request.Headers["JOB-TOKEN"]);
            if (job == null || job.Id != id) return Message(HttpStatusCode.Forbidden, "403 Forbidden");
            var type = Request.QueryString["artifact_type"];
            var format = Request.QueryString["artifact_format"];
            if (!string.IsNullOrEmpty(type) && type != CiService.ArchiveType || !string.IsNullOrEmpty(format) && format != "zip")
            {
                return Message(HttpStatusCode.BadRequest, "Bonobo keeps only the artifacts archive (zip)");
            }
            var limit = CiSettings.MaximumArtifactBytes;
            if (Request.ContentLength > limit + 1024 * 1024) return TooLarge(limit);
            Stream body;
            try
            {
                body = Request.GetBufferlessInputStream(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is HttpException)
            {
                // Something read the body already (ASP.NET then has it buffered, on disk when large).
                Request.InputStream.Position = 0;
                body = Request.InputStream;
            }
            var result = CiMultipart.SaveFile(body, Request.ContentType, "file", CiFiles.ArtifactPath(id), limit);
            switch (result.Outcome)
            {
                case CiMultipart.Outcome.TooLarge:
                    Log.Warning("CI: job {JobId}'s artifacts are larger than {Limit} bytes", id, limit);
                    // Read the rest of the upload first: a client still sending when the answer comes
                    // sees a broken connection instead of the 413 and its message.
                    try
                    {
                        var sink = new byte[81920];
                        while (body.Read(sink, 0, sink.Length) > 0) { }
                    }
                    catch (Exception ex) when (ex is IOException || ex is HttpException)
                    {
                        Log.Debug(ex, "CI: the rest of job {JobId}'s upload couldn't be read", id);
                    }
                    return TooLarge(limit);
                case CiMultipart.Outcome.Malformed:
                    return Message(HttpStatusCode.BadRequest, "The upload isn't a form with a file field");
            }
            var artifact = Ci.SaveArtifact(id, result.FileName, result.Size, result.Sha256, Request.QueryString["expire_in"]);
            Log.Information("CI: job {JobId} uploaded artifacts ({Size} bytes, expires {ExpiresAt})", id, result.Size, artifact.ExpiresAt);
            return Message(HttpStatusCode.Created, "201 Created");
        }

        private ActionResult TooLarge(long limit)
        {
            return Message((HttpStatusCode)413, string.Format("The artifacts are larger than this server allows ({0} MB)", limit / (1024 * 1024)));
        }

        // GET jobs/:id/artifacts[?direct_download=...]: a later job of the same pipeline downloads them
        // (its own job token; the runner passes it as the dependency's token).
        [HttpGet]
        public ActionResult DownloadArtifacts(long id)
        {
            var downloader = Ci.RunningJobByToken(Request.Headers["JOB-TOKEN"]);
            var job = Ci.Job(id);
            if (downloader == null || job == null || job.PipelineId != downloader.PipelineId) return Message(HttpStatusCode.Forbidden, "403 Forbidden");
            var artifact = Ci.Artifact(id);
            var path = CiFiles.ArtifactPath(id);
            if (artifact == null || !System.IO.File.Exists(path)) return Message(HttpStatusCode.NotFound, "404 Not Found");
            return File(path, "application/zip", artifact.FileName);
        }

        private static ActionResult Message(HttpStatusCode status, string message)
        {
            return new JsonContentResult(status, new JObject { ["message"] = message });
        }

        private sealed class JsonContentResult : ActionResult
        {
            private readonly HttpStatusCode _status;
            private readonly object _value;

            public JsonContentResult(HttpStatusCode status, object value)
            {
                _status = status;
                _value = value;
            }

            public override void ExecuteResult(ControllerContext context)
            {
                var response = context.HttpContext.Response;
                response.StatusCode = (int)_status;
                // Keep this answer: IIS would otherwise put its own error page in place of a 4xx body.
                response.TrySkipIisCustomErrors = true;
                response.ContentType = "application/json";
                response.Write(_value is JToken ? ((JToken)_value).ToString(Formatting.None) : JsonConvert.SerializeObject(_value));
            }
        }
    }
}
