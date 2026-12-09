using System;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>Problems found by the code review of the whole project (2026-12).</summary>
    [TestClass]
    public class ReviewFixTests : EdgeTestBase
    {
        private static int Status(string page)
        {
            return Browser.Eval<int>("fetch(" + EdgeBrowser.Js(Site + "/" + page) + ", { credentials: 'same-origin', redirect: 'manual' }).then(r => r.status)");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void MissingPathsAndCommitsAreNotFound()
        {
            SignInAsAdmin();
            var name = Unique("missing");
            var id = CreateRepository(name);
            string branch;
            using (var git = GitClient.Bundled())
            {
                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                git.Commit(@"docs\README.md", "[nowhere](nowhere/)", "First commit");
                git.Push().ExpectSuccess();
                branch = git.Run("rev-parse --abbrev-ref HEAD").StdOut.Trim();
            }
            var at = "Repository/" + id + "/" + branch + "/";
            Assert.AreEqual(200, Status(at + "Tree/docs"));
            Assert.AreEqual(404, Status(at + "Tree/docs/nowhere"));
            Assert.AreEqual(404, Status(at + "Download/nowhere"));
            Assert.AreEqual(404, Status(at + "Blame/no-such-file.txt"));
            Assert.AreEqual(404, Status(at + "Commit/deadbeefdeadbeefdeadbeefdeadbeefdeadbeef/"));
            Assert.AreEqual(200, Status("Repository/Tags/" + id));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SettingsShowTheChosenDataFolder()
        {
            SignInAsAdmin();
            Go("Settings");
            var chosen = Browser.Text("code.settings-path");
            var note = Browser.Text(".settings-path-note");
            Console.WriteLine("Data folder: " + chosen + "; " + note);
            StringAssert.Matches(chosen, new System.Text.RegularExpressions.Regex(@"^([A-Za-z]:\\|\\\\)"), "not a full path");
            // The data is in the chosen folder's bonobo-data subfolder (or App_Data itself), never shown as the folder.
            Assert.IsFalse(chosen.TrimEnd('\\').EndsWith("bonobo-data", StringComparison.OrdinalIgnoreCase), chosen);
            StringAssert.Contains(note, chosen.TrimEnd('\\'));
            if (!chosen.TrimEnd('\\').EndsWith("App_Data", StringComparison.OrdinalIgnoreCase))
            {
                StringAssert.Contains(note, chosen.TrimEnd('\\') + "\\bonobo-data\\");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheLanguageSwitchStaysOnTheSite()
        {
            SignInAsAdmin();
            Go("Home/ChangeCulture?lang=en&returnUrl=" + Uri.EscapeDataString("https://example.com/phish"));
            Assert.AreEqual(new Uri(Site).Host, Browser.Eval<string>("location.hostname"));
            Go("Home/ChangeCulture?lang=xx-nonsense-1&returnUrl=" + Uri.EscapeDataString(new Uri(Site).AbsolutePath + "/Repository/Index"));
            AssertOnPage("Repository/Index");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void BrowserAndSwitchLanguagesFindTheirTranslation()
        {
            // A browser asking for Austrian German gets German (before 7.4.0 it was cut to "de", which
            // matched no translation, so it got English).
            var origin = new Uri(Site).GetLeftPart(UriPartial.Authority);
            var userAgent = Browser.Eval<string>("navigator.userAgent");
            SignInAsAdmin();
            Go("Settings");
            var setting = Browser.Property<string>("#DefaultLanguage", "value");
            ChangeSettings(() => Browser.Select("#DefaultLanguage", ""));
            try
            {
                Browser.Call("Emulation.setUserAgentOverride", new { userAgent, acceptLanguage = "de-AT,de;q=0.9,en;q=0.5" });
                Browser.ClearSiteData(origin);
                Go("Home/LogOn");
                StringAssert.Contains(Browser.Text("h1"), "Anmelden", "de-AT finds the German translation");
            }
            finally
            {
                Browser.Call("Emulation.setUserAgentOverride", new { userAgent, acceptLanguage = "en-US,en;q=0.9" });
                Browser.ClearSiteData(origin);
                SignInAsAdmin();
                ChangeSettings(() => Browser.Select("#DefaultLanguage", setting));
            }

            // The language switch takes a language alone too.
            SignInAsAdmin();
            var back = Uri.EscapeDataString(new Uri(Site).AbsolutePath + "/Repository/Index");
            Go("Home/ChangeCulture?lang=fr&returnUrl=" + back);
            StringAssert.Contains(Browser.Eval<string>("document.documentElement.innerHTML"), "Déconnexion", "fr finds the French translation");
            Go("Home/ChangeCulture?lang=en-US&returnUrl=" + back);
            StringAssert.Contains(Browser.Eval<string>("document.documentElement.innerHTML"), Resources.Layout_LogOff);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheClonePageOffersGroupsAndKeepsPrivateRepositoriesPrivate()
        {
            SignInAsAdmin();
            var group = CreateGroup(Unique("clone-grp"));
            var name = Unique("clone-src");
            var id = CreateRepository(name, group);

            Go("Repository/Clone/" + id);
            Assert.IsTrue(Browser.Exists("select#GroupId"), "The Clone page has no group list");
            Assert.AreEqual("", Browser.Property<string>("#Name", "value"), "The name isn't the source's");
            var copy = Unique("clone-copy");
            Browser.Type("#Name", copy);
            Browser.Select("#GroupId", group.ToString());
            Submit("Repository/Clone");
            AssertNoErrors();
            Go("Group/Detail/" + group);
            StringAssert.Contains(Browser.Text("body"), copy);

            // A user without access to the source can't open its Clone page.
            var user = Unique("cloner");
            CreateUser(user);
            WithSetting("AllowUserRepositoryCreation", true, () =>
            {
                SignIn(user, UserPassword);
                Go("Repository/Clone/" + id);
                Assert.IsFalse(Browser.Exists("form[action*=\"Repository/Clone\"]"), "A user without access saw the Clone page");
            });
        }
    }
}
