using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>
    /// Git clients (the bundled git and 2.6.1) against the running application, and the pages that show what was pushed.
    /// </summary>
    [TestClass]
    public class GitClientTests : EdgeTestBase
    {
        private static void ForAllGits(Action<GitClient> test)
        {
            foreach (var git in GitClient.All())
            {
                using (git)
                {
                    Console.WriteLine("git: " + git.Name);
                    test(git);
                }
            }
        }

        private static void AllowAnonymous(Guid id, RepositoryPushMode push)
        {
            EditRepository(id, () =>
            {
                Browser.SetChecked("#AllowAnonymous", true);
                // The list may use names or numbers as values.
                Browser.Run("var s = document.querySelector('#AllowAnonymousPush');" +
                            "var o = Array.from(s.options).find(x => x.value === '" + push + "' || x.value === '" + push.ToString("D") + "'); s.value = o.value;");
            });
        }

        private static Guid CreateAndPush(GitClient git, string name)
        {
            var id = CreateRepository(name);
            git.Clone(AdminUrl(name), "work").ExpectSuccess();
            git.Commit("file.txt", "content", "First commit");
            git.Push().ExpectSuccess();
            return id;
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CloneCommitPushPull()
        {
            ForAllGits(git =>
            {
                var name = Unique("repo");
                CreateRepository(name);
                git.Clone(AdminUrl(name), "work").ExpectSuccess();

                var bytes = new byte[5 * 1024 * 1024];   // more than one request's buffer
                new Random(1).NextBytes(bytes);
                File.WriteAllBytes(Path.Combine(git.WorkingDirectory, "big.dat"), bytes);
                git.Commit(@"folder\file.txt", "content", "Files");
                git.Push().ExpectSuccess();
                git.Run("tag -a v1.4 -m version").ExpectSuccess();
                git.Run("push --tags origin").ExpectSuccess();
                git.Run("checkout -b TestBranch").ExpectSuccess();
                git.Push("TestBranch").ExpectSuccess();
                git.Leave();

                git.Clone(AdminUrl(name), "again").ExpectSuccess();
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(git.WorkingDirectory, "big.dat")));
                StringAssert.Contains(git.Run("tag").StdOut, "v1.4");
                StringAssert.Contains(git.Run("branch -r").StdOut, "origin/TestBranch");
                git.Leave();

                git.Init("pulled");
                git.Run("remote add origin " + AdminUrl(name)).ExpectSuccess();
                git.Run("pull origin master").ExpectSuccess();
                Assert.AreEqual("content", File.ReadAllText(Path.Combine(git.WorkingDirectory, @"folder\file.txt")));
                git.Run("pull origin TestBranch").ExpectSuccess();
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ManyFilesDoNotDeadlock()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("repo");
                CreateRepository(name);
                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                for (var i = 0; i < 2000; i++)
                {
                    File.WriteAllText(Path.Combine(git.WorkingDirectory, "file" + i), "");
                }
                git.Commit("last", "x", "Many files");
                git.Push().ExpectSuccess();
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void WrongPasswordIsRefused()
        {
            ForAllGits(git =>
            {
                var name = Unique("repo");
                CreateRepository(name);
                git.Clone(GitUrl(name, "admin", "wrong"), "work").ExpectFailure("Authentication failed");
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AnonymousCloneOnlyWhenAllowed()
        {
            ForAllGits(git =>
            {
                var name = Unique("repo");
                var id = CreateRepository(name);
                git.Clone(GitUrl(name), "refused").ExpectFailure(GitClient.NeedsSignIn);
                AllowAnonymous(id, RepositoryPushMode.No);
                git.Clone(GitUrl(name), "allowed").ExpectSuccess();
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void AnonymousPushFollowsTheRepositoryThenTheGlobalSetting()
        {
            foreach (var global in new[] { false, true })
            {
                WithSetting("AllowAnonymousPush", global, () => ForAllGits(git =>
                {
                    foreach (var mode in new[] { RepositoryPushMode.Global, RepositoryPushMode.Yes, RepositoryPushMode.No })
                    {
                        var name = Unique("repo");
                        AllowAnonymous(CreateRepository(name), mode);
                        git.Clone(GitUrl(name), name).ExpectSuccess();
                        git.Commit("file.txt", "x", "Anonymous");
                        var result = git.Push();
                        if (mode == RepositoryPushMode.Yes || (mode == RepositoryPushMode.Global && global))
                        {
                            result.ExpectSuccess();
                        }
                        else
                        {
                            result.ExpectFailure(GitClient.NeedsSignIn);
                        }
                        git.Leave();
                    }
                }));
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void SignedInPushToARepositoryWithAnonymousClone()
        {
            ForAllGits(git =>
            {
                var name = Unique("repo");
                AllowAnonymous(CreateRepository(name), RepositoryPushMode.No);
                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                git.Commit("file.txt", "x", "Named");
                git.Push().ExpectSuccess();
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PushToCreateOnlyWhenAllowed()
        {
            ForAllGits(git =>
            {
                var name = Unique("group") + "/" + Unique("repo");
                git.Init("work");
                git.Run("remote add origin " + AdminUrl(name)).ExpectSuccess();
                git.Commit("file.txt", "x", "First");
                WithSetting("AllowPushToCreate", false, () => git.Push().ExpectFailure("not found"));
                WithSetting("AllowPushToCreate", true, () => git.Push().ExpectSuccess());
                git.Leave();
                git.Clone(AdminUrl(name), "again").ExpectSuccess();
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheFirstBranchPushedBecomesTheDefault()
        {
            // A new repository's HEAD names "master"; a push of only "develop" must not leave clones
            // and the repository browser on a branch that doesn't exist.
            ForAllGits(git =>
            {
                var name = Unique("repo");
                git.Init("work");
                git.Run("remote add origin " + AdminUrl(name)).ExpectSuccess();
                git.Commit("file.txt", "x", "First");
                WithSetting("AllowPushToCreate", true, () => git.Push("develop").ExpectSuccess());
                // A commit of its own, so even old clients (which guess the default branch from HEAD's
                // commit; ls-remote --symref is newer than git 2.6) can only find develop.
                git.Commit("later.txt", "y", "Later");
                git.Push("feature/later").ExpectSuccess();
                git.Leave();
                git.Clone(AdminUrl(name), "again").ExpectSuccess();
                Assert.AreEqual("develop", git.Run("rev-parse --abbrev-ref HEAD").ExpectSuccess().StdOut.Trim());
                Assert.IsTrue(File.Exists(Path.Combine(git.WorkingDirectory, "file.txt")));
            });
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OldPathsRedirect()
        {
            ForAllGits(git =>
            {
                var name = Unique("repo");
                var id = CreateAndPush(git, name);
                RenameRepository(id, Unique("renamed"));
                git.Commit("second.txt", "x", "After the rename");
                git.Push().ExpectSuccess();
                git.Leave();
                git.Clone(AdminUrl(name), "again").ExpectSuccess();
                Assert.IsTrue(File.Exists(Path.Combine(git.WorkingDirectory, "second.txt")));
            });
        }

        /// <summary>
        /// With a password from a credential helper, git signs in only after a 401, follows the
        /// redirect of its first request, and then still sends the pack requests (push, and fetch
        /// with something to download) to the old path.  Those must work there too.
        /// </summary>
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OldPathsWorkWithACredentialHelper()
        {
            ForAllGits(git =>
            {
                git.StoreCredentials(Site, "admin", AdminPassword);
                var name = Unique("repo");
                var id = CreateRepository(name);
                git.Clone(GitUrl(name), "work").ExpectSuccess();
                git.Commit("file.txt", "content", "First commit");
                git.Push().ExpectSuccess();
                var renamed = Unique("renamed");
                RenameRepository(id, renamed);

                // A push to the old path goes into the repository, and git shows where it is now.
                git.Commit("second.txt", "x", "After the rename");
                var push = git.Push().ExpectSuccess();
                StringAssert.Contains(push.StdErr, "remote: ");
                StringAssert.Contains(push.StdErr, "git remote set-url origin " + GitUrl(renamed));

                // A clone from the old path...
                git.Leave();
                git.Clone(GitUrl(name), "again").ExpectSuccess();
                Assert.IsTrue(File.Exists(Path.Combine(git.WorkingDirectory, "second.txt")));

                // ... and a fetch of new commits from it.
                git.Enter("work");
                git.Commit("third.txt", "y", "Third");
                git.Push().ExpectSuccess();
                git.Enter("again");
                git.Run("pull --ff-only origin master").ExpectSuccess();
                Assert.IsTrue(File.Exists(Path.Combine(git.WorkingDirectory, "third.txt")));
            });
        }

        /// <summary>
        /// Someone who may not pull the moved repository finds nothing at its old path: neither the
        /// first request nor the pack requests, which a client could send without the first.
        /// </summary>
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OldPathsShowNothingToOthers()
        {
            var user = Unique("user");
            CreateUser(user);
            var name = Unique("repo");
            var renamed = Unique("renamed");
            using (var git = GitClient.Bundled())
            {
                git.StoreCredentials(Site, "admin", AdminPassword);
                var id = CreateRepository(name);
                git.Clone(GitUrl(name), "work").ExpectSuccess();
                git.Commit("file.txt", "content", "First commit");
                git.Push().ExpectSuccess();
                RenameRepository(id, renamed);
            }
            using (var git = GitClient.Bundled())
            {
                git.StoreCredentials(Site, user, UserPassword);
                git.Clone(GitUrl(name), "work").ExpectFailure("not found");
            }

            Assert.AreEqual(404, PackRequest(name, "git-upload-pack", user, UserPassword));
            Assert.AreEqual(404, PackRequest(name, "git-receive-pack", user, UserPassword));
            // The same requests from someone who may pull it reach git (which finds the body empty).
            Assert.AreNotEqual(404, PackRequest(name, "git-upload-pack", "admin", AdminPassword));
        }

        /// <summary>The status of a bare pack request (a flush only) to a repository path.</summary>
        private static int PackRequest(string path, string service, string user, string password)
        {
            var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(GitUrl(path) + "/" + service);
            request.Method = "POST";
            request.ContentType = "application/x-" + service + "-request";
            request.Headers["Authorization"] = "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user + ":" + password));
            var body = System.Text.Encoding.ASCII.GetBytes("0000");
            using (var stream = request.GetRequestStream())
            {
                stream.Write(body, 0, body.Length);
            }
            try
            {
                using (var response = (System.Net.HttpWebResponse)request.GetResponse())
                {
                    return (int)response.StatusCode;
                }
            }
            catch (System.Net.WebException e) when (e.Response is System.Net.HttpWebResponse)
            {
                return (int)((System.Net.HttpWebResponse)e.Response).StatusCode;
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PushToCreateRefusesSomeoneElsesOldPath()
        {
            var user = Unique("user");
            CreateUser(user);
            var name = Unique("repo");
            RenameRepository(CreateRepository(name), Unique("renamed"));
            WithSetting("AllowUserRepositoryCreation", true, () => WithSetting("AllowPushToCreate", true, () =>
            {
                using (var git = GitClient.Bundled())
                {
                    git.Init("work");
                    git.Run("remote add origin " + GitUrl(name, user, UserPassword)).ExpectSuccess();
                    git.Commit("file.txt", "x", "First");
                    git.Push().ExpectFailure("it is the old address of a repository");
                }
            }));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void LinksInCommitMessages()
        {
            ChangeSettings(() =>
            {
                Browser.Type("#LinksRegex", @"#(\d)(\d+)");
                Browser.Type("#LinksUrl", "http://some.url/{0}{1}{2}");
            });
            try
            {
                using (var git = GitClient.Bundled())
                {
                    var name = Unique("repo");
                    var id = CreateRepository(name);
                    git.Clone(AdminUrl(name), "work").ExpectSuccess();
                    git.Commit("file.txt", "x", "For link tests: #1234");
                    git.Push().ExpectSuccess();

                    EditRepository(id, () => Browser.SetChecked("#LinksUseGlobal", true));
                    CollectionAssert.AreEqual(new[] { "http://some.url/#12341234" }, CommitLinks(id));

                    EditRepository(id, () =>
                    {
                        Browser.SetChecked("#LinksUseGlobal", false);
                        Browser.Type("#LinksRegex", @"#\d+");
                        Browser.Type("#LinksUrl", "http://otherurl.here/{0}");
                    });
                    CollectionAssert.AreEqual(new[] { "http://otherurl.here/#1234" }, CommitLinks(id));

                    EditRepository(id, () =>
                    {
                        Browser.Type("#LinksRegex", "");
                        Browser.Type("#LinksUrl", "");
                    });
                    Assert.AreEqual(0, CommitLinks(id).Count);
                }
            }
            finally
            {
                ChangeSettings(() =>
                {
                    Browser.Type("#LinksRegex", "");
                    Browser.Type("#LinksUrl", "");
                });
            }
        }

        private static List<string> CommitLinks(Guid id)
        {
            Go("Repository/Commits/" + id);
            return Browser.Eval<List<string>>("Array.from(document.querySelectorAll('a.linkified')).map(a => a.getAttribute('href'))");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TagLinks()
        {
            using (var git = GitClient.Bundled())
            {
                var id = CreateAndPush(git, Unique("repo"));
                git.Run("tag a HEAD").ExpectSuccess();
                git.Run("push --tags").ExpectSuccess();
                var commit = git.Run("rev-parse HEAD").ExpectSuccess().StdOut.Trim();
                foreach (var page in new[] { "Repository/Commits/" + id, "Repository/Tags/" + id, "Repository/Commit/" + id + "?commit=" + commit })
                {
                    Go(page);
                    Browser.AndWaitForPage(() => Browser.Click("span.tag a, div.tag a"));
                    AssertOnPage("Repository/" + id + "/a/Commits");
                    Assert.IsTrue(Browser.Exists("a.commit-url"), page);
                }
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void FoldersOfEachBranch()
        {
            using (var git = GitClient.Bundled())
            {
                var id = CreateAndPush(git, Unique("repo"));
                git.Run("branch branchX").ExpectSuccess();
                git.Commit(@"dir1\file1.txt", "1", "dir1 on master");
                git.Push().ExpectSuccess();
                git.Run("checkout branchX").ExpectSuccess();
                git.Commit(@"dir2\file2.txt", "2", "dir2 on branchX");
                git.Push("branchX").ExpectSuccess();

                foreach (var branch in new Dictionary<string, string> { { "master", "dir1" }, { "branchX", "dir2" } })
                {
                    Go("Repository/" + id + "/" + branch.Key + "/Tree");
                    CollectionAssert.AreEqual(new[] { branch.Value }, Browser.Texts("table#files td.path a.directory"));
                    Browser.AndWaitForPage(() => Browser.Click("table#files td.path a.directory"));
                    AssertOnPage("Repository/" + id + "/" + branch.Key + "/Tree/" + branch.Value);
                }
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ReadmeIsRenderedSafely()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("repo");
                var id = CreateAndPush(git, name);
                git.Commit("README.md", "# Title\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n\n[file](file.txt)\n\n<script>window.__evil = true</script>\n", "Readme");
                git.Push().ExpectSuccess();
                Go("Repository/Tree/" + id);
                StringAssert.Contains(Browser.Text(".readme .markdown h1"), "Title");
                Assert.IsTrue(Browser.Exists(".readme .markdown table td"));
                Assert.IsTrue(Browser.Exists(".readme .markdown input[type=checkbox]:checked"));
                Assert.IsFalse(Browser.Eval<bool>("!!window.__evil"));
                Browser.AndWaitForPage(() => Browser.Click(".readme .markdown a[href*='file.txt']"));
                AssertOnPage("Repository/" + id + "/master/Blob/file.txt");
            }
        }

        /// <summary>Fetches a page as the signed-in user and returns its bytes.</summary>
        private static byte[] Download(string url)
        {
            return Convert.FromBase64String(Browser.Eval<string>(
                "fetch(" + EdgeBrowser.Js(url) + ", { credentials: 'same-origin' })" +
                ".then(r => { if (!r.ok) { throw new Error(r.status); } return r.arrayBuffer(); })" +
                ".then(b => { var a = new Uint8Array(b), s = ''; for (var i = 0; i < a.length; i += 32768) { s += String.fromCharCode.apply(null, a.subarray(i, i + 32768)); } return btoa(s); })"));
        }

        private static Dictionary<string, string> ZipContents(byte[] zip)
        {
            using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(zip)))
            {
                var result = new Dictionary<string, string>();
                foreach (var entry in archive.Entries)
                {
                    using (var reader = new StreamReader(entry.Open()))
                    {
                        result.Add(entry.FullName, reader.ReadToEnd());
                    }
                }
                return result;
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ZipDownloads()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("repo");
                var id = CreateAndPush(git, name);
                const string unicode = "Ünïcødé ✓.txt";
                git.Commit(@"folder\inner.txt", "inner", "Folder");
                git.Commit(unicode, "unicode", "Unicode name");
                git.Commit("empty.txt", "", "Empty file");
                var head = git.Run("rev-parse HEAD").ExpectSuccess().StdOut.Trim();
                git.Run("update-index --add --cacheinfo 160000," + head + ",sub").ExpectSuccess();
                git.Run("commit -m Submodule").ExpectSuccess();
                git.Push().ExpectSuccess();

                Go("Repository/Tree/" + id);
                var whole = ZipContents(Download(Browser.Property<string>("a.download", "href")));
                CollectionAssert.AreEquivalent(new[] { "master/file.txt", "master/folder/inner.txt", "master/" + unicode, "master/empty.txt", "master/sub/" },
                    whole.Keys.ToList());
                Assert.AreEqual("content", whole["master/file.txt"]);
                Assert.AreEqual("unicode", whole["master/" + unicode]);
                Assert.AreEqual("", whole["master/empty.txt"]);

                var folder = ZipContents(Download(Site + "/Repository/" + id + "/master/Download/folder"));
                CollectionAssert.AreEqual(new[] { "master/folder/inner.txt" }, folder.Keys.ToList());
                Assert.AreEqual("inner", folder["master/folder/inner.txt"]);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void LargeFetchRequestsAreCompressed()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("repo");
                CreateAndPush(git, name);
                // Commits the server doesn't have make the client list many "have" lines, and git
                // compresses a request of more than 1 KiB.
                for (var i = 0; i < 60; i++)
                {
                    git.Run("commit --allow-empty -m Local" + i).ExpectSuccess();
                }
                using (var other = GitClient.Bundled())
                {
                    other.Clone(AdminUrl(name), "other").ExpectSuccess();
                    other.Commit("remote.txt", "x", "Remote change");
                    other.Push().ExpectSuccess();
                }

                var fetch = git.Run("fetch origin", "GIT_TRACE_CURL=1", "GIT_TRACE_CURL_NO_DATA=1").ExpectSuccess();
                StringAssert.Contains(fetch.StdErr, "Content-Encoding: gzip");
                StringAssert.Contains(git.Run("log --format=%s origin/master").ExpectSuccess().StdOut, "Remote change");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PushesAreAudited()
        {
            ForAllGits(git =>
            {
                var name = Unique("audit");
                var id = CreateRepository(name);
                git.Clone(AdminUrl(name), "audited").ExpectSuccess();

                // Settings > Allow push auditing off: the repository's Audit Pushes says so, and nothing is recorded.
                WithSetting("PushAuditEnabled", false, () =>
                {
                    EditRepository(id, () =>
                    {
                        Assert.IsTrue(Browser.Exists("#audit-push-off"), "the Edit page says push auditing is off");
                        Browser.SetChecked("#AuditPushUser", true);
                    });
                    git.Commit("o.txt", "0", "Unaudited");
                    git.Push().ExpectSuccess();
                });

                // On: the next pushes are recorded, without a restart.
                WithSetting("PushAuditEnabled", true, () =>
                {
                    Go("Repository/Edit/" + id);
                    Assert.IsFalse(Browser.Exists("#audit-push-off"));
                    git.Commit("a.txt", "1", "First");
                    git.Commit("b.txt", "2", "Second");
                    git.Push().ExpectSuccess();
                    git.Push("copy").ExpectSuccess();   // no new commits
                    git.Commit("c.txt", "3", "Third");
                    git.Push().ExpectSuccess();
                });

                git.Run("fetch origin refs/notes/*:refs/notes/*").ExpectSuccess();
                var log = git.Run("log --notes=pusher --format=%s:%N master").ExpectSuccess().StdOut;
                CollectionAssert.AreEqual(new[] { "Third:admin", "Second:admin", "First:admin", "Unaudited:" },
                    log.Split('\n').Select(l => l.Trim()).Where(l => l != "").ToList());
                Assert.AreEqual(3, git.Run("notes --ref=pusher list").ExpectSuccess().StdOut.Trim().Split('\n').Length);
                git.Leave();

                var plain = Unique("plain");
                CreateAndPush(git, plain);
                Assert.IsFalse(git.Run("ls-remote origin").ExpectSuccess().StdOut.Contains("refs/notes"), "a repository without auditing has no notes");
            });
        }
    }
}
