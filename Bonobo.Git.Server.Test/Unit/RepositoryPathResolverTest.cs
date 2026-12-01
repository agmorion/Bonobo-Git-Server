using System;
using System.IO;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Test.MembershipTests.EFTests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    [TestClass]
    public class RepositoryPathResolverTest
    {
        const string Root = @"C:\Bonobo\Repositories";

        private IDatabaseTestConnection _connection;
        private EFRepositoryGroupRepository _groups;
        private RepositoryPathResolver _resolver;

        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqliteTestConnection();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            _groups = new EFRepositoryGroupRepository { CreateContext = () => _connection.GetContext() };
            _resolver = new RepositoryPathResolver { GroupRepository = _groups, RepositoriesRoot = () => Root };
        }

        [TestCleanup]
        public void Cleanup()
        {
            _connection.Dispose();
        }

        private Guid Group(string path, Guid? parent = null)
        {
            var model = new RepositoryGroupModel { Path = path, ParentId = parent };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model));
            return model.Id;
        }

        [TestMethod]
        public void TopLevelRepositoryPathIsItsName()
        {
            var repo = new RepositoryModel { Name = "alpha" };
            Assert.AreEqual("alpha", _resolver.GetFullPath(repo));
            Assert.AreEqual(Path.Combine(Root, "alpha"), _resolver.GetDirectory(repo));
        }

        [TestMethod]
        public void GroupedRepositoryPathIncludesItsGroups()
        {
            var tools = Group("tools");
            var build = Group("build", tools);
            var repo = new RepositoryModel { Name = "scripts", GroupId = build };
            Assert.AreEqual("tools/build/scripts", _resolver.GetFullPath(repo));
            Assert.AreEqual(Path.Combine(Root, "tools", "build", "scripts"), _resolver.GetDirectory(repo));
        }

        [TestMethod]
        public void MissingGroupIsAnError()
        {
            var repo = new RepositoryModel { Name = "orphan", GroupId = Guid.NewGuid() };
            Assert.ThrowsException<InvalidOperationException>(() => _resolver.GetFullPath(repo));
        }

        [TestMethod]
        public void WithoutGroupRepositoryGroupedRepositoryIsAnError()
        {
            var resolver = new RepositoryPathResolver { RepositoriesRoot = () => Root };
            Assert.AreEqual("alpha", resolver.GetFullPath(new RepositoryModel { Name = "alpha" }));
            Assert.ThrowsException<InvalidOperationException>(() => resolver.GetFullPath(new RepositoryModel { Name = "x", GroupId = Guid.NewGuid() }));
        }

        [TestMethod]
        public void RootIsReadOnEveryCall()
        {
            var root = @"C:\one";
            var resolver = new RepositoryPathResolver { RepositoriesRoot = () => root };
            Assert.AreEqual(@"C:\one\r", resolver.GetDirectoryForFullPath("r"));
            root = @"D:\two";
            Assert.AreEqual(@"D:\two\r", resolver.GetDirectoryForFullPath("r"));
        }

        [TestMethod]
        public void FullPathMapsToNestedFolders()
        {
            Assert.AreEqual(Path.Combine(Root, "a", "b", "c"), _resolver.GetDirectoryForFullPath("a/b/c"));
        }

        [TestMethod]
        public void PathsThatCouldEscapeTheRootAreRejected()
        {
            foreach (var bad in new[] { "", " ", "..", "a/../b", "./a", "a//b", "/a", "a/", @"a\b", @"..\x", "C:", @"C:\x", "a/b:c", "a/<b>", " a", "a ", "a|b" })
            {
                Assert.ThrowsException<ArgumentException>(() => _resolver.GetDirectoryForFullPath(bad), "path: '" + bad + "'");
            }
            Assert.ThrowsException<ArgumentException>(() => _resolver.GetDirectoryForFullPath(null));
        }

        [TestMethod]
        public void OrdinaryNamesWithDotsAndDashesAreAccepted()
        {
            Assert.AreEqual(Path.Combine(Root, "my.repo-1"), _resolver.GetDirectoryForFullPath("my.repo-1"));
            Assert.AreEqual(Path.Combine(Root, "g_1", "x.y"), _resolver.GetDirectoryForFullPath("g_1/x.y"));
        }

        [TestMethod]
        public void LocatorUsesTheSameRules()
        {
            var locator = new ConfigurationBasedRepositoryLocator(Root);
            Assert.AreEqual(Path.Combine(Root, "a", "b"), locator.GetRepositoryDirectoryPath("a/b").FullName);
            Assert.ThrowsException<ArgumentException>(() => locator.GetRepositoryDirectoryPath("../outside"));
        }
    }
}
