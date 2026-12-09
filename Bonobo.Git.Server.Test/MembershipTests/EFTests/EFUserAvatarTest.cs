using System;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Helpers;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteUserAvatarTest : EFUserAvatarTest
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
    public class EFSqlServerUserAvatarTest : EFUserAvatarTest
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

    /// <summary>User pictures (UserAvatar table, added by AddUserAvatars; docs/design/avatars.md).</summary>
    public abstract class EFUserAvatarTest
    {
        protected IDatabaseTestConnection _connection;
        private EFUserAvatarRepository _avatars;
        private static readonly byte[] Png1 = { 0x89, 0x50, 0x4E, 0x47, 1 };
        private static readonly byte[] Png2 = { 0x89, 0x50, 0x4E, 0x47, 2, 2 };

        protected void InitialiseTestObjects()
        {
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            EFUserAvatarRepository.ClearCache();
            _avatars = Fresh();
        }

        /// <summary>A new repository object with an empty cache, so it reads the database.</summary>
        private EFUserAvatarRepository Fresh()
        {
            EFUserAvatarRepository.ClearCache();
            return new EFUserAvatarRepository { CreateContext = () => _connection.GetContext() };
        }

        [TestMethod]
        public void NobodyHasAPictureAtFirst()
        {
            Assert.IsNull(_avatars.Version(Guid.NewGuid()));
            Assert.IsNull(_avatars.Version(Guid.Empty), "anonymous visitors");
            Assert.IsNull(_avatars.Image(Guid.NewGuid()));
        }

        [TestMethod]
        public void PicturesAreStoredReplacedAndRemoved()
        {
            var user = Guid.NewGuid();
            var other = Guid.NewGuid();
            _avatars.Set(user, Png1);
            var first = _avatars.Version(user);
            Assert.IsNotNull(first);
            CollectionAssert.AreEqual(Png1, Fresh().Image(user));
            Assert.AreEqual(first, Fresh().Version(user), "the version is stored, not only cached");

            _avatars.Set(user, Png2);
            var second = _avatars.Version(user);
            Assert.IsTrue(second > first, "a new picture gets a new version, so browsers don't keep the old one");
            CollectionAssert.AreEqual(Png2, Fresh().Image(user));
            Assert.IsNull(_avatars.Version(other));

            _avatars = Fresh();
            _avatars.Remove(user);
            Assert.IsNull(_avatars.Version(user));
            Assert.IsNull(Fresh().Image(user));
            Assert.IsNull(Fresh().Version(user));
        }

        [TestMethod]
        public void DeletingAUserDeletesTheirPicture()
        {
            var users = new EFMembershipService { CreateContext = () => _connection.GetContext() };
            Assert.IsTrue(users.CreateUser("ann", "pw-ann-1", "Ann", "Lee", "ann@example.com"));
            var ann = users.GetUserModel("ann").Id;
            _avatars.Set(ann, Png1);
            users.DeleteUser(ann);
            Assert.IsNull(_avatars.Version(ann), "the cache forgets it");
            Assert.IsNull(Fresh().Image(ann), "the row is gone");
        }

        [TestMethod]
        public void TheUpdateScriptRunsOnlyOnce()
        {
            _avatars.Set(Guid.NewGuid(), Png1);
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(1, db.UserAvatars.Count(), "the table was kept");
            }
        }

        [TestMethod]
        public void InitialsAreTheFirstLettersOfTheFirstAndLastNames()
        {
            Assert.AreEqual("AL", AvatarHtml.Initials("Ada Lovelace"));
            Assert.AreEqual("AL", AvatarHtml.Initials("ada  king  lovelace"));
            Assert.AreEqual("A", AvatarHtml.Initials("admin"));
            Assert.AreEqual("JS", AvatarHtml.Initials("john.smith"));
            Assert.AreEqual("?", AvatarHtml.Initials(""));
            Assert.AreEqual("?", AvatarHtml.Initials(null));
            Assert.AreEqual("Admin User", AvatarHtml.DisplayName("admin", "Admin", "User"));
            Assert.AreEqual("admin", AvatarHtml.DisplayName("admin", null, " "));
        }
    }
}
