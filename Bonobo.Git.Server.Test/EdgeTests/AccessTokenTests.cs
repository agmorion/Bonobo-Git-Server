using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>
    /// Personal access tokens: made on the profile page, used by git as the password
    /// (docs/design/access-tokens.md).
    /// </summary>
    [TestClass]
    public class AccessTokenTests : EdgeTestBase
    {
        /// <summary>Makes a token on the signed-in user's Access tokens page and returns its secret.</summary>
        private static string MakeToken(string[] scopes, string kind = "All", string[] chosen = null, string name = null)
        {
            Go("Account/Tokens");
            Browser.Type("#name", name ?? Unique("token"));
            Browser.Run("document.querySelectorAll('input[name=scopes]').forEach(c => c.checked = " + EdgeBrowser.Js(string.Join(",", scopes)) + ".split(',').includes(c.value));" +
                        "document.querySelector('input[name=kind][value=" + kind + "]').click();");
            if (chosen != null)
            {
                var list = kind == "Groups" ? "#groups" : "#repositories";
                Browser.Run("Array.from(document.querySelectorAll('" + list + " option')).forEach(o => o.selected = " +
                            EdgeBrowser.Js(string.Join("\n", chosen)) + ".split('\\n').includes(o.text.trim()));");
            }
            Submit("Account/CreateToken");
            AssertNoErrors();
            Assert.IsFalse(Browser.Exists("#token-error"), Browser.Exists("#token-error") ? Browser.Text("#token-error") : "");
            var secret = Browser.Text("#new-token");
            StringAssert.StartsWith(secret, "bnpat_");
            return secret;
        }

        private static void AddMember(Guid group, Guid user, string role)
        {
            Go("Group/Members/" + group);
            Browser.Run("var f = Array.from(document.querySelectorAll('.group-member-add-row form')).find(x => x.elements.Kind.value === 'user');" +
                        "f.elements.MemberId.value = '" + user + "'; f.elements.Role.value = Array.from(f.elements.Role.options).find(o => o.value === '" + role + "' || o.text === '" + role + "').value; f.setAttribute('data-add', '');");
            Browser.AndWaitForPage(() => Browser.Click("form[data-add] [type=submit]"));
            Assert.IsTrue(Browser.Exists(".summary-success"));
        }

        private static void RemoveMember(Guid group, Guid user)
        {
            Go("Group/Members/" + group);
            Browser.Run("Array.from(document.querySelectorAll('.group-member-remove form')).find(f => f.elements.MemberId.value === '" + user + "').setAttribute('data-remove', '');");
            Browser.AndWaitForPage(() => Browser.Click("form[data-remove] [type=submit]"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TokensAreThePasswordWhateverTheUserName()
        {
            var name = Unique("tok");
            var id = CreateRepository(name);
            EditRepository(id, () => Browser.SetChecked("#AuditPushUser", true));
            var read = MakeToken(new[] { "read_repository" });
            Assert.IsTrue(Browser.Exists("#token-created"));
            StringAssert.Contains(Browser.Text("#token-created"), "admin@");
            Assert.IsFalse(Browser.Text("#token-created pre:last-of-type").Contains("bnpat_"), "the example URL leaves the token out");
            var write = MakeToken(new[] { "write_repository" });
            Go("Account/Tokens");
            Assert.IsFalse(Browser.Exists("#new-token"), "shown only once");
            Assert.IsFalse(Browser.Text("body").Contains(write), "the list doesn't show tokens");

            using (var git = GitClient.Bundled())
            {
                git.Clone(GitUrl(name, "anyone", read), "read").ExpectSuccess();
                git.Commit("a.txt", "1", "First");
                git.Push().ExpectFailure("write_repository");
                git.Run("remote set-url origin " + GitUrl(name, "mallory", write)).ExpectSuccess();
                git.Push().ExpectSuccess();
                git.Run("fetch origin refs/notes/*:refs/notes/*").ExpectSuccess();
                StringAssert.Contains(git.Run("log --notes=pusher --format=%N -1 master").StdOut, "admin", "the token's owner, not the typed name");
            }

            // Last used is recorded.
            Go("Account/Tokens");
            StringAssert.Contains(Browser.Text(".tokens-table tbody tr:first-child"), "UTC", "the write token was used last");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void GroupTokensReachTheirSubgroupsOnly()
        {
            var top = Unique("tg");
            var sub = Unique("ts");
            var other = Unique("to");
            var topId = CreateGroup(top);
            var subId = CreateGroup(sub, topId);
            var otherId = CreateGroup(other);
            var inSub = Unique("in");
            var outside = Unique("out");
            CreateRepository(inSub, subId);
            CreateRepository(outside, otherId);
            var token = MakeToken(new[] { "read_repository" }, "Groups", new[] { top });

            using (var git = GitClient.Bundled())
            {
                git.Run("ls-remote " + GitUrl(top + "/" + sub + "/" + inSub, "x", token)).ExpectSuccess();
                git.Run("ls-remote " + GitUrl(other + "/" + outside, "x", token)).ExpectFailure("read_repository");
                git.Run("ls-remote " + GitUrl(other + "/" + outside, "admin", AdminPassword)).ExpectSuccess();
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PushToCreateNeedsTheScopeAndStaysInTheTokensGroups()
        {
            var group = Unique("pc");
            CreateGroup(group);
            var otherGroup = Unique("pco");
            CreateGroup(otherGroup);
            var create = MakeToken(new[] { "create_repository" }, "Groups", new[] { group });
            var write = MakeToken(new[] { "write_repository" });
            WithSetting("AllowPushToCreate", true, () =>
            {
                using (var git = GitClient.Bundled())
                {
                    git.Init("new");
                    git.Commit("a.txt", "1", "First");
                    git.Run("remote add inside " + GitUrl(group + "/" + Unique("made"), "x", create)).ExpectSuccess();
                    git.Run("push inside master").ExpectSuccess();
                    git.Run("remote add deeper " + GitUrl(group + "/sub/" + Unique("made"), "x", create)).ExpectSuccess();
                    git.Run("push deeper master").ExpectSuccess();
                    git.Run("remote add outside " + GitUrl(otherGroup + "/" + Unique("made"), "x", create)).ExpectSuccess();
                    git.Run("push outside master").ExpectFailure("can't create a repository at this path");
                    git.Run("remote add top " + GitUrl(Unique("made"), "x", create)).ExpectSuccess();
                    git.Run("push top master").ExpectFailure("can't create a repository at this path");
                    git.Run("remote add noscope " + GitUrl(group + "/" + Unique("made"), "x", write)).ExpectSuccess();
                    git.Run("push noscope master").ExpectFailure("create_repository");
                }
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RevokedSwitchedOffAndWebSignInAreRefused()
        {
            var name = Unique("rv");
            CreateRepository(name);
            var token = MakeToken(new[] { "read_repository" });
            using (var git = GitClient.Bundled())
            {
                git.Run("ls-remote " + GitUrl(name, "x", token)).ExpectSuccess();

                WithSetting("AccessTokensEnabled", false, () =>
                {
                    git.Run("ls-remote " + GitUrl(name, "x", token)).ExpectFailure("Authentication failed");
                    Go("Account/Tokens");
                    Assert.IsTrue(Browser.Exists("#tokens-off"));
                    Assert.IsFalse(Browser.Exists("#create-token"));
                });
                git.Run("ls-remote " + GitUrl(name, "x", token)).ExpectSuccess();

                // Never a password for the web pages.
                SignIn("admin", token);
                AssertOnPage("Home/LogOn");
                SignInAsAdmin();

                Go("Account/Tokens");
                Browser.AndWaitForPage(() => Browser.Click(".tokens-table tbody tr:first-child .tokens-revoke"));
                git.Run("ls-remote " + GitUrl(name, "x", token)).ExpectFailure("Authentication failed");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ATokenLosesWhatItsOwnerLoses()
        {
            var user = Unique("tu");
            var userId = CreateUser(user);
            var groupPath = Unique("tl");
            var group = CreateGroup(groupPath);
            var name = Unique("tr");
            CreateRepository(name, group);
            AddMember(group, userId, "Developer");
            var path = groupPath + "/" + name;

            SignIn(user, UserPassword);
            var token = MakeToken(new[] { "write_repository" });
            // The page offers only what the user can reach.
            Go("Account/Tokens");
            Assert.AreEqual(1, Browser.Eval<int>("document.querySelectorAll('#groups option').length"));
            using (var git = GitClient.Bundled())
            {
                git.Clone(GitUrl(path, user, token), "work").ExpectSuccess();
                git.Commit("a.txt", "1", "First");
                git.Push().ExpectSuccess();

                SignInAsAdmin();
                RemoveMember(group, userId);
                git.Commit("b.txt", "2", "Second");
                Assert.AreNotEqual(0, git.Push().ExitCode, "the owner lost the group");

                // Administrators see and revoke anyone's tokens.
                Go("Account/Tokens/" + userId);
                Assert.AreEqual(1, Browser.Eval<int>("document.querySelectorAll('.tokens-table tbody tr').length"));
                Assert.IsFalse(Browser.Exists("#create-token"), "tokens are made only by their owner");
                Browser.AndWaitForPage(() => Browser.Click("#revoke-all"));
                Assert.IsTrue(Browser.Exists("#no-tokens"));
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PasswordsCantLookLikeTokens()
        {
            Go("Account/Create");
            Browser.Type("#Username", Unique("pw"));
            Browser.Type("#Name", "Given");
            Browser.Type("#Surname", "Name");
            Browser.Type("#Email", "pw@example.com");
            Browser.Type("#Password", "bnpat_password");
            Browser.Type("#ConfirmPassword", "bnpat_password");
            Submit("Account/Create");
            Assert.IsTrue(Errors().Any(e => e.Contains("bnpat_")), string.Join("; ", Errors()));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ScopesAndReachesAreOnePerLineWithTheirHelpBeside()
        {
            Go("Account/Tokens");
            const string tops = "Array.from(document.querySelectorAll('{0}')).map(e => Math.round(e.getBoundingClientRect().top)).join(',')";
            var scopes = Browser.Eval<string>(string.Format(tops, ".tokens-option-name")).Split(',').Select(int.Parse).ToArray();
            Assert.AreEqual(3, scopes.Length);
            Assert.IsTrue(scopes[0] < scopes[1] && scopes[1] < scopes[2], "one scope per line: " + string.Join(",", scopes));
            Assert.IsTrue(Browser.Eval<bool>("Array.from(document.querySelectorAll('.tokens-option')).every(l => " +
                "l.querySelector('.tokens-option-help').getBoundingClientRect().left > l.querySelector('.tokens-option-name').getBoundingClientRect().right)"),
                "the description is to the right of its scope");
            // Both columns are left-aligned: every checkbox, and every description, starts at the same x.
            const string lefts = "new Set(Array.from(document.querySelectorAll('{0}')).map(e => Math.round(e.getBoundingClientRect().left))).size";
            Assert.AreEqual(1, Browser.Eval<int>(string.Format(lefts, "input[name=scopes]")), "the checkboxes line up");
            Assert.AreEqual(1, Browser.Eval<int>(string.Format(lefts, ".tokens-option-help")), "the descriptions line up");
            var reaches = Browser.Eval<string>(string.Format(tops, ".tokens-reach")).Split(',').Select(int.Parse).ToArray();
            Assert.IsTrue(reaches.Zip(reaches.Skip(1), (a, b) => a < b).All(x => x), "one reach per line: " + string.Join(",", reaches));
            Assert.IsTrue(Browser.Eval<bool>("document.querySelector('.tokens-list-hint').hidden"), "no Ctrl hint without a list");
            Browser.Click("input[name=kind][value=Repositories]");
            Assert.IsFalse(Browser.Eval<bool>("document.querySelector('.tokens-list-hint').hidden"));
            Assert.IsFalse(Browser.Eval<bool>("document.getElementById('repositories').hidden"));
            // Clicking a description ticks its scope.
            Browser.Run("document.querySelector('input[name=scopes][value=write_repository]').checked = false;");
            Browser.Run("document.querySelectorAll('.tokens-option-help')[1].click();");
            Assert.IsTrue(Browser.Eval<bool>("document.querySelector('input[name=scopes][value=write_repository]').checked"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void HigherScopesTickAndDisableTheScopesTheyInclude()
        {
            Go("Account/Tokens");
            Func<string> state = () => Browser.Eval<string>(
                "Array.from(document.querySelectorAll('input[name=scopes]')).map(c => (c.checked ? 'x' : '-') + (c.disabled ? 'd' : '')).join(' ')");
            const string read = "input[name=scopes][value=read_repository]";
            const string write = "input[name=scopes][value=write_repository]";
            const string create = "input[name=scopes][value=create_repository]";
            // read, write, create: x = ticked, d = disabled.
            Assert.AreEqual("x - -", state());
            Browser.Click(create);
            Assert.AreEqual("xd xd x", state(), "create includes write and read");
            StringAssert.Contains(Browser.Eval<string>("document.querySelector('" + read + "').closest('label').title"), "write_repository");
            Browser.Click(create);
            Assert.AreEqual("xd x -", state(), "write stays ticked and is enabled; read is still included in write");
            Browser.Click(write);
            Assert.AreEqual("x - -", state(), "read stays ticked and is enabled");

            // Browsers don't post disabled boxes; the server adds what a scope includes.
            Browser.Type("#name", Unique("stack"));
            Browser.Click(create);
            Submit("Account/CreateToken");
            AssertNoErrors();
            StringAssert.Contains(Browser.Text(".tokens-table tbody tr:first-child"), "read_repository, write_repository, create_repository");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheFormExplainsWhatIsMissing()
        {
            Go("Account/Tokens");
            Browser.Type("#name", Unique("bad"));
            Browser.Run("document.querySelectorAll('input[name=scopes]').forEach(c => c.checked = false);");
            Submit("Account/CreateToken");
            StringAssert.Contains(Browser.Text("#token-error"), "scope");
            Assert.AreEqual(Browser.Property<string>("#name", "value").Length > 0, true, "the form keeps what was typed");
            Browser.Run("document.querySelector('input[name=scopes][value=read_repository]').checked = true; document.querySelector('input[name=kind][value=Repositories]').click();");
            Submit("Account/CreateToken");
            StringAssert.Contains(Browser.Text("#token-error"), "repository");
        }
    }
}
