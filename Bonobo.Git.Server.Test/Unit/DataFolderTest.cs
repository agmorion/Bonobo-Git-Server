using System;
using System.Configuration;
using System.Data.SQLite;
using System.IO;
using Bonobo.Git.Server.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>Path resolution against the data folder (docs/design/data-folder.md).</summary>
    [TestClass]
    public class DataFolderTest
    {
        private const string App = @"C:\inetpub\wwwroot\bonobo";
        private Func<string, string> _savedMap;
        private object _savedDataDirectory;

        [TestInitialize]
        public void Setup()
        {
            _savedMap = DataFolder.MapApplicationPath;
            _savedDataDirectory = AppDomain.CurrentDomain.GetData("DataDirectory");
            DataFolder.MapApplicationPath = p => Path.Combine(App, p.TrimStart('~').TrimStart('/', '\\').Replace('/', '\\'));
        }

        [TestCleanup]
        public void Cleanup()
        {
            DataFolder.MapApplicationPath = _savedMap;
            DataFolder.Root = null;
            AppDomain.CurrentDomain.SetData("DataDirectory", _savedDataDirectory);
        }

        [TestMethod]
        public void AnEmptySettingMeansAppData()
        {
            Assert.AreEqual(App + @"\App_Data", DataFolder.ResolveRoot(null));
            Assert.AreEqual(App + @"\App_Data", DataFolder.ResolveRoot("  "));
        }

        [TestMethod]
        public void AFullPathIsTheChosenFolder()
        {
            Assert.AreEqual(@"D:\Bonobo Data\git", DataFolder.ResolveChosen(@" D:\Bonobo Data\git "));
            Assert.AreEqual(@"\\server\share\bonobo", DataFolder.ResolveChosen(@"\\server\share\bonobo"));
            Assert.AreEqual(@"D:\Data", DataFolder.ResolveChosen(@"D:\Data\x\.."));
        }

        [TestMethod]
        public void TheDataIsInTheChosenFoldersBonoboDataSubfolder()
        {
            Assert.AreEqual(@"D:\Bonobo Data\git\bonobo-data", DataFolder.ResolveRoot(@" D:\Bonobo Data\git "));
            Assert.AreEqual(App + @"\Data\bonobo-data", DataFolder.ResolveRoot(@"~\Data"));
        }

        [TestMethod]
        public void EnvironmentVariablesAreExpanded()
        {
            var programData = Environment.GetEnvironmentVariable("ProgramData");
            Assert.AreEqual(Path.Combine(programData, "Bonobo Git Server", "git"), DataFolder.ResolveChosen(@"%ProgramData%\Bonobo Git Server\git"));
        }

        [TestMethod]
        public void TheRootOfADriveCanBeTheDataFolder()
        {
            Assert.AreEqual(@"E:\", DataFolder.ResolveChosen(@"E:\"));
            Assert.AreEqual(@"E:\bonobo-data", DataFolder.ResolveRoot(@"E:\"));
            DataFolder.Root = DataFolder.ResolveRoot(@"E:\");
            Assert.AreEqual(@"E:\bonobo-data\Logs", DataFolder.Resolve("Logs"));
        }

        [TestMethod]
        public void APathFromTheDriveRootIsOnTheApplicationsDrive()
        {
            DataFolder.Root = @"D:\Data";
            Assert.AreEqual(@"C:\Logs", DataFolder.Resolve(@"\Logs"));
        }

        [TestMethod]
        [ExpectedException(typeof(ConfigurationErrorsException))]
        public void APathRelativeToADrivesCurrentFolderIsRefused()
        {
            DataFolder.Root = @"D:\Data";
            DataFolder.Resolve(@"C:Logs");
        }

        [TestMethod]
        public void ATildeIsTheApplication()
        {
            Assert.AreEqual(App + @"\Data", DataFolder.ResolveChosen(@"~\Data"));
        }

        [TestMethod]
        public void ARelativeOrDriveRelativeDataFolderIsRefused()
        {
            foreach (var value in new[] { "Data", @"\Data", "D:Data" })
            {
                Assert.ThrowsException<ConfigurationErrorsException>(() => DataFolder.ResolveRoot(value), value);
            }
        }

        [TestMethod]
        public void DataPathsResolveAgainstTheDataFolder()
        {
            DataFolder.Root = @"E:\BonoboData";
            Assert.AreEqual(@"E:\BonoboData\config.xml", DataFolder.Resolve("config.xml"));
            Assert.AreEqual(@"E:\BonoboData\CI\logs", DataFolder.Resolve(@"CI\logs"));
        }

        [TestMethod]
        public void FullPathsStayAsTheyAre()
        {
            DataFolder.Root = @"E:\BonoboData";
            Assert.AreEqual(@"F:\Repositories", DataFolder.Resolve(@"F:\Repositories"));
            Assert.AreEqual(@"\\nas\git", DataFolder.Resolve(@"\\nas\git"));
        }

        [TestMethod]
        public void TildePathsKeepMeaningTheApplication()
        {
            // config.xml of an installation from before 7.1 holds ~\App_Data\Repositories.
            DataFolder.Root = @"E:\BonoboData";
            Assert.AreEqual(App + @"\App_Data\Repositories", DataFolder.Resolve(@"~\App_Data\Repositories"));
        }

        [TestMethod]
        public void EmptyStaysEmpty()
        {
            Assert.IsNull(DataFolder.Resolve(null));
            Assert.AreEqual("", DataFolder.Resolve(""));
        }

        [TestMethod]
        public void WithoutTheSettingThePathsAreWhereTheyWereBefore()
        {
            DataFolder.Root = DataFolder.ResolveRoot("");
            Assert.AreEqual(App + @"\App_Data\config.xml", DataFolder.Resolve("config.xml"));
            Assert.AreEqual(App + @"\App_Data\Repositories", DataFolder.Resolve("Repositories"));
            Assert.AreEqual(App + @"\App_Data\Logs", DataFolder.Resolve("Logs"));
        }

        [TestMethod]
        public void PrepareCreatesTheFolderAndPointsTheSqliteDatabaseAtIt()
        {
            var root = Path.Combine(Path.GetTempPath(), "bonobo-datafolder-" + Guid.NewGuid().ToString("N"), "data");
            try
            {
                DataFolder.Root = root;
                DataFolder.Prepare();
                Assert.IsTrue(Directory.Exists(root));

                using (var connection = new SQLiteConnection("Data Source=|DataDirectory|Bonobo.Git.Server.db;BinaryGUID=False;"))
                {
                    connection.Open();
                    using (var command = new SQLiteCommand("CREATE TABLE t (x INTEGER)", connection))
                    {
                        command.ExecuteNonQuery();
                    }
                }
                SQLiteConnection.ClearAllPools();
                Assert.IsTrue(File.Exists(Path.Combine(root, "Bonobo.Git.Server.db")));
            }
            finally
            {
                SQLiteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Directory.Delete(Path.GetDirectoryName(root), true);
            }
        }
    }
}
