using System.Collections.Generic;
using Bonobo.Git.Server.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    [TestClass]
    public class MarkdownRendererTest
    {
        /// <summary>Fake URL builder so tests can see which path and target a link resolved to.</summary>
        static string FakeUrl(string path, MarkdownLinkTarget target)
        {
            return "/" + target.ToString().ToLowerInvariant() + "/" + path;
        }

        static string Render(string markdown, string baseDirectory = "")
        {
            return MarkdownRenderer.Render(markdown, baseDirectory, FakeUrl);
        }

        // ---- GitLab/GitHub-flavored markdown ----

        [TestMethod]
        public void TablesAreRendered()
        {
            var html = Render("| Name | Value |\n|------|------:|\n| a | 1 |\n| b | 2 |\n");
            StringAssert.Contains(html, "<table>");
            StringAssert.Contains(html, "<th>Name</th>");
            StringAssert.Contains(html, "<td>a</td>");
            StringAssert.Contains(html, "text-align: right");
        }

        [TestMethod]
        public void TaskListsAreRendered()
        {
            var html = Render("- [x] done\n- [ ] todo\n");
            StringAssert.Contains(html, "<li class=\"task-list-item\">");
            StringAssert.Contains(html, "type=\"checkbox\"");
            StringAssert.Contains(html, "checked");
            StringAssert.Contains(html, "disabled");
        }

        [TestMethod]
        public void StrikethroughIsRendered()
        {
            StringAssert.Contains(Render("~~gone~~"), "<del>gone</del>");
        }

        [TestMethod]
        public void BareUrlsAreAutoLinked()
        {
            StringAssert.Contains(Render("see https://example.com/x for details"), "<a href=\"https://example.com/x\">");
        }

        [TestMethod]
        public void FencedCodeKeepsLanguageClassForHighlighting()
        {
            StringAssert.Contains(Render("```csharp\nvar x = 1;\n```\n"), "class=\"language-csharp\"");
        }

        [TestMethod]
        public void EmptyInputRendersEmpty()
        {
            Assert.AreEqual(string.Empty, Render(null));
            Assert.AreEqual(string.Empty, Render(""));
        }

        // ---- Heading anchors ----

        [TestMethod]
        public void HeadingsGetGitHubStyleIdsAndAnchorLinks()
        {
            var html = Render("## Getting Started\n");
            StringAssert.Contains(html, "id=\"getting-started\"");
            StringAssert.Contains(html, "<a class=\"anchor\" href=\"#getting-started\"");
        }

        // ---- Sanitizing ----

        [TestMethod]
        public void ScriptTagsAreRemoved()
        {
            var html = Render("hello\n\n<script>alert(1)</script>\n");
            Assert.IsFalse(html.Contains("<script"), html);
            Assert.IsFalse(html.Contains("alert(1)"), html);
        }

        [TestMethod]
        public void EventHandlerAttributesAreRemoved()
        {
            var html = Render("<img src=\"x.png\" onerror=\"alert(1)\">");
            Assert.IsFalse(html.Contains("onerror"), html);
        }

        [TestMethod]
        public void JavascriptLinksAreRemoved()
        {
            var html = Render("[click](javascript:alert(1))");
            Assert.IsFalse(html.ToLowerInvariant().Contains("javascript:"), html);
            Assert.IsFalse(html.Contains("<a"), html);
            StringAssert.Contains(html, "click");
        }

        [TestMethod]
        public void NamedAnchorsAreKept()
        {
            StringAssert.Contains(Render("<a id=\"here\"></a>\n\ntext"), "<a id=\"here\">");
        }

        [TestMethod]
        public void SafeHtmlIsKept()
        {
            var html = Render("<details><summary>More</summary>\n\nHidden text\n\n</details>\n");
            StringAssert.Contains(html, "<details>");
            StringAssert.Contains(html, "<summary>More</summary>");
        }

        [TestMethod]
        public void MailtoLinksAreKept()
        {
            StringAssert.Contains(Render("[mail](mailto:someone@example.com)"), "href=\"mailto:someone@example.com\"");
        }

        // ---- Relative links and images ----

        [TestMethod]
        public void RelativeFileLinkResolvesAgainstBaseDirectory()
        {
            StringAssert.Contains(Render("[guide](guide.md)", "docs"), "href=\"/file/docs/guide.md\"");
        }

        [TestMethod]
        public void RelativeLinkWithParentSegmentResolves()
        {
            StringAssert.Contains(Render("[up](../src/main.cs)", "docs/api"), "href=\"/file/docs/src/main.cs\"");
        }

        [TestMethod]
        public void RootRelativeLinkStartsAtRepositoryRoot()
        {
            StringAssert.Contains(Render("[lic](/LICENSE)", "docs/api"), "href=\"/file/LICENSE\"");
        }

        [TestMethod]
        public void TrailingSlashLinksToDirectory()
        {
            StringAssert.Contains(Render("[src](src/)", ""), "href=\"/directory/src\"");
        }

        [TestMethod]
        public void RelativeImageUsesRawUrl()
        {
            StringAssert.Contains(Render("![logo](images/logo.png)", "docs"), "src=\"/image/docs/images/logo.png\"");
        }

        [TestMethod]
        public void RelativeImageInRawHtmlUsesRawUrl()
        {
            StringAssert.Contains(Render("<img src=\"logo.png\" width=\"100\">", ""), "src=\"/image/logo.png\"");
        }

        [TestMethod]
        public void FragmentIsKeptOnRelativeLink()
        {
            StringAssert.Contains(Render("[install](guide.md#install)"), "href=\"/file/guide.md#install\"");
        }

        [TestMethod]
        public void PercentEncodedRelativeLinkIsDecodedBeforeResolving()
        {
            StringAssert.Contains(Render("[spec](my%20spec.md)"), "href=\"/file/my spec.md\"");
        }

        [TestMethod]
        public void InPageFragmentLinksAreUnchanged()
        {
            StringAssert.Contains(Render("[top](#intro)"), "href=\"#intro\"");
        }

        [TestMethod]
        public void AbsoluteLinksAreUnchanged()
        {
            StringAssert.Contains(Render("[ex](https://example.com/a.md)"), "href=\"https://example.com/a.md\"");
        }

        [TestMethod]
        public void RelativeLinksAreUnchangedWithoutUrlBuilder()
        {
            StringAssert.Contains(MarkdownRenderer.Render("[g](guide.md)", "docs", null), "href=\"guide.md\"");
        }

        // ---- Path helpers ----

        [TestMethod]
        public void ParentSegmentsNeverGoAboveRoot()
        {
            Assert.AreEqual("x.md", MarkdownRenderer.ResolveRepositoryPath("a", "../../../x.md"));
        }

        [TestMethod]
        public void DirectoryOfReturnsFolderPart()
        {
            Assert.AreEqual("docs/api", MarkdownRenderer.DirectoryOf("docs/api/readme.md"));
            Assert.AreEqual("", MarkdownRenderer.DirectoryOf("readme.md"));
            Assert.AreEqual("", MarkdownRenderer.DirectoryOf(null));
        }

        [TestMethod]
        public void MarkdownFilesAreRecognizedByExtension()
        {
            Assert.IsTrue(MarkdownRenderer.IsMarkdownFile("README.md"));
            Assert.IsTrue(MarkdownRenderer.IsMarkdownFile("docs/Guide.MARKDOWN"));
            Assert.IsFalse(MarkdownRenderer.IsMarkdownFile("readme.txt"));
            Assert.IsFalse(MarkdownRenderer.IsMarkdownFile(null));
        }

        [TestMethod]
        public void ReadmeMarkdownIsPreferredOverPlainText()
        {
            Assert.AreEqual("README.md", MarkdownRenderer.FindReadme(new List<string> { "readme.txt", "README.md", "a.cs" }));
            Assert.AreEqual("ReadMe.markdown", MarkdownRenderer.FindReadme(new List<string> { "README", "ReadMe.markdown" }));
            Assert.AreEqual("README", MarkdownRenderer.FindReadme(new List<string> { "README", "main.c" }));
            Assert.IsNull(MarkdownRenderer.FindReadme(new List<string> { "main.c" }));
        }
    }
}
