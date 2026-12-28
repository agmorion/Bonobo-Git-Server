using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteCiServiceTest : EFCiServiceTest
    {
        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqliteTestConnection();
            InitialiseTestObjects();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _connection.Dispose();
        }
    }

    [TestClass]
    public class EFSqlServerCiServiceTest : EFCiServiceTest
    {
        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqlServerTestConnection();
            InitialiseTestObjects();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _connection.Dispose();
        }
    }

    /// <summary>Runners, pipelines and the scheduling rules (CiService).</summary>
    public abstract class EFCiServiceTest
    {
        protected IDatabaseTestConnection _connection;
        private CiService _ci;
        private EFRepositoryRepository _repos;
        private EFRepositoryGroupRepository _groups;
        private Guid _repo;
        private string _files;
        private DateTime _now = CiClock.AsStored(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc));
        private const string Sha = "1234567890123456789012345678901234567890";

        protected void InitialiseTestObjects()
        {
            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            _ci = new CiService { CreateContext = ctx, Now = () => _now };
            _repo = Repo("app");
            _files = Path.Combine(Path.GetTempPath(), "bonobo-ci-service-" + Guid.NewGuid().ToString("N"));
            CiSettings.DataPath = _files;
            CiSecrets.KeyPath = Path.Combine(_files, "ci-variables.key");
        }

        // ---- helpers ----

        private Guid Repo(string name, Guid? group = null)
        {
            var model = new RepositoryModel { Name = name, GroupId = group };
            Assert.IsTrue(_repos.Create(model));
            return model.Id;
        }

        private Guid Group(string path, Guid? parent = null)
        {
            var model = new RepositoryGroupModel { Name = path, Path = path, ParentId = parent };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model));
            return model.Id;
        }

        private CiPipeline Create(string yaml, Guid? repository = null, string refName = "master", bool tag = false, string sha = Sha)
        {
            var files = new CiDictionaryFileSource(new Dictionary<string, string> { { ".gitlab-ci.yml", yaml } });
            var context = CiContext.For("app", refName, tag, "push", sha, "master", "Commit");
            var read = CiConfigReader.Read(files, ".gitlab-ci.yml", context);
            Assert.IsTrue(read.IsValid, string.Join("; ", read.Errors));
            var plan = CiPlanner.Plan(read.Config, context, files);
            return _ci.CreatePipeline(new CiPipelineRequest
            {
                RepositoryId = repository ?? _repo, Sha = sha, Ref = refName, IsTag = tag, CiFile = ".gitlab-ci.yml", Plan = plan, UserName = "fred"
            });
        }

        /// <summary>"name:status" of the current (not retried) jobs, in stage order.</summary>
        private string States(CiPipeline pipeline)
        {
            return string.Join(" ", _ci.Jobs(pipeline.Id).Where(j => !j.Retried).Select(j => j.Name + ":" + j.Status));
        }

        private string Status(CiPipeline pipeline)
        {
            return _ci.Pipeline(pipeline.Id).Status;
        }

        private CiRunner Runner(string tags = "", bool untagged = true, CiRunnerScope scope = CiRunnerScope.Instance, Guid? group = null, Guid? repository = null, int? maximumTimeout = null)
        {
            return _ci.CreateRunner(scope, group, repository, "test", new[] { tags }, untagged, maximumTimeout, null).Runner;
        }

        private CiAssignment Take(CiRunner runner, string expectedJob)
        {
            var assignment = _ci.AssignJob(runner);
            Assert.IsNotNull(assignment, "no job for the runner; expected " + expectedJob);
            Assert.AreEqual(expectedJob, assignment.Job.Name);
            return assignment;
        }

        private void Done(CiAssignment assignment, string state = CiStatus.Success, int? exitCode = null)
        {
            _ci.UpdateJob(assignment.Job.Id, state, exitCode ?? (state == CiStatus.Success ? 0 : 1), state == CiStatus.Failed ? "script_failure" : null);
        }

        private CiJob JobNamed(CiPipeline pipeline, string name)
        {
            return _ci.Jobs(pipeline.Id).Single(j => j.Name == name && !j.Retried);
        }

        private const string ThreeStages = "build:\n  stage: build\n  script: x\ntest:\n  script: x\ndeploy:\n  stage: deploy\n  script: x\n";

        // ---- runners ----

        [TestMethod]
        public void RunnerTokensAreShownOnceAndStoredAsHashes()
        {
            var created = _ci.CreateRunner(CiRunnerScope.Instance, null, null, " BUILD01 ", new[] { "Windows, PWSH", "windows" }, false, null, null);
            StringAssert.StartsWith(created.Token, "glrt-");
            Assert.AreEqual(CiTokens.Hash(created.Token), created.Runner.TokenHash);
            Assert.AreNotEqual(created.Token, created.Runner.TokenHash);
            Assert.AreEqual("BUILD01", created.Runner.Description);
            Assert.AreEqual("windows,pwsh", created.Runner.Tags, "lower case, no duplicates");
            Assert.AreEqual(created.Runner.Id, _ci.FindRunner(created.Token).Id);
            Assert.IsNull(_ci.FindRunner("glrt-nonsense"));
            Assert.IsNull(_ci.FindRunner(null));

            _ci.RecordContact(created.Runner.Id, new CiRunnerInfo { Version = "19.6.1", Shell = "pwsh", SystemId = "s_1" });
            var runner = _ci.Runner(created.Runner.Id);
            Assert.AreEqual("19.6.1", runner.Version);
            Assert.AreEqual(_now, runner.ContactedAt);
            _ci.ForgetManager(runner.Id);
            Assert.IsNull(_ci.Runner(runner.Id).SystemId, "unregister keeps the runner");
            Assert.IsTrue(_ci.DeleteRunner(runner.Id));
            Assert.IsNull(_ci.FindRunner(created.Token));
        }

        [TestMethod]
        public void ARunnersSettingsCanBeChanged()
        {
            var created = _ci.CreateRunner(CiRunnerScope.Instance, null, null, "old", new[] { "linux" }, false, 600, null);
            var id = created.Runner.Id;
            var pipeline = Create("build:\n  tags: [windows]\n  timeout: 1h\n  script: x\nlint:\n  script: x\n");
            Assert.IsNull(_ci.AssignJob(_ci.FindRunner(created.Token)), "neither job is for it");

            Assert.IsTrue(_ci.UpdateRunner(id, " new ", new[] { "Windows, vs2019,windows" }, false, 120));
            var runner = _ci.FindRunner(created.Token);
            Assert.AreEqual(id, runner.Id, "the token still works");
            Assert.AreEqual("new", runner.Description);
            Assert.AreEqual("windows,vs2019", runner.Tags);
            Assert.AreEqual(120, runner.MaximumTimeout);
            Assert.AreEqual(created.Runner.Created, runner.Created);
            var build = Take(runner, "build");
            Assert.AreEqual(120, _ci.Job(build.Job.Id).TimeoutSeconds);
            Assert.IsNull(_ci.AssignJob(runner), "the other job has no tags");

            Assert.IsTrue(_ci.UpdateRunner(id, "", null, true, null));
            runner = _ci.Runner(id);
            Assert.IsNull(runner.Description);
            Assert.AreEqual("", runner.Tags);
            Assert.IsNull(runner.MaximumTimeout);
            Take(runner, "lint");
            Assert.AreEqual("build:running lint:running", States(pipeline), "the running job isn't affected");
            Assert.IsFalse(_ci.UpdateRunner(id + 1000, "x", null, true, null));
        }

        [TestMethod]
        public void ARunnerNeedsTagsOrUntaggedJobs()
        {
            Assert.IsNotNull(CiService.RunnerError(new[] { " , " }, false));
            Assert.IsNotNull(CiService.RunnerError(null, false));
            Assert.IsNull(CiService.RunnerError(new[] { "" }, true));
            Assert.IsNull(CiService.RunnerError(new[] { "a" }, false));
        }

        // ---- stages ----

        [TestMethod]
        public void StagesRunInOrder()
        {
            var pipeline = Create(ThreeStages);
            Assert.AreEqual("build:pending test:created deploy:created", States(pipeline));
            Assert.AreEqual(CiStatus.Pending, Status(pipeline));

            var runner = Runner();
            var build = Take(runner, "build");
            Assert.AreEqual(CiStatus.Running, Status(pipeline));
            Assert.IsNull(_ci.AssignJob(runner), "test waits for build");
            Done(build);
            Assert.AreEqual("build:success test:pending deploy:created", States(pipeline));
            Assert.AreEqual(CiStatus.Running, Status(pipeline), "still going between jobs");
            Done(Take(runner, "test"));
            Done(Take(runner, "deploy"));
            var finished = _ci.Pipeline(pipeline.Id);
            Assert.AreEqual(CiStatus.Success, finished.Status);
            Assert.AreEqual(_now, finished.Started);
            Assert.AreEqual(_now, finished.Finished);
        }

        [TestMethod]
        public void AFailureSkipsLaterJobsButRunsOnFailureAndAlwaysJobs()
        {
            var pipeline = Create(ThreeStages + "notify:\n  stage: deploy\n  script: x\n  when: on_failure\ncleanup:\n  stage: deploy\n  script: x\n  when: always\n");
            var runner = Runner();
            Done(Take(runner, "build"), CiStatus.Failed);
            Assert.AreEqual("build:failed test:skipped deploy:skipped notify:pending cleanup:pending", States(pipeline));
            Done(Take(runner, "notify"));
            Done(Take(runner, "cleanup"));
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));
        }

        [TestMethod]
        public void OnFailureJobsAreSkippedWhenAllIsWell()
        {
            var pipeline = Create("build:\n  stage: build\n  script: x\nnotify:\n  script: x\n  when: on_failure\n");
            Done(Take(Runner(), "build"));
            Assert.AreEqual("build:success notify:skipped", States(pipeline));
            Assert.AreEqual(CiStatus.Success, Status(pipeline));
        }

        [TestMethod]
        public void JobsAllowedToFailDontStopThePipeline()
        {
            var pipeline = Create("lint:\n  stage: build\n  script: x\n  allow_failure: true\ntest:\n  script: x\n");
            var runner = Runner();
            Done(Take(runner, "lint"), CiStatus.Failed);
            Done(Take(runner, "test"));
            Assert.AreEqual(CiStatus.Success, Status(pipeline));
        }

        [TestMethod]
        public void AllowedExitCodes()
        {
            var pipeline = Create("a:\n  stage: build\n  script: x\n  allow_failure:\n    exit_codes: [2]\nb:\n  stage: build\n  script: x\n  allow_failure:\n    exit_codes: [2]\n");
            var runner = Runner();
            Done(Take(runner, "a"), CiStatus.Failed, 2);
            Assert.IsTrue(JobNamed(pipeline, "a").AllowFailure, "exit code 2 may fail");
            Done(Take(runner, "b"), CiStatus.Failed, 3);
            Assert.IsFalse(JobNamed(pipeline, "b").AllowFailure);
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));
        }

        // ---- needs ----

        [TestMethod]
        public void NeedsStartJobsEarly()
        {
            var pipeline = Create(@"
compile:
  stage: build
  script: x
lint:
  stage: build
  script: x
unit:
  script: x
  needs: [compile]
docs:
  stage: deploy
  script: x
  needs: []
");
            Assert.AreEqual("compile:pending lint:pending unit:created docs:pending", States(pipeline), "needs: [] starts at once");
            var runner = Runner();
            var compile = Take(runner, "compile");
            var lint = Take(runner, "lint");
            Done(compile);
            Assert.AreEqual(CiStatus.Pending, JobNamed(pipeline, "unit").Status, "unit doesn't wait for lint");
            Done(lint, CiStatus.Failed);
            Assert.AreEqual(CiStatus.Pending, JobNamed(pipeline, "unit").Status, "lint's failure doesn't matter to unit");
        }

        [TestMethod]
        public void NeedingAFailedJobSkips()
        {
            var pipeline = Create("compile:\n  stage: build\n  script: x\nunit:\n  script: x\n  needs: [compile]\n");
            Done(Take(Runner(), "compile"), CiStatus.Failed);
            Assert.AreEqual("compile:failed unit:skipped", States(pipeline));
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));
        }

        // ---- manual jobs ----

        [TestMethod]
        public void ManualJobsThatMayFailDontHoldThePipelineUp()
        {
            var pipeline = Create("build:\n  stage: build\n  script: x\nrelease:\n  stage: build\n  script: x\n  when: manual\ntest:\n  script: x\n");
            Assert.AreEqual("build:pending release:manual test:created", States(pipeline));
            var runner = Runner();
            Done(Take(runner, "build"));
            Done(Take(runner, "test"));
            Assert.AreEqual(CiStatus.Success, Status(pipeline), "the manual job wasn't started, and doesn't have to be");

            Assert.IsTrue(_ci.PlayJob(JobNamed(pipeline, "release").Id, null, "fred"));
            Assert.AreEqual(CiStatus.Running, Status(pipeline));
            var release = Take(runner, "release");
            Assert.AreEqual("fred", release.Job.UserName);
            Done(release);
            Assert.AreEqual(CiStatus.Success, Status(pipeline));
            Assert.IsFalse(_ci.PlayJob(release.Job.Id, null, "fred"), "only manual jobs can be started");
        }

        [TestMethod]
        public void ManualJobsFromRulesBlockLaterStages()
        {
            var pipeline = Create("approve:\n  stage: build\n  script: x\n  rules:\n    - when: manual\ndeploy:\n  stage: deploy\n  script: x\n");
            Assert.AreEqual("approve:manual deploy:created", States(pipeline));
            Assert.AreEqual(CiStatus.Manual, Status(pipeline), "waiting for someone");
            Assert.IsNull(_ci.AssignJob(Runner()));
            _ci.PlayJob(JobNamed(pipeline, "approve").Id, null, "boss");
            var runner = Runner();
            Done(Take(runner, "approve"));
            Done(Take(runner, "deploy"));
            Assert.AreEqual(CiStatus.Success, Status(pipeline));
        }

        // ---- choosing runners ----

        [TestMethod]
        public void TagsChooseRunners()
        {
            Create("win:\n  script: x\n  tags: [windows]\nlinux:\n  script: x\n  tags: [Linux, docker]\nany:\n  script: x\n");
            var tagged = Runner("linux,docker,big", untagged: false);
            Take(tagged, "linux");
            Assert.IsNull(_ci.AssignJob(tagged), "no windows tag, and doesn't take untagged jobs");
            var windows = Runner("windows");
            Take(windows, "win");
            Take(windows, "any");
        }

        [TestMethod]
        public void PausedRunnersGetNothing()
        {
            Create("job:\n  script: x\n");
            var runner = Runner();
            _ci.SetPaused(runner.Id, true);
            Assert.IsNull(_ci.AssignJob(_ci.Runner(runner.Id)));
            _ci.SetPaused(runner.Id, false);
            Take(_ci.Runner(runner.Id), "job");
        }

        [TestMethod]
        public void ScopesChooseRunners()
        {
            var tools = Group("tools");
            var sub = Group("sub", tools);
            var other = Group("other");
            var deep = Repo("deep", sub);
            var elsewhere = Repo("elsewhere", other);
            Create("job:\n  script: x\n", deep);
            Create("job:\n  script: x\n", elsewhere);

            Assert.IsNull(_ci.AssignJob(Runner(scope: CiRunnerScope.Repository, repository: _repo)), "another repository's runner");
            Assert.AreEqual(deep, Take(Runner(scope: CiRunnerScope.Group, group: tools), "job").Pipeline.RepositoryId, "a group runner takes jobs of subgroups");
            Assert.IsNull(_ci.AssignJob(Runner(scope: CiRunnerScope.Group, group: tools)), "but not of other groups");
            Assert.AreEqual(elsewhere, Take(Runner(scope: CiRunnerScope.Repository, repository: elsewhere), "job").Pipeline.RepositoryId);
        }

        [TestMethod]
        public void OldestJobsGoFirst()
        {
            var first = Create("a:\n  script: x\n");
            Create("b:\n  script: x\n");
            var runner = Runner();
            Assert.AreEqual(first.Id, Take(runner, "a").Pipeline.Id);
            Take(runner, "b");
        }

        // ---- job tokens ----

        [TestMethod]
        public void JobTokensWorkOnlyWhileTheJobRuns()
        {
            var pipeline = Create("job:\n  script: x\n");
            var assignment = Take(Runner(), "job");
            StringAssert.StartsWith(assignment.Token, "glcbt-");
            var found = _ci.RunningJobByToken(assignment.Token);
            Assert.AreEqual(assignment.Job.Id, found.Id);
            Assert.AreEqual(_repo, found.Pipeline.RepositoryId);
            Assert.IsNull(_ci.RunningJobByToken("glcbt-guess"));
            Done(assignment);
            Assert.IsNull(_ci.RunningJobByToken(assignment.Token), "finished: the token is gone");
            Assert.IsNull(JobNamed(pipeline, "job").TokenHash);
        }

        [TestMethod]
        public void TimeoutsAreLimited()
        {
            Create("long:\n  script: x\n  timeout: 5h\nshort:\n  script: x\n  timeout: 10m\nplain:\n  script: x\n");
            var runner = Runner(maximumTimeout: 1200);
            Assert.AreEqual(1200, Take(runner, "long").Job.TimeoutSeconds, "the runner's limit");
            Assert.AreEqual(600, Take(runner, "short").Job.TimeoutSeconds);
            Assert.AreEqual(1200, Take(runner, "plain").Job.TimeoutSeconds);
            Create("long:\n  script: x\n  timeout: 5h\n");
            Assert.AreEqual(CiSettings.MaximumJobTimeoutSeconds, Take(Runner(), "long").Job.TimeoutSeconds, "the instance's limit");
        }

        [TestMethod]
        public void RetriesGetTheJobsOwnTimeoutAgain()
        {
            var pipeline = Create("long:\n  script: x\n  timeout: 30m\n  retry:\n    max: 1\n    when: script_failure\n");
            var first = Take(Runner(maximumTimeout: 600), "long");
            Assert.AreEqual(600, first.Job.TimeoutSeconds, "the first runner's limit");
            Done(first, CiStatus.Failed);
            var automatic = Take(Runner(), "long");
            Assert.AreEqual(1800, automatic.Job.TimeoutSeconds, "an automatic retry isn't held to the first runner's limit");
            Done(automatic, CiStatus.Failed);
            var manual = _ci.RetryJob(automatic.Job.Id, null, "fred");
            Assert.AreEqual(1800, manual.TimeoutSeconds, "nor is a retry from the page");
        }

        // ---- cancel, retry ----

        [TestMethod]
        public void CancellingAPipeline()
        {
            var pipeline = Create(ThreeStages + "other:\n  stage: build\n  script: x\n");
            var running = Take(Runner(), "build");
            _ci.CancelPipeline(pipeline.Id);
            Assert.AreEqual("build:running other:canceled test:canceled deploy:canceled", States(pipeline));
            var job = JobNamed(pipeline, "build");
            Assert.IsTrue(job.CancelRequested);
            Assert.AreEqual("canceling", CiService.StatusForRunner(job), "the runner is told to stop");
            Assert.AreEqual(CiStatus.Running, Status(pipeline));
            Done(running, CiStatus.Failed);
            Assert.AreEqual(CiStatus.Canceled, JobNamed(pipeline, "build").Status, "a cancelled job that stops is canceled, not failed");
            Assert.AreEqual(CiStatus.Canceled, Status(pipeline));
        }

        [TestMethod]
        public void CancellingOneJob()
        {
            var pipeline = Create("a:\n  stage: build\n  script: x\nb:\n  script: x\n");
            Assert.IsTrue(_ci.CancelJob(JobNamed(pipeline, "a").Id));
            Assert.AreEqual("a:canceled b:skipped", States(pipeline));
            Assert.AreEqual(CiStatus.Canceled, Status(pipeline));
            Assert.IsFalse(_ci.CancelJob(JobNamed(pipeline, "a").Id), "already finished");
        }

        [TestMethod]
        public void RetryingAFailedJobGivesLaterJobsAnotherChance()
        {
            var pipeline = Create(ThreeStages);
            var runner = Runner();
            var build = Take(runner, "build");
            Done(build, CiStatus.Failed);
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));

            var retry = _ci.RetryJob(build.Job.Id, null, "fred");
            Assert.IsNotNull(retry);
            Assert.AreEqual(build.Job.Id, retry.RetryOfId);
            Assert.IsTrue(_ci.Job(build.Job.Id).Retried);
            Assert.AreEqual("build:pending test:created deploy:created", States(pipeline));
            Assert.AreEqual(CiStatus.Running, Status(pipeline));
            Assert.IsNull(_ci.Pipeline(pipeline.Id).Finished);
            Done(Take(runner, "build"));
            Done(Take(runner, "test"));
            Done(Take(runner, "deploy"));
            Assert.AreEqual(CiStatus.Success, Status(pipeline));
            Assert.AreEqual(4, _ci.Jobs(pipeline.Id).Count, "the failed attempt is kept");
            Assert.IsNull(_ci.RetryJob(build.Job.Id, null, "fred"), "an attempt that was retried can't be retried again");
        }

        [TestMethod]
        public void AutomaticRetries()
        {
            var pipeline = Create("flaky:\n  script: x\n  retry:\n    max: 2\n    when: script_failure\nsystem:\n  script: x\n  retry:\n    max: 1\n    when: runner_system_failure\n");
            var runner = Runner();
            Done(Take(runner, "flaky"), CiStatus.Failed);
            Done(Take(runner, "system"), CiStatus.Failed);
            Assert.AreEqual("system:failed flaky:pending", States(pipeline), "script failures are retried, the other job only on system failures");
            Done(Take(runner, "flaky"), CiStatus.Failed);
            Done(Take(runner, "flaky"), CiStatus.Failed);
            Assert.IsNull(_ci.AssignJob(runner), "two retries, then no more");
            Assert.AreEqual(3, _ci.Jobs(pipeline.Id).Count(j => j.Name == "flaky"));
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));
        }

        // ---- housekeeping ----

        [TestMethod]
        public void StuckAndOverdueJobsFail()
        {
            var pipeline = Create("quiet:\n  script: x\nslow:\n  script: x\n  timeout: 10m\nwaiting:\n  script: x\n  tags: [nobody]\n");
            var runner = Runner();
            var quiet = Take(runner, "quiet");
            var slow = Take(runner, "slow");
            _now = _now.AddMinutes(9);
            _ci.Touch(slow.Job.Id, 100);
            _ci.Maintain(force: true);
            Assert.AreEqual("quiet:running slow:running waiting:pending", States(pipeline));

            _now = _now.AddMinutes(2);
            _ci.Touch(slow.Job.Id, 200);
            _ci.Maintain(force: true);
            Assert.AreEqual("stuck_or_timeout_failure", _ci.Job(quiet.Job.Id).FailureReason, "nothing heard for over 10 minutes");
            Assert.AreEqual(CiStatus.Running, _ci.Job(slow.Job.Id).Status, "still reporting");

            _now = _now.AddMinutes(5);
            _ci.Touch(slow.Job.Id, 300);
            _ci.Maintain(force: true);
            Assert.AreEqual("job_execution_timeout", _ci.Job(slow.Job.Id).FailureReason, "over its 10 minutes (plus 5 minutes' grace)");

            _now = _now.AddHours(24);
            _ci.Maintain(force: true);
            Assert.AreEqual("quiet:failed slow:failed waiting:failed", States(pipeline), "no runner took it in a day");
            Assert.AreEqual(CiStatus.Failed, Status(pipeline));
        }

        // ---- pipelines that fail at once ----

        [TestMethod]
        public void InvalidFilesGiveFailedPipelines()
        {
            var pipeline = _ci.CreatePipeline(new CiPipelineRequest
            {
                RepositoryId = _repo, Sha = Sha, Ref = "master", CiFile = ".gitlab-ci.yml",
                Errors = { new CiMessage(".gitlab-ci.yml", 3, "unknown keyword scirpt") },
                Warnings = { new CiMessage(".gitlab-ci.yml", 5, "environment is ignored") },
            });
            var stored = _ci.Pipeline(pipeline.Id);
            Assert.AreEqual(CiStatus.Failed, stored.Status);
            Assert.AreEqual(".gitlab-ci.yml, line 3: unknown keyword scirpt", stored.Error);
            Assert.AreEqual(".gitlab-ci.yml, line 5: environment is ignored", stored.Warnings);
            Assert.AreEqual(_now, stored.Finished);
            Assert.AreEqual(0, _ci.Jobs(pipeline.Id).Count);
        }

        [TestMethod]
        public void JobsKeepWhatTheRunnerNeeds()
        {
            var pipeline = Create("variables: { A: '1' }\njob:\n  script: [one, two]\n  before_script: [zero]\n  after_script: [after]\n  variables: { B: $A }\n  tags: [Linux]\n  needs: []\n");
            var job = JobNamed(pipeline, "job");
            Assert.AreEqual("linux", job.Tags);
            Assert.AreEqual("[]", job.Needs);
            var definition = Newtonsoft.Json.Linq.JObject.Parse(job.Definition);
            Assert.AreEqual("zero one two after", string.Join(" ", definition["before_script"].Concat(definition["script"]).Concat(definition["after_script"]).Select(t => (string)t)));
            Assert.AreEqual("A=1 B=$A", string.Join(" ", definition["variables"].Select(v => v["key"] + "=" + v["value"])));
        }

        // ---- status icons ----

        [TestMethod]
        public void TheNewestPipelineOfEachCommitAndReference()
        {
            var a = new string('a', 40);
            var b = new string('b', 40);
            var first = Create("job:\n  script: x\n", sha: a);
            var second = Create("job:\n  script: x\n", sha: a);
            var other = Create("job:\n  script: x\n", sha: b, refName: "topic");
            var tag = Create("job:\n  script: x\n", sha: b, refName: "topic", tag: true);
            Create("job:\n  script: x\n", repository: Repo("elsewhere"), sha: a);

            var commits = _ci.LatestPipelinesForCommits(_repo, new[] { a, b, new string('c', 40) });
            Assert.AreEqual(2, commits.Count);
            Assert.AreEqual(second.Id, commits[a].Id, "the newest, and only this repository's");
            Assert.AreEqual(tag.Id, commits[b].Id);
            Assert.AreEqual(0, _ci.LatestPipelinesForCommits(_repo, new string[0]).Count);

            var refs = _ci.LatestPipelinesForRefs(_repo);
            CollectionAssert.AreEquivalent(new[] { "branch:master", "branch:topic", "tag:topic" }, refs.Keys.ToList());
            Assert.AreEqual(second.Id, refs[CiService.RefKey("master", false)].Id);
            Assert.AreEqual(other.Id, refs[CiService.RefKey("topic", false)].Id, "a branch and a tag of the same name are apart");
            Assert.AreEqual(tag.Id, refs[CiService.RefKey("topic", true)].Id);
            Assert.AreNotEqual(first.Id, second.Id);
        }

        // ---- CI variables ----

        [TestMethod]
        public void VariablesAreCheckedAndStoredEncrypted()
        {
            Assert.AreEqual(Resources.Ci_Variables_BadKey, _ci.SaveVariable(_repo, null, null, "BAD KEY", "x", false, CiVariableType.EnvVar));
            Assert.AreEqual(Resources.Ci_Variables_MaskShort, _ci.SaveVariable(_repo, null, null, "TOKEN", "short", true, CiVariableType.EnvVar));
            Assert.AreEqual(Resources.Ci_Variables_MaskLines, _ci.SaveVariable(_repo, null, null, "TOKEN", "long enough\nbut two lines", true, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(_repo, null, null, "TOKEN", "a long secret", true, CiVariableType.File));
            Assert.AreEqual(string.Format(Resources.Ci_Variables_Duplicate, "TOKEN"), _ci.SaveVariable(_repo, null, null, "TOKEN", "again", false, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(_repo, null, null, "token", "names are case-sensitive", false, CiVariableType.EnvVar));

            var stored = _ci.Variables(_repo, null).Single(v => v.Key == "TOKEN");
            StringAssert.StartsWith(stored.Value, "v1:");
            Assert.IsFalse(stored.Value.Contains("secret"));
            Assert.AreEqual(CiVariableType.File, stored.VariableType);
            Assert.AreEqual("a long secret", CiSecrets.Decrypt(stored.Value));

            // Changing it without a value keeps the value (masked values aren't shown again).
            Assert.IsNull(_ci.SaveVariable(_repo, null, stored.Id, "API_TOKEN", null, true, CiVariableType.EnvVar));
            var changed = _ci.Variable(stored.Id);
            Assert.AreEqual("API_TOKEN", changed.Key);
            Assert.AreEqual("a long secret", CiSecrets.Decrypt(changed.Value));
            Assert.AreEqual(CiVariableType.EnvVar, changed.VariableType);
            Assert.AreEqual(Resources.Ci_Variables_NoValue, _ci.SaveVariable(_repo, null, null, "NEW", null, false, CiVariableType.EnvVar));

            _ci.DeleteVariable(stored.Id);
            CollectionAssert.AreEqual(new[] { "token" }, _ci.Variables(_repo, null).Select(v => v.Key).ToList());
        }

        [TestMethod]
        public void JobsGetTheirGroupsVariablesThenTheirOwn()
        {
            var top = Group("top");
            var sub = Group("sub", top);
            var app = Repo("deep", sub);
            Assert.IsNull(_ci.SaveVariable(null, top, null, "A", "top", false, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(null, top, null, "B", "top", false, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(null, sub, null, "B", "sub", false, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(app, null, null, "A", "repository", false, CiVariableType.EnvVar));
            Assert.IsNull(_ci.SaveVariable(app, null, null, "KEY", "-----BEGIN-----", false, CiVariableType.File));
            Assert.IsNull(_ci.SaveVariable(_repo, null, null, "OTHER", "not for deep", false, CiVariableType.EnvVar));

            var variables = _ci.VariablesForJob(app, new List<Guid> { top, sub });
            Assert.AreEqual("A=top B=top B=sub A=repository KEY=-----BEGIN-----", string.Join(" ", variables.Select(v => v.Key + "=" + v.Value)), "the runner takes the last of a name");
            Assert.IsTrue(variables.Single(v => v.Key == "KEY").File);
            Assert.AreEqual(0, _ci.VariablesForJob(Repo("plain"), new List<Guid>()).Count);
        }

        [TestMethod]
        public void AJobWhoseVariableCantBeReadIsToldWhy()
        {
            Assert.IsNull(_ci.SaveVariable(_repo, null, null, "SECRET", "value", false, CiVariableType.EnvVar));
            File.Delete(CiSecrets.KeyPath);
            CiSecrets.Reset();
            try
            {
                _ci.VariablesForJob(_repo, new List<Guid>());
                Assert.Fail("read without a key");
            }
            catch (CiSecrets.UnreadableException ex)
            {
                StringAssert.Contains(ex.Message, "SECRET");
            }
        }

        [TestMethod]
        public void SavingWithAKeyFileThatCantBeOpenedSaysWhy()
        {
            Assert.IsNull(_ci.SaveVariable(_repo, null, null, "SECRET", "value", false, CiVariableType.EnvVar));
            // As after copying App_Data to another computer: the file is there, but DPAPI can't open it.
            File.WriteAllBytes(CiSecrets.KeyPath, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            CiSecrets.Reset();
            Assert.AreEqual(Resources.Ci_Variables_KeyUnreadable, _ci.SaveVariable(_repo, null, null, "OTHER", "value", false, CiVariableType.EnvVar));
            CollectionAssert.AreEqual(new[] { "SECRET" }, _ci.Variables(_repo, null).Select(v => v.Key).ToList());
        }

        // ---- artifacts ----

        private CiArtifact Upload(CiJob job, string expireIn = null)
        {
            var path = CiFiles.ArtifactPath(job.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "zip of " + job.Name);
            return _ci.SaveArtifact(job.Id, "artifacts.zip", 10, "hash", expireIn);
        }

        [TestMethod]
        public void ArtifactsComeFromEarlierStagesDependenciesOrNeeds()
        {
            var pipeline = Create(
                "build:\n  stage: build\n  script: x\n  artifacts:\n    paths: [out]\n" +
                "lint:\n  stage: build\n  script: x\n  artifacts:\n    paths: [report]\n" +
                "plain:\n  stage: build\n  script: x\n" +
                "test:\n  stage: test\n  script: x\n" +
                "deploy:\n  stage: deploy\n  script: x\n  dependencies: [lint]\n" +
                "quick:\n  stage: deploy\n  script: x\n  needs:\n    - job: build\n      artifacts: false\n    - lint\n");
            var runner = Runner();
            foreach (var name in new[] { "build", "lint", "plain" })
            {
                var assignment = Take(runner, name);
                if (name != "plain") Upload(assignment.Job);
                Done(assignment);
            }
            Func<string, string> deps = job => string.Join(" ", _ci.Dependencies(JobNamed(pipeline, job)).Select(d => d.Job.Name));
            Assert.AreEqual("build lint", deps("test"), "earlier stages, only jobs with artifacts");
            Assert.AreEqual("lint", deps("deploy"), "dependencies:");
            Assert.AreEqual("lint", deps("quick"), "needs, without build's (artifacts: false)");
            Assert.AreEqual("", deps("build"));

            // A retried job's newest attempt counts.
            var retry = _ci.RetryJob(JobNamed(pipeline, "lint").Id, null, "fred");
            Assert.AreEqual("build", deps("test"), "the new attempt has no artifacts yet");
            Upload(retry);
            Assert.AreEqual(retry.Id, _ci.Dependencies(JobNamed(pipeline, "test")).Single(d => d.Job.Name == "lint").Job.Id);
        }

        [TestMethod]
        public void ArtifactsExpireAsAsked()
        {
            Assert.IsNull(_ci.ExpiryFor("never"));
            Assert.AreEqual(_now.AddHours(2), _ci.ExpiryFor("2 hours"));
            Assert.AreEqual(_now.AddDays(CiSettings.ArtifactExpiryDays), _ci.ExpiryFor(null));
            Assert.AreEqual(_now.AddDays(CiSettings.ArtifactExpiryDays), _ci.ExpiryFor("whenever"), "not a duration: the default");
        }

        [TestMethod]
        public void ExpiredArtifactsGoExceptTheNewestSuccessfulPipelineOfEachBranch()
        {
            var runner = Runner();
            Func<string, bool, string, CiJob> run = (refName, tag, state) =>
            {
                Create("job:\n  script: x\n", refName: refName, tag: tag);
                var assignment = Take(runner, "job");
                Upload(assignment.Job, "1 day");
                Done(assignment, state);
                return assignment.Job;
            };
            var oldMaster = run("master", false, CiStatus.Success);
            var newMaster = run("master", false, CiStatus.Success);
            var failedMaster = run("master", false, CiStatus.Failed);
            var topic = run("topic", false, CiStatus.Success);
            var tagged = run("v1", true, CiStatus.Success);
            Create("job:\n  script: x\n", refName: "other");
            var neverJob = Take(runner, "job").Job;
            Upload(neverJob, "never");

            Assert.AreEqual(0, _ci.ExpireArtifacts(), "nothing expired yet");
            _now = _now.AddDays(2);
            Assert.AreEqual(3, _ci.ExpireArtifacts());
            foreach (var gone in new[] { oldMaster, failedMaster, tagged })
            {
                Assert.IsNull(_ci.Artifact(gone.Id));
                Assert.IsFalse(File.Exists(CiFiles.ArtifactPath(gone.Id)));
            }
            foreach (var kept in new[] { newMaster, topic, neverJob })
            {
                Assert.IsNotNull(_ci.Artifact(kept.Id));
                Assert.IsTrue(File.Exists(CiFiles.ArtifactPath(kept.Id)));
            }
            Assert.IsTrue(_ci.KeepsArtifacts(newMaster.PipelineId));
            Assert.IsFalse(_ci.KeepsArtifacts(oldMaster.PipelineId));

            // A newer successful pipeline of master lets the previous one's artifacts go.
            var newest = run("master", false, CiStatus.Success);
            Assert.AreEqual(1, _ci.ExpireArtifacts());
            Assert.IsNull(_ci.Artifact(newMaster.Id));
            Assert.IsNotNull(_ci.Artifact(newest.Id), "not expired yet anyway");
        }
    }
}
