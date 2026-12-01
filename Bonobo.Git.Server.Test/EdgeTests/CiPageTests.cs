using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>The CI/CD Validate page (Ci/Validate).</summary>
    [TestClass]
    public class CiPageTests : EdgeTestBase
    {
        private const string TwoStages =
            "stages: [build, test]\n" +
            "compile:\n" +
            "  stage: build\n" +
            "  script: make\n" +
            "unit:\n" +
            "  script: make test\n" +
            "  needs: [compile]\n" +
            "release:\n" +
            "  stage: test\n" +
            "  script: make release\n" +
            "  rules:\n" +
            "    - if: $CI_COMMIT_TAG\n" +
            "      when: manual\n";

        private static void Validate(string content, string reference = null, string repository = null)
        {
            Go("Ci/Validate");
            if (repository != null) Browser.Select("#Repository", repository);
            if (reference != null) Browser.Type("#Ref", reference);
            Browser.Type("#Content", content);
            Submit("Ci/Validate");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ThePageIsInTheMenu()
        {
            Go("Repository/Index");
            Browser.AndWaitForPage(() => Browser.Click(".sidenav a[href$=\"/Ci/Validate\"]"));
            AssertOnPage("Ci/Validate");
            Assert.AreEqual("page", Browser.Property<string>(".sidenav a[href$=\"/Ci/Validate\"]", "ariaCurrent"));
            Assert.AreEqual(Resources.Ci_Validate_Title, Browser.Text("h1"));
            Assert.AreEqual("", Browser.Eval<string>("Array.from(document.querySelector('.ci-validate-form').childNodes).filter(n => n.nodeType === 3).map(n => n.textContent.trim()).join('')"),
                "no stray text in the form");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void APastedFileShowsItsPipeline()
        {
            Validate(TwoStages);
            Assert.AreEqual(Resources.Ci_Validate_Valid, Browser.Text(".ci-result-ok"));
            CollectionAssert.AreEqual(new[] { "build", "test" }, Browser.Texts(".ci-stage h3"));
            CollectionAssert.AreEqual(new[] { "compile", "unit" }, Browser.Texts(".ci-job-name"), "release only runs for tags");
            StringAssert.Contains(Browser.Text(".ci-stage:nth-child(2) .ci-needs"), "compile");
            Assert.AreEqual(TwoStages, Browser.Eval<string>("document.querySelector('#Content').value").Replace("\r\n", "\n"), "the text stays in the box");

            Validate(TwoStages, "v1.0");
            Browser.SetChecked("#IsTag", true);
            Submit("Ci/Validate");
            CollectionAssert.AreEqual(new[] { "compile", "unit", "release" }, Browser.Texts(".ci-job-name"));
            StringAssert.Contains(Browser.Text(".ci-stage:nth-child(2) .ci-job:last-child summary"), "manual");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ErrorsShowTheLine()
        {
            Validate("build:\n  script: make\n  scirpt: oops\n");
            var error = Browser.Text(".ci-result-error");
            StringAssert.Contains(error, ".gitlab-ci.yml, line 3");
            StringAssert.Contains(error, "unknown keyword scirpt");
            Assert.IsFalse(Browser.Exists(".ci-stages"));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void YamlThatLooksLikeHtmlIsAccepted()
        {
            Validate("build:\n  script:\n    - echo \"<b>bold</b>\" > out.html\n");
            Assert.AreEqual(Resources.Ci_Validate_Valid, Browser.Text(".ci-result-ok"));
            Browser.Click(".ci-job summary");
            StringAssert.Contains(Browser.Text(".ci-job .ci-script"), "echo \"<b>bold</b>\" > out.html", "shown as text, not HTML");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheCommittedFileAndItsIncludesAreRead()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("ci");
                CreateRepository(name);
                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                git.Commit(".gitlab-ci.yml", "ignored:\n  script: x\n", "GitLab file");
                git.Commit(".bonobo-ci.yml", "include: ci/jobs.yml\nlocal:\n  script: here\n", "Bonobo file");
                git.Commit("ci/jobs.yml", "included:\n  stage: build\n  script: there\n", "Included jobs");
                git.Push().ExpectSuccess();
                git.Run("tag v2").ExpectSuccess();
                git.Run("push origin v2").ExpectSuccess();

                Go("Ci/Validate?repository=" + name);
                StringAssert.Contains(Browser.Text(".ci-source"), ".bonobo-ci.yml");
                Assert.AreEqual("master", Browser.Property<string>("#Ref", "value"), "the default branch");
                CollectionAssert.AreEqual(new[] { "included", "local" }, Browser.Texts(".ci-job-name"));
                StringAssert.Contains(Browser.Text(".ci-files"), "ci/jobs.yml");

                // A pasted file is checked with the includes of the chosen branch or tag.
                Validate("include: ci/jobs.yml\npasted:\n  script: x\n", "v2", name);
                StringAssert.Contains(Browser.Text(".ci-source"), ".bonobo-ci.yml");
                Assert.IsTrue(Browser.Property<bool>("#IsTag", "checked"), "v2 is a tag");
                CollectionAssert.AreEqual(new[] { "included", "pasted" }, Browser.Texts(".ci-job-name"));

                Go("Ci/Validate?repository=" + name + "&reference=nothing");
                Assert.AreEqual(string.Format(Resources.Ci_Validate_RefNotFound, name, "nothing"), Browser.Text(".ci-result-problem"));
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RepositoriesOthersCantPullAreNotFound()
        {
            var name = Unique("private-ci");
            CreateRepository(name);
            var user = Unique("ciuser");
            CreateUser(user);
            SignIn(user, UserPassword);

            Go("Ci/Validate");
            Assert.IsFalse(Browser.Texts("#Repository option").Contains(name), "not offered");
            Go("Ci/Validate?repository=" + name);
            Assert.AreEqual(Resources.Ci_Validate_RepositoryNotFound, Browser.Text(".ci-result-problem"));
            Go("Ci/Validate?repository=no-such-repository");
            Assert.AreEqual(Resources.Ci_Validate_RepositoryNotFound, Browser.Text(".ci-result-problem"), "the same answer as for one that doesn't exist");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SigningInIsRequired()
        {
            SignOut();
            Go("Ci/Validate");
            AssertOnPage("Home/LogOn");
        }
    }
}
