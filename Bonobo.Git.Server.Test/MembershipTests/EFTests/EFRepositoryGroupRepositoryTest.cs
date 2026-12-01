using System;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteRepositoryGroupRepositoryTest : EFRepositoryGroupRepositoryTest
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
    public class EFSqlServerRepositoryGroupRepositoryTest : EFRepositoryGroupRepositoryTest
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

    public abstract class EFRepositoryGroupRepositoryTest
    {
        protected IDatabaseTestConnection _connection;
        private EFRepositoryGroupRepository _groups;
        private EFRepositoryRedirectRepository _redirects;
        private EFRepositoryRepository _repos;
        private EFMembershipService _users;
        private EFTeamRepository _teams;

        protected void InitialiseTestObjects()
        {
            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            _redirects = new EFRepositoryRedirectRepository { CreateContext = ctx };
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _users = new EFMembershipService { CreateContext = ctx };
            _teams = new EFTeamRepository { CreateContext = ctx };
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
        }

        // ---- helpers ----

        private RepositoryGroupModel Group(string path, RepositoryGroupModel parent = null)
        {
            var model = new RepositoryGroupModel { Path = path, Name = path, ParentId = parent?.Id };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model), "creating group " + path);
            return model;
        }

        private bool CreateRepo(string name, Guid? groupId = null)
        {
            return _repos.Create(new RepositoryModel { Name = name, GroupId = groupId });
        }

        private Guid User(string name)
        {
            _users.CreateUser(name, "letmein", name, "Surname", name + "@example.com");
            return _users.GetUserModel(name).Id;
        }

        private Guid Team(string name)
        {
            var team = new TeamModel { Name = name };
            Assert.IsTrue(_teams.Create(team));
            return team.Id;
        }

        // ---- groups and paths ----

        [TestMethod]
        public void NewDatabaseHasNoGroups()
        {
            Assert.AreEqual(0, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void TopLevelGroupCanBeCreatedAndFoundByPathIgnoringCase()
        {
            var tools = Group("Tools");
            Assert.AreNotEqual(Guid.Empty, tools.Id);
            Assert.AreEqual(tools.Id, _groups.GetGroupByPath("tools").Id);
            Assert.AreEqual("Tools", _groups.GetGroup(tools.Id).Path);
            Assert.IsNull(_groups.GetGroupByPath("nothing"));
        }

        [TestMethod]
        public void NestedGroupsHaveFullPathAndAncestry()
        {
            var a = Group("a");
            var b = Group("b", a);
            var c = Group("c", b);
            Assert.AreEqual("a/b/c", _groups.GetFullPath(c.Id));
            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, _groups.GetAncestry(c.Id).Select(g => g.Path).ToArray());
            Assert.AreEqual(c.Id, _groups.GetGroupByPath("A/B/C").Id);
            Assert.AreEqual(c.Id, _groups.GetGroupByPath("/a/b/c/").Id);
            Assert.IsNull(_groups.GetGroupByPath("a/c"));
            CollectionAssert.AreEqual(new[] { b.Id }, _groups.GetChildGroups(a.Id).Select(g => g.Id).ToArray());
            CollectionAssert.AreEqual(new[] { a.Id }, _groups.GetChildGroups(null).Select(g => g.Id).ToArray());
        }

        [TestMethod]
        public void DuplicatePathAtSameLevelIsRejectedIgnoringCase()
        {
            var a = Group("a");
            Group("x", a);
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Create(new RepositoryGroupModel { Path = "A" }));
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Create(new RepositoryGroupModel { Path = "X", ParentId = a.Id }));
        }

        [TestMethod]
        public void SamePathUnderDifferentParentsIsAllowed()
        {
            var a = Group("a");
            var b = Group("b");
            Group("common", a);
            Group("common", b);
            Group("common");
            Assert.AreEqual(5, _groups.GetAllGroups().Count);
        }

        [TestMethod]
        public void InvalidPathsAreRejected()
        {
            foreach (var path in new[] { "", "a/b", "repo.git", "REPO.GIT", "has space", "trailing.", "trailing-" })
            {
                Assert.AreEqual(GroupOperationResult.InvalidPath, _groups.Create(new RepositoryGroupModel { Path = path }), path);
            }
            Assert.AreEqual(GroupOperationResult.InvalidPath, _groups.Create(new RepositoryGroupModel { Path = null }));
        }

        [TestMethod]
        public void GroupPathCannotReuseARepositoryNameAtTheSameLevel()
        {
            Assert.IsTrue(CreateRepo("tools"));
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Create(new RepositoryGroupModel { Path = "Tools" }));

            var g = Group("g");
            Assert.IsTrue(CreateRepo("lib", g.Id));
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Create(new RepositoryGroupModel { Path = "lib", ParentId = g.Id }));
            Group("lib");   // a top-level group "lib" is fine: the repository is inside g
        }

        [TestMethod]
        public void MissingParentIsRejected()
        {
            Assert.AreEqual(GroupOperationResult.ParentNotFound, _groups.Create(new RepositoryGroupModel { Path = "x", ParentId = Guid.NewGuid() }));
        }

        [TestMethod]
        public void NestingIsLimitedToTwentyLevels()
        {
            RepositoryGroupModel parent = null;
            for (int i = 1; i <= RepositoryGroupRules.MaxDepth; i++)
            {
                parent = Group("level" + i, parent);
            }
            Assert.AreEqual(GroupOperationResult.TooDeep, _groups.Create(new RepositoryGroupModel { Path = "level21", ParentId = parent.Id }));
        }

        [TestMethod]
        public void NameDefaultsToPath()
        {
            var model = new RepositoryGroupModel { Path = "nameless" };
            _groups.Create(model);
            Assert.AreEqual("nameless", _groups.GetGroup(model.Id).Name);
        }

        // ---- update, move, delete ----

        [TestMethod]
        public void GroupCanBeRenamed()
        {
            var a = Group("a");
            Group("taken");
            Assert.AreEqual(GroupOperationResult.Success, _groups.Update(new RepositoryGroupModel { Id = a.Id, Path = "renamed", Name = "Renamed", Description = "d" }));
            var updated = _groups.GetGroup(a.Id);
            Assert.AreEqual("renamed", updated.Path);
            Assert.AreEqual("Renamed", updated.Name);
            Assert.AreEqual("d", updated.Description);
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Update(new RepositoryGroupModel { Id = a.Id, Path = "TAKEN" }));
            Assert.AreEqual(GroupOperationResult.Success, _groups.Update(new RepositoryGroupModel { Id = a.Id, Path = "RENAMED" }), "changing only the case of its own path");
            Assert.AreEqual(GroupOperationResult.NotFound, _groups.Update(new RepositoryGroupModel { Id = Guid.NewGuid(), Path = "x" }));
        }

        [TestMethod]
        public void GroupCanBeMovedAndItsFullPathChanges()
        {
            var a = Group("a");
            var b = Group("b");
            var c = Group("c", a);
            Assert.AreEqual(GroupOperationResult.Success, _groups.Move(c.Id, b.Id));
            Assert.AreEqual("b/c", _groups.GetFullPath(c.Id));
            Assert.AreEqual(GroupOperationResult.Success, _groups.Move(c.Id, null));
            Assert.AreEqual("c", _groups.GetFullPath(c.Id));
        }

        [TestMethod]
        public void GroupCannotBeMovedBelowItself()
        {
            var a = Group("a");
            var b = Group("b", a);
            Assert.AreEqual(GroupOperationResult.WouldCreateCycle, _groups.Move(a.Id, a.Id));
            Assert.AreEqual(GroupOperationResult.WouldCreateCycle, _groups.Move(a.Id, b.Id));
        }

        [TestMethod]
        public void MoveIsRejectedWhenThePathIsTakenAtTheDestination()
        {
            var a = Group("a");
            var b = Group("b");
            var x1 = Group("x", a);
            Group("x", b);
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Move(x1.Id, b.Id));
            Assert.IsTrue(CreateRepo("a2", b.Id));
            var a2 = Group("a2");
            Assert.AreEqual(GroupOperationResult.PathInUse, _groups.Move(a2.Id, b.Id), "a repository named a2 is already in b");
        }

        [TestMethod]
        public void MoveIsRejectedWhenTheSubtreeWouldBeTooDeep()
        {
            // A chain of 19 levels, and a separate group with one subgroup (height 2).
            RepositoryGroupModel deep = null;
            for (int i = 1; i <= RepositoryGroupRules.MaxDepth - 1; i++)
            {
                deep = Group("d" + i, deep);
            }
            var top = Group("top");
            Group("child", top);
            Assert.AreEqual(GroupOperationResult.TooDeep, _groups.Move(top.Id, deep.Id));
        }

        [TestMethod]
        public void OnlyEmptyGroupsCanBeDeleted()
        {
            var a = Group("a");
            var b = Group("b", a);
            Assert.AreEqual(GroupOperationResult.NotEmpty, _groups.Delete(a.Id));
            Assert.IsTrue(CreateRepo("repo", b.Id));
            Assert.AreEqual(GroupOperationResult.NotEmpty, _groups.Delete(b.Id));

            var empty = Group("empty");
            Assert.AreEqual(GroupOperationResult.Success, _groups.Delete(empty.Id));
            Assert.IsNull(_groups.GetGroup(empty.Id));
            Assert.AreEqual(GroupOperationResult.NotFound, _groups.Delete(empty.Id));
        }

        [TestMethod]
        public void DeletingAGroupRemovesItsRoles()
        {
            var g = Group("g");
            var fred = User("fred");
            var team = Team("devs");
            _groups.SetUserRole(g.Id, fred, GroupRole.Owner);
            _groups.SetTeamRole(g.Id, team, GroupRole.Developer);
            Assert.AreEqual(GroupOperationResult.Success, _groups.Delete(g.Id));
            Assert.AreEqual(0, _groups.GetGrants(fred, new[] { team }).Count);
        }

        // ---- roles ----

        [TestMethod]
        public void UserRolesCanBeAddedChangedAndRemoved()
        {
            var g = Group("g");
            var fred = User("fred");
            Assert.IsTrue(_groups.SetUserRole(g.Id, fred, GroupRole.Reporter));
            var members = _groups.GetUserRoles(g.Id);
            Assert.AreEqual(1, members.Count);
            Assert.AreEqual("fred", members[0].Name);
            Assert.AreEqual(fred, members[0].MemberId);
            Assert.AreEqual(GroupRole.Reporter, members[0].Role);

            Assert.IsTrue(_groups.SetUserRole(g.Id, fred, GroupRole.Owner));
            Assert.AreEqual(GroupRole.Owner, _groups.GetUserRoles(g.Id).Single().Role);

            Assert.IsTrue(_groups.SetUserRole(g.Id, fred, null));
            Assert.AreEqual(0, _groups.GetUserRoles(g.Id).Count);
        }

        [TestMethod]
        public void TeamRolesCanBeAddedAndRemoved()
        {
            var g = Group("g");
            var team = Team("devs");
            Assert.IsTrue(_groups.SetTeamRole(g.Id, team, GroupRole.Maintainer));
            var members = _groups.GetTeamRoles(g.Id);
            Assert.AreEqual("devs", members.Single().Name);
            Assert.AreEqual(GroupRole.Maintainer, members.Single().Role);
            Assert.IsTrue(_groups.SetTeamRole(g.Id, team, null));
            Assert.AreEqual(0, _groups.GetTeamRoles(g.Id).Count);
        }

        [TestMethod]
        public void RolesForMissingGroupsUsersOrTeamsAreRejected()
        {
            var g = Group("g");
            var fred = User("fred");
            Assert.IsFalse(_groups.SetUserRole(g.Id, Guid.NewGuid(), GroupRole.Owner));
            Assert.IsFalse(_groups.SetUserRole(Guid.NewGuid(), fred, GroupRole.Owner));
            Assert.IsFalse(_groups.SetTeamRole(g.Id, Guid.NewGuid(), GroupRole.Owner));
        }

        [TestMethod]
        public void GrantsIncludeDirectAndTeamRoles()
        {
            var a = Group("a");
            var b = Group("b");
            var c = Group("c");
            var fred = User("fred");
            var devs = Team("devs");
            var other = Team("other");
            _groups.SetUserRole(a.Id, fred, GroupRole.Owner);
            _groups.SetTeamRole(b.Id, devs, GroupRole.Developer);
            _groups.SetTeamRole(c.Id, other, GroupRole.Reporter);

            var grants = _groups.GetGrants(fred, new[] { devs });
            Assert.AreEqual(2, grants.Count);
            Assert.AreEqual(GroupRole.Owner, grants.Single(x => x.GroupId == a.Id).Role);
            Assert.AreEqual(GroupRole.Developer, grants.Single(x => x.GroupId == b.Id).Role);
            Assert.AreEqual(1, _groups.GetGrants(fred, null).Count);
        }

        [TestMethod]
        public void DeletingAUserOrTeamRemovesTheirGroupRoles()
        {
            var g = Group("g");
            var fred = User("fred");
            var devs = Team("devs");
            _groups.SetUserRole(g.Id, fred, GroupRole.Owner);
            _groups.SetTeamRole(g.Id, devs, GroupRole.Developer);

            _users.DeleteUser(fred);
            _teams.Delete(devs);

            Assert.AreEqual(0, _groups.GetUserRoles(g.Id).Count);
            Assert.AreEqual(0, _groups.GetTeamRoles(g.Id).Count);
        }

        // ---- repositories in groups ----

        [TestMethod]
        public void RepositoryGroupIsStoredAndNotChangedByUpdate()
        {
            var g = Group("g");
            Assert.IsTrue(CreateRepo("repo", g.Id));
            var repo = _repos.GetAllRepositories().Single();
            Assert.AreEqual(g.Id, repo.GroupId);
            Assert.AreEqual(g.Id, _repos.GetRepository(repo.Id).GroupId);

            repo.GroupId = null;
            repo.Description = "changed";
            _repos.Update(repo);
            var updated = _repos.GetRepository(repo.Id);
            Assert.AreEqual("changed", updated.Description);
            Assert.AreEqual(g.Id, updated.GroupId, "Update must not move the repository");
        }

        [TestMethod]
        public void RepositoryNamesAreUniquePerGroup()
        {
            var a = Group("a");
            var b = Group("b");
            Assert.IsTrue(CreateRepo("lib", a.Id));
            Assert.IsTrue(CreateRepo("lib", b.Id));
            Assert.IsTrue(CreateRepo("lib"));
            Assert.IsFalse(CreateRepo("LIB", a.Id), "duplicate in the same group");
            Assert.IsFalse(CreateRepo("Lib"), "duplicate among top-level repositories");
        }

        // ---- redirects ----

        [TestMethod]
        public void RedirectsAreFoundIgnoringCaseSlashesAndGitSuffix()
        {
            Assert.IsTrue(CreateRepo("repo"));
            var id = _repos.GetAllRepositories().Single().Id;
            _redirects.Add("Old/Place/Repo", id);
            Assert.AreEqual(id, _redirects.Find("old/place/repo"));
            Assert.AreEqual(id, _redirects.Find("/OLD/place/repo.git"));
            Assert.IsNull(_redirects.Find("old/place"));
            Assert.AreEqual("old/place/repo", _redirects.GetForRepository(id).Single().OldPath);
        }

        [TestMethod]
        public void AddingARedirectForAnExistingPathRepointsIt()
        {
            Assert.IsTrue(CreateRepo("one"));
            Assert.IsTrue(CreateRepo("two"));
            var one = _repos.GetRepository("one").Id;
            var two = _repos.GetRepository("two").Id;
            _redirects.Add("old", one);
            _redirects.Add("OLD", two);
            Assert.AreEqual(two, _redirects.Find("old"));
            Assert.AreEqual(0, _redirects.GetForRepository(one).Count);
        }

        [TestMethod]
        public void RedirectsCanBeRemoved()
        {
            Assert.IsTrue(CreateRepo("repo"));
            var id = _repos.GetAllRepositories().Single().Id;
            _redirects.Add("a/old", id);
            _redirects.Add("b/old", id);
            _redirects.Remove("A/OLD.git");
            Assert.IsNull(_redirects.Find("a/old"));
            Assert.AreEqual(id, _redirects.Find("b/old"));
        }

        [TestMethod]
        public void DeletingARepositoryRemovesItsRedirects()
        {
            Assert.IsTrue(CreateRepo("repo"));
            var id = _repos.GetAllRepositories().Single().Id;
            _redirects.Add("old/repo", id);
            _repos.Delete(id);
            Assert.IsNull(_redirects.Find("old/repo"));
        }
    }
}
