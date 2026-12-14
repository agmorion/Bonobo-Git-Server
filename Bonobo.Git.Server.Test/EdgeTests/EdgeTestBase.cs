using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    /// <summary>
    /// Tests of the running application in headless Edge.  deploy/test-edge.sh installs the
    /// application with an empty database, sets the environment variables and runs these tests;
    /// without the variables they are skipped (inconclusive).
    ///
    /// All tests share one database, so each uses names of its own (Unique) and puts back any
    /// setting it changes.
    /// </summary>
    [TestClass]
    public abstract class EdgeTestBase
    {
        protected static readonly string Site = (Environment.GetEnvironmentVariable("BONOBO_E2E_URL") ?? "").TrimEnd('/');
        protected static readonly string AdminPassword = Environment.GetEnvironmentVariable("BONOBO_E2E_PASSWORD");
        protected const string UserPassword = "Edge-test-pass-1";

        private static string _profile;
        private static EdgeBrowser _browser;

        // What happened when admin first signed in, for DefaultPasswordTest.
        protected static string FirstSignInPath, GitBeforeChange;
        protected static List<string> DefaultPasswordAgainErrors;

        public TestContext TestContext { get; set; }

        protected static EdgeBrowser Browser
        {
            get { return _browser; }
        }

        [AssemblyInitialize]
        public static void AssemblyStart(TestContext context)
        {
            Resources.Culture = new System.Globalization.CultureInfo("en-US");
        }

        [AssemblyCleanup]
        public static void AssemblyEnd()
        {
            if (_browser != null)
            {
                _browser.Dispose();
                try
                {
                    Directory.Delete(_profile, true);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Edge may hold a file for a moment; it is in the temporary folder.
                }
            }
        }

        [TestInitialize]
        public void StartTest()
        {
            if (Site == "" || string.IsNullOrEmpty(AdminPassword))
            {
                Assert.Inconclusive("Edge tests run with deploy/test-edge.sh");
            }
            if (_browser == null)
            {
                Assert.IsNotNull(EdgeBrowser.FindEdge(), "Microsoft Edge isn't installed");
                _profile = Path.Combine(Path.GetTempPath(), "bonobo-edge-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_profile);
                _browser = new EdgeBrowser(_profile);
                ReplaceDefaultPassword();
            }
            Browser.SetViewport(1400, 1000);
            Browser.SetColorSchemePreference("light");
            SignInAsAdmin();
        }

        [TestCleanup]
        public void EndTest()
        {
            if (_browser != null && TestContext.CurrentTestOutcome != UnitTestOutcome.Passed)
            {
                try
                {
                    var file = Path.Combine(TestContext.TestResultsDirectory, TestContext.TestName + ".png");
                    Directory.CreateDirectory(TestContext.TestResultsDirectory);
                    Browser.Screenshot(file);
                    TestContext.AddResultFile(file);
                    TestContext.WriteLine("Page: " + Browser.Eval<string>("location.href") + ", screenshot: " + file);
                }
                catch (Exception e) when (e is InvalidOperationException || e is IOException || e is OperationCanceledException)
                {
                    TestContext.WriteLine("No screenshot: " + e.Message);
                }
            }
        }

        private static void ReplaceDefaultPassword()
        {
            SignIn("admin", "admin");
            if (Browser.Path.EndsWith("/LogOn"))
            {
                return;   // already replaced, by an earlier run against the same database
            }
            FirstSignInPath = Browser.Path;
            using (var git = GitClient.Bundled())
            {
                GitBeforeChange = git.Run("ls-remote " + GitUrl("anything", "admin", "admin")).StdErr;
            }
            foreach (var password in new[] { "admin", AdminPassword })
            {
                Browser.Type("#NewPassword", password);
                Browser.Type("#ConfirmPassword", password);
                Submit("ChangeDefaultPassword");
                DefaultPasswordAgainErrors = DefaultPasswordAgainErrors ?? Errors();
            }
            Assert.IsFalse(Browser.Path.Contains("ChangeDefaultPassword"), "The default password couldn't be replaced");
        }

        /// <summary>Closes Edge and starts it again with the same profile.</summary>
        protected static void RestartBrowser()
        {
            _browser.Dispose();
            _browser = new EdgeBrowser(_profile);
        }

        // ---- pages and addresses ----

        protected static string Unique(string name)
        {
            return name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        protected static void Go(string page)
        {
            Browser.Navigate(Site + "/" + page);
        }

        protected static void AssertOnPage(string page)
        {
            StringAssert.StartsWith(Browser.Path.TrimEnd('/') + "/", new Uri(Site).AbsolutePath + "/" + page.TrimEnd('/') + "/");
        }

        /// <summary>Git URLs use http: the 2.6.1 client doesn't know the internal certificate authority.</summary>
        protected static string GitUrl(string path, string user = null, string password = null)
        {
            var site = new Uri(Site);
            return "http://" + (user == null ? "" : user + ":" + Uri.EscapeDataString(password) + "@") + site.Host + site.AbsolutePath + "/" + path + ".git";
        }

        protected static string AdminUrl(string path)
        {
            return GitUrl(path, "admin", AdminPassword);
        }

        // ---- forms ----

        private static string SubmitButton(string action)
        {
            return "form[action*=\"" + action + "\"] [type=submit]";
        }

        /// <summary>Submits a form that the server answers (possibly with errors).</summary>
        protected static void Submit(string action)
        {
            Browser.AndWaitForPage(() => Browser.Click(SubmitButton(action)));
        }

        /// <summary>Submits a form that the page's own validation should stop.</summary>
        protected static void SubmitExpectingPageError(string action)
        {
            Browser.Click(SubmitButton(action));
            Browser.WaitFor("document.querySelector('.input-validation-error')");
        }

        protected static List<string> Errors()
        {
            return Browser.Texts(".field-validation-error, .validation-summary-errors li").Where(t => t != "").Distinct().ToList();
        }

        protected static void AssertNoErrors()
        {
            Assert.AreEqual("", string.Join("; ", Errors()));
        }

        protected static void AssertFieldError(string id, string message)
        {
            Browser.WaitFor("document.querySelector('#" + id + ".input-validation-error')");
            Browser.WaitFor("document.querySelector('[data-valmsg-for=\"" + id + "\"].field-validation-error')");
            StringAssert.Contains(Browser.Text("[data-valmsg-for=\"" + id + "\"]"), message);
        }

        // ---- signing in ----

        protected static void SignIn(string user, string password, bool remember = false)
        {
            Browser.ClearSiteData(new Uri(Site).GetLeftPart(UriPartial.Authority));
            Go("Home/LogOn");
            Browser.Type("#Username", user);
            Browser.Type("#Password", password);
            Browser.SetChecked("#RememberMe", remember);
            Submit("LogOn");
        }

        protected static void SignInAsAdmin()
        {
            SignIn("admin", AdminPassword);
            Assert.IsFalse(Browser.Path.EndsWith("/LogOn"), "admin couldn't sign in");
        }

        protected static void SignOut()
        {
            Go("Home/LogOff");
        }

        // ---- things to test with ----

        protected static Guid CreateUser(string name)
        {
            Go("Account/Create");
            Browser.Type("#Username", name);
            Browser.Type("#Name", "Given");
            Browser.Type("#Surname", name);
            Browser.Type("#Email", name + "@example.com");
            Browser.Type("#Password", UserPassword);
            Browser.Type("#ConfirmPassword", UserPassword);
            Submit("Account/Create");
            AssertNoErrors();
            return new Guid(Browser.Property<string>(".summary-success p", "id"));
        }

        protected static Guid CreateTeam(string name)
        {
            Go("Team/Create");
            Browser.Type("#Name", name);
            Browser.Type("#Description", "A team");
            Submit("Team/Create");
            AssertNoErrors();
            return new Guid(Browser.Property<string>(".summary-success p", "id"));
        }

        protected static Guid CreateGroup(string path, Guid? parent = null)
        {
            Go("Group/Create" + (parent.HasValue ? "?parentId=" + parent : ""));
            Browser.Type("#Name", path);
            Browser.Type("#Path", path);
            Submit("Group/Create");
            AssertNoErrors();
            AssertOnPage("Group/Detail");
            return IdFromAddress();
        }

        protected static Guid CreateRepository(string name, Guid? group = null)
        {
            Go("Repository/Create" + (group.HasValue ? "?groupId=" + group : ""));
            Browser.Type("#Name", name);
            Submit("Repository/Create");
            AssertNoErrors();
            Browser.AndWaitForPage(() => Browser.Click(".summary-success a"));
            return IdFromAddress();
        }

        protected static Guid IdFromAddress()
        {
            var match = System.Text.RegularExpressions.Regex.Match(Browser.Eval<string>("location.href"), "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}");
            Assert.IsTrue(match.Success, "No id in the address");
            return new Guid(match.Value);
        }

        protected static Guid? FindRepository(string name)
        {
            Go("Repository/Index");
            var id = Browser.Eval<string>("(Array.from(document.querySelectorAll('select#Repositories option')).find(o => o.text.trim() === " +
                                          EdgeBrowser.Js(name) + ") || {}).value");
            return id == null ? (Guid?)null : new Guid(System.Text.RegularExpressions.Regex.Match(id, "[0-9a-f-]{36}").Value);
        }

        /// <summary>Gives a user a role on a group (Developer, Maintainer, Owner...).</summary>
        protected static void AddMember(Guid group, Guid user, string role)
        {
            Go("Group/Members/" + group);
            Browser.Run("var f = Array.from(document.querySelectorAll('.group-member-add-row form')).find(x => x.elements.Kind.value === 'user');" +
                        "f.elements.MemberId.value = '" + user + "'; f.elements.Role.value = Array.from(f.elements.Role.options).find(o => o.value === '" + role + "' || o.text === '" + role + "').value; f.setAttribute('data-add', '');");
            Browser.AndWaitForPage(() => Browser.Click("form[data-add] [type=submit]"));
            Assert.IsTrue(Browser.Exists(".summary-success"));
        }

        protected static void EditRepository(Guid id, Action change)
        {
            Go("Repository/Edit/" + id);
            change();
            Submit("Repository/Edit");
            AssertNoErrors();
        }

        protected static void RenameRepository(Guid id, string name)
        {
            EditRepository(id, () => Browser.Type("#Name", name));
        }

        /// <summary>Saves the settings page after a change.</summary>
        protected static void ChangeSettings(Action change)
        {
            Go("Settings");
            change();
            Submit("Settings");
            AssertNoErrors();
            Assert.IsTrue(Browser.Exists(".summary-success"), "The settings weren't saved");
        }

        /// <summary>Sets a checkbox on the settings page for the duration of an action.</summary>
        protected static void WithSetting(string id, bool value, Action action)
        {
            Go("Settings");
            var before = Browser.Property<bool>("#" + id, "checked");
            ChangeSettings(() => Browser.SetChecked("#" + id, value));
            try
            {
                action();
            }
            finally
            {
                SignInAsAdmin();
                ChangeSettings(() => Browser.SetChecked("#" + id, before));
            }
        }
    }
}
