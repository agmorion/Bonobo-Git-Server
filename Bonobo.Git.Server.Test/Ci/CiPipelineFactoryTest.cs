using System;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Test.MembershipTests.EFTests;
using LibGit2Sharp;
using Repository = LibGit2Sharp.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>Pipelines made from real commits (CiPipelineFactory, used by the push hook).</summary>
    [TestClass]
    public class CiPipelineFactoryTest
    {
        private SqliteTestConnection _connection;
        private CiService _ci;
        private CiPipelineFactory _factory;
        private RepositoryModel _model;
        private string _folder;
        private Repository _git;
        private static readonly Signature Who = new Signature("Tester", "t@example.com", DateTimeOffset.Now);

        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqliteTestConnection();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            _model = new RepositoryModel { Name = "app" };
            Assert.IsTrue(new EFRepositoryRepository { CreateContext = ctx }.Create(_model));
            _ci = new CiService { CreateContext = ctx };
            _factory = new CiPipelineFactory(_ci);
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-ci-" + Guid.NewGuid().ToString("N"));
            CiSecrets.KeyPath = Path.Combine(_folder + "-key", "ci-variables.key");
            Repository.Init(_folder);
            _git = new Repository(_folder);
        }

        [TestCleanup]
        public void Cleanup()
        {
            _git.Dispose();
            foreach (var f in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_folder, true);
            _connection.Dispose();
        }

        private Commit Commit(string message, params string[] files)
        {
            for (var i = 0; i + 1 < files.Length; i += 2)
            {
                var path = Path.Combine(_folder, files[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, files[i + 1]);
            }
            Commands.Stage(_git, "*");
            return _git.Commit(message, Who, Who, new CommitOptions { AllowEmptyCommit = true });
        }

        private CiPipeline Push(string sha, string before = null, string refName = "master", bool tag = false)
        {
            return _factory.Create(_model, "group/app", _folder, refName, tag, sha, before ?? new string('0', 40), "push", null, "fred");
        }

        private string Jobs(CiPipeline pipeline)
        {
            return string.Join(" ", _ci.Jobs(pipeline.Id).Select(j => j.Name));
        }

        [TestMethod]
        public void NoCiFileNoPipeline()
        {
            Assert.IsNull(Push(Commit("plain", "README.md", "hi").Sha));
        }

        [TestMethod]
        public void APushMakesAPipeline()
        {
            var commit = Commit("Add CI\n\nwith a body", ".gitlab-ci.yml", "build:\n  script: make\n");
            var pipeline = Push(commit.Sha);
            Assert.AreEqual("build", Jobs(pipeline));
            Assert.AreEqual(CiStatus.Pending, pipeline.Status);
            Assert.AreEqual(commit.Sha, pipeline.Sha);
            Assert.AreEqual("master", pipeline.Ref);
            Assert.IsFalse(pipeline.IsTag);
            Assert.IsNull(pipeline.BeforeSha, "a new branch");
            Assert.AreEqual(".gitlab-ci.yml", pipeline.CiFile);
            Assert.AreEqual("Add CI\n\nwith a body\n", pipeline.CommitMessage);
            Assert.AreEqual("fred", pipeline.UserName);
        }

        [TestMethod]
        public void OnlyUpdatesGitMadeGetPipelines()
        {
            var first = Commit("one", "a.txt", "1");
            var second = Commit("two", "a.txt", "2");
            Assert.IsTrue(CiPushHook.PointsAt(_folder, "refs/heads/master", second.Sha));
            Assert.IsTrue(CiPushHook.PointsAt(_folder, "refs/heads/master", second.Sha.ToUpperInvariant()));
            Assert.IsFalse(CiPushHook.PointsAt(_folder, "refs/heads/master", first.Sha), "refused or moved on");
            Assert.IsFalse(CiPushHook.PointsAt(_folder, "refs/heads/other", second.Sha), "not created");
        }

        [TestMethod]
        public void TheBonoboFileWins()
        {
            var commit = Commit("both", ".gitlab-ci.yml", "gitlab:\n  script: x\n", ".bonobo-ci.yml", "bonobo:\n  script: x\n");
            var pipeline = Push(commit.Sha);
            Assert.AreEqual("bonobo", Jobs(pipeline));
            Assert.AreEqual(".bonobo-ci.yml", pipeline.CiFile);
        }

        [TestMethod]
        public void SkipCi()
        {
            Assert.IsNull(Push(Commit("Typo [skip ci]", ".gitlab-ci.yml", "build:\n  script: x\n").Sha));
            Assert.IsNull(Push(Commit("Typo [CI SKIP]").Sha));
            Assert.IsNotNull(Push(Commit("skip ci without brackets").Sha));
        }

        [TestMethod]
        public void AnnotatedTagsUseTheirCommit()
        {
            var commit = Commit("CI", ".gitlab-ci.yml", "build:\n  script: x\nrelease:\n  script: x\n  rules:\n    - if: $CI_COMMIT_TAG\n");
            var tag = _git.ApplyTag("v1.0", commit.Sha, Who, "Version 1.0");
            var pipeline = Push(tag.Target.Sha, tag: true, refName: "v1.0");
            Assert.AreEqual(commit.Sha, pipeline.Sha, "the commit, not the tag object");
            Assert.IsTrue(pipeline.IsTag);
            Assert.AreEqual("build release", Jobs(pipeline));
            Assert.AreEqual("build", Jobs(Push(commit.Sha)), "not on a branch");
        }

        [TestMethod]
        public void ChangedFilesComeFromThePush()
        {
            var first = Commit("CI", ".gitlab-ci.yml", "docs:\n  script: x\n  rules:\n    - changes: ['docs/**/*']\ncode:\n  script: x\n  rules:\n    - changes: ['src/**/*']\n");
            var docs = Commit("docs", "docs/guide.md", "words");
            Assert.AreEqual("docs", Jobs(Push(docs.Sha, first.Sha)));
            var code = Commit("code", "src/a.cs", "class A {}");
            Assert.AreEqual("code", Jobs(Push(code.Sha, docs.Sha)));
            Assert.AreEqual("docs code", Jobs(Push(code.Sha, first.Sha)), "both changed since then");
            Assert.AreEqual("docs code", Jobs(Push(code.Sha)), "a new branch: changes unknown, so both run");
            Assert.IsNull(Push(Commit("nothing relevant", "README.md", "x").Sha, code.Sha), "no job left, no pipeline");
        }

        [TestMethod]
        public void BrokenFilesGiveAFailedPipeline()
        {
            var pipeline = Push(Commit("bad", ".gitlab-ci.yml", "build:\n  script: x\n  scirpt: y\n  environment: prod\n").Sha);
            Assert.AreEqual(CiStatus.Failed, pipeline.Status);
            Assert.AreEqual(".gitlab-ci.yml, line 3: job build: unknown keyword scirpt", pipeline.Error);
            Assert.AreEqual("", Jobs(pipeline));
            var stored = _ci.Pipeline(pipeline.Id);
            Assert.AreEqual(CiStatus.Failed, stored.Status);
        }

        [TestMethod]
        public void IncludesComeFromTheCommit()
        {
            var commit = Commit("CI", ".gitlab-ci.yml", "include: ci/jobs.yml\nlocal:\n  script: x\n", "ci/jobs.yml", "included:\n  script: x\n");
            Assert.AreEqual("included local", Jobs(Push(commit.Sha)));
        }

        [TestMethod]
        public void RulesSeeTheRepositorysCiVariables()
        {
            var commit = Commit("CI", ".gitlab-ci.yml", "deploy:\n  script: x\n  rules:\n    - if: $DEPLOY_TO == \"production\"\n");
            Assert.IsNull(Push(commit.Sha), "no variable, no job");
            Assert.IsNull(_ci.SaveVariable(_model.Id, null, null, "DEPLOY_TO", "production", false, CiVariableType.EnvVar));
            Assert.AreEqual("deploy", Jobs(Push(commit.Sha)));
        }
    }
}
