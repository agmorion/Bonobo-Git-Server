using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>The About page (Home/About): version, credits, license and third-party notices.</summary>
    [TestClass]
    public class AboutTests : EdgeTestBase
    {
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void EveryoneSeesTheVersionCreditsAndLicenses()
        {
            SignOut();
            Go("Home/About");
            AssertOnPage("Home/About");
            Assert.IsTrue(Regex.IsMatch(Browser.Text("#about-version"), @"Bonobo Git Server \d+\.\d+\.\d+\.\d+"), Browser.Text("#about-version"));
            StringAssert.Contains(Browser.Text("#about-created"), "Jakub Chodounský");
            StringAssert.Contains(Browser.Text("#about-version7"), "Jesse Beach");
            StringAssert.Contains(Browser.Text(".about-license"), "Permission is hereby granted, free of charge");
            StringAssert.Contains(Browser.Text(".about-notices"), "MinGit");
            Assert.IsTrue(Browser.Exists(".about-notices table"), "the notices' tables are rendered");
            Assert.IsFalse(Browser.Exists("#about-server"), "only system administrators see the server's details");
            Assert.IsTrue(Browser.Exists("#footer-about"), "the footer links to the page");
            SignInAsAdmin();
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SystemAdministratorsAlsoSeeTheServer()
        {
            Go("Repository/Index");
            Browser.Click("#account-button");
            Browser.AndWaitForPage(() => Browser.Click("#menu-about"));
            AssertOnPage("Home/About");
            var server = Browser.Text("#about-server");
            StringAssert.Contains(server, ".NET Framework");
            StringAssert.Contains(server, "SQLite");
            StringAssert.Contains(server, "Bonobo Git Server");   // the data folder, under ProgramData\Bonobo Git Server
        }
    }
}
