using System;
using System.IO;
using System.Linq;
using System.Text;
using Bonobo.Git.Server.Git;
using LibGit2Sharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>
    /// The default branch (HEAD) of repositories whose HEAD names a branch that was never pushed, as
    /// git leaves a new repository: HEAD -> refs/heads/master with no master.
    /// </summary>
    [TestClass]
    public class DefaultBranchTest
    {
        private string _folder;

        [TestInitialize]
        public void CreateRepository()
        {
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-head-" + Guid.NewGuid().ToString("N"));
            Repository.Init(_folder, isBare: true);
            using (var repository = new Repository(_folder))
            {
                // Whatever git's default name is on this computer, start from the classic case.
                repository.Refs.UpdateTarget("HEAD", "refs/heads/master");
            }
        }

        [TestCleanup]
        public void DeleteRepository()
        {
            foreach (var file in new DirectoryInfo(_folder).GetFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }
            Directory.Delete(_folder, true);
        }

        private void Branch(params string[] names)
        {
            using (var repository = new Repository(_folder))
            {
                var blob = repository.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes("readme")));
                var tree = new TreeDefinition();
                tree.Add("README.md", blob, Mode.NonExecutableFile);
                var signature = new Signature("Tester", "tester@example.com", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
                var commit = repository.ObjectDatabase.CreateCommit(signature, signature, "first", repository.ObjectDatabase.CreateTree(tree), new Commit[0], false);
                foreach (var name in names)
                {
                    repository.Refs.Add("refs/heads/" + name, commit.Id);
                }
            }
        }

        private string Head()
        {
            using (var repository = new Repository(_folder))
            {
                return repository.Refs.Head.TargetIdentifier;
            }
        }

        [TestMethod]
        public void APushOfOtherBranchesMakesTheFirstOneTheDefault()
        {
            Branch("develop", "feature/runners");
            Assert.AreEqual("feature/runners", DefaultBranch.AfterPush(_folder, new[] { "refs/heads/feature/runners", "refs/heads/develop" }));
            Assert.AreEqual("refs/heads/feature/runners", Head());
        }

        [TestMethod]
        public void MainOrMasterWinsWhenPushedTogetherWithOthers()
        {
            Branch("develop", "main");
            Assert.AreEqual("main", DefaultBranch.AfterPush(_folder, new[] { "refs/heads/develop", "refs/heads/main" }));
            Assert.AreEqual("refs/heads/main", Head());
        }

        [TestMethod]
        public void AnExistingDefaultBranchIsKept()
        {
            Branch("master", "develop");
            Assert.IsNull(DefaultBranch.AfterPush(_folder, new[] { "refs/heads/develop" }));
            Assert.AreEqual("refs/heads/master", Head());
        }

        [TestMethod]
        public void TagsAndDeletedBranchesDontBecomeTheDefault()
        {
            Branch("develop");
            Assert.IsNull(DefaultBranch.AfterPush(_folder, new[] { "refs/tags/v1", "refs/heads/gone", "refs/notes/pusher" }));
            Assert.AreEqual("refs/heads/master", Head());
        }

        [TestMethod]
        public void TheFallbackIsMainThenMasterThenTheFirstByName()
        {
            Branch("feature/x", "develop");
            using (var repository = new Repository(_folder))
            {
                Assert.IsFalse(DefaultBranch.Exists(repository));
                Assert.AreEqual("develop", DefaultBranch.Fallback(repository));
            }
            Branch("main");
            using (var repository = new Repository(_folder))
            {
                Assert.AreEqual("main", DefaultBranch.Fallback(repository));
            }
        }

        [TestMethod]
        public void SetAcceptsOnlyExistingBranches()
        {
            Branch("develop", "release");
            Assert.IsTrue(DefaultBranch.Set(_folder, "release"));
            Assert.AreEqual("refs/heads/release", Head());
            Assert.IsFalse(DefaultBranch.Set(_folder, "nope"));
            Assert.AreEqual("refs/heads/release", Head());
            // Full names and HEAD are found by the lookup but aren't branch names.
            Assert.IsFalse(DefaultBranch.Set(_folder, "refs/heads/develop"));
            Assert.IsFalse(DefaultBranch.Set(_folder, "HEAD"));
            Assert.AreEqual("refs/heads/release", Head());
        }

        [TestMethod]
        public void TheEditPageListsTheBranchesAndTheEffectiveDefault()
        {
            Branch("develop", "feature/runners");
            var branches = DefaultBranch.Branches(_folder, out var current);
            CollectionAssert.AreEqual(new[] { "develop", "feature/runners" }, branches.ToArray());
            Assert.AreEqual("develop", current);
        }

        [TestMethod]
        public void TheBrowserOpensOnABranchThatExists()
        {
            Branch("develop");
            using (var browser = new RepositoryBrowser(_folder))
            {
                var files = browser.BrowseTree(null, null, out var referenceName).ToList();
                Assert.AreEqual("develop", referenceName);
                Assert.AreEqual("README.md", files.Single().Name);
            }
        }

        [TestMethod]
        public void AnEmptyRepositoryStillBrowsesAsEmpty()
        {
            using (var browser = new RepositoryBrowser(_folder))
            {
                Assert.AreEqual(0, browser.BrowseTree(null, null, out var referenceName).Count());
            }
        }
    }
}
