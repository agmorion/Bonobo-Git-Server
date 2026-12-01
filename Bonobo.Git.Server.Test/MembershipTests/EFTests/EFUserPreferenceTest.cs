using System;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteUserPreferenceTest : EFUserPreferenceTest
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
    public class EFSqlServerUserPreferenceTest : EFUserPreferenceTest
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

    /// <summary>
    /// The Appearance settings stored per user (UserPreference table, added by AddUserPreference and
    /// AddAppearanceSettings): theme, text sizes, line wrapping, tab width.
    /// </summary>
    public abstract class EFUserPreferenceTest
    {
        protected IDatabaseTestConnection _connection;
        private EFUserPreferenceRepository _preferences;

        protected void InitialiseTestObjects()
        {
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            EFUserPreferenceRepository.ClearCache();
            _preferences = new EFUserPreferenceRepository { CreateContext = () => _connection.GetContext() };
        }

        /// <summary>A new repository object reads from the database, not from the cache.</summary>
        private AppearanceSettings Stored(Guid userId)
        {
            EFUserPreferenceRepository.ClearCache();
            return new EFUserPreferenceRepository { CreateContext = () => _connection.GetContext() }.GetAppearance(userId);
        }

        private static string Describe(AppearanceSettings a)
        {
            return string.Format("{0} code {1} page {2} tab {3} wrap {4}", a.Theme, a.CodeSize, a.PageSize, a.TabSize, a.WrapLines);
        }

        [TestMethod]
        public void TheDefaults()
        {
            var expected = "Auto code 16 page 16 tab 4 wrap False";
            Assert.AreEqual(expected, Describe(_preferences.GetAppearance(Guid.NewGuid())));
            Assert.AreEqual(expected, Describe(_preferences.GetAppearance(Guid.Empty)), "anonymous visitors");
        }

        [TestMethod]
        public void ThemesAreSavedAndChanged()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Dark });
            Assert.AreEqual(Theme.Dark, _preferences.GetAppearance(user).Theme);
            Assert.AreEqual(Theme.Dark, Stored(user).Theme);

            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Light });
            Assert.AreEqual(Theme.Light, Stored(user).Theme);

            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Auto });
            Assert.AreEqual(Theme.Auto, Stored(user).Theme);
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(1, db.UserPreferences.Count(), "one row per user");
                Assert.IsNull(db.UserPreferences.Single().Theme, "Auto is stored as no value");
            }
        }

        [TestMethod]
        public void EverySettingIsSaved()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Dark, CodeSize = 20, PageSize = 18, TabSize = 8, WrapLines = true });
            Assert.AreEqual("Dark code 20 page 18 tab 8 wrap True", Describe(Stored(user)));

            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Dark, CodeSize = 12, PageSize = 14, TabSize = 2 });
            Assert.AreEqual("Dark code 12 page 14 tab 2 wrap False", Describe(Stored(user)));
        }

        [TestMethod]
        public void DefaultsAreStoredAsNoValue()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Light });
            using (var db = _connection.GetContext())
            {
                var row = db.UserPreferences.Single();
                Assert.IsNull(row.CodeSize);
                Assert.IsNull(row.PageSize);
                Assert.IsNull(row.TabSize);
                Assert.IsNull(row.WrapLines);
            }
        }

        [TestMethod]
        public void ValuesThatArentOfferedBecomeTheDefault()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { Theme = (Theme)42, CodeSize = 15, PageSize = 99, TabSize = 3 });
            Assert.AreEqual("Auto code 16 page 16 tab 4 wrap False", Describe(Stored(user)));

            // A value put in the database some other way is read as the default too.
            using (var db = _connection.GetContext())
            {
                var row = db.UserPreferences.Single();
                row.CodeSize = 1000;
                row.TabSize = -1;
                db.SaveChanges();
            }
            Assert.AreEqual("Auto code 16 page 16 tab 4 wrap False", Describe(Stored(user)));
        }

        [TestMethod]
        public void TheCachedSettingsCantBeChangedByCallers()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { CodeSize = 20 });
            _preferences.GetAppearance(user).CodeSize = 24;
            Assert.AreEqual(20, _preferences.GetAppearance(user).CodeSize);
        }

        [TestMethod]
        public void UsersHaveTheirOwnSettings()
        {
            var alice = Guid.NewGuid();
            var bob = Guid.NewGuid();
            _preferences.SetAppearance(alice, new AppearanceSettings { Theme = Theme.Dark, CodeSize = 24 });
            _preferences.SetAppearance(bob, new AppearanceSettings { Theme = Theme.Light, WrapLines = true });
            Assert.AreEqual("Dark code 24 page 16 tab 4 wrap False", Describe(Stored(alice)));
            Assert.AreEqual("Light code 16 page 16 tab 4 wrap True", Describe(Stored(bob)));
        }

        [TestMethod]
        public void TheUpdateScriptsCanRunAgain()
        {
            var user = Guid.NewGuid();
            _preferences.SetAppearance(user, new AppearanceSettings { Theme = Theme.Dark, CodeSize = 18 });
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            Assert.AreEqual("Dark code 18 page 16 tab 4 wrap False", Describe(Stored(user)), "a second start leaves the table and its rows alone");
        }
    }
}
