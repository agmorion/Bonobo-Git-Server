using System;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    [TestClass]
    public class SignInPageTests : EdgeTestBase
    {
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DefaultPasswordMustBeReplaced()
        {
            if (FirstSignInPath == null)
            {
                Assert.Inconclusive("The database already had another admin password");
            }
            StringAssert.Contains(FirstSignInPath, "ChangeDefaultPassword");
            StringAssert.Contains(GitBeforeChange, "still has its default password");
            CollectionAssert.Contains(DefaultPasswordAgainErrors, Resources.DefaultPassword_SameAsOld);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PagesRequireSignIn()
        {
            SignOut();
            Go("Account/Detail/7479fc09-2c0b-4e93-a2cf-5e4bbf6bab4f");
            AssertOnPage("Home/LogOn");
            StringAssert.Contains(Browser.Eval<string>("decodeURIComponent(location.search)"), "/Account/Detail/7479fc09-2c0b-4e93-a2cf-5e4bbf6bab4f");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void EmptyUserAndPasswordAreRefused()
        {
            SignOut();
            Go("Home/LogOn");
            SubmitExpectingPageError("LogOn");
            Assert.IsTrue(Browser.Exists("#Username.input-validation-error"));
            Assert.IsTrue(Browser.Exists("#Password.input-validation-error"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void WrongPasswordIsRefused()
        {
            SignIn("admin", "wrong-" + AdminPassword);
            AssertOnPage("Home/LogOn");
            Assert.AreNotEqual(0, Errors().Count);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RememberMeSurvivesRestartingTheBrowser()
        {
            SignIn("admin", AdminPassword, remember: true);
            RestartBrowser();
            Go("Repository/Index");
            AssertOnPage("Repository");

            SignIn("admin", AdminPassword, remember: false);
            RestartBrowser();
            Go("Repository/Index");
            AssertOnPage("Home/LogOn");
        }
    }

    [TestClass]
    public class UserAndTeamPageTests : EdgeTestBase
    {
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateUserNameIsReportedWhileTypingANewUser()
        {
            var name = Unique("user");
            CreateUser(name);
            Go("Account/Create");
            Browser.Type("#Username", name);
            Browser.Type("#Name", "x");
            AssertFieldError("Username", Resources.Validation_Duplicate_Name);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RolesAreCalledSystemAdministratorAndOwners()
        {
            var id = CreateUser(Unique("user"));
            Go("Account/Edit/" + id);
            StringAssert.Contains(Browser.Text(".checkboxlist"), Resources.Role_SystemAdministrator);
            Assert.IsFalse(Browser.Text(".checkboxlist").Contains("Administrator"), "the stored role name isn't shown");
            Go("Account/Detail/3eb9995e-99e3-425a-b978-1409bdd61fb6");
            StringAssert.Contains(Browser.Text("body"), Resources.Role_SystemAdministrator, "the admin's roles");
            Go("Repository/Create");
            StringAssert.Contains(Browser.Text("body"), Resources.Repository_Detail_Administrators);
            Assert.AreEqual("Owners", Resources.Repository_Detail_Administrators);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateUserNameIsReportedWhileEditing()
        {
            var name = Unique("user");
            CreateUser(name);
            var other = CreateUser(Unique("user"));
            Go("Account/Edit/" + other);
            Browser.Type("#Username", name);
            Browser.Type("#Name", "x");
            AssertFieldError("Username", Resources.Validation_Duplicate_Name);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OtherUserFieldsCanBeEdited()
        {
            var id = CreateUser(Unique("user"));
            Go("Account/Edit/" + id);
            Browser.Type("#Name", "somename");
            Submit("Account/Edit");
            AssertNoErrors();
            Go("Account/Edit/" + id);
            Assert.AreEqual("somename", Browser.Property<string>("#Name", "value"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void UsersCanBeDeleted()
        {
            var name = Unique("user");
            var id = CreateUser(name);
            Go("Account/Delete/" + id);
            Submit("Account/Delete");
            Assert.IsTrue(Browser.Exists(".summary-success"));
            Assert.IsFalse(Browser.Eval<bool>("document.body.textContent.includes(" + EdgeBrowser.Js(name) + ")"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateTeamNameIsReportedWhileTypingANewTeam()
        {
            var name = Unique("team");
            CreateTeam(name);
            Go("Team/Create");
            Browser.Type("#Name", name);
            Browser.Type("#Description", "x");
            AssertFieldError("Name", Resources.Validation_Duplicate_Name);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateTeamNameIsReportedWhileEditing()
        {
            var name = Unique("team");
            CreateTeam(name);
            var other = CreateTeam(Unique("team"));
            Go("Team/Edit/" + other);
            Browser.Type("#Name", name);
            Browser.Type("#Description", "x");
            AssertFieldError("Name", Resources.Validation_Duplicate_Name);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OtherTeamFieldsCanBeEdited()
        {
            var id = CreateTeam(Unique("team"));
            Go("Team/Edit/" + id);
            Browser.Type("#Description", "somename");
            Submit("Team/Edit");
            AssertNoErrors();
            Go("Team/Edit/" + id);
            Assert.AreEqual("somename", Browser.Property<string>("#Description", "value"));
        }
    }

    [TestClass]
    public class SettingsPageTests : EdgeTestBase
    {
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SelectedLanguageIsSaved()
        {
            string before = null;
            ChangeSettings(() =>
            {
                before = Browser.Property<string>("#DefaultLanguage", "value");
                Assert.AreNotEqual("de-DE", before);
                Browser.Select("#DefaultLanguage", "de-DE");
            });
            try
            {
                Go("Settings");
                Assert.AreEqual("de-DE", Browser.Property<string>("#DefaultLanguage", "value"));
            }
            finally
            {
                ChangeSettings(() => Browser.Select("#DefaultLanguage", before));
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void LinksRegexCanBeEmptied()
        {
            ChangeSettings(() => Browser.Type("#LinksRegex", "some_value"));
            ChangeSettings(() => Browser.Type("#LinksRegex", ""));
            Go("Settings");
            Assert.AreEqual("", Browser.Property<string>("#LinksRegex", "value"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void BrokenLinksRegexIsReportedWhileTyping()
        {
            Go("Settings");
            Browser.Type("#LinksRegex", "\\");
            Browser.Type("#LinksUrl", "x");
            AssertFieldError("LinksRegex", Resources.Validation_Invalid_Regex.Replace("{0}", ""));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void BrokenLinksRegexIsNotSaved()
        {
            Go("Settings");
            Browser.Type("#LinksRegex", "\\");
            SubmitExpectingPageError("Settings");
            Assert.IsTrue(Browser.Exists("#LinksRegex.input-validation-error"));
            Go("Settings");
            Assert.AreNotEqual("\\", Browser.Property<string>("#LinksRegex", "value"));
        }
    }

    [TestClass]
    public class RepositoryPageTests : EdgeTestBase
    {
        private const string AdminBoxes = "input[name=PostedSelectedAdministrators]";

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CheckboxesStayCheckedWhenCreatingFails()
        {
            var name = Unique("repo");
            CreateRepository(name);
            CreateUser(Unique("user"));
            Go("Repository/Create");
            // The server has to find the mistake, so skip the page's own validation.
            Browser.Run("$('form[action*=\"Repository/Create\"]').data('validator', null).off('submit');");
            Browser.Type("#Name", name);
            Browser.SetAllChecked(".checkboxlist input[type=checkbox]", true);
            Submit("Repository/Create");
            Assert.AreNotEqual(0, Errors().Count);
            Assert.IsTrue(Browser.Eval<int>("document.querySelectorAll('.checkboxlist input[type=checkbox]').length") >= 2);
            Assert.IsFalse(Browser.Exists(".checkboxlist input[type=checkbox]:not(:checked)"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateNameIsRefusedInAnyCase()
        {
            var name = Unique("repo");
            CreateRepository(name);
            foreach (var duplicate in new[] { name, name.ToUpperInvariant() })
            {
                Go("Repository/Create");
                Browser.Type("#Name", duplicate);
                SubmitExpectingPageError("Repository/Create");
                AssertFieldError("Name", Resources.Validation_Duplicate_Name);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RenamingToAnExistingNameIsRefusedInAnyCase()
        {
            var name = Unique("repo");
            CreateRepository(name);
            var other = CreateRepository(Unique("other"));
            foreach (var duplicate in new[] { name, name.ToUpperInvariant() })
            {
                Go("Repository/Edit/" + other);
                Browser.Type("#Name", duplicate);
                SubmitExpectingPageError("Repository/Edit");
                AssertFieldError("Name", Resources.Validation_Duplicate_Name);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void DuplicateNameIsReportedWhileTyping()
        {
            var name = Unique("repo");
            CreateRepository(name);
            var other = CreateRepository(Unique("other"));
            foreach (var page in new[] { "Repository/Create", "Repository/Edit/" + other })
            {
                Go(page);
                Browser.Type("#Name", name);
                Browser.Type("#Description", "x");
                AssertFieldError("Name", Resources.Validation_Duplicate_Name);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OtherFieldsCanBeEdited()
        {
            var id = CreateRepository(Unique("repo"));
            EditRepository(id, () => Browser.Type("#Description", "another description"));
            Go("Repository/Edit/" + id);
            Assert.AreEqual("another description", Browser.Property<string>("#Description", "value"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SystemAdministratorCanRemoveEveryRepositoryAdministrator()
        {
            var id = CreateRepository(Unique("repo"));
            EditRepository(id, () => Browser.SetAllChecked(AdminBoxes, false));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RepositoryAdministratorCannotRemoveThemselves()
        {
            var user = Unique("user");
            var userId = CreateUser(user);
            var id = CreateRepository(Unique("repo"));
            EditRepository(id, () => Browser.SetChecked(AdminBoxes + "[value=\"" + userId + "\"]", true));

            SignIn(user, UserPassword);
            Go("Repository/Edit/" + id);
            Browser.SetAllChecked(AdminBoxes, false);
            Submit("Repository/Edit");
            CollectionAssert.Contains(Errors(), Resources.Repository_Edit_CantRemoveYourself);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AnonymousPushOfANewRepositoryFollowsTheGlobalSetting()
        {
            Go("Repository/Create");
            Assert.AreEqual(RepositoryPushMode.Global.ToString("D"), PushModeNumber(Browser.Property<string>("#AllowAnonymousPush", "value")));
        }

        private static string PushModeNumber(string value)
        {
            return ((RepositoryPushMode)Enum.Parse(typeof(RepositoryPushMode), value)).ToString("D");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void InvalidAnonymousPushModeIsRefused()
        {
            var id = CreateRepository(Unique("repo"));
            foreach (var page in new[] { "Repository/Edit/" + id, "Repository/Create" })
            {
                Go(page);
                if (page.EndsWith("Create"))
                {
                    Browser.Type("#Name", Unique("repo"));
                }
                Browser.SetChecked("#AllowAnonymous", true);
                Browser.Run("var o = document.querySelector('#AllowAnonymousPush').selectedOptions[0]; o.value = '47';");
                Submit(page.Substring(0, page.IndexOf('/', 11) < 0 ? page.Length : page.IndexOf('/', 11)));
                CollectionAssert.Contains(Errors(), Resources.Repository_Edit_InvalidAnonymousPushMode, page);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void BrokenLinksRegexIsReportedWhileTyping()
        {
            var id = CreateRepository(Unique("repo"));
            Go("Repository/Edit/" + id);
            Browser.SetChecked("#LinksUseGlobal", false);
            Browser.Type("#LinksRegex", "\\");
            Browser.Type("#Description", "x");
            AssertFieldError("LinksRegex", Resources.Validation_Invalid_Regex.Replace("{0}", ""));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RepositoriesCanBeDeleted()
        {
            var name = Unique("repo");
            var id = CreateRepository(name);
            Go("Repository/Delete/" + id);
            Submit("Repository/Delete");
            Assert.IsTrue(Browser.Exists(".summary-success"));
            Assert.IsNull(FindRepository(name));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void GoToRepositoryMenuWorks()
        {
            var name = Unique("repo");
            var other = Unique("other");
            var id = CreateRepository(name);
            var otherId = CreateRepository(other);
            Browser.AndWaitForPage(() => Browser.SelectByText("select#Repositories", name));
            Assert.AreEqual(id, IdFromAddress());
            Browser.AndWaitForPage(() => Browser.SelectByText("select#Repositories", other));
            Assert.AreEqual(otherId, IdFromAddress());
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AdministratorMayTakeOverAnOldPathAfterAWarning()
        {
            var name = Unique("repo");
            var id = CreateRepository(name);
            RenameRepository(id, Unique("renamed"));

            Go("Repository/Create");
            Browser.Type("#Name", name);
            Submit("Repository/Create");
            Assert.AreEqual(1, Errors().Count(e => e.Contains("is the old address of")), "The warning should be shown once");
            Browser.SetChecked("input[name=TakeOverOldPath]", true);
            Submit("Repository/Create");
            AssertNoErrors();
            Assert.IsNotNull(FindRepository(name));
            Go("Repository/Detail/" + id);
            Assert.IsFalse(Browser.Exists(".old-paths"), "The old path is gone");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OtherUsersMayNotTakeOverAnOldPath()
        {
            var user = Unique("user");
            CreateUser(user);
            var name = Unique("repo");
            RenameRepository(CreateRepository(name), Unique("renamed"));
            WithSetting("AllowUserRepositoryCreation", true, () =>
            {
                SignIn(user, UserPassword);
                Go("Repository/Create");
                Browser.Type("#Name", name);
                Submit("Repository/Create");
                Assert.AreEqual(1, Errors().Count(e => e.Contains("is the old address of")));
                Assert.IsFalse(Browser.Exists("input[name=TakeOverOldPath]"));
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OldPathsCanBeRemoved()
        {
            var name = Unique("repo");
            var id = CreateRepository(name);
            RenameRepository(id, Unique("renamed"));
            Go("Repository/Detail/" + id);
            CollectionAssert.Contains(Browser.Texts(".old-paths code"), name + ".git");
            Submit("RemoveOldPath");
            Assert.IsFalse(Browser.Exists(".old-paths"));
        }
    }

    [TestClass]
    public class LayoutTests : EdgeTestBase
    {
        private const string Background = "getComputedStyle(document.body).backgroundColor";

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void NavigationPaneStaysCollapsed()
        {
            Go("Repository/Index");
            Assert.AreEqual("true", NavExpanded());
            var wide = NavWidth();
            Browser.Click(".nav-toggle");
            Browser.WaitFor("document.querySelector('.sidenav').offsetWidth < " + wide);
            Assert.AreEqual("false", NavExpanded());
            Go("Settings");
            Assert.IsTrue(NavWidth() < wide, "Collapsed on the next page too");
            Browser.Click(".nav-toggle");
            Browser.WaitFor("document.querySelector('.sidenav').offsetWidth === " + wide);
        }

        private static int NavWidth()
        {
            return Browser.Property<int>(".sidenav", "offsetWidth");
        }

        private static string NavExpanded()
        {
            return Browser.Eval<string>("document.querySelector('.nav-toggle').getAttribute('aria-expanded')");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void NarrowPagesHaveASlideOutMenuAndNoSidewaysScroll()
        {
            // A name and group path as long as real ones.
            CreateRepository(Unique("a-repository-with-a-rather-long-name"), CreateGroup(Unique("a-group-with-a-long-name")));
            Browser.SetViewport(420, 900);
            Go("Repository/Index");
            Assert.IsTrue(Browser.Eval<bool>("document.documentElement.scrollWidth <= window.innerWidth"), "Sideways scroll");
            Assert.AreEqual("false", NavExpanded());
            Browser.Click(".nav-toggle");
            Assert.AreEqual("true", NavExpanded());
            Browser.Click(".nav-backdrop");
            Assert.AreEqual("false", NavExpanded());
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void YourNameOpensAMenuOfYourOwnPages()
        {
            var user = Unique("menu");
            var id = CreateUser(user);
            SignIn(user, UserPassword);
            Go("Repository/Index");
            const string open = "!document.getElementById('account-items').hidden";
            Assert.IsFalse(Browser.Eval<bool>(open));
            Browser.Click("#account-button");
            Assert.IsTrue(Browser.Eval<bool>(open));
            Assert.AreEqual("true", Browser.Eval<string>("document.getElementById('account-button').getAttribute('aria-expanded')"));
            CollectionAssert.AreEqual(new[] { Resources.Layout_Profile, Resources.Layout_Appearance, Resources.Layout_AccessTokens, Resources.Layout_About, Resources.Layout_LogOff },
                Browser.Texts("#account-items a").Select(t => t.Trim()).ToArray());
            StringAssert.EndsWith(Browser.Property<string>("#menu-profile", "href"), "/Account/Edit/" + id);

            // Keyboard: Escape closes it and gives the focus back; Down opens it on the first item.
            Browser.Press("Escape", 27);
            Assert.IsFalse(Browser.Eval<bool>(open));
            Assert.AreEqual("account-button", Browser.Eval<string>("document.activeElement.id"));
            Browser.Press("ArrowDown", 40);
            Assert.AreEqual("menu-profile", Browser.Eval<string>("document.activeElement.id"));
            Browser.Press("ArrowUp", 38);
            Assert.AreEqual("menu-logoff", Browser.Eval<string>("document.activeElement.id"));
            // A click elsewhere closes it.
            Browser.Run("document.querySelector('.content').click();");
            Assert.IsFalse(Browser.Eval<bool>(open));

            // The profile is just the profile now, and the browser isn't invited to fill in passwords.
            Browser.Navigate(Browser.Property<string>("#menu-profile", "href"));
            Assert.IsFalse(Browser.Exists("#appearance"));
            Assert.IsFalse(Browser.Exists("#manage-tokens"));
            Assert.AreEqual("current-password", Browser.Property<string>("#OldPassword", "autocomplete"));
            Assert.AreEqual("new-password", Browser.Property<string>("#NewPassword", "autocomplete"));
            Assert.IsTrue(Browser.Exists("#password-hint"));
            Browser.Navigate(Browser.Property<string>("#menu-appearance", "href"));
            AssertOnPage("Account/Appearance");
            Assert.IsTrue(Browser.Exists("#appearance"));
            Browser.Navigate(Browser.Property<string>("#menu-tokens", "href"));
            AssertOnPage("Account/Tokens");

            // An administrator still reaches another user's tokens from that user's profile.
            SignInAsAdmin();
            Go("Account/Edit/" + id);
            Assert.IsTrue(Browser.Exists("#manage-tokens"));
            WithSetting("AccessTokensEnabled", false, () =>
            {
                Go("Repository/Index");
                Assert.IsFalse(Browser.Exists("#menu-tokens"), "no menu item for a page that's switched off");
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CurrentPageIsMarkedInTheMenu()
        {
            foreach (var page in new[] { "Repository", "Group", "Account", "Team", "Settings" })
            {
                Go(page + "/Index");
                var current = Browser.Texts(".sidenav [aria-current=page]");
                Assert.AreEqual(1, current.Count, page);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ThemeIsPreviewedSavedAndKeptForTheUser()
        {
            var user = Unique("user");
            CreateUser(user);
            SignIn(user, UserPassword);
            OpenAppearance();
            var light = Browser.Eval<string>(Background);
            Browser.Click("input[name=theme][value=Dark]");
            Assert.AreNotEqual(light, Browser.Eval<string>(Background), "Previewed at once");
            Submit("Account/Appearance");
            Assert.IsTrue(Browser.Exists("#appearance .summary-success"));
            var dark = Browser.Eval<string>(Background);

            SignIn(user, UserPassword);
            Go("Repository/Index");
            Assert.AreEqual("dark", Browser.Eval<string>("document.documentElement.dataset.theme"));
            Assert.AreEqual(dark, Browser.Eval<string>(Background), "Dark although the system is light");

            SignInAsAdmin();
            Assert.AreEqual("auto", Browser.Eval<string>("document.documentElement.dataset.theme"), "Another user isn't affected");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AutomaticThemeFollowsTheSystem()
        {
            Go("Repository/Index");
            var light = Browser.Eval<string>(Background);
            Browser.SetColorSchemePreference("dark");
            Assert.AreNotEqual(light, Browser.Eval<string>(Background));
        }

        private static void OpenAppearance()
        {
            Browser.Navigate(Browser.Property<string>("#menu-appearance", "href"));
        }
    }
}
