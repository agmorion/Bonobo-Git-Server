using System;
using System.Configuration;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteGroupPermissionServiceTest : EFGroupPermissionServiceTest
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
    public class EFSqlServerGroupPermissionServiceTest : EFGroupPermissionServiceTest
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

    /// <summary>Repository and group permissions that come from group roles (inherited down the group tree).</summary>
    public abstract class EFGroupPermissionServiceTest
    {
        protected IDatabaseTestConnection _connection;
        private RepositoryPermissionService _service;
        private EFRepositoryGroupRepository _groups;
        private EFRepositoryRepository _repos;
        private EFMembershipService _users;
        private EFTeamRepository _teams;

        // a / b / c, plus a separate top-level group "other"; repositories "inA" in a and "inC" in c
        private Guid _a, _b, _c, _other, _repoInA, _repoInC, _fred;

        protected void InitialiseTestObjects()
        {
            var configFileName = Path.Combine(Path.GetTempFileName(), "BonoboTestConfig.xml");
            ConfigurationManager.AppSettings["UserConfiguration"] = configFileName;
            UserConfiguration.InitialiseForTest();

            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _users = new EFMembershipService { CreateContext = ctx };
            _teams = new EFTeamRepository { CreateContext = ctx };
            _service = new RepositoryPermissionService
            {
                Repository = _repos,
                TeamRepository = _teams,
                RoleProvider = new EFRoleProvider { CreateContext = ctx },
                GroupRepository = _groups,
            };
            new AutomaticUpdater().RunWithContext(_connection.GetContext());

            _a = Group("a", null);
            _b = Group("b", _a);
            _c = Group("c", _b);
            _other = Group("other", null);
            _repoInA = Repo("inA", _a);
            _repoInC = Repo("inC", _c);
            _users.CreateUser("fred", "letmein", "Fred", "Blogs", "fred@example.com");
            _fred = _users.GetUserModel("fred").Id;
        }

        private Guid Group(string path, Guid? parent)
        {
            var model = new RepositoryGroupModel { Path = path, ParentId = parent };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model));
            return model.Id;
        }

        private Guid Repo(string name, Guid? group)
        {
            var model = new RepositoryModel { Name = name, GroupId = group };
            Assert.IsTrue(_repos.Create(model));
            return model.Id;
        }

        private Guid TeamWithFred(string name)
        {
            var team = new TeamModel { Name = name, Members = new[] { _users.GetUserModel(_fred) } };
            Assert.IsTrue(_teams.Create(team));
            return team.Id;
        }

        private bool Can(Guid repo, RepositoryAccessLevel level)
        {
            bool byId = _service.HasPermission(_fred, repo, level);
            // Git requests check by full path, e.g. "a/b/c/inC".
            var fullPath = new RepositoryPathResolver { GroupRepository = _groups }.GetFullPath(_repos.GetRepository(repo));
            bool byPath = _service.HasPermission(_fred, fullPath, level);
            Assert.AreEqual(byId, byPath, "check by id and by full path disagree");
            return byId;
        }

        // ---- repository access from group roles ----

        [TestMethod]
        public void NoGroupRoleMeansNoAccess()
        {
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Pull));
            Assert.IsNull(_service.GetGroupRole(_fred, _a));
        }

        [TestMethod]
        public void ReporterCanPullOnly()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Reporter);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Pull));
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Push));
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Administer));
        }

        [TestMethod]
        public void DeveloperCanPullAndPush()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Developer);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Pull));
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Push));
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Administer));
        }

        [TestMethod]
        public void MaintainerAndOwnerCanAdministerRepositories()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Maintainer);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Administer));
            _groups.SetUserRole(_a, _fred, GroupRole.Owner);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Administer));
        }

        [TestMethod]
        public void RolesAreInheritedBySubgroupRepositories()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Developer);
            Assert.IsTrue(Can(_repoInC, RepositoryAccessLevel.Push), "a role on a applies to a/b/c");
            Assert.AreEqual(GroupRole.Developer, _service.GetGroupRole(_fred, _c));
        }

        [TestMethod]
        public void RolesDoNotApplyUpwardsOrSideways()
        {
            _groups.SetUserRole(_c, _fred, GroupRole.Owner);
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Pull), "a role on a/b/c doesn't apply to a");
            Assert.IsNull(_service.GetGroupRole(_fred, _other));
            Assert.IsNull(_service.GetGroupRole(_fred, _b));
        }

        [TestMethod]
        public void HighestRoleWinsAndSubgroupsCannotLowerIt()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Maintainer);
            _groups.SetUserRole(_c, _fred, GroupRole.Reporter);
            Assert.AreEqual(GroupRole.Maintainer, _service.GetGroupRole(_fred, _c));
            Assert.IsTrue(Can(_repoInC, RepositoryAccessLevel.Administer));

            _groups.SetUserRole(_a, _fred, GroupRole.Reporter);
            _groups.SetUserRole(_c, _fred, GroupRole.Owner);
            Assert.AreEqual(GroupRole.Owner, _service.GetGroupRole(_fred, _c), "a subgroup can raise a role");
            Assert.AreEqual(GroupRole.Reporter, _service.GetGroupRole(_fred, _a));
        }

        [TestMethod]
        public void TeamRolesApplyToTeamMembers()
        {
            var team = TeamWithFred("devs");
            _groups.SetTeamRole(_b, team, GroupRole.Developer);
            Assert.IsTrue(Can(_repoInC, RepositoryAccessLevel.Push));
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Pull));
        }

        [TestMethod]
        public void DirectAndTeamRolesCombineToTheHighest()
        {
            var team = TeamWithFred("maintainers");
            _groups.SetUserRole(_c, _fred, GroupRole.Reporter);
            _groups.SetTeamRole(_a, team, GroupRole.Maintainer);
            Assert.AreEqual(GroupRole.Maintainer, _service.GetGroupRole(_fred, _c));
        }

        [TestMethod]
        public void RepositoryGrantsStillWorkAlongsideGroupRoles()
        {
            // Old-style per-repository permission, no group role.
            var repo = _repos.GetRepository(_repoInA);
            repo.Users = new[] { _users.GetUserModel(_fred) };
            _repos.Update(repo);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Push));
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Administer));

            // A group Reporter role doesn't take the repository user's push permission away.
            _groups.SetUserRole(_a, _fred, GroupRole.Reporter);
            Assert.IsTrue(Can(_repoInA, RepositoryAccessLevel.Push));
        }

        [TestMethod]
        public void PermittedRepositoryListIncludesGroupRepositories()
        {
            Repo("toplevel", null);
            _groups.SetUserRole(_b, _fred, GroupRole.Reporter);
            var permitted = _service.GetAllPermittedRepositories(_fred, RepositoryAccessLevel.Pull).Select(r => r.Name).ToList();
            CollectionAssert.AreEquivalent(new[] { "inC" }, permitted);
            Assert.AreEqual(0, _service.GetAllPermittedRepositories(_fred, RepositoryAccessLevel.Push).Count());
        }

        [TestMethod]
        public void AnonymousUsersGetNothingFromGroupRoles()
        {
            Assert.IsFalse(_service.HasPermission(Guid.Empty, _repoInA, RepositoryAccessLevel.Pull));
            Assert.IsNull(_service.GetGroupRole(Guid.Empty, _a));
            Assert.IsFalse(_service.HasCreateTopLevelGroupPermission(Guid.Empty));
        }

        // ---- group permissions ----

        [TestMethod]
        public void SystemAdministratorIsOwnerOfEveryGroup()
        {
            var admin = _users.GetUserModel("admin").Id;
            Assert.AreEqual(GroupRole.Owner, _service.GetGroupRole(admin, _c));
            Assert.IsTrue(_service.HasGroupPermission(admin, _other, GroupRole.Owner));
        }

        [TestMethod]
        public void HasGroupPermissionComparesRoles()
        {
            _groups.SetUserRole(_a, _fred, GroupRole.Maintainer);
            Assert.IsTrue(_service.HasGroupPermission(_fred, _c, GroupRole.Reporter));
            Assert.IsTrue(_service.HasGroupPermission(_fred, _c, GroupRole.Maintainer));
            Assert.IsFalse(_service.HasGroupPermission(_fred, _c, GroupRole.Owner));
            Assert.IsFalse(_service.HasGroupPermission(_fred, _other, GroupRole.Reporter));
        }

        [TestMethod]
        public void TopLevelGroupCreationNeedsAdminOrTheSetting()
        {
            var admin = _users.GetUserModel("admin").Id;
            Assert.IsTrue(_service.HasCreateTopLevelGroupPermission(admin));
            Assert.IsFalse(_service.HasCreateTopLevelGroupPermission(_fred));
            UserConfiguration.Current.AllowUserGroupCreation = true;
            Assert.IsTrue(_service.HasCreateTopLevelGroupPermission(_fred));
        }

        [TestMethod]
        public void WithoutAGroupRepositoryGroupsAreIgnored()
        {
            // Active Directory mode: no group repository is registered.
            _groups.SetUserRole(_a, _fred, GroupRole.Owner);
            _service.GroupRepository = null;
            Assert.IsFalse(Can(_repoInA, RepositoryAccessLevel.Pull));
            Assert.IsNull(_service.GetGroupRole(_fred, _a));
            Assert.IsFalse(_service.HasCreateTopLevelGroupPermission(_users.GetUserModel("admin").Id));
        }
    }
}
