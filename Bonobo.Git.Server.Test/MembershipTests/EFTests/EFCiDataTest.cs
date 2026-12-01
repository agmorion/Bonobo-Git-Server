using System;
using System.Data.Entity.Infrastructure;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteCiDataTest : EFCiDataTest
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
    public class EFSqlServerCiDataTest : EFCiDataTest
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

    /// <summary>The CI/CD tables added by the update script AddCi (Data/CiData.cs).</summary>
    public abstract class EFCiDataTest
    {
        protected IDatabaseTestConnection _connection;
        private EFRepositoryRepository _repos;
        private EFRepositoryGroupRepository _groups;

        private static readonly DateTime Now = CiClock.AsStored(new DateTime(2026, 11, 27, 10, 30, 15, DateTimeKind.Utc));

        protected void InitialiseTestObjects()
        {
            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
        }

        // ---- helpers ----

        private Guid Repo(string name, Guid? groupId = null)
        {
            var model = new RepositoryModel { Name = name, GroupId = groupId };
            Assert.IsTrue(_repos.Create(model), "creating repository " + name);
            return model.Id;
        }

        private Guid Group(string path)
        {
            var model = new RepositoryGroupModel { Path = path, Name = path };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model), "creating group " + path);
            return model.Id;
        }

        private static string Hash(char c)
        {
            return new string(c, 64);
        }

        private T Add<T>(T entity) where T : class
        {
            using (var db = _connection.GetContext())
            {
                db.Set<T>().Add(entity);
                db.SaveChanges();
            }
            return entity;
        }

        private void AssertRefused<T>(T entity, string because) where T : class
        {
            try
            {
                Add(entity);
            }
            catch (DbUpdateException)
            {
                return;
            }
            Assert.Fail(because);
        }

        private CiRunner Runner(char hash, CiRunnerScope scope = CiRunnerScope.Instance, Guid? repositoryId = null, Guid? groupId = null)
        {
            return new CiRunner { TokenHash = Hash(hash), Scope = scope, RepositoryId = repositoryId, RepositoryGroupId = groupId, Tags = "", RunUntagged = true, Created = Now };
        }

        private CiPipeline Pipeline(Guid repositoryId, string sha = "1111111111111111111111111111111111111111")
        {
            return new CiPipeline { RepositoryId = repositoryId, Sha = sha, Ref = "master", Source = "push", Status = CiStatus.Pending, Created = Now };
        }

        private CiJob Job(long pipelineId, string name = "build", string tokenHash = null)
        {
            return new CiJob
            {
                PipelineId = pipelineId, Name = name, Stage = "build", StageIndex = 0, Status = CiStatus.Pending, When = "on_success",
                Tags = "", Definition = "{}", TimeoutSeconds = 3600, TokenHash = tokenHash, Created = Now
            };
        }

        private CiVariable Variable(string key, Guid? repositoryId = null, Guid? groupId = null)
        {
            return new CiVariable { Key = key, Value = "v", RepositoryId = repositoryId, RepositoryGroupId = groupId, Created = Now };
        }

        // ---- tests ----

        [TestMethod]
        public void EveryColumnIsStoredAndReadBack()
        {
            var group = Group("tools");
            var repo = Repo("app", group);
            var user = Guid.NewGuid();
            var runner = Add(new CiRunner
            {
                Description = "Build server pwsh", TokenHash = Hash('a'), Scope = CiRunnerScope.Group, RepositoryGroupId = group,
                Tags = "windows,pwsh", RunUntagged = false, Paused = true, MaximumTimeout = 1800, CreatedById = user, Created = Now,
                ContactedAt = Now.AddMinutes(1), Version = "19.6.1", Platform = "windows", Architecture = "amd64",
                Executor = "shell", Shell = "pwsh", IpAddress = "fe80::1", SystemId = "s_0123456789ab"
            });
            var pipeline = Add(new CiPipeline
            {
                RepositoryId = repo, Sha = new string('b', 64), BeforeSha = new string('0', 40), Ref = "release/1.0 ü", IsTag = true,
                Source = "push", UserId = user, UserName = "fred", Status = CiStatus.Failed, CiFile = ".bonobo-ci.yml",
                Error = "line 3: unknown keyword", Warnings = "environment is ignored\nrelease is ignored",
                CommitMessage = "Fix it\n\nLong text ü", Created = Now, Started = Now.AddSeconds(5), Finished = Now.AddSeconds(65)
            });
            var job = Add(new CiJob
            {
                PipelineId = pipeline.Id, Name = "test 1/2", Stage = "test", StageIndex = 1, Status = CiStatus.Running, When = "manual",
                AllowFailure = true, Tags = "linux", Needs = "[\"build\"]", Definition = "{\"steps\":[]}", TimeoutSeconds = 600,
                RunnerId = runner.Id, TokenHash = Hash('c'), ExitCode = 3, FailureReason = "script_failure", TraceLength = 5000000000,
                CancelRequested = true, RetryOfId = 42, Retried = true, UserId = user, UserName = "fred", Created = Now,
                Queued = Now.AddSeconds(1), Started = Now.AddSeconds(2), Finished = Now.AddSeconds(3), ContactedAt = Now.AddSeconds(4)
            });
            var variable = Add(new CiVariable { RepositoryId = repo, Key = "DEPLOY_KEY", Value = "s3cret\nü", Masked = true, Created = Now, Updated = Now.AddDays(1) });
            var artifact = Add(new CiArtifact { JobId = job.Id, FileType = "archive", FileName = "artifacts.zip", Size = 104857600, Sha256 = Hash('d'), Created = Now, ExpiresAt = Now.AddDays(30) });

            using (var db = _connection.GetContext())
            {
                var r = db.CiRunners.Single(x => x.Id == runner.Id);
                Assert.AreEqual("Build server pwsh", r.Description);
                Assert.AreEqual(Hash('a'), r.TokenHash);
                Assert.AreEqual(CiRunnerScope.Group, r.Scope);
                Assert.AreEqual(group, r.RepositoryGroupId);
                Assert.IsNull(r.RepositoryId);
                Assert.AreEqual("windows,pwsh", r.Tags);
                Assert.IsFalse(r.RunUntagged);
                Assert.IsTrue(r.Paused);
                Assert.AreEqual(1800, r.MaximumTimeout);
                Assert.AreEqual(user, r.CreatedById);
                Assert.AreEqual(Now, r.Created);
                Assert.AreEqual(Now.AddMinutes(1), r.ContactedAt);
                Assert.AreEqual("19.6.1 windows amd64 shell pwsh fe80::1 s_0123456789ab",
                    string.Join(" ", r.Version, r.Platform, r.Architecture, r.Executor, r.Shell, r.IpAddress, r.SystemId));

                var p = db.CiPipelines.Single(x => x.Id == pipeline.Id);
                Assert.AreEqual(repo, p.RepositoryId);
                Assert.AreEqual(new string('b', 64), p.Sha, "SHA-256 commit ids fit");
                Assert.AreEqual(new string('0', 40), p.BeforeSha);
                Assert.AreEqual("release/1.0 ü", p.Ref);
                Assert.IsTrue(p.IsTag);
                Assert.AreEqual("push", p.Source);
                Assert.AreEqual(user, p.UserId);
                Assert.AreEqual("fred", p.UserName);
                Assert.AreEqual(CiStatus.Failed, p.Status);
                Assert.AreEqual(".bonobo-ci.yml", p.CiFile);
                Assert.AreEqual("line 3: unknown keyword", p.Error);
                Assert.AreEqual("environment is ignored\nrelease is ignored", p.Warnings);
                Assert.AreEqual("Fix it\n\nLong text ü", p.CommitMessage);
                Assert.AreEqual(Now, p.Created);
                Assert.AreEqual(Now.AddSeconds(5), p.Started);
                Assert.AreEqual(Now.AddSeconds(65), p.Finished);

                var j = db.CiJobs.Single(x => x.Id == job.Id);
                Assert.AreEqual(pipeline.Id, j.PipelineId);
                Assert.AreEqual("test 1/2", j.Name);
                Assert.AreEqual("test", j.Stage);
                Assert.AreEqual(1, j.StageIndex);
                Assert.AreEqual(CiStatus.Running, j.Status);
                Assert.AreEqual("manual", j.When);
                Assert.IsTrue(j.AllowFailure);
                Assert.AreEqual("linux", j.Tags);
                Assert.AreEqual("[\"build\"]", j.Needs);
                Assert.AreEqual("{\"steps\":[]}", j.Definition);
                Assert.AreEqual(600, j.TimeoutSeconds);
                Assert.AreEqual(runner.Id, j.RunnerId);
                Assert.AreEqual(Hash('c'), j.TokenHash);
                Assert.AreEqual(3, j.ExitCode);
                Assert.AreEqual("script_failure", j.FailureReason);
                Assert.AreEqual(5000000000, j.TraceLength, "logs over 4 GB are counted");
                Assert.IsTrue(j.CancelRequested);
                Assert.AreEqual(42L, j.RetryOfId);
                Assert.IsTrue(j.Retried);
                Assert.AreEqual(user, j.UserId);
                Assert.AreEqual("fred", j.UserName);
                Assert.AreEqual(Now.AddSeconds(1), j.Queued);
                Assert.AreEqual(Now.AddSeconds(2), j.Started);
                Assert.AreEqual(Now.AddSeconds(3), j.Finished);
                Assert.AreEqual(Now.AddSeconds(4), j.ContactedAt);
                Assert.AreEqual(repo, db.CiJobs.Where(x => x.Id == job.Id).Select(x => x.Pipeline.RepositoryId).Single(), "job to pipeline navigation");

                var v = db.CiVariables.Single(x => x.Id == variable.Id);
                Assert.AreEqual(repo, v.RepositoryId);
                Assert.IsNull(v.RepositoryGroupId);
                Assert.AreEqual("DEPLOY_KEY", v.Key);
                Assert.AreEqual("s3cret\nü", v.Value);
                Assert.IsTrue(v.Masked);
                Assert.AreEqual(Now.AddDays(1), v.Updated);

                var a = db.CiArtifacts.Single(x => x.Id == artifact.Id);
                Assert.AreEqual(job.Id, a.JobId);
                Assert.AreEqual("archive", a.FileType);
                Assert.AreEqual("artifacts.zip", a.FileName);
                Assert.AreEqual(104857600, a.Size);
                Assert.AreEqual(Hash('d'), a.Sha256);
                Assert.AreEqual(Now.AddDays(30), a.ExpiresAt);
            }
        }

        [TestMethod]
        public void OptionalColumnsMayBeEmpty()
        {
            var repo = Repo("app");
            var runner = Add(Runner('a'));
            var pipeline = Add(Pipeline(repo));
            var job = Add(Job(pipeline.Id));
            using (var db = _connection.GetContext())
            {
                var r = db.CiRunners.Single(x => x.Id == runner.Id);
                Assert.IsNull(r.Description);
                Assert.IsNull(r.ContactedAt);
                Assert.IsFalse(r.Paused);
                var p = db.CiPipelines.Single(x => x.Id == pipeline.Id);
                Assert.IsNull(p.UserId, "anonymous pushes");
                Assert.IsNull(p.Error);
                Assert.IsNull(p.Started);
                var j = db.CiJobs.Single(x => x.Id == job.Id);
                Assert.IsNull(j.RunnerId);
                Assert.IsNull(j.TokenHash);
                Assert.IsNull(j.Needs);
                Assert.IsNull(j.ExitCode);
                Assert.AreEqual(0, j.TraceLength);
            }
        }

        [TestMethod]
        public void IdsCountUpAndAreNotReused()
        {
            var repo = Repo("app");
            var first = Add(Pipeline(repo));
            var second = Add(Pipeline(repo));
            Assert.IsTrue(first.Id > 0);
            Assert.IsTrue(second.Id > first.Id);
            var job = Add(Job(second.Id));
            using (var db = _connection.GetContext())
            {
                db.CiJobs.Remove(db.CiJobs.Single(x => x.Id == job.Id));
                db.CiPipelines.Remove(db.CiPipelines.Single(x => x.Id == second.Id));
                db.SaveChanges();
            }
            Assert.IsTrue(Add(Pipeline(repo)).Id > second.Id, "a pipeline number is never given out twice");
            Assert.IsTrue(Add(Job(first.Id)).Id > job.Id, "nor a job number: logs and artifacts are files named after it");
        }

        [TestMethod]
        public void RunnerTokensAreUnique()
        {
            Add(Runner('a'));
            AssertRefused(Runner('a'), "two runners with the same token");
        }

        [TestMethod]
        public void JobTokensAreUniqueButMostJobsHaveNone()
        {
            var pipeline = Add(Pipeline(Repo("app")));
            Add(Job(pipeline.Id, "a"));
            Add(Job(pipeline.Id, "b"));
            Add(Job(pipeline.Id, "c", Hash('t')));
            AssertRefused(Job(pipeline.Id, "d", Hash('t')), "two jobs with the same token");
        }

        [TestMethod]
        public void VariableNamesAreUniquePerRepositoryOrGroup()
        {
            var group = Group("tools");
            var app = Repo("app", group);
            var lib = Repo("lib", group);
            Add(Variable("TOKEN", repositoryId: app));
            Add(Variable("TOKEN", repositoryId: lib));
            Add(Variable("TOKEN", groupId: group));
            Add(Variable("Token", repositoryId: app));
            AssertRefused(Variable("TOKEN", repositoryId: app), "the same name twice on a repository");
            AssertRefused(Variable("TOKEN", groupId: group), "the same name twice on a group");
        }

        [TestMethod]
        public void AJobCanBeHandedOutOnlyOnce()
        {
            // Scheduling (phase 3) relies on this conditional update to stop two runners getting the same job.
            var job = Add(Job(Add(Pipeline(Repo("app"))).Id));
            const string assign = "UPDATE CiJob SET Status = 'running', Runner_Id = {0} WHERE Id = {1} AND Status = 'pending'";
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(1, db.Database.ExecuteSqlCommand(assign, 1L, job.Id), "the first runner gets it");
                Assert.AreEqual(0, db.Database.ExecuteSqlCommand(assign, 2L, job.Id), "the second doesn't");
            }
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(1L, db.CiJobs.Single(x => x.Id == job.Id).RunnerId);
            }
        }

        [TestMethod]
        public void DeletingARepositoryRemovesItsCiData()
        {
            var app = Repo("app");
            var other = Repo("other");
            var runner = Add(Runner('a', CiRunnerScope.Repository, repositoryId: app));
            var instanceRunner = Add(Runner('b'));
            var pipeline = Add(Pipeline(app));
            var job = Add(Job(pipeline.Id, tokenHash: Hash('t')));
            Add(new CiArtifact { JobId = job.Id, FileType = "archive", FileName = "a.zip", Size = 1, Created = Now });
            Add(Variable("X", repositoryId: app));
            var otherPipeline = Add(Pipeline(other));
            var otherJob = Add(Job(otherPipeline.Id, tokenHash: Hash('u')));
            Add(new CiArtifact { JobId = otherJob.Id, FileType = "archive", FileName = "b.zip", Size = 1, Created = Now });
            Add(Variable("X", repositoryId: other));

            _repos.Delete(app);

            using (var db = _connection.GetContext())
            {
                Assert.IsFalse(db.CiPipelines.Any(p => p.RepositoryId == app));
                Assert.IsFalse(db.CiJobs.Any(j => j.PipelineId == pipeline.Id));
                Assert.IsFalse(db.CiArtifacts.Any(a => a.JobId == job.Id));
                Assert.IsFalse(db.CiVariables.Any(v => v.RepositoryId == app));
                Assert.IsFalse(db.CiRunners.Any(r => r.Id == runner.Id), "the repository's runner goes too");

                Assert.IsTrue(db.CiRunners.Any(r => r.Id == instanceRunner.Id), "instance runners stay");
                Assert.AreEqual(1, db.CiPipelines.Count(p => p.RepositoryId == other), "other repositories keep theirs");
                Assert.AreEqual(1, db.CiJobs.Count(j => j.PipelineId == otherPipeline.Id));
                Assert.AreEqual(1, db.CiArtifacts.Count(a => a.JobId == otherJob.Id));
                Assert.AreEqual(1, db.CiVariables.Count(v => v.RepositoryId == other));
            }
        }

        [TestMethod]
        public void DeletingAGroupRemovesItsRunnersAndVariables()
        {
            var gone = Group("gone");
            var kept = Group("kept");
            Add(Runner('a', CiRunnerScope.Group, groupId: gone));
            Add(Runner('b', CiRunnerScope.Group, groupId: kept));
            Add(Variable("X", groupId: gone));
            Add(Variable("X", groupId: kept));

            Assert.AreEqual(GroupOperationResult.Success, _groups.Delete(gone));

            using (var db = _connection.GetContext())
            {
                Assert.IsFalse(db.CiRunners.Any(r => r.RepositoryGroupId == gone));
                Assert.IsFalse(db.CiVariables.Any(v => v.RepositoryGroupId == gone));
                Assert.AreEqual(1, db.CiRunners.Count(r => r.RepositoryGroupId == kept));
                Assert.AreEqual(1, db.CiVariables.Count(v => v.RepositoryGroupId == kept));
            }
        }

        [TestMethod]
        public void ARunnerCanBeRemovedWhileItsJobsStay()
        {
            var runner = Add(Runner('a'));
            var job = Job(Add(Pipeline(Repo("app"))).Id);
            job.RunnerId = runner.Id;
            Add(job);
            using (var db = _connection.GetContext())
            {
                db.CiRunners.Remove(db.CiRunners.Single(r => r.Id == runner.Id));
                db.SaveChanges();
            }
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(runner.Id, db.CiJobs.Single(j => j.Id == job.Id).RunnerId, "the job still says which runner ran it");
            }
        }

        [TestMethod]
        public void TheUpdateScriptCanRunAgain()
        {
            var pipeline = Add(Pipeline(Repo("app")));
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(1, db.CiPipelines.Count(p => p.Id == pipeline.Id), "a second start leaves the tables and their rows alone");
            }
        }

        [TestMethod]
        public void TimesFromCiClockComeBackUnchanged()
        {
            var before = DateTime.UtcNow.AddSeconds(-1);
            var created = CiClock.UtcNow;
            Assert.AreEqual(DateTimeKind.Unspecified, created.Kind);
            var runner = Runner('a');
            runner.Created = created;
            Add(runner);
            using (var db = _connection.GetContext())
            {
                var stored = db.CiRunners.Single(r => r.Id == runner.Id).Created;
                Assert.IsTrue(Math.Abs((stored - created).TotalMilliseconds) < 5, "stored " + stored + ", expected " + created);
                Assert.IsTrue(stored >= before, "still UTC, not converted to local time");
            }
        }

        [TestMethod]
        public void StatusesThatAreFinished()
        {
            foreach (var s in new[] { CiStatus.Success, CiStatus.Failed, CiStatus.Canceled, CiStatus.Skipped })
            {
                Assert.IsTrue(CiStatus.IsFinished(s), s);
            }
            foreach (var s in new[] { CiStatus.Created, CiStatus.Pending, CiStatus.Running, CiStatus.Manual })
            {
                Assert.IsFalse(CiStatus.IsFinished(s), s);
            }
        }
    }
}
