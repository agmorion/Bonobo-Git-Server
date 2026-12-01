using System;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Test.MembershipTests.EFTests;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    [TestClass]
    public class RepositoryGroupsUpgradeTestSqlite : RepositoryGroupsUpgradeTest
    {
        [TestInitialize]
        public void Initialize() { _connection = new SqliteTestConnection(); }

        [TestCleanup]
        public void Cleanup() { _connection.Dispose(); }
    }

    [TestClass]
    public class RepositoryGroupsUpgradeTestSqlServer : RepositoryGroupsUpgradeTest
    {
        [TestInitialize]
        public void Initialize() { _connection = new SqlServerTestConnection(); }

        [TestCleanup]
        public void Cleanup() { _connection.Dispose(); }
    }

    /// <summary>
    /// Upgrading an existing database (one built by every update script before AddRepositoryGroups,
    /// i.e. what a current installation has) must keep all repositories and their permissions.
    /// On SQLite this exercises the Repository table rebuild with real rows in it.
    /// </summary>
    public abstract class RepositoryGroupsUpgradeTest
    {
        protected IDatabaseTestConnection _connection;

        static readonly string UserId = "9a1fd3d1-0f2e-4c55-9a8b-6d3c1c2a0001";
        static readonly string TeamId = "9a1fd3d1-0f2e-4c55-9a8b-6d3c1c2a0002";
        static readonly string RepoId = "9a1fd3d1-0f2e-4c55-9a8b-6d3c1c2a0003";
        static readonly string Repo2Id = "9a1fd3d1-0f2e-4c55-9a8b-6d3c1c2a0004";

        /// <summary>Runs the update scripts the way AutomaticUpdater does, but stops before AddRepositoryGroups.</summary>
        private void BuildPreGroupsDatabase()
        {
            var ctx = _connection.GetContext();
            var provider = ctx.Database.Connection.GetType().Name;
            foreach (var script in UpdateScriptRepository.GetScriptsBySqlProviderName(provider))
            {
                if (script.GetType().Name == "AddRepositoryGroups")
                {
                    break;
                }
                if (!string.IsNullOrEmpty(script.Precondition))
                {
                    try
                    {
                        if (ctx.Database.SqlQuery<int>(script.Precondition).Single() == 0) continue;
                    }
                    catch (Exception)
                    {
                        // as in AutomaticUpdater: a failing precondition means "run the script"
                    }
                }
                if (!string.IsNullOrEmpty(script.Command))
                {
                    ctx.Database.ExecuteSqlCommand(script.Command);
                }
                script.CodeAction(ctx);
            }
        }

        private void InsertData()
        {
            var db = _connection.GetContext().Database;
            db.ExecuteSqlCommand("INSERT INTO [User] (Id, Name, Surname, Username, Password, PasswordSalt, Email) VALUES ({0}, 'Fred', 'Blogs', 'fred', 'x', 'y', 'fred@example.com')", UserId);
            db.ExecuteSqlCommand("INSERT INTO [Team] (Id, Name, Description) VALUES ({0}, 'devs', 'Developers')", TeamId);
            db.ExecuteSqlCommand("INSERT INTO [Repository] (Id, Name, Description, Anonymous, AuditPushUser, [Group], AllowAnonymousPush, LinksRegex, LinksUrl, LinksUseGlobal) " +
                                 "VALUES ({0}, 'Alpha', 'first', 1, 1, 'Old Label', {1}, 'rx', 'url', 0)", RepoId, (int)RepositoryPushMode.Yes);
            db.ExecuteSqlCommand("INSERT INTO [Repository] (Id, Name, Description, Anonymous, AuditPushUser, AllowAnonymousPush, LinksRegex, LinksUrl, LinksUseGlobal) " +
                                 "VALUES ({0}, 'beta', NULL, 0, 0, {1}, '', '', 1)", Repo2Id, (int)RepositoryPushMode.Global);
            db.ExecuteSqlCommand("INSERT INTO [UserRepository_Permission] (User_Id, Repository_Id) VALUES ({0}, {1})", UserId, RepoId);
            db.ExecuteSqlCommand("INSERT INTO [UserRepository_Administrator] (User_Id, Repository_Id) VALUES ({0}, {1})", UserId, RepoId);
            db.ExecuteSqlCommand("INSERT INTO [TeamRepository_Permission] (Team_Id, Repository_Id) VALUES ({0}, {1})", TeamId, RepoId);
            db.ExecuteSqlCommand("INSERT INTO [UserTeam_Member] (User_Id, Team_Id) VALUES ({0}, {1})", UserId, TeamId);
        }

        [TestMethod]
        public void UpgradeKeepsRepositoriesAndPermissions()
        {
            BuildPreGroupsDatabase();
            InsertData();

            new AutomaticUpdater().RunWithContext(_connection.GetContext());

            var repos = new EFRepositoryRepository { CreateContext = () => _connection.GetContext() };
            var all = repos.GetAllRepositories();
            Assert.AreEqual(2, all.Count);

            var alpha = repos.GetRepository(Guid.Parse(RepoId));
            Assert.AreEqual("Alpha", alpha.Name);
            Assert.AreEqual("first", alpha.Description);
            Assert.AreEqual("Old Label", alpha.Group);
            Assert.IsNull(alpha.GroupId);
            Assert.IsTrue(alpha.AnonymousAccess);
            Assert.IsTrue(alpha.AuditPushUser);
            Assert.AreEqual(RepositoryPushMode.Yes, alpha.AllowAnonymousPush);
            Assert.AreEqual("rx", alpha.LinksRegex);
            Assert.AreEqual("url", alpha.LinksUrl);
            Assert.IsFalse(alpha.LinksUseGlobal);
            Assert.AreEqual("fred", alpha.Users.Single().Username);
            Assert.AreEqual("fred", alpha.Administrators.Single().Username);
            Assert.AreEqual("devs", alpha.Teams.Single().Name);

            var beta = repos.GetRepository(Guid.Parse(Repo2Id));
            Assert.AreEqual("beta", beta.Name);
            Assert.AreEqual(0, beta.Users.Length);

            // The new name rule is in force after the upgrade: unique among top-level repositories,
            // but the same name may be used inside a group.
            Assert.IsFalse(repos.Create(new Models.RepositoryModel { Name = "ALPHA" }));
            var groups = new EFRepositoryGroupRepository { CreateContext = () => _connection.GetContext() };
            var g = new Models.RepositoryGroupModel { Path = "g" };
            Assert.AreEqual(Models.GroupOperationResult.Success, groups.Create(g));
            Assert.IsTrue(repos.Create(new Models.RepositoryModel { Name = "alpha", GroupId = g.Id }));
        }

        [TestMethod]
        public void UpgradeRunsOnlyOnce()
        {
            BuildPreGroupsDatabase();
            InsertData();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            new AutomaticUpdater().RunWithContext(_connection.GetContext());

            var repos = new EFRepositoryRepository { CreateContext = () => _connection.GetContext() };
            Assert.AreEqual(2, repos.GetAllRepositories().Count);
        }
    }
}
