using System;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>
    /// The file view's line numbers (Scripts/CodeLines.js) and the Appearance settings on the profile page:
    /// text sizes, tab width, line wrapping.
    /// </summary>
    [TestClass]
    public class AppearanceTests : EdgeTestBase
    {
        private static readonly string LongLine = "\tint x; // " + new string('w', 40) + " " + string.Join(" ", new string[30]).Replace(" ", " word") + "\n";
        private static readonly string Code =
            "/* a comment\n" +
            "   over two lines */\n" +
            "class A\n" +
            "{\n" +
            LongLine +
            "}\n";

        // Copies the whole code block the way Ctrl+C does (through the page's copy handler) and returns the text.
        private const string CopyAll =
            "(() => { const code = document.querySelector('.blob pre.code-lines code'); const range = document.createRange();" +
            " range.selectNodeContents(code); const sel = getSelection(); sel.removeAllRanges(); sel.addRange(range);" +
            " const data = new DataTransfer(); code.dispatchEvent(new ClipboardEvent('copy', { clipboardData: data, bubbles: true, cancelable: true }));" +
            " return data.getData('text/plain'); })()";

        private static string Before(string id)
        {
            return Browser.Eval<string>("getComputedStyle(document.getElementById(" + EdgeBrowser.Js(id) + "), '::before').content");
        }

        private static double Height(string id)
        {
            return Browser.Eval<double>("document.getElementById(" + EdgeBrowser.Js(id) + ").getBoundingClientRect().height");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheFileViewNumbersEveryLine()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("lines");
                var id = CreateRepository(name);
                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                git.Commit("code.cs", Code, "Code");
                git.Commit("crlf.txt", "one\r\ntwo\r\n", "Windows line ends");
                git.Push().ExpectSuccess();

                Go("Repository/" + id + "/master/Blob/code.cs");
                Browser.WaitFor("document.querySelectorAll('.code-line').length > 0");
                Assert.AreEqual(6, Browser.Eval<int>("document.querySelectorAll('.blob .code-line').length"), "a line end at the end of the file starts no line");
                StringAssert.Contains(Browser.Text(".blob .controls span"), "6 lines");
                Assert.AreEqual("\"1\"", Before("L1"));
                Assert.AreEqual("\"6\"", Before("L6"));
                var html = Browser.Eval<string>("document.querySelector('.blob pre').outerHTML.slice(0, 600)");
                Assert.IsTrue(Browser.Exists("#L1 .hljs-comment"), "the comment is highlighted: " + html);
                Assert.IsTrue(Browser.Exists("#L2 .hljs-comment"), "the comment keeps its colour on its second line: " + html);
                Assert.AreEqual("16px", Browser.Eval<string>("getComputedStyle(document.querySelector('.blob pre')).fontSize"), "the default code size");
                Assert.AreEqual("4", Browser.Eval<string>("getComputedStyle(document.querySelector('.blob pre')).tabSize"), "tabs stay tabs, 4 wide by default");

                Assert.AreEqual(Code, Browser.Eval<string>(CopyAll), "copying gives the file's text, without line numbers");

                // Without wrapping the long line scrolls sideways and takes one screen line.
                Assert.AreEqual(Height("L3"), Height("L5"), 1.0);
                Assert.IsTrue(Browser.Eval<bool>("(p => p.scrollWidth > p.clientWidth)(document.querySelector('.blob pre'))"),
                    "scrolls sideways: " + Browser.Eval<string>("(p => p.scrollWidth + ' ' + p.clientWidth)(document.querySelector('.blob pre'))"));

                // A click on a number links to that line.
                Browser.Run("(l => { const r = l.getBoundingClientRect(); l.dispatchEvent(new MouseEvent('click', { clientX: r.left + 3, clientY: r.top + 3, bubbles: true })); })(document.getElementById('L4'))");
                Browser.WaitFor("location.hash === '#L4'");
                Assert.IsTrue(Browser.Exists("#L4.target"), "the linked line is marked");
                // A click on the text doesn't.
                Browser.Run("(l => { const r = l.getBoundingClientRect(); l.dispatchEvent(new MouseEvent('click', { clientX: r.right - 3, clientY: r.top + 3, bubbles: true })); })(document.getElementById('L2'))");
                Assert.AreEqual("#L4", Browser.Eval<string>("location.hash"));

                // Opening an address with a line marks it.
                Go("Repository/" + id + "/master/Blob/code.cs#L3");
                Browser.WaitFor("!!document.querySelector('#L3.target')");

                Go("Repository/" + id + "/master/Blob/crlf.txt");
                Browser.WaitFor("document.querySelectorAll('.code-line').length > 0");
                Assert.AreEqual(2, Browser.Eval<int>("document.querySelectorAll('.blob .code-line').length"));
                Assert.AreEqual("one\n", Browser.Eval<string>("document.getElementById('L1').textContent"), "no stray carriage return");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AppearanceSettingsArePreviewedSavedAndApplied()
        {
            var user = Unique("looks");
            CreateUser(user);
            SignIn(user, UserPassword);
            Browser.Navigate(Browser.Property<string>(".topbar .account a", "href"));
            Browser.WaitFor("!!document.querySelector('.appearance-preview .code-line')");
            const string preview = "getComputedStyle(document.querySelector('.appearance-preview pre'))";
            Assert.AreEqual("16px", Browser.Eval<string>(preview + ".fontSize"));

            // Each choice shows at once.
            Browser.Select("#appearance-code-size", "20");
            Assert.AreEqual("20px", Browser.Eval<string>(preview + ".fontSize"));
            Browser.Select("#appearance-page-size", "18");
            Assert.AreEqual("18px", Browser.Eval<string>("getComputedStyle(document.documentElement).fontSize"));
            Browser.Select("#appearance-tab-size", "8");
            Assert.AreEqual("8", Browser.Eval<string>(preview + ".tabSize"));
            var oneLine = Height("L1");
            Browser.SetChecked("#appearance-wrap", true);
            Assert.IsTrue(Height("L5") > 1.5 * oneLine, "the long line wraps");
            Assert.AreEqual("\"5\"", Before("L5"), "one number for the whole wrapped line");
            Assert.AreEqual(6, Browser.Eval<int>("document.querySelectorAll('.appearance-preview .code-line').length"));
            StringAssert.Contains(Browser.Text("#appearance-code-size option:checked"), string.Format(Resources.Account_Appearance_SizeOption, Resources.Account_Appearance_Size_Larger, 20));

            Submit("Account/Appearance");
            Assert.IsTrue(Browser.Exists("#appearance .summary-success"));
            Browser.WaitFor("!!document.querySelector('.appearance-preview .code-line')");
            Assert.AreEqual("20px", Browser.Eval<string>(preview + ".fontSize"), "kept after saving");
            Assert.AreEqual("18px", Browser.Eval<string>("getComputedStyle(document.documentElement).fontSize"));
            Assert.AreEqual("8", Browser.Eval<string>(preview + ".tabSize"));
            Assert.IsTrue(Browser.Eval<bool>("document.documentElement.classList.contains('wrap-lines')"));
            Assert.AreEqual("20", Browser.Property<string>("#appearance-code-size", "value"));
            Assert.IsTrue(Browser.Eval<bool>("document.getElementById('appearance-wrap').checked"));

            SignInAsAdmin();
            Go("Repository/Index");
            Assert.AreEqual("16px", Browser.Eval<string>("getComputedStyle(document.documentElement).fontSize"), "another user isn't affected");
            Assert.IsFalse(Browser.Eval<bool>("document.documentElement.classList.contains('wrap-lines')"));
        }
    }
}
