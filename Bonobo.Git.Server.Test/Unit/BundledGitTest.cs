using System;
using System.IO;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>Which bundled git Bonobo runs (Configuration/BundledGit.cs).</summary>
    [TestClass]
    public class BundledGitTest
    {
        private const string App = @"C:\inetpub\wwwroot\bonobo";
        private const string Current = App + @"\App_Data\Git\cmd\git.exe";
        private const string Windows7 = App + @"\App_Data\Git-Windows7\cmd\git.exe";

        private static string Map(string path)
        {
            return Path.Combine(App, path.TrimStart('~', '\\'));
        }

        private static bool Both(string path)
        {
            return true;
        }

        [TestMethod]
        public void Windows10AndLaterUseTheCurrentGit()
        {
            Assert.AreEqual(Current, BundledGit.Resolve(BundledGit.DefaultPath, Map, false, Both));
        }

        [TestMethod]
        public void OlderWindowsUseTheWindows7Git()
        {
            Assert.AreEqual(Windows7, BundledGit.Resolve(BundledGit.DefaultPath, Map, true, Both));
            Assert.AreEqual(Windows7, BundledGit.Resolve(@" ~/App_Data/git/cmd/GIT.exe ", Map, true, Both));
        }

        [TestMethod]
        public void WithoutTheWindows7CopyTheCurrentGitIsUsed()
        {
            Assert.AreEqual(Current, BundledGit.Resolve(BundledGit.DefaultPath, Map, true, path => path == Current));
        }

        [TestMethod]
        public void WithoutTheCurrentGitTheWindows7CopyIsUsed()
        {
            // Windows 7 upgraded in place to Windows 10: only the Windows 7 copy is installed.
            Assert.AreEqual(Windows7, BundledGit.Resolve(BundledGit.DefaultPath, Map, false, path => path == Windows7));
        }

        [TestMethod]
        public void AChangedGitPathIsUsedAsItIs()
        {
            Assert.AreEqual(@"D:\Git\cmd\git.exe", BundledGit.Resolve(@"D:\Git\cmd\git.exe", Map, true, Both));
            Assert.AreEqual(App + @"\App_Data\Other\git.exe", BundledGit.Resolve(@"~\App_Data\Other\git.exe", Map, true, Both));
        }

        [TestMethod]
        public void TheWindowsCheckAnswersOnThisMachine()
        {
            // The build and test machines run Windows 10 or later.
            Assert.IsFalse(BundledGit.IsBeforeWindows10());
        }

        [TestMethod]
        public void TheDefaultIsTheGitPathInWebConfig()
        {
            var webConfig = File.ReadAllText(Path.Combine(SourceFolder(), "Bonobo.Git.Server", "web.config"));
            var configured = Regex.Match(webConfig, "<add key=\"GitPath\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.IsTrue(BundledGit.IsDefault(configured), "web.config's GitPath is " + configured);
        }

        [TestMethod]
        public void BothBundledGitsAreInTheNotices()
        {
            var targets = File.ReadAllText(Path.Combine(SourceFolder(), "Bonobo.Git.Server", "Bonobo.Build.targets"));
            var version = Regex.Match(targets, "<MinGitWindows7Version>([^<]+)</MinGitWindows7Version>").Groups[1].Value;
            Assert.AreNotEqual("", version);
            StringAssert.Contains(Bonobo.Git.Server.Helpers.AboutInfo.Notices, "| " + version + " |", "THIRD-PARTY-NOTICES.md names MinGit " + version);
        }

        private static string SourceFolder()
        {
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Bonobo.Git.Server.sln")))
            {
                folder = folder.Parent;
            }
            Assert.IsNotNull(folder, "the source folder");
            return folder.FullName;
        }
    }
}
