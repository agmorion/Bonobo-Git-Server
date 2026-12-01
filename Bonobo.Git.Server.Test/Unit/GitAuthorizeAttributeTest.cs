using System;
using Bonobo.Git.Server.App_Start;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    [TestClass]
    public class GitAuthorizeAttributeTest
    {
        [TestMethod]
        public void GetRepoPathTest()
        {
            var repo = GitAuthorizeAttribute.GetRepoPath("/other/test.git/info/refs", "/other");
            Assert.AreEqual("test", repo);
            repo = GitAuthorizeAttribute.GetRepoPath("/test.git/info/refs", "/");
            Assert.AreEqual("test", repo);
        }

        [TestMethod]
        public void GetRepoPathKeepsGroups()
        {
            Assert.AreEqual("tools/build/scripts", GitAuthorizeAttribute.GetRepoPath("/BonoboPlus/tools/build/scripts.git/info/refs", "/BonoboPlus"));
            Assert.AreEqual("tools/scripts", GitAuthorizeAttribute.GetRepoPath("/bonoboplus/tools/scripts.git/git-receive-pack", "/BonoboPlus"), "the application path is case-insensitive");
            Assert.AreEqual("a/b", GitAuthorizeAttribute.GetRepoPath("/a/b.git", "/"));
        }

        [TestMethod]
        public void GetRepoPathIsNotFooledByGitInNames()
        {
            Assert.AreEqual("my.github.io/site", GitAuthorizeAttribute.GetRepoPath("/my.github.io/site.git/info/refs", "/"));
            Assert.AreEqual("a.git", GitAuthorizeAttribute.GetRepoPath("/a.git.git/info/refs", "/"));
            Assert.AreEqual("other/x", GitAuthorizeAttribute.GetRepoPath("/other/other/x.git/info/refs", "/other"), "only the leading application path is removed");
            Assert.IsNull(GitAuthorizeAttribute.GetRepoPath("/Repository/Index", "/"));
        }
    }

    [TestClass]
    public class GitRouteTest
    {
        private static void AssertParses(string path, string repository, string endpoint)
        {
            string r, e;
            Assert.IsTrue(GitRoute.TryParse(path, out r, out e), path);
            Assert.AreEqual(repository, r, path);
            Assert.AreEqual(endpoint, e, path);
        }

        [TestMethod]
        public void GitUrlsAreParsed()
        {
            AssertParses("~/repo.git/info/refs", "repo", GitRoute.InfoRefs);
            AssertParses("~/a/b/c/repo.git/git-upload-pack", "a/b/c/repo", GitRoute.UploadPack);
            AssertParses("~/a/repo.git/git-receive-pack", "a/repo", GitRoute.ReceivePack);
            AssertParses("~/a/repo.git", "a/repo", GitRoute.BaseUrl);
            AssertParses("~/Repo.GIT/info/refs", "Repo", GitRoute.InfoRefs);
            AssertParses("~/a/repo.git/", "a/repo", GitRoute.BaseUrl);
            AssertParses("~/Repository/sub/x.git/info/refs", "Repository/sub/x", GitRoute.InfoRefs);
        }

        [TestMethod]
        public void OtherUrlsAreNotGitUrls()
        {
            string r, e;
            foreach (var path in new[] { "~/", "~/Repository/Index", "~/.git", "~/repo.git/other", "~/repo.gitx", "~/Content/site.css",
                "~/Repository/0b9a3a2e-1c2d-4e5f-8a9b-0c1d2e3f4a5b/master/Tree/vendor.git",
                "~/Repository/0b9a3a2e-1c2d-4e5f-8a9b-0c1d2e3f4a5b/master/Blob/x.git" })
            {
                Assert.IsFalse(GitRoute.TryParse(path, out r, out e), path);
            }
        }
    }
}
