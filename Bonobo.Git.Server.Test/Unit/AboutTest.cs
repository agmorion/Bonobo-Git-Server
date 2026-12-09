using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>
    /// The About page's texts: license.md and THIRD-PARTY-NOTICES.md are embedded in the assembly, and the
    /// notices keep up with the packages and the bundled git, so a package change without a notice fails here.
    /// </summary>
    [TestClass]
    public class AboutTest
    {
        private static string SourceFolder()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "THIRD-PARTY-NOTICES.md")))
            {
                dir = dir.Parent;
            }
            Assert.IsNotNull(dir, "the source tree wasn't found above " + AppDomain.CurrentDomain.BaseDirectory);
            return dir.FullName;
        }

        private static bool Names(string text, string name)
        {
            return Regex.IsMatch(text, @"(?<![\w.])" + Regex.Escape(name) + @"(?![\w.])");
        }

        [TestMethod]
        public void TheLicenseAndNoticesAreEmbedded()
        {
            StringAssert.Contains(AboutInfo.License, "The MIT License");
            StringAssert.Contains(AboutInfo.License, "Jakub Chodounsky");
            StringAssert.Contains(AboutInfo.Notices, "MinGit");
            Assert.AreEqual(File.ReadAllText(Path.Combine(SourceFolder(), "THIRD-PARTY-NOTICES.md")), AboutInfo.Notices,
                "the embedded notices are the file's");
        }

        [TestMethod]
        public void TheNoticesBodyLeavesOutTheTitle()
        {
            Assert.IsFalse(AboutInfo.NoticesBody.StartsWith("Third-party components"));
            Assert.IsTrue(AboutInfo.NoticesBody.StartsWith("Bonobo Git Server itself"), AboutInfo.NoticesBody.Substring(0, 40));
        }

        [TestMethod]
        public void EveryPackageIsInTheNotices()
        {
            var packages = File.ReadAllText(Path.Combine(SourceFolder(), "Bonobo.Git.Server", "packages.config"));
            var missing = Regex.Matches(packages, "id=\"([^\"]+)\" version=\"([^\"]+)\"").Cast<Match>()
                .Where(m => !Names(AboutInfo.Notices, m.Groups[1].Value) || !AboutInfo.Notices.Contains(m.Groups[2].Value))
                .Select(m => m.Groups[1].Value + " " + m.Groups[2].Value).ToList();
            Assert.AreEqual(0, missing.Count, "THIRD-PARTY-NOTICES.md lacks: " + string.Join(", ", missing));
        }

        [TestMethod]
        public void TheBundledGitVersionIsInTheNotices()
        {
            var targets = File.ReadAllText(Path.Combine(SourceFolder(), "Bonobo.Git.Server", "Bonobo.Build.targets"));
            var version = Regex.Match(targets, "<MinGitVersion>([^<]+)</MinGitVersion>").Groups[1].Value;
            Assert.AreNotEqual("", version);
            StringAssert.Contains(AboutInfo.Notices, "| " + version + " |", "THIRD-PARTY-NOTICES.md names MinGit " + version);
        }

        [TestMethod]
        public void TheCommitComesFromTheInformationalVersion()
        {
            Assert.AreEqual("8653a29", AboutInfo.CommitOf("7.4.0.1302+8653a29"));
            Assert.AreEqual("8653a29-dirty", AboutInfo.CommitOf("7.4.0.1302+8653a29-dirty"));
            Assert.IsNull(AboutInfo.CommitOf("7.4.0.1302"));
            Assert.IsNull(AboutInfo.CommitOf("7.4.0.1302+"));
            Assert.IsNull(AboutInfo.CommitOf(null));
        }
    }
}
