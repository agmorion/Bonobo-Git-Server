using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Ci.Config;
using LibGit2Sharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>rules:if expressions, durations, file patterns and reading files from a commit.</summary>
    [TestClass]
    public class CiExpressionTest
    {
        private static readonly Dictionary<string, string> Variables = new Dictionary<string, string>
        {
            { "BRANCH", "main" },
            { "OTHER", "main" },
            { "EMPTY", "" },
            { "MESSAGE", "Fix the build [skip deploy]" },
            { "PATTERN", "/^ma/" },
            { "QUOTE", "it's" },
        };

        private static bool Eval(string expression)
        {
            return CiExpression.Parse(expression).Evaluate(Variables);
        }

        private static void AssertInvalid(string expression, string part)
        {
            try
            {
                CiExpression.Parse(expression);
            }
            catch (FormatException ex)
            {
                StringAssert.Contains(ex.Message, part);
                return;
            }
            Assert.Fail("expected " + expression + " to be invalid");
        }

        [TestMethod]
        public void VariablesAlone()
        {
            Assert.IsTrue(Eval("$BRANCH"));
            Assert.IsTrue(Eval("${BRANCH}"));
            Assert.IsFalse(Eval("$EMPTY"), "empty");
            Assert.IsFalse(Eval("$MISSING"), "not set");
        }

        [TestMethod]
        public void Equality()
        {
            Assert.IsTrue(Eval("$BRANCH == \"main\""));
            Assert.IsTrue(Eval("$BRANCH == 'main'"));
            Assert.IsTrue(Eval("\"main\" == $BRANCH"));
            Assert.IsTrue(Eval("$BRANCH == $OTHER"));
            Assert.IsFalse(Eval("$BRANCH != $OTHER"));
            Assert.IsTrue(Eval("$BRANCH != \"Main\""), "case-sensitive");
            Assert.IsTrue(Eval("$QUOTE == 'it\\'s'"));
        }

        [TestMethod]
        public void Null()
        {
            Assert.IsTrue(Eval("$MISSING == null"));
            Assert.IsFalse(Eval("$EMPTY == null"), "empty isn't null");
            Assert.IsTrue(Eval("$EMPTY == \"\""));
            Assert.IsFalse(Eval("$MISSING == \"\""));
            Assert.IsTrue(Eval("$BRANCH != null"));
        }

        [TestMethod]
        public void Patterns()
        {
            Assert.IsTrue(Eval("$BRANCH =~ /^ma/"));
            Assert.IsFalse(Eval("$BRANCH =~ /^MA/"));
            Assert.IsTrue(Eval("$BRANCH =~ /^MA/i"));
            Assert.IsTrue(Eval("$MESSAGE =~ /\\[skip deploy\\]/"));
            Assert.IsTrue(Eval("$BRANCH !~ /^release/"));
            Assert.IsFalse(Eval("$MISSING =~ /.*/"), "an unset variable matches nothing");
            Assert.IsTrue(Eval("$BRANCH =~ $PATTERN"), "a variable holding /pattern/");
            Assert.IsTrue(Eval("$BRANCH =~ \"/n$/\""));
            Assert.IsTrue(Eval("$BRANCH =~ /a\\/?i/"), "escaped slash");
        }

        [TestMethod]
        public void AndOrParentheses()
        {
            Assert.IsTrue(Eval("$MISSING || $BRANCH"));
            Assert.IsFalse(Eval("$MISSING && $BRANCH"));
            Assert.IsTrue(Eval("$BRANCH == \"x\" && $MISSING || $BRANCH == \"main\""), "&& binds tighter");
            Assert.IsFalse(Eval("$BRANCH == \"x\" && ($MISSING || $BRANCH == \"main\")"));
            Assert.IsTrue(Eval("($BRANCH == \"main\") && ($OTHER =~ /ai/)"));
        }

        [TestMethod]
        public void InvalidExpressions()
        {
            AssertInvalid("", "empty");
            AssertInvalid("$A = \"b\"", "unexpected");
            AssertInvalid("$A == ", "expected a value");
            AssertInvalid("($A == \"b\"", "missing )");
            AssertInvalid("$A == \"b", "unterminated string");
            AssertInvalid("$A =~ /[/", "invalid regular expression");
            AssertInvalid("$A =~ \"text\"", "needs a /pattern/");
            AssertInvalid("main == $A", "unexpected");
            AssertInvalid("$A $B", "unexpected");
        }

        [TestMethod]
        public void Durations()
        {
            Assert.AreEqual(3600, CiDuration.ParseSeconds("3600"));
            Assert.AreEqual(1800, CiDuration.ParseSeconds("30 minutes"));
            Assert.AreEqual(5400, CiDuration.ParseSeconds("1h 30m"));
            Assert.AreEqual(5400, CiDuration.ParseSeconds("1h30m"));
            Assert.AreEqual(5400, CiDuration.ParseSeconds("1 hour and 30 minutes"));
            Assert.AreEqual(9000, CiDuration.ParseSeconds("2.5 hours"));
            Assert.AreEqual(604800, CiDuration.ParseSeconds("1 week"));
            Assert.AreEqual(2592000, CiDuration.ParseSeconds("1 month"));
            Assert.AreEqual(90061, CiDuration.ParseSeconds("1 day, 1 hour, 1 min and 1 sec"));
            Assert.IsNull(CiDuration.ParseSeconds("soon"));
            Assert.IsNull(CiDuration.ParseSeconds("10 parsecs"));
            Assert.IsNull(CiDuration.ParseSeconds(""));
        }

        [TestMethod]
        public void FilePatterns()
        {
            Assert.IsTrue(CiGlob.IsMatch("docs/*.md", "docs/a.md"));
            Assert.IsFalse(CiGlob.IsMatch("docs/*.md", "docs/sub/a.md"), "* stays in one folder");
            Assert.IsTrue(CiGlob.IsMatch("docs/**/*.md", "docs/a.md"), "**/ may be no folder");
            Assert.IsTrue(CiGlob.IsMatch("docs/**/*.md", "docs/x/y/a.md"));
            Assert.IsTrue(CiGlob.IsMatch("**/*.cs", "a.cs"));
            Assert.IsTrue(CiGlob.IsMatch("src/**", "src/a/b"));
            Assert.IsTrue(CiGlob.IsMatch("/README.md", "README.md"), "leading slash is the root");
            Assert.IsFalse(CiGlob.IsMatch("README.md", "docs/README.md"));
            Assert.IsTrue(CiGlob.IsMatch("*.{yml,yaml}", "ci.yaml"));
            Assert.IsTrue(CiGlob.IsMatch("file?.txt", "file1.txt"));
            Assert.IsTrue(CiGlob.IsMatch("[ab].txt", "b.txt"));
            Assert.IsFalse(CiGlob.IsMatch("[!ab].txt", "b.txt"));
            Assert.IsFalse(CiGlob.IsMatch("*.MD", "a.md"), "case-sensitive");
            Assert.IsTrue(CiGlob.IsMatch("a+b (1).txt", "a+b (1).txt"), "regex characters are literal");
        }

        [TestMethod]
        public void ReadingFromACommit()
        {
            var folder = Path.Combine(Path.GetTempPath(), "bonobo-ci-" + Guid.NewGuid().ToString("N"));
            try
            {
                Repository.Init(folder);
                using (var repo = new Repository(folder))
                {
                    Directory.CreateDirectory(Path.Combine(folder, "ci", "deep"));
                    File.WriteAllText(Path.Combine(folder, ".gitlab-ci.yml"), "include: 'ci/**/*.yml'\nmain:\n  script: x\n");
                    File.WriteAllText(Path.Combine(folder, "ci", "a.yml"), "a:\n  script: a\n");
                    File.WriteAllText(Path.Combine(folder, "ci", "deep", "b.yml"), "b:\n  script: b\n");
                    Commands.Stage(repo, "*");
                    var who = new Signature("T", "t@example.com", DateTimeOffset.Now);
                    var commit = repo.Commit("ci", who, who);

                    var source = new CiCommitFileSource(commit);
                    CollectionAssert.AreEqual(new[] { ".gitlab-ci.yml", "ci/a.yml", "ci/deep/b.yml" }, source.AllFiles().OrderBy(p => p, StringComparer.Ordinal).ToList());
                    Assert.IsNull(source.ReadFile("missing.yml"));
                    Assert.IsNull(source.ReadFile("ci"), "a folder isn't a file");
                    Assert.AreEqual(".gitlab-ci.yml", CiConfigReader.FindCiFile(source));

                    var result = CiConfigReader.Read(source, ".gitlab-ci.yml", new CiContext());
                    Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
                    CollectionAssert.AreEqual(new[] { "a", "b", "main" }, result.Config.Jobs.Select(j => j.Name).ToList());
                }
            }
            finally
            {
                foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                }
                Directory.Delete(folder, true);
            }
        }
    }
}
