using System;
using System.IO;
using System.Linq;
using System.Text;
using Bonobo.Git.Server;
using LibGit2Sharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>Tags and missing paths in the repository browser.</summary>
    [TestClass]
    public class RepositoryBrowserTest
    {
        private string _folder;
        // A sha, not a Commit: LibGit2Sharp objects can't be used after their repository is disposed.
        private string _first;

        [TestInitialize]
        public void CreateRepository()
        {
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-browser-" + Guid.NewGuid().ToString("N"));
            Repository.Init(_folder, isBare: true);
            using (var repository = new Repository(_folder))
            {
                repository.Refs.UpdateTarget("HEAD", "refs/heads/master");
                var blob = repository.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes("readme")));
                var tree = new TreeDefinition();
                tree.Add("docs/README.md", blob, Mode.NonExecutableFile);
                var signature = new Signature("Tester", "tester@example.com", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
                var first = repository.ObjectDatabase.CreateCommit(signature, signature, "first", repository.ObjectDatabase.CreateTree(tree), new Commit[0], false);
                repository.Refs.Add("refs/heads/master", first.Id);
                _first = first.Sha;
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

        private Commit AddCommit(Repository repository, int day)
        {
            var signature = new Signature("Tester", "tester@example.com", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero));
            var commit = repository.ObjectDatabase.CreateCommit(signature, signature, "day " + day, repository.Head.Tip.Tree, new[] { repository.Head.Tip }, false);
            repository.Refs.UpdateTarget("refs/heads/master", commit.Id.Sha);
            return commit;
        }

        [TestMethod]
        public void AMissingFolderIsNull()
        {
            using (var browser = new RepositoryBrowser(_folder))
            {
                Assert.IsNull(browser.BrowseTree("master", "no-such-folder", out var referenceName));
                Assert.AreEqual("README.md", browser.BrowseTree("master", "docs", out referenceName).Single().Name);
            }
        }

        [TestMethod]
        public void TagsOfTagsAreFollowedAndTagsOfBlobsSkipped()
        {
            using (var repository = new Repository(_folder))
            {
                var signature = new Signature("Tester", "tester@example.com", DateTimeOffset.Now);
                var first = repository.Lookup<Commit>(_first);
                var inner = repository.ApplyTag("inner", _first, signature, "inner");
                repository.Tags.Add("outer", inner.Annotation, signature, "outer");
                repository.Tags.Add("blob-tag", first.Tree["docs/README.md"].Target);
            }
            using (var browser = new RepositoryBrowser(_folder))
            {
                var tags = browser.GetTags("master", 1, 10, out var referenceName, out var total).ToList();
                Assert.AreEqual(1, total);
                Assert.AreEqual(_first, tags.Single().ID);
            }
        }

        [TestMethod]
        public void TagsArePaged()
        {
            using (var repository = new Repository(_folder))
            {
                repository.Tags.Add("t1", _first);
                for (var day = 2; day <= 12; day++)
                {
                    repository.Tags.Add("t" + day, AddCommit(repository, day));
                }
            }
            using (var browser = new RepositoryBrowser(_folder))
            {
                var page1 = browser.GetTags("master", 1, 10, out var referenceName, out var total).ToList();
                var page2 = browser.GetTags("master", 2, 10, out referenceName, out total).ToList();
                Assert.AreEqual(12, total);
                Assert.AreEqual(10, page1.Count);
                Assert.AreEqual(2, page2.Count);
                Assert.AreEqual("day 12", page1.First().Message);
                Assert.AreEqual(_first, page2.Last().ID);
            }
        }
    }
}
