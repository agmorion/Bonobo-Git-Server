using System;
using System.Configuration;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using MoveResult = Bonobo.Git.Server.Git.MoveResult;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteNestedRepositoryTest : EFNestedRepositoryTest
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
            RemoveRoot();
        }
    }

    [TestClass]
    public class EFSqlServerNestedRepositoryTest : EFNestedRepositoryTest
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
            RemoveRoot();
        }
    }

    /// <summary>Repositories in groups: lookup by full path, push-to-create and the folder synchronizer.</summary>
    public abstract class EFNestedRepositoryTest
    {
        protected IDatabaseTestConnection _connection;
        private string _root;
        private EFRepositoryGroupRepository _groups;
        private EFRepositoryRepository _repos;
        private EFMembershipService _users;
        private RepositoryPermissionService _permissions;
        private RepositoryPathResolver _resolver;
        private PushToCreateService _push;
        private Guid _admin, _fred;

        protected void InitialiseTestObjects()
        {
            var configFileName = Path.Combine(Path.GetTempFileName(), "BonoboTestConfig.xml");
            ConfigurationManager.AppSettings["UserConfiguration"] = configFileName;
            UserConfiguration.InitialiseForTest();

            _root = Path.Combine(Path.GetTempPath(), "BonoboNested-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);

            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _users = new EFMembershipService { CreateContext = ctx };
            _permissions = new RepositoryPermissionService
            {
                Repository = _repos,
                TeamRepository = new EFTeamRepository { CreateContext = ctx },
                RoleProvider = new EFRoleProvider { CreateContext = ctx },
                GroupRepository = _groups,
            };
            _resolver = new RepositoryPathResolver { GroupRepository = _groups, RepositoriesRoot = () => _root };
            _push = new PushToCreateService
            {
                RepositoryRepository = _repos,
                GroupRepository = _groups,
                PermissionService = _permissions,
                MembershipService = _users,
                PathResolver = _resolver,
            };
            new AutomaticUpdater().RunWithContext(_connection.GetContext());

            _admin = _users.GetUserModel("admin").Id;
            _users.CreateUser("fred", "letmein", "Fred", "Blogs", "fred@example.com");
            _fred = _users.GetUserModel("fred").Id;
        }

        protected void RemoveRoot()
        {
            if (_root == null || !Directory.Exists(_root)) return;
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(_root, true);
        }

        private Guid Group(string path, Guid? parent = null)
        {
            var model = new RepositoryGroupModel { Path = path, ParentId = parent };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model));
            return model.Id;
        }

        private Guid Repo(string name, Guid? group = null)
        {
            var model = new RepositoryModel { Name = name, GroupId = group };
            Assert.IsTrue(_repos.Create(model));
            return model.Id;
        }

        private bool IsGitRepository(params string[] parts)
        {
            return LibGit2Sharp.Repository.IsValid(Path.Combine(new[] { _root }.Concat(parts).ToArray()));
        }

        // ---- lookup by full path ----

        [TestMethod]
        public void RepositoriesAreFoundByFullPath()
        {
            var tools = Group("tools");
            var build = Group("build", tools);
            var top = Repo("scripts");
            var nested = Repo("scripts", build);

            Assert.AreEqual(top, _repos.GetRepository("scripts").Id);
            Assert.AreEqual(nested, _repos.GetRepository("tools/build/scripts").Id);
            Assert.AreEqual(nested, _repos.GetRepository("TOOLS/Build/SCRIPTS").Id, "case-insensitive");
            Assert.IsNull(_repos.GetRepository("tools/scripts"));
            Assert.IsNull(_repos.GetRepository("missing/scripts"));
            Assert.IsNull(_repos.GetRepository("/tools/build/scripts"));
            Assert.IsNull(_repos.GetRepository("tools//build/scripts"));
        }

        [TestMethod]
        public void NameIsUniqueChecksTopLevelGroupsToo()
        {
            var tools = Group("tools");
            Repo("inside", tools);
            Assert.IsFalse(_repos.NameIsUnique("Tools", Guid.Empty), "a top-level group has that folder");
            Assert.IsTrue(_repos.NameIsUnique("inside", Guid.Empty), "a repository in a group doesn't block the top level");
        }

        [TestMethod]
        public void NormalizingKeepsTheGroupPath()
        {
            var tools = Group("tools");
            Repo("Scripts", tools);
            Repo("Top");
            Assert.AreEqual("tools/Scripts", Repository.NormalizeRepositoryName("tools/scripts", _repos));
            Assert.AreEqual("Top", Repository.NormalizeRepositoryName("top", _repos));
            Assert.AreEqual("scripts", Repository.NormalizeRepositoryName("scripts", _repos), "a grouped repository isn't found by its bare name");
            Assert.AreEqual("x/y", Repository.NormalizeRepositoryName("x/y", _repos));
        }

        [TestMethod]
        public void PermissionsAreCheckedByFullPath()
        {
            var tools = Group("tools");
            Repo("scripts", tools);
            Assert.IsFalse(_permissions.HasPermission(_fred, "tools/scripts", RepositoryAccessLevel.Pull));
            _groups.SetUserRole(tools, _fred, GroupRole.Reporter);
            Assert.IsTrue(_permissions.HasPermission(_fred, "tools/scripts", RepositoryAccessLevel.Pull));
        }

        // ---- push-to-create ----

        [TestMethod]
        public void PushCreatesATopLevelRepositoryAsBefore()
        {
            Assert.IsNull(_push.TryCreate(_fred, "mine"), "users can't create repositories by default");
            var repo = _push.TryCreate(_admin, "mine");
            Assert.IsNotNull(repo);
            Assert.IsNull(repo.GroupId);
            Assert.IsTrue(IsGitRepository("mine"));
            Assert.AreEqual(repo.Id, _repos.GetRepository("mine").Id);
        }

        [TestMethod]
        public void PushCreatesMissingGroupsAndMakesThePusherOwner()
        {
            UserConfiguration.Current.AllowUserGroupCreation = true;
            var repo = _push.TryCreate(_fred, "a/b/c/repo");
            Assert.IsNotNull(repo);
            Assert.IsTrue(IsGitRepository("a", "b", "c", "repo"));
            Assert.AreEqual("a/b/c/repo", _resolver.GetFullPath(_repos.GetRepository(repo.Id)));

            var a = _groups.GetGroupByPath("a");
            Assert.AreEqual(GroupRole.Owner, _groups.GetUserRoles(a.Id).Single(m => m.MemberId == _fred).Role);
            Assert.AreEqual(0, _groups.GetUserRoles(_groups.GetGroupByPath("a/b").Id).Count, "subgroups inherit, no extra grants");
            Assert.AreEqual(GroupRole.Owner, _permissions.GetGroupRole(_fred, _groups.GetGroupByPath("a/b/c").Id));
            Assert.IsTrue(_permissions.HasPermission(_fred, "a/b/c/repo", RepositoryAccessLevel.Push));
        }

        [TestMethod]
        public void NewTopLevelGroupNeedsPermission()
        {
            Assert.IsNull(_push.TryCreate(_fred, "a/repo"));
            Assert.AreEqual(0, _groups.GetAllGroups().Count, "nothing is created");
            Assert.IsNotNull(_push.TryCreate(_admin, "a/repo"));
        }

        [TestMethod]
        public void NewSubgroupsNeedOwnerOnTheDeepestExistingGroup()
        {
            var a = Group("a");
            _groups.SetUserRole(a, _fred, GroupRole.Maintainer);
            Assert.IsNull(_push.TryCreate(_fred, "a/b/repo"), "Maintainer can't create subgroups");
            Assert.IsNull(_groups.GetGroupByPath("a/b"));

            _groups.SetUserRole(a, _fred, GroupRole.Owner);
            Assert.IsNotNull(_push.TryCreate(_fred, "a/b/repo"));
            Assert.AreEqual(0, _groups.GetUserRoles(_groups.GetGroupByPath("a/b").Id).Count);
        }

        [TestMethod]
        public void NewRepositoryInAnExistingGroupNeedsMaintainer()
        {
            var a = Group("a");
            _groups.SetUserRole(a, _fred, GroupRole.Developer);
            Assert.IsNull(_push.TryCreate(_fred, "a/repo"));
            _groups.SetUserRole(a, _fred, GroupRole.Maintainer);
            Assert.IsNotNull(_push.TryCreate(_fred, "a/repo"));
        }

        [TestMethod]
        public void PushIsRefusedWhenARepositoryIsInTheWay()
        {
            var a = Group("a");
            Repo("b", a);
            Assert.IsNull(_push.TryCreate(_admin, "a/b/repo"), "a/b is a repository, not a group");
            Assert.IsNull(_groups.GetGroupByPath("a/b"));
        }

        [TestMethod]
        public void PushIsRefusedWhenAGroupHasTheRepositoryName()
        {
            var a = Group("a");
            Group("b", a);
            Assert.IsNull(_push.TryCreate(_admin, "a/b"));
            Assert.IsNull(_push.TryCreate(_admin, "a"), "a top-level group has that folder");
        }

        [TestMethod]
        public void PushIsRefusedForInvalidOrTooDeepPaths()
        {
            foreach (var bad in new[] { "a/../b", "a//b", "a/b.git/c", "bad name", "a/trailing.", "a/" + new string('x', 51) })
            {
                Assert.IsNull(_push.TryCreate(_admin, bad), bad);
            }
            var deep = string.Join("/", Enumerable.Range(0, RepositoryGroupRules.MaxDepth + 1).Select(i => "g" + i)) + "/repo";
            Assert.IsNull(_push.TryCreate(_admin, deep));
            Assert.AreEqual(0, _groups.GetAllGroups().Count);
            Assert.AreEqual(0, _repos.GetAllRepositories().Count);
        }

        [TestMethod]
        public void AnonymousUsersCanNotCreate()
        {
            UserConfiguration.Current.AllowUserGroupCreation = true;
            UserConfiguration.Current.AllowUserRepositoryCreation = true;
            Assert.IsNull(_push.TryCreate(Guid.Empty, "repo"));
            Assert.IsNull(_push.TryCreate(Guid.Empty, "a/repo"));
        }

        [TestMethod]
        public void WithoutGroupsOnlyTopLevelRepositoriesAreCreated()
        {
            _push.GroupRepository = null;
            Assert.IsNull(_push.TryCreate(_admin, "a/repo"));
            Assert.IsNotNull(_push.TryCreate(_admin, "repo"));
        }

        // ---- names unique per group ----

        [TestMethod]
        public void NamesAreUniquePerGroup()
        {
            var a = Group("a");
            Group("sub", a);
            var inA = Repo("x", a);
            Repo("x");
            Assert.IsFalse(_repos.NameIsUnique("X", Guid.Empty, a), "a repository in a has that name");
            Assert.IsTrue(_repos.NameIsUnique("x", inA, a), "a repository may keep its own name");
            Assert.IsFalse(_repos.NameIsUnique("sub", Guid.Empty, a), "a subgroup has that path");
            Assert.IsTrue(_repos.NameIsUnique("y", Guid.Empty, a));
            Assert.IsFalse(_repos.NameIsUnique("x", Guid.Empty, null), "the top level has its own x");
            Assert.IsFalse(_repos.NameIsUnique("a", Guid.Empty, null), "top-level group a");
        }

        // ---- group tree ----

        private GroupTreeBuilder Tree()
        {
            return new GroupTreeBuilder { GroupRepository = _groups, PermissionService = _permissions };
        }

        [TestMethod]
        public void TreeShowsGroupsAboveAVisibleRepository()
        {
            var a = Group("a");
            var b = Group("b", a);
            var c = Group("c", b);
            Group("other");
            var x = Repo("x", c);
            Repo("hidden", b);
            var repo = _repos.GetRepository(x);
            repo.Users = new[] { _users.GetUserModel(_fred) };
            _repos.Update(repo);

            var tree = Tree().Build(_fred);
            CollectionAssert.AreEquivalent(new[] { a, b, c }, tree.Keys.ToArray(), "'other' is hidden");
            Assert.IsNull(tree[a].Role);
            Assert.AreEqual("a/b/c", tree[c].FullPath);
            Assert.AreEqual(b, tree[a].Subgroups.Single().Group.Id);
            Assert.AreEqual(0, tree[b].Repositories.Count, "repositories fred can't pull are not listed");
            Assert.AreEqual("x", tree[c].Repositories.Single().Name);
            Assert.AreEqual(1, GroupTreeBuilder.TopLevel(tree).Count);
        }

        [TestMethod]
        public void TreeShowsGroupsWithARoleAndTheirContents()
        {
            var a = Group("a");
            var b = Group("b", a);
            var other = Group("other");
            Repo("r", b);
            _groups.SetUserRole(a, _fred, GroupRole.Reporter);

            var tree = Tree().Build(_fred);
            CollectionAssert.AreEquivalent(new[] { a, b }, tree.Keys.ToArray());
            Assert.AreEqual(GroupRole.Reporter, tree[b].Role, "inherited");
            Assert.AreEqual(1, tree[b].Repositories.Count);
            Assert.IsFalse(tree.ContainsKey(other));
        }

        [TestMethod]
        public void AdministratorsSeeEveryGroup()
        {
            var a = Group("a");
            var empty = Group("empty", a);
            var tree = Tree().Build(_admin);
            Assert.AreEqual(GroupRole.Owner, tree[empty].Role);
            Assert.IsTrue(tree[empty].IsEmpty);
            Assert.AreEqual(0, Tree().Build(Guid.Empty).Count, "anonymous users see no groups");
        }

        [TestMethod]
        public void GroupIconsAreStoredAndRemoved()
        {
            var a = Group("a");
            var group = _groups.GetGroup(a);
            group.Logo = new byte[] { 1, 2, 3 };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Update(group));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, _groups.GetGroup(a).Logo);

            group = _groups.GetGroup(a);
            group.Logo = null;
            group.Description = "kept icon";
            _groups.Update(group);
            Assert.IsNotNull(_groups.GetGroup(a).Logo, "no new icon keeps the old one");

            group.RemoveLogo = true;
            _groups.Update(group);
            Assert.IsNull(_groups.GetGroup(a).Logo);
        }

        // ---- moves, renames and redirects ----

        private EFRepositoryRedirectRepository Redirects()
        {
            return new EFRepositoryRedirectRepository { CreateContext = () => _connection.GetContext() };
        }

        private RepositoryMoveService Mover()
        {
            return new RepositoryMoveService { RepositoryRepository = _repos, GroupRepository = _groups, RedirectRepository = Redirects(), PathResolver = _resolver };
        }

        /// <summary>A repository in the database with a real bare git repository in its folder.</summary>
        private Guid RepoOnDisk(string name, Guid? group = null)
        {
            var id = Repo(name, group);
            LibGit2Sharp.Repository.Init(_resolver.GetDirectory(_repos.GetRepository(id)), true);
            return id;
        }

        private string PathOf(Guid repo)
        {
            return _resolver.GetFullPath(_repos.GetRepository(repo));
        }

        [TestMethod]
        public void RenamingARepositoryMovesItsFolderAndLeavesARedirect()
        {
            var a = Group("a");
            var id = RepoOnDisk("old", a);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, a, "new"));
            Assert.AreEqual("a/new", PathOf(id));
            Assert.IsTrue(IsGitRepository("a", "new"));
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "a", "old")));
            Assert.AreEqual(id, Redirects().Find("a/old.git"));
        }

        [TestMethod]
        public void MovingARepositoryTwiceRedirectsEveryOldPath()
        {
            var a = Group("a");
            var b = Group("b");
            var id = RepoOnDisk("r", a);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, b));
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, null));
            Assert.AreEqual("r", PathOf(id));
            Assert.IsTrue(IsGitRepository("r"));
            Assert.AreEqual(id, Redirects().Find("a/r"));
            Assert.AreEqual(id, Redirects().Find("b/r"));

            // Moving back to a/r makes that path live again, so its redirect goes.
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, a));
            Assert.IsNull(Redirects().Find("a/r"));
            CollectionAssert.AreEquivalent(new[] { "b/r", "r" }, Redirects().GetForRepository(id).Select(r => r.OldPath).ToArray());
        }

        [TestMethod]
        public void MovesAndRenamesRefuseAnotherRepositorysOldPath()
        {
            var a = Group("a");
            var b = Group("b");
            var moved = RepoOnDisk("app", a);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(moved, a, "app2"));
            var other = RepoOnDisk("app", b);
            var x = RepoOnDisk("x", a);

            var mover = Mover();
            Assert.AreEqual(MoveResult.OldPathOfAnother, mover.MoveRepository(other, a), "a move onto a/app");
            Assert.AreEqual("a/app", mover.BlockedOldPath);
            Assert.AreEqual(MoveResult.OldPathOfAnother, Mover().MoveRepository(x, a, "app"), "a rename onto a/app");
            Assert.AreEqual(moved, Redirects().Find("a/app"), "the redirect is kept");
            Assert.AreEqual("b/app", PathOf(other));
            Assert.AreEqual("a/x", PathOf(x));
            Assert.IsTrue(IsGitRepository("b", "app"));
            Assert.IsTrue(IsGitRepository("a", "x"));

            // The repository the old path belongs to may go back to it.
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(moved, a, "app"));
            Assert.IsNull(Redirects().Find("a/app"));
        }

        [TestMethod]
        public void GroupChangesRefuseAnotherRepositorysOldPath()
        {
            var c = Group("c");
            var moved = RepoOnDisk("r", c);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(moved, null));
            Assert.AreEqual(MoveResult.Success, Mover().RenameGroup(c, "d"));
            var b = Group("b");
            var inside = RepoOnDisk("r", b);

            // Renaming b to c would put b/r at c/r, the old path of the other repository.
            var mover = Mover();
            Assert.AreEqual(MoveResult.OldPathOfAnother, mover.RenameGroup(b, "c"));
            Assert.AreEqual("c/r", mover.BlockedOldPath);
            Assert.AreEqual("b/r", PathOf(inside));
            Assert.IsTrue(IsGitRepository("b", "r"));
            Assert.AreEqual(moved, Redirects().Find("c/r"));

            // Moving b below d would put it at d/b/r: fine.
            Assert.AreEqual(MoveResult.Success, Mover().MoveGroup(b, c));
            Assert.AreEqual("d/b/r", PathOf(inside));
        }

        [TestMethod]
        public void ChangingOnlyTheCaseOfANameWorks()
        {
            var id = RepoOnDisk("Mixed");
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, null, "mixed"));
            Assert.AreEqual("mixed", _repos.GetRepository(id).Name);
            Assert.AreEqual("mixed", new DirectoryInfo(_root).GetDirectories().Single().Name);
            Assert.AreEqual(0, Redirects().GetForRepository(id).Count, "the path is the same, so no redirect");
        }

        [TestMethod]
        public void MovesThatWouldClashChangeNothing()
        {
            var a = Group("a");
            var id = RepoOnDisk("r", a);
            Repo("taken");
            Assert.AreEqual(MoveResult.NameInUse, Mover().MoveRepository(id, null, "taken"));
            Group("sub", a);
            Assert.AreEqual(MoveResult.NameInUse, Mover().MoveRepository(id, a, "sub"), "a group has that path");
            Directory.CreateDirectory(Path.Combine(_root, "stray"));
            Assert.AreEqual(MoveResult.FolderInUse, Mover().MoveRepository(id, null, "stray"));
            Assert.AreEqual(MoveResult.InvalidName, Mover().MoveRepository(id, a, "bad name"));
            Assert.AreEqual("a/r", PathOf(id));
            Assert.IsTrue(IsGitRepository("a", "r"));
            Assert.AreEqual(0, Redirects().GetForRepository(id).Count);
        }

        [TestMethod]
        public void AFolderThatCantBeMovedLeavesTheDatabaseUnchanged()
        {
            var id = RepoOnDisk("locked");
            using (File.Open(Path.Combine(_root, "locked", "HEAD"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.AreEqual(MoveResult.FolderError, Mover().MoveRepository(id, null, "moved"));
            }
            Assert.AreEqual("locked", _repos.GetRepository(id).Name);
            Assert.IsTrue(IsGitRepository("locked"));
            Assert.IsNull(Redirects().Find("locked"));
        }

        [TestMethod]
        public void RenamingAGroupMovesEverythingBelowIt()
        {
            var tools = Group("tools");
            var build = Group("build", tools);
            var top = RepoOnDisk("top", tools);
            var deep = RepoOnDisk("deep", build);

            Assert.AreEqual(MoveResult.Success, Mover().RenameGroup(tools, "kit"));
            Assert.AreEqual("kit/top", PathOf(top));
            Assert.AreEqual("kit/build/deep", PathOf(deep));
            Assert.IsTrue(IsGitRepository("kit", "build", "deep"));
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "tools")));
            Assert.AreEqual(top, Redirects().Find("tools/top"));
            Assert.AreEqual(deep, Redirects().Find("tools/build/deep"));
        }

        [TestMethod]
        public void MovingAGroupMovesItsFolderAndRedirects()
        {
            var a = Group("a");
            var b = Group("b");
            var sub = Group("sub", a);
            var r = RepoOnDisk("r", sub);

            Assert.AreEqual(MoveResult.Success, Mover().MoveGroup(sub, b));
            Assert.AreEqual("b/sub/r", PathOf(r));
            Assert.IsTrue(IsGitRepository("b", "sub", "r"));
            Assert.AreEqual(r, Redirects().Find("a/sub/r"));

            Assert.AreEqual(MoveResult.Success, Mover().MoveGroup(sub, null));
            Assert.AreEqual("sub/r", PathOf(r));
            Assert.AreEqual(r, Redirects().Find("a/sub/r"), "the first old path still redirects");
            Assert.AreEqual(r, Redirects().Find("b/sub/r"));
        }

        [TestMethod]
        public void AGroupCantMoveIntoItself()
        {
            var a = Group("a");
            var b = Group("b", a);
            Assert.AreEqual(MoveResult.WouldCreateCycle, Mover().MoveGroup(a, b));
            Assert.AreEqual(MoveResult.WouldCreateCycle, Mover().MoveGroup(a, a));
            Group("b");
            Assert.AreEqual(MoveResult.NameInUse, Mover().MoveGroup(b, null), "a top-level group b exists");
            Assert.AreEqual("a/b", _groups.GetFullPath(b));
        }

        [TestMethod]
        public void AGroupMoveWithAStrayFolderInTheWayChangesNothing()
        {
            var a = Group("a");
            var r = RepoOnDisk("r", a);
            Directory.CreateDirectory(Path.Combine(_root, "z"));
            Assert.AreEqual(MoveResult.FolderInUse, Mover().RenameGroup(a, "z"));
            Assert.AreEqual("a", _groups.GetGroup(a).Path);
            Assert.IsTrue(IsGitRepository("a", "r"));
        }

        [TestMethod]
        public void ANewRepositoryAtAnOldPathTakesItOver()
        {
            var id = RepoOnDisk("first");
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, null, "second"));
            Assert.AreEqual(id, Redirects().Find("first"));
            Repo("FIRST");
            Assert.IsNull(Redirects().Find("first"));
        }

        // ---- converting old labels into groups ----

        private Guid Labelled(string name, string label)
        {
            var model = new RepositoryModel { Name = name, Group = label };
            Assert.IsTrue(_repos.Create(model));
            LibGit2Sharp.Repository.Init(Path.Combine(_root, name), true);
            return model.Id;
        }

        private GroupLabelConverter Converter()
        {
            return new GroupLabelConverter { RepositoryRepository = _repos, GroupRepository = _groups, Mover = Mover() };
        }

        [TestMethod]
        public void LabelsBecomeGroupsAndRepositoriesMoveIntoThem()
        {
            var a = Labelled("a", "Team Alpha");
            var b = Labelled("b", "team alpha");
            var c = Labelled("c", "Team Alpha");
            var plain = Labelled("plain", null);

            Assert.AreEqual(3, Converter().Run());

            var group = _groups.GetChildGroups(null).Single();
            Assert.AreEqual("Team Alpha", group.Name, "the most used spelling names the group");
            Assert.AreEqual("Team-Alpha", group.Path);
            foreach (var id in new[] { a, b, c })
            {
                var repo = _repos.GetRepository(id);
                Assert.AreEqual(group.Id, repo.GroupId);
                Assert.IsNull(repo.Group, "the label is cleared");
                Assert.IsTrue(IsGitRepository("Team-Alpha", repo.Name));
            }
            Assert.AreEqual(a, Redirects().Find("a"), "old clones of a keep working");
            Assert.IsNull(_repos.GetRepository(plain).GroupId);
            Assert.AreEqual(0, _groups.GetUserRoles(group.Id).Count, "no memberships are created");

            Assert.AreEqual(0, Converter().Run(), "a second run does nothing");
            Assert.AreEqual(1, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void LabelPathsAreMadeValidAndUnique()
        {
            Assert.AreEqual("tools-2024-co", GroupLabelConverter.PathFromLabel("tools/2024 & co!"));
            Assert.AreEqual("release", GroupLabelConverter.PathFromLabel("release.git"));
            Assert.AreEqual("group", GroupLabelConverter.PathFromLabel("!!!"));
            Assert.AreEqual("x.y_z", GroupLabelConverter.PathFromLabel("  x.y_z  "));

            Repo("taken");
            var r = Labelled("r", "taken");
            Converter().Run();
            Assert.AreEqual("taken-2/r", PathOf(r), "a top-level repository already has the path");
        }

        [TestMethod]
        public void ALabelMatchingAnExistingGroupUsesIt()
        {
            var existing = _groups.GetGroup(Group("demo-kit"));
            existing.Name = "Demo Tools";
            _groups.Update(existing);
            var r = Labelled("r", "demo tools");
            Converter().Run();
            Assert.AreEqual(existing.Id, _repos.GetRepository(r).GroupId);
            Assert.AreEqual(1, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void AGroupWithMembersIsNotReusedForALabel()
        {
            var existing = Group("Team");
            _groups.SetUserRole(existing, _fred, GroupRole.Reporter);
            var r = Labelled("r", "Team");
            Converter().Run();
            var repo = _repos.GetRepository(r);
            Assert.AreNotEqual(existing, repo.GroupId, "fred must not gain access to r");
            Assert.AreEqual("Team-2/r", PathOf(r));
            Assert.IsFalse(_permissions.HasPermission(_fred, r, RepositoryAccessLevel.Pull));
        }

        [TestMethod]
        public void LongLabelsGiveShortPaths()
        {
            var path = GroupLabelConverter.PathFromLabel(new string('x', 200));
            Assert.AreEqual(GroupLabelConverter.MaxLabelPathLength, path.Length);
        }

        [TestMethod]
        public void PathsTooLongForWindowsAreRefused()
        {
            var deep = string.Join("/", Enumerable.Range(0, 5).Select(i => new string((char)('a' + i), 40)));
            Assert.IsFalse(_resolver.IsUsable(deep));
            Assert.IsTrue(_resolver.IsUsable("short/path"));
            Assert.ThrowsException<ArgumentException>(() => _resolver.GetDirectoryForFullPath(deep));
            Assert.IsNull(_push.TryCreate(_admin, deep + "/repo"), "push-to-create refuses it before creating anything");
            Assert.AreEqual(0, _groups.GetAllGroups().Count);

            var a = Group(new string('a', 100));
            var id = RepoOnDisk("r");
            Assert.AreEqual(MoveResult.PathTooLong, Mover().MoveRepository(id, a, new string('n', 50)), "temp root + 100 + 50 characters is over the limit");
            // The longest group path that still leaves room for "\r" below the temp root.
            var room = RepositoryPathResolver.MaxDirectoryLength - Path.GetFullPath(_root).Length - "\\".Length - "\\r".Length;
            var b = Group(new string('b', room));
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(id, b), "exactly at the limit");
            Assert.AreEqual(MoveResult.PathTooLong, Mover().MoveGroup(b, a), "everything below must still fit");
            Assert.AreEqual("r", _repos.GetRepository(id).Name);
        }

        [TestMethod]
        public void GroupPathsCanBeLoadedOnce()
        {
            var a = Group("a");
            var b = Group("b", a);
            var paths = _resolver.GetGroupPaths();
            Assert.AreEqual("a/b", paths[b]);
            Assert.AreEqual("a/b/x", _resolver.GetFullPath(new RepositoryModel { Name = "x", GroupId = b }, paths));
            Assert.AreEqual("x", _resolver.GetFullPath(new RepositoryModel { Name = "x" }, paths));
        }

        [TestMethod]
        public void ARepositoryThatCantMoveKeepsItsLabel()
        {
            var g = Group("Team");
            Repo("dup", g);
            var r = Labelled("dup", "Team");
            Assert.AreEqual(0, Converter().Run());
            Assert.AreEqual("Team", _repos.GetRepository(r).Group);
            Assert.IsNull(_repos.GetRepository(r).GroupId);
            Assert.IsTrue(IsGitRepository("dup"));
        }

        // ---- synchronizer ----

        private void InitOnDisk(params string[] parts)
        {
            LibGit2Sharp.Repository.Init(Path.Combine(new[] { _root }.Concat(parts).ToArray()), true);
        }

        [TestMethod]
        public void SynchronizerFindsRepositoriesInGroupFolders()
        {
            var tools = Group("tools");
            InitOnDisk("top");
            InitOnDisk("tools", "inexisting");
            InitOnDisk("new", "sub", "deep");
            Directory.CreateDirectory(Path.Combine(_root, "empty", "folder"));

            new RepositorySynchronizer(_repos, _groups, () => _root).Run();

            Assert.IsNull(_repos.GetRepository("top").GroupId);
            Assert.AreEqual(tools, _repos.GetRepository("tools/inexisting").GroupId);
            Assert.IsNotNull(_repos.GetRepository("new/sub/deep"));
            Assert.IsNull(_groups.GetGroupByPath("empty"), "folders without repositories don't become groups");
            Assert.AreEqual(0, _groups.GetUserRoles(_groups.GetGroupByPath("new").Id).Count, "new groups get no members");

            // A second run adds nothing.
            var count = _repos.GetAllRepositories().Count;
            new RepositorySynchronizer(_repos, _groups, () => _root).Run();
            Assert.AreEqual(count, _repos.GetAllRepositories().Count);
            Assert.AreEqual(3, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void SynchronizerDoesNotLookInsideRepositories()
        {
            InitOnDisk("outer");
            InitOnDisk("outer", "inner");
            new RepositorySynchronizer(_repos, _groups, () => _root).Run();
            Assert.IsNotNull(_repos.GetRepository("outer"));
            Assert.IsNull(_repos.GetRepository("outer/inner"));
            Assert.AreEqual(0, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void SynchronizerWithoutGroupsSearchesTheTopLevelOnly()
        {
            InitOnDisk("top");
            InitOnDisk("g", "nested");
            new RepositorySynchronizer(_repos, null, () => _root).Run();
            Assert.IsNotNull(_repos.GetRepository("top"));
            Assert.AreEqual(1, _repos.GetAllRepositories().Count);
        }

        [TestMethod]
        public void PushToCreateDoesNotTakeOverAnOldPath()
        {
            var a = Group("a");
            var b = Group("b");
            var moved = RepoOnDisk("r", a);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(moved, b));
            _push.RedirectRepository = Redirects();

            Assert.IsTrue(_push.IsOldPath("a/r"));
            Assert.IsTrue(_push.IsOldPath("A/R.git"), "matched like git URLs: any case, with or without .git");
            Assert.IsFalse(_push.IsOldPath("a/other"));
            Assert.IsNull(_push.TryCreate(_admin, "a/r"), "not even an administrator takes the path by pushing");
            Assert.AreEqual(moved, Redirects().Find("a/r"), "the redirect is kept");

            // Once the old path is removed from the repository, the address is free again.
            Redirects().Remove("a/r");
            Assert.IsFalse(_push.IsOldPath("a/r"));
            Assert.IsNotNull(_push.TryCreate(_admin, "a/r"));
        }

        // ---- batch moves ----

        private BatchMoveService Batch()
        {
            return new BatchMoveService { RepositoryRepository = _repos, GroupRepository = _groups, PermissionService = _permissions, PathResolver = _resolver, Mover = Mover() };
        }

        private static MoveItem R(Guid id) { return new MoveItem { Kind = MoveItemKind.Repository, Id = id }; }
        private static MoveItem G(Guid id) { return new MoveItem { Kind = MoveItemKind.Group, Id = id }; }

        [TestMethod]
        public void BatchMovesRepositoriesAndGroupsTogether()
        {
            var a = Group("a");
            var sub = Group("sub", a);
            var b = Group("b");
            var r1 = RepoOnDisk("r1", a);
            var inner = RepoOnDisk("inner", sub);
            var top = RepoOnDisk("top");

            var result = Batch().Move(_admin, new[] { R(r1), G(sub), R(top) }, b);

            Assert.IsTrue(result.Checked);
            Assert.AreEqual(3, result.Moved.Count);
            Assert.AreEqual(0, result.NotMoved.Count);
            Assert.AreEqual("b/r1", PathOf(r1));
            Assert.AreEqual("b/sub/inner", PathOf(inner));
            Assert.AreEqual("b/top", PathOf(top));
            Assert.IsTrue(IsGitRepository("b", "sub", "inner"));
            Assert.IsTrue(IsGitRepository("b", "top"));
            Assert.AreEqual(inner, Redirects().Find("a/sub/inner"));
            Assert.AreEqual(top, Redirects().Find("top"));
            var groupEntry = result.Plan.Items.Single(i => i.Kind == MoveItemKind.Group);
            Assert.AreEqual("a/sub", groupEntry.OldPath);
            Assert.AreEqual("b/sub", groupEntry.NewPath);
            Assert.AreEqual(1, groupEntry.RepositoriesInside);
        }

        [TestMethod]
        public void BatchMovesRefuseAnotherRepositorysOldPath()
        {
            var a = Group("a");
            var b = Group("b");
            var moved = RepoOnDisk("app", a);
            Assert.AreEqual(MoveResult.Success, Mover().MoveRepository(moved, null, "app2"));
            var fine = RepoOnDisk("fine", b);
            var other = RepoOnDisk("app", b);

            var result = Batch().Move(_admin, new[] { R(fine), R(other) }, a);

            Assert.IsFalse(result.Checked);
            Assert.AreEqual(0, result.Moved.Count);
            StringAssert.Contains(result.Plan.Items.Single(i => i.Id == other).Problem, "a/app");
            Assert.IsNull(result.Plan.Items.Single(i => i.Id == fine).Problem);
            Assert.AreEqual("b/app", PathOf(other));
            Assert.AreEqual(moved, Redirects().Find("a/app"));
        }

        [TestMethod]
        public void BatchMovesNothingIfOneItemClashesAtTheDestination()
        {
            var a = Group("a");
            var b = Group("b");
            var fine = RepoOnDisk("fine", a);
            var clash = RepoOnDisk("clash", a);
            RepoOnDisk("clash", b);

            var result = Batch().Move(_admin, new[] { R(fine), R(clash) }, b);

            Assert.IsFalse(result.Checked);
            Assert.AreEqual(0, result.Moved.Count);
            Assert.AreEqual("a/fine", PathOf(fine), "nothing moves when any check fails");
            Assert.IsNull(result.Plan.Items.Single(i => i.Id == fine).Problem);
            Assert.AreEqual(Resources.Move_NameInUse, result.Plan.Items.Single(i => i.Id == clash).Problem);
        }

        [TestMethod]
        public void BatchFindsNameClashesWithinTheSelection()
        {
            var a = Group("a");
            var c = Group("c");
            var b = Group("b");
            var x1 = Repo("x", a);
            var x2 = Group("X", c);

            var plan = Batch().Check(_admin, new[] { R(x1), G(x2) }, b);

            Assert.IsFalse(plan.CanMove);
            Assert.IsTrue(plan.Items.All(i => i.Problem == Resources.BatchMove_SameNameInSelection));
        }

        [TestMethod]
        public void BatchMovesItemsInsideASelectedGroupWithTheirGroup()
        {
            var a = Group("a");
            var sub = Group("sub", a);
            var b = Group("b");
            var r = RepoOnDisk("r", sub);

            var result = Batch().Move(_admin, new[] { G(a), G(sub), R(r) }, b);

            Assert.IsTrue(result.Checked);
            Assert.AreEqual(1, result.Moved.Count);
            CollectionAssert.AreEquivalent(new[] { sub, r }, result.Plan.MovingWithTheirGroup.Select(i => i.Id).ToArray());
            Assert.AreEqual("b/a/sub/r", PathOf(r));
        }

        [TestMethod]
        public void BatchRefusesToMoveAGroupIntoItselfOrBelowItself()
        {
            var a = Group("a");
            var sub = Group("sub", a);

            Assert.AreEqual(Resources.Move_WouldCreateCycle, Batch().Check(_admin, new[] { G(a) }, sub).Items.Single().Problem);
            Assert.AreEqual(Resources.Move_WouldCreateCycle, Batch().Check(_admin, new[] { G(sub) }, sub).Items.Single().Problem);
        }

        [TestMethod]
        public void BatchRefusesGroupsThatWouldBeTooDeep()
        {
            Guid? parent = null;
            for (int i = 0; i < RepositoryGroupRules.MaxDepth; i++)
            {
                parent = Group("d" + i, parent);
            }
            var other = Group("other");
            var child = Group("child", other);

            // other (2 levels) below the deepest group would be 21 + 1 levels.
            Assert.AreEqual(Resources.Group_TooDeep, Batch().Check(_admin, new[] { G(other) }, parent).Items.Single().Problem);
            Assert.AreEqual(Resources.Group_TooDeep, Batch().Check(_admin, new[] { G(child) }, parent).Items.Single().Problem);
        }

        [TestMethod]
        public void BatchReportsItemsAlreadyThere()
        {
            var a = Group("a");
            var r = Repo("r", a);
            var plan = Batch().Check(_admin, new[] { R(r) }, a);
            Assert.IsFalse(plan.CanMove);
            Assert.AreEqual(1, plan.AlreadyThere.Count);
            Assert.AreEqual(Resources.BatchMove_NothingToMove, plan.Problems.Single());
        }

        [TestMethod]
        public void BatchRefusesAStrayFolderAtTheDestination()
        {
            var a = Group("a");
            var b = Group("b");
            var r = RepoOnDisk("r", a);
            Directory.CreateDirectory(Path.Combine(_root, "b", "r"));
            Assert.AreEqual(Resources.Move_FolderInUse, Batch().Check(_admin, new[] { R(r) }, b).Items.Single().Problem);
        }

        [TestMethod]
        public void BatchChecksPermissions()
        {
            var a = Group("a");
            var sub = Group("sub", a);
            var b = Group("b");
            var r = Repo("r", a);
            _groups.SetUserRole(a, _fred, GroupRole.Owner);

            // No role on b: neither repositories nor groups may go there.
            var plan = Batch().Check(_fred, new[] { R(r), G(sub) }, b);
            Assert.AreEqual(Resources.BatchMove_DestinationNotFound, plan.Problems.Single(), "fred can't see b");

            // Maintainer on b: repositories yes, groups no.
            _groups.SetUserRole(b, _fred, GroupRole.Maintainer);
            plan = Batch().Check(_fred, new[] { R(r), G(sub) }, b);
            Assert.IsNull(plan.Items.Single(i => i.Id == r).Problem);
            Assert.AreEqual(Resources.BatchMove_DestinationNotAllowedForGroups, plan.Items.Single(i => i.Id == sub).Problem);

            // Owner on b: both.
            _groups.SetUserRole(b, _fred, GroupRole.Owner);
            Assert.IsTrue(Batch().Check(_fred, new[] { R(r), G(sub) }, b).CanMove);

            // Only Developer where the items are: may not move them out.
            _groups.SetUserRole(a, _fred, GroupRole.Developer);
            plan = Batch().Check(_fred, new[] { R(r), G(sub) }, b);
            Assert.IsTrue(plan.Items.All(i => i.Problem == Resources.BatchMove_NotAllowed));

            // Top level: fred may create neither top-level repositories nor groups.
            _groups.SetUserRole(a, _fred, GroupRole.Owner);
            plan = Batch().Check(_fred, new[] { R(r), G(sub) }, null);
            Assert.AreEqual(Resources.BatchMove_DestinationNotAllowedForRepositories, plan.Items.Single(i => i.Id == r).Problem);
            Assert.AreEqual(Resources.BatchMove_DestinationNotAllowedForGroups, plan.Items.Single(i => i.Id == sub).Problem);
        }

        [TestMethod]
        public void BatchDoesNotRevealItemsTheUserCanNotSee()
        {
            var a = Group("a");
            var hidden = Group("hidden");
            var secret = Repo("secret", hidden);
            _groups.SetUserRole(a, _fred, GroupRole.Owner);

            var plan = Batch().Check(_fred, new[] { R(secret), G(hidden) }, a);
            Assert.IsTrue(plan.Items.All(i => i.Problem == Resources.Move_NotFound && i.Name == "?" && i.OldPath == "?"));
        }

        [TestMethod]
        public void BatchMoveToTheTopLevelKeepsAnOwner()
        {
            var a = Group("a");
            var sub = Group("sub", a);
            var result = Batch().Move(_admin, new[] { G(sub) }, null);
            Assert.AreEqual(1, result.Moved.Count);
            Assert.IsNull(_groups.GetGroup(sub).ParentId);
            Assert.AreEqual(GroupRole.Owner, _groups.GetUserRoles(sub).Single(m => m.MemberId == _admin).Role);
        }

        [TestMethod]
        public void BatchKeepsEarlierMovesWhenALaterOneFails()
        {
            var a = Group("a");
            var b = Group("b");
            var first = RepoOnDisk("first", a);
            var locked = RepoOnDisk("locked", a);
            var lockFile = Path.Combine(_root, "a", "locked", "lock.txt");
            File.WriteAllText(lockFile, "x");

            BatchMoveResult result;
            using (new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                result = Batch().Move(_admin, new[] { R(first), R(locked) }, b);
            }

            Assert.IsTrue(result.Checked);
            Assert.AreEqual(first, result.Moved.Single().Id);
            Assert.AreEqual(locked, result.NotMoved.Single().Id);
            Assert.AreEqual(Resources.Move_FolderError, result.NotMoved.Single().Problem);
            Assert.AreEqual("b/first", PathOf(first));
            Assert.AreEqual("a/locked", PathOf(locked), "the failed move was undone");
            Assert.IsTrue(IsGitRepository("a", "locked"));
        }
    }
}
