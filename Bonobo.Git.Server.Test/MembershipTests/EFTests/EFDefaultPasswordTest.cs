using System;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteDefaultPasswordTest : EFDefaultPasswordTest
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
    public class EFSqlServerDefaultPasswordTest : EFDefaultPasswordTest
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

    /// <summary>The admin account's default password must be changed before the account is used.</summary>
    public abstract class EFDefaultPasswordTest
    {
        protected IDatabaseTestConnection _connection;
        private EFMembershipService _users;

        protected void InitialiseTestObjects()
        {
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            _users = new EFMembershipService { CreateContext = () => _connection.GetContext() };
            DefaultPassword.ForgetAll();
        }

        private Guid AdminId
        {
            get { return _users.GetUserModel("admin").Id; }
        }

        [TestMethod]
        public void ANewInstallationHasTheDefaultPassword()
        {
            Assert.IsTrue(DefaultPassword.IsInUse(_users, AdminId, "admin"));
            Assert.IsTrue(DefaultPassword.IsInUse(_users, AdminId, "Admin"), "user names are not case-sensitive");
        }

        [TestMethod]
        public void ChangingThePasswordEndsIt()
        {
            var id = AdminId;
            Assert.IsTrue(DefaultPassword.IsInUse(_users, id, "admin"));
            _users.UpdateUser(id, null, null, null, null, "a-better-one");
            Assert.IsFalse(DefaultPassword.IsInUse(_users, id, "admin"), "the cached answer is forgotten when the password changes");

            DefaultPassword.ForgetAll();
            Assert.IsFalse(DefaultPassword.IsInUse(_users, id, "admin"), "and it is read again from the database");
        }

        [TestMethod]
        public void SettingItBackToAdminCountsAgain()
        {
            var id = AdminId;
            _users.UpdateUser(id, null, null, null, null, "a-better-one");
            Assert.IsFalse(DefaultPassword.IsInUse(_users, id, "admin"));
            _users.UpdateUser(id, null, null, null, null, "admin");
            Assert.IsTrue(DefaultPassword.IsInUse(_users, id, "admin"));
        }

        [TestMethod]
        public void OnlyTheAdminAccountCounts()
        {
            _users.CreateUser("someone", "admin", "Some", "One", "someone@example.com");
            Assert.IsFalse(DefaultPassword.IsInUse(_users, _users.GetUserModel("someone").Id, "someone"));
            Assert.IsFalse(DefaultPassword.IsInUse(_users, Guid.Empty, "admin"), "anonymous");
            Assert.IsFalse(DefaultPassword.IsInUse(null, AdminId, "admin"), "no membership service");
        }
    }
}
