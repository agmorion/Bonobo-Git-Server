using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.App_GlobalResources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    using TC = TestCategories;

    /// <summary>
    /// Pipelines from pushes, the runner interface and the pipeline pages, with the test playing the
    /// runner over HTTP (the requests gitlab-runner 19.6.1 was seen to make; docs/design/runners.md, "The runner
    /// interface").  ARealRunnerRunsAPipeline uses the real runner.
    /// </summary>
    [TestClass]
    public class CiRunnerTests : EdgeTestBase
    {
        private sealed class Answer
        {
            public int Status;
            public string Body;
            public byte[] Bytes;
            public WebHeaderCollection Headers;
            public JObject Json => string.IsNullOrEmpty(Body) ? null : JObject.Parse(Body);
        }

        private static Answer Call(string method, string path, object body = null, string jobToken = null, byte[] raw = null, string contentRange = null, string contentType = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(Site + "/api/v4/" + path);
            request.Method = method;
            if (jobToken != null) request.Headers["JOB-TOKEN"] = jobToken;
            if (contentRange != null) request.Headers["Content-Range"] = contentRange;
            var data = raw ?? (body == null ? null : Encoding.UTF8.GetBytes(JObject.FromObject(body).ToString()));
            if (data != null)
            {
                request.ContentType = contentType ?? (raw != null ? "text/plain" : "application/json");
                if (contentType != null && contentType.StartsWith("multipart/")) request.SendChunked = true;   // as the runner sends it
                using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
            }
            HttpWebResponse response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex) when (ex.Response != null)
            {
                response = (HttpWebResponse)ex.Response;
            }
            using (response)
            using (var copy = new MemoryStream())
            {
                response.GetResponseStream().CopyTo(copy);
                return new Answer { Status = (int)response.StatusCode, Bytes = copy.ToArray(), Body = Encoding.UTF8.GetString(copy.ToArray()), Headers = response.Headers };
            }
        }

        /// <summary>A zip with these files, as the runner makes the artifacts archive.</summary>
        private static byte[] Zip(params string[] nameThenContent)
        {
            using (var memory = new MemoryStream())
            {
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    for (var i = 0; i + 1 < nameThenContent.Length; i += 2)
                    {
                        using (var writer = new StreamWriter(zip.CreateEntry(nameThenContent[i]).Open())) writer.Write(nameThenContent[i + 1]);
                    }
                }
                return memory.ToArray();
            }
        }

        /// <summary>POST jobs/:id/artifacts as gitlab-runner 19.6.1 sends it: multipart, the field "file", chunked.</summary>
        private static Answer UploadArtifacts(long jobId, string jobToken, byte[] zip, string expireIn = null)
        {
            var boundary = "b" + Guid.NewGuid().ToString("N");
            var head = Encoding.ASCII.GetBytes("--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"artifacts.zip\"\r\nContent-Type: application/octet-stream\r\n\r\n");
            var tail = Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n");
            var query = "artifact_format=zip&artifact_type=archive" + (expireIn == null ? "" : "&expire_in=" + Uri.EscapeDataString(expireIn));
            return Call("POST", "jobs/" + jobId + "/artifacts?" + query, jobToken: jobToken, raw: head.Concat(zip).Concat(tail).ToArray(),
                contentType: "multipart/form-data; boundary=" + boundary);
        }

        private static string CreateRunner(string description, string tags = "", bool untagged = true)
        {
            Go("Ci/Runners");
            Browser.Type("#description", description);
            Browser.Type("#tags", tags);
            Browser.SetChecked("#runUntagged", untagged);
            Submit("Ci/CreateRunner");
            var token = Browser.Text("#runner-token");
            StringAssert.StartsWith(token, "glrt-");
            return token;
        }

        private static JObject RequestJob(string runnerToken)
        {
            var answer = Call("POST", "jobs/request", new { token = runnerToken, info = new { name = "gitlab-runner", version = "19.6.1", platform = "windows", architecture = "amd64", executor = "shell", shell = "pwsh" } });
            if (answer.Status == 204) return null;
            Assert.AreEqual(201, answer.Status, answer.Body);
            return answer.Json;
        }

        private static string Variable(JObject job, string key)
        {
            return (string)job["variables"].LastOrDefault(v => (string)v["key"] == key)?["value"];
        }

        private static string PipelineStatus(long id)
        {
            Go("Ci/Pipeline/" + id);
            return Regex.Match(Browser.Eval<string>("document.querySelector('h1 .ci-status').className"), "ci-status-([a-z]+)").Groups[1].Value;
        }

        private static long PushCiFile(GitClient git, string repository, string yaml)
        {
            CreateRepository(repository);
            git.Clone(AdminUrl(repository), "work").ExpectSuccess();
            git.Commit(".gitlab-ci.yml", yaml, "CI");
            git.Push().ExpectSuccess();
            Go("Ci/Pipelines?repository=" + repository);
            var link = Browser.Property<string>(".ci-pipelines a[href*=\"/Ci/Pipeline/\"]", "href");
            return long.Parse(link.Substring(link.LastIndexOf('/') + 1));
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RunnersAreCreatedOnTheirPage()
        {
            Go("Repository/Index");
            Browser.AndWaitForPage(() => Browser.Click(".sidenav a[href$=\"/Ci/Runners\"]"));
            AssertOnPage("Ci/Runners");
            Assert.IsFalse(Browser.Text(".sidenav").Contains("{"), "no stray code in the menu");
            var description = Unique("runner");
            var token = CreateRunner(description, "Linux, bash", untagged: false);
            StringAssert.Contains(Browser.Text(".ci-created"), "--token \"" + token + "\"");
            Assert.IsTrue(Browser.Texts(".ci-runners td").Contains(description));

            var verify = Call("POST", "runners/verify", new { token });
            Assert.AreEqual(200, verify.Status);
            Assert.IsTrue((long)verify.Json["id"] > 0);
            Assert.AreEqual(token, (string)verify.Json["token"]);
            Assert.AreEqual(403, Call("POST", "runners/verify", new { token = "glrt-wrong" }).Status);

            Go("Ci/Runners");
            Assert.IsFalse(Browser.Exists("#runner-token"), "the token is shown only once");
            Assert.AreEqual(204, Call("DELETE", "runners/managers", new { token, system_id = "s_test" }).Status, "unregister");
            Assert.AreEqual(200, Call("POST", "runners/verify", new { token }).Status, "unregister keeps the runner");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ARunnersTagsCanBeEdited()
        {
            // A runner that could never take a job is refused, and the form keeps what was entered.
            var description = Unique("edited");
            Go("Ci/Runners");
            Browser.Type("#description", description);
            Browser.SetChecked("#runUntagged", false);
            Submit("Ci/CreateRunner");
            Assert.AreEqual(Resources.Ci_Runners_NoJobs, Browser.Text("#runner-error"));
            Assert.AreEqual(description, Browser.Property<string>("#description", "value"));
            Assert.IsFalse(Browser.Property<bool>("#runUntagged", "checked"));

            var before = Unique("before");
            var after = Unique("after");
            var token = CreateRunner(description, before, untagged: false);
            var id = RunnerIds(".ci-runners").Max();
            var row = "tr[data-runner=\"" + id + "\"]";
            using (var git = GitClient.Bundled())
            {
                PushCiFile(git, Unique("editrunner"), "build:\n  tags: [" + after + "]\n  script: echo\n");
                Assert.IsNull(RequestJob(token), "the job's tag isn't the runner's");

                Go("Ci/Runners");
                Browser.AndWaitForPage(() => Browser.Click(row + " .ci-edit-runner"));
                AssertOnPage("Ci/EditRunner/" + id);
                Assert.AreEqual(description, Browser.Property<string>("#description", "value"));
                Assert.AreEqual(before, Browser.Property<string>("#tags", "value"));
                Assert.IsFalse(Browser.Property<bool>("#runUntagged", "checked"));
                Browser.Type("#tags", "");
                Submit("Ci/EditRunner");
                Assert.AreEqual(Resources.Ci_Runners_NoJobs, Browser.Text("#runner-error"));

                Browser.Type("#tags", before + ", " + after.ToUpperInvariant());
                Browser.Type("#maximumTimeoutMinutes", "7");
                Submit("Ci/EditRunner");
                AssertOnPage("Ci/Runners");
                StringAssert.Contains(Browser.Text(".summary-success"), "#" + id);
                StringAssert.Contains(Browser.Text(row), before + ", " + after);

                var job = RequestJob(token);
                Assert.IsNotNull(job, "the same token now gets the job");
                Assert.AreEqual(420, (int)job["runner_info"]["timeout"]);
                Call("PUT", "jobs/" + (long)job["id"], new { token = (string)job["token"], state = "success", exit_code = 0 });
            }

            Go("Ci/EditRunner/" + id);
            Assert.AreEqual("7", Browser.Property<string>("#maximumTimeoutMinutes", "value"));
            Browser.SetChecked("#runUntagged", true);
            Browser.Type("#tags", "");
            Submit("Ci/EditRunner");
            StringAssert.Contains(Browser.Text(row), Resources.Ci_Runners_Untagged);
            // It would take other tests' untagged jobs only if it asked, but leave nothing behind.
            Assert.AreEqual(204, Call("DELETE", "runners", new { token }).Status);
        }

        private static long[] RunnerIds(string within)
        {
            return Browser.Eval<string>("Array.from(document.querySelectorAll(" + EdgeBrowser.Js(within + " tr[data-runner]") + ")).map(r => r.getAttribute('data-runner')).join(',')")
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray();
        }

        /// <summary>Older runners register themselves with a registration token (POST runners), as gitlab-runner 12.5 does.</summary>
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void RunnersRegisterWithARegistrationToken()
        {
            Go("Ci/Runners");
            Browser.AndWaitForPage(() => Browser.Click("#reset-registration"));
            var registration = Browser.Text("#registration-token");
            StringAssert.StartsWith(registration, "bnrr_");
            StringAssert.Contains(Browser.Text(".ci-created"), "--registration-token");

            var description = Unique("registered");
            var info = new { name = "gitlab-runner", version = "12.5.0", revision = "577f813d", platform = "windows", architecture = "386", executor = "shell", shell = "cmd" };
            var answer = Call("POST", "runners", new { token = registration, description, tag_list = "XP, vc6", run_untagged = false, locked = true, active = true, maximum_timeout = 0, info });
            Assert.AreEqual(201, answer.Status, answer.Body);
            var token = (string)answer.Json["token"];
            StringAssert.StartsWith(token, "glrt-");
            Assert.AreEqual(200, Call("POST", "runners/verify", new { token }).Status);
            Assert.AreEqual(403, Call("POST", "runners", new { token = registration + "x", description }).Status);

            Go("Ci/Runners");
            Assert.IsTrue(Browser.Exists("#registration-exists"), "the token isn't shown again");
            Assert.IsFalse(Browser.Text("body").Contains(registration));
            var row = Browser.Eval<string>("Array.from(document.querySelectorAll('.ci-runners tr')).map(r => r.textContent).find(t => t.includes(" + EdgeBrowser.Js(description) + ")) || ''");
            StringAssert.Contains(row, "xp, vc6");
            StringAssert.Contains(row, "12.5.0");

            // A new registration token replaces the old one; removing it stops registration.
            Browser.AndWaitForPage(() => Browser.Click("#reset-registration"));
            var second = Browser.Text("#registration-token");
            Assert.AreEqual(403, Call("POST", "runners", new { token = registration, description }).Status);
            Browser.AndWaitForPage(() => Browser.Click("#remove-registration"));
            Assert.IsTrue(Browser.Exists("#no-registration"));
            Assert.AreEqual(403, Call("POST", "runners", new { token = second, description }).Status);

            // gitlab-runner 12.5 unregisters with DELETE runners, which removes the runner.
            Assert.AreEqual(204, Call("DELETE", "runners", new { token }).Status);
            Assert.AreEqual(403, Call("POST", "runners/verify", new { token }).Status);
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void GroupOwnersAndRepositoryAdministratorsHaveRunnerPages()
        {
            var parent = CreateGroup(Unique("cig"));
            var sub = CreateGroup(Unique("cis"), parent);
            var repositoryId = CreateRepository(Unique("cir"), sub);
            CreateRunner(Unique("instance"));
            var instanceId = RunnerIds(".ci-runners").Max();

            // A user who owns the subgroup (and so administers its repositories), nothing more.
            var user = Unique("owner");
            var userId = CreateUser(user);
            Go("Group/Members/" + sub);
            Browser.Run("var f = Array.from(document.querySelectorAll('.group-member-add-row form')).find(x => x.elements.Kind.value === 'user');" +
                        "f.elements.MemberId.value = '" + userId + "'; f.elements.Role.value = Array.from(f.elements.Role.options).find(o => o.value === 'Owner' || o.value === '50').value; f.setAttribute('data-add', '');");
            Browser.AndWaitForPage(() => Browser.Click("form[data-add] [type=submit]"));
            Assert.IsTrue(Browser.Exists(".summary-success"));

            SignIn(user, UserPassword);
            Go("Ci/Runners");
            AssertOnPage("Home/Unauthorized");
            Go("Ci/Runners?groupId=" + parent);
            AssertOnPage("Home/Unauthorized");

            Go("Group/Detail/" + sub);
            Browser.AndWaitForPage(() => Browser.Click(".group-actions a[href*=\"Ci/Runners\"]"));
            Assert.IsTrue(Browser.Exists("#no-runners"));
            CollectionAssert.Contains(RunnerIds(".ci-inherited"), instanceId, "the instance runner takes the group's jobs too");
            Browser.Type("#description", "group runner");
            Submit("Ci/CreateRunner");
            var groupToken = Browser.Text("#runner-token");
            Assert.AreEqual(200, Call("POST", "runners/verify", new { token = groupToken }).Status);
            var groupRunner = RunnerIds(".ci-runners:not(.ci-inherited .ci-runners)").Single();

            Go("Ci/Pipelines/" + repositoryId);
            Browser.AndWaitForPage(() => Browser.Click(".ci-actions a[href*=\"Ci/Runners\"]"));
            // Other tests add instance runners too, so look for these two rather than an exact list.
            CollectionAssert.IsSubsetOf(new[] { instanceId, groupRunner }, RunnerIds(".ci-inherited"));
            CollectionAssert.DoesNotContain(RunnerIds(".ci-runners:not(.ci-inherited .ci-runners)"), groupRunner, "managed on the group's page");
            Browser.Type("#description", "repository runner");
            Submit("Ci/CreateRunner");
            StringAssert.StartsWith(Browser.Text("#runner-token"), "glrt-");
            Go("Ci/Runners?repositoryId=" + repositoryId);
            var repositoryRunner = RunnerIds(".ci-runners:not(.ci-inherited .ci-runners)").Single();
            Browser.AndWaitForPage(() => Browser.Click("tr[data-runner=\"" + repositoryRunner + "\"] .ci-edit-runner"));
            Browser.Type("#tags", "own");
            Submit("Ci/EditRunner");
            AssertOnPage("Ci/Runners");
            StringAssert.Contains(Browser.Text("tr[data-runner=\"" + repositoryRunner + "\"]"), "own", "back on the repository's page");
            Go("Ci/EditRunner/" + instanceId);
            AssertOnPage("Home/Unauthorized");
            Go("Ci/Runners?repositoryId=" + repositoryId);
            Submit("Ci/PauseRunner");
            StringAssert.Contains(Browser.Text("tr[data-runner=\"" + repositoryRunner + "\"]"), Resources.Ci_Runners_Paused);
            Browser.Run("window.confirm = () => true;");
            Submit("Ci/DeleteRunner");
            Assert.IsTrue(Browser.Exists("#no-runners"), "deleted");

            SignInAsAdmin();
            Go("Ci/Runners");
            StringAssert.Contains(Browser.Text("tr[data-runner=\"" + groupRunner + "\"] .ci-runner-scope"), "/");
        }

        private static void SetCiEnabled(bool enabled)
        {
            Go("Settings/Index");
            Browser.SetChecked("#CiEnabled", enabled);
            Submit("Settings");
            AssertNoErrors();
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CiCanBeSwitchedOff()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("ci-off");
                var runner = CreateRunner(Unique("fake"), "e2e-" + name, untagged: true);
                var id = CreateRepository(name);
                try
                {
                    SetCiEnabled(false);
                    git.Clone(AdminUrl(name), "work").ExpectSuccess();
                    git.Commit(".gitlab-ci.yml", "job:\n  script: [x]\n  tags: [e2e-" + name + "]\n", "CI");
                    git.Push().ExpectSuccess();
                    Go("Repository/Detail/" + id);
                    Assert.IsFalse(Browser.Exists(".repository-menu a.pipelines"), "no Pipelines tab");
                    Go("Ci/Pipelines/" + id);
                    Assert.IsFalse(Browser.Exists(".ci-pipelines"), "no pipeline from the push");
                    Assert.IsNull(RequestJob(runner));
                }
                finally
                {
                    SetCiEnabled(true);
                }
                Go("Repository/Detail/" + id);
                Assert.IsTrue(Browser.Exists(".repository-menu a.pipelines"));
            }
        }

        private static void SaveVariable(string key, string value, bool masked = false, bool file = false)
        {
            Browser.Run("document.getElementById('variable-id').value = ''; document.getElementById('variable-keep').value = 'false';");
            Browser.Type("#key", key);
            Browser.Type("#value", value);
            Browser.SetChecked("#masked", masked);
            Browser.SetChecked("#file", file);
            Submit("Ci/SaveVariable");
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CiVariablesReachTheJob()
        {
            using (var git = GitClient.Bundled())
            {
                var groupPath = Unique("civ");
                var group = CreateGroup(groupPath);
                var name = Unique("vars");
                var repositoryId = CreateRepository(name, group);
                var tag = "e2e-" + name;
                var runner = CreateRunner(Unique("fake"), tag, untagged: false);

                Go("Group/Detail/" + group);
                Browser.AndWaitForPage(() => Browser.Click(".group-actions a[href*=\"Ci/Variables\"]"));
                SaveVariable("FROM_GROUP", "group value");
                SaveVariable("SHARED", "group loses");
                Assert.IsTrue(Browser.Exists(".summary-success"));

                Go("Ci/Pipelines/" + repositoryId);
                Browser.AndWaitForPage(() => Browser.Click(".ci-actions a[href*=\"Ci/Variables\"]"));
                CollectionAssert.AreEquivalent(new[] { "FROM_GROUP", "SHARED" }, Browser.Texts(".ci-inherited-variables td code"));
                Browser.Type("#key", "bad name");
                Assert.IsTrue(Browser.Eval<bool>("document.getElementById('key').validity.patternMismatch"), "the page refuses names GitLab wouldn't take");
                SaveVariable("TOKEN", "short", masked: true);
                StringAssert.Contains(Browser.Text("#variable-error"), Resources.Ci_Variables_MaskShort);
                SaveVariable("TOKEN", "a-long-secret-value", masked: true);
                SaveVariable("SHARED", "repository wins");
                SaveVariable("CERT", "-----BEGIN TEST-----", file: true);
                Assert.IsFalse(Browser.Text("#variables").Contains("a-long-secret-value"), "masked values aren't shown again");
                Assert.IsTrue(Browser.Text("#variables").Contains("repository wins"));

                // Changing a masked variable without a value keeps the value.
                Browser.Click("tr[data-variable=\"TOKEN\"] .ci-edit-variable");
                Assert.AreEqual("", Browser.Property<string>("#value", "value"));
                Submit("Ci/SaveVariable");
                AssertNoErrors();
                // A value that is shown can be emptied: an empty field means an empty value.
                SaveVariable("EMPTIED", "to be cleared");
                Browser.Click("tr[data-variable=\"EMPTIED\"] .ci-edit-variable");
                Assert.AreEqual("to be cleared", Browser.Property<string>("#value", "value"));
                Assert.IsTrue(Browser.Eval<bool>("document.getElementById('keep-hint').hidden"), "no keep hint for a value that is shown");
                Browser.Run("document.getElementById('value').value = '';");
                Submit("Ci/SaveVariable");
                AssertNoErrors();

                git.Clone(AdminUrl(groupPath + "/" + name), "work").ExpectSuccess();
                git.Commit(".gitlab-ci.yml", "job:\n  tags: [" + tag + "]\n  script: [x]\n  rules:\n    - if: $SHARED == \"repository wins\"\n", "CI");
                git.Push().ExpectSuccess();
                var job = RequestJob(runner);
                Assert.IsNotNull(job, "the rule saw the CI variable");
                Func<string, JObject> variable = key => (JObject)job["variables"].Last(v => (string)v["key"] == key);
                Assert.AreEqual("group value", (string)variable("FROM_GROUP")["value"]);
                Assert.AreEqual("repository wins", (string)variable("SHARED")["value"], "the last one wins in the runner");
                Assert.AreEqual("a-long-secret-value", (string)variable("TOKEN")["value"]);
                Assert.IsTrue((bool)variable("TOKEN")["masked"]);
                Assert.AreEqual("", (string)variable("EMPTIED")["value"], "the emptied value");
                Assert.IsTrue((bool)variable("CERT")["file"]);
                Assert.IsFalse((bool)variable("CERT")["public"]);
                Call("PUT", "jobs/" + job["id"], new { token = (string)job["token"], state = "success", exit_code = 0 }, (string)job["token"]);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ArtifactsGoToLaterJobsAndThePage()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("art");
                var tag = "e2e-" + name;
                var runner = CreateRunner(Unique("fake"), tag, untagged: false);
                var id = PushCiFile(git, name,
                    "build:\n  stage: build\n  tags: [" + tag + "]\n  script: [x]\n  artifacts:\n    paths: [out/]\n    expire_in: 2 days\n" +
                    "test:\n  stage: test\n  tags: [" + tag + "]\n  script: [x]\n");
                var build = RequestJob(runner);
                var buildId = (long)build["id"];
                var buildToken = (string)build["token"];
                var rule = (JObject)build["artifacts"].Single();
                Assert.AreEqual("out/", (string)rule["paths"][0]);
                Assert.AreEqual("zip", (string)rule["artifact_format"]);
                Assert.AreEqual("2 days", (string)rule["expire_in"]);

                Assert.AreEqual(403, UploadArtifacts(buildId, "glcbt-wrong", Zip("x", "y")).Status);
                var zip = Zip("out/app.txt", "built!", "out/sub/readme.md", "# hello");
                var upload = UploadArtifacts(buildId, buildToken, zip, "2 days");
                Assert.AreEqual(201, upload.Status, upload.Body);
                Call("PUT", "jobs/" + buildId, new { token = buildToken, state = "success", exit_code = 0 }, buildToken);

                var test = RequestJob(runner);
                var dependency = (JObject)test["dependencies"].Single();
                Assert.AreEqual(buildId, (long)dependency["id"]);
                Assert.AreEqual("build", (string)dependency["name"]);
                Assert.AreEqual(zip.Length, (long)dependency["artifacts_file"]["size"]);
                var download = Call("GET", "jobs/" + buildId + "/artifacts", jobToken: (string)dependency["token"]);
                Assert.AreEqual(200, download.Status);
                CollectionAssert.AreEqual(zip, download.Bytes);
                Assert.AreEqual(403, Call("GET", "jobs/" + buildId + "/artifacts", jobToken: buildToken).Status, "the build's token ended with it");
                Call("PUT", "jobs/" + test["id"], new { token = (string)test["token"], state = "success", exit_code = 0 }, (string)test["token"]);

                Go("Ci/Job/" + buildId);
                CollectionAssert.AreEqual(new[] { "out/app.txt", "out/sub/readme.md" }, Browser.Texts(".ci-artifact-files li a"));
                StringAssert.Contains(Browser.Text("#artifacts-expiry"), "master", "kept: the newest successful pipeline of master");
                var single = Browser.Eval<string>("fetch(document.querySelector('.ci-artifact-files li a').href).then(r => r.text())");
                Assert.AreEqual("built!", single);
                var archiveSize = Browser.Eval<long>("fetch(document.getElementById('artifacts-download').href).then(r => r.arrayBuffer()).then(b => b.byteLength)");
                Assert.AreEqual(zip.Length, archiveSize);
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ArtifactsOverTheLimitAreRefused()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("big");
                var tag = "e2e-" + name;
                var runner = CreateRunner(Unique("fake"), tag, untagged: false);
                PushCiFile(git, name, "build:\n  tags: [" + tag + "]\n  script: [x]\n  artifacts:\n    paths: [out]\n");
                var build = RequestJob(runner);
                try
                {
                    SetArtifactLimit(1);
                    var big = new byte[1536 * 1024];
                    new Random(3).NextBytes(big);
                    var answer = UploadArtifacts((long)build["id"], (string)build["token"], big);
                    Assert.AreEqual(413, answer.Status);
                    StringAssert.Contains((string)answer.Json["message"], "1 MB");
                    Assert.AreEqual(201, UploadArtifacts((long)build["id"], (string)build["token"], new byte[1000]).Status, "a small one still goes");
                }
                finally
                {
                    SetArtifactLimit(100);
                }
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void JobLogsStopAtTheLimit()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("loglimit");
                var tag = "e2e-" + name;
                var runner = CreateRunner(Unique("fake"), tag, untagged: false);
                PushCiFile(git, name, "noisy:\n  tags: [" + tag + "]\n  script: [x]\n");
                var job = RequestJob(runner);
                var token = (string)job["token"];
                var jobId = (long)job["id"];
                try
                {
                    SetLogLimit(1);
                    Func<string, int, byte[]> lines = (prefix, count) =>
                    {
                        var text = new StringBuilder();
                        for (var i = 0; i < count; i++) text.Append(prefix + " line " + i.ToString("D6") + "\n");
                        return Encoding.UTF8.GetBytes(text.ToString());
                    };
                    Func<long, byte[], Answer> send = (offset, data) =>
                        Call("PATCH", "jobs/" + jobId + "/trace", jobToken: token, raw: data, contentRange: offset + "-" + (offset + data.Length - 1));

                    var first = lines("first", 30000);      // about 600 KB
                    var second = lines("second", 30000);    // crosses 1 MB
                    var third = lines("third", 100);        // all of it past the limit
                    var answer = send(0, first);
                    Assert.AreEqual(202, answer.Status);
                    Assert.AreEqual("0-" + first.Length, answer.Headers["Range"]);
                    answer = send(first.Length, second);
                    Assert.AreEqual(202, answer.Status, "the part that crosses the limit is accepted");
                    var sent = first.Length + second.Length;
                    Assert.AreEqual("0-" + sent, answer.Headers["Range"], "the runner's count goes on");
                    answer = send(sent, third);
                    Assert.AreEqual(202, answer.Status, "a part past the limit is accepted and discarded");
                    sent += third.Length;
                    Assert.AreEqual("0-" + sent, answer.Headers["Range"]);
                    answer = send(5, third);
                    Assert.AreEqual(416, answer.Status, "out of step");
                    Assert.AreEqual("0-" + sent, answer.Headers["Range"]);
                    Assert.AreEqual(200, Call("PUT", "jobs/" + jobId, new { token, state = "success" }, token).Status);

                    // The page shows the end of the log, which is the cut-off line; the job kept its own result.
                    Go("Ci/Job/" + jobId);
                    Assert.IsTrue(Browser.Exists("#ci-header h1 .ci-status-success"), "the job ended with its own result");
                    var shown = Browser.Eval<string>("document.getElementById('log').innerText");
                    StringAssert.Contains(shown, "The job log reached the limit of 1 MB");
                    Assert.IsFalse(shown.Contains("third line"), "nothing after the limit");
                    Assert.IsTrue(Browser.Eval<bool>("!document.getElementById('log-shortened').hidden"), "the page says it shows only the end");

                    // An unchanged log isn't sent again; a changed length gets the HTML.
                    var length = Browser.Eval<string>("document.getElementById('log').dataset.length");
                    Func<string, string> poll = known => Browser.Eval<string>(
                        "(function(){var x=new XMLHttpRequest();x.open('GET','" + Site + "/Ci/JobLog/" + jobId + "?length=" + known + "',false);x.send();return x.responseText;})()");
                    var same = JObject.Parse(poll(length));
                    Assert.AreEqual(JTokenType.Null, same["html"].Type, "nothing new");
                    Assert.AreEqual(length, (string)same["length"]);
                    var changed = JObject.Parse(poll("0"));
                    StringAssert.Contains((string)changed["html"], "reached the limit");
                    Assert.IsTrue((bool)changed["shortened"]);

                    // The plain-text log has everything that was kept, from the first line to the cut-off line.
                    Go("Ci/Job/" + jobId + "?raw=true");
                    var raw = Browser.Eval<string>("document.body.innerText");
                    StringAssert.StartsWith(raw, "first line 000000\n");
                    StringAssert.Contains(raw, "first line 029999\nsecond line 000000\n");
                    StringAssert.Contains(raw, "The job log reached the limit of 1 MB");
                    Assert.IsFalse(raw.Contains("third line"));
                    Assert.IsTrue(raw.Length > 1000000 && raw.Length < 1100000, "about 1 MB of text: " + raw.Length);
                }
                finally
                {
                    SetLogLimit(100);
                }
            }
        }

        private static void SetLogLimit(int megabytes)
        {
            Go("Settings/Index");
            Browser.Type("#CiMaximumLogMegabytes", megabytes.ToString());
            Submit("Settings");
            AssertNoErrors();
        }

        private static void SetArtifactLimit(int megabytes)
        {
            Go("Settings/Index");
            Browser.Type("#CiMaximumArtifactMegabytes", megabytes.ToString());
            Submit("Settings");
            AssertNoErrors();
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void OnlyAdministratorsExportTheKeyWithTheirPassword()
        {
            Go("Settings/Index");
            Browser.AndWaitForPage(() => Browser.Click("#ci-key-link"));
            AssertOnPage("Ci/Key");

            // Fetch posts the page's own form (with its anti-forgery token) and reads the answer.
            Func<string, string, string> post = (form, password) => Browser.Eval<string>(
                "(() => { const f = document.getElementById(" + EdgeBrowser.Js(form) + "); const d = new FormData(f); d.set('password', " + EdgeBrowser.Js(password) + ");" +
                " if (window.__keyFile) d.set('keyFile', new Blob([window.__keyFile]), 'bonobo-ci-variables.key');" +
                " return fetch(f.action, { method: 'POST', body: d }).then(r => r.text().then(t => (r.headers.get('content-type') || '').indexOf('html') >= 0" +
                " ? new DOMParser().parseFromString(t, 'text/html').body.textContent : t)); })()");
            StringAssert.Contains(post("export-form", "wrong password"), Resources.Ci_Key_WrongPassword);
            var key = post("export-form", AdminPassword);
            StringAssert.StartsWith(key, "Bonobo CI variable key v1");

            Browser.Run("window.__keyFile = " + EdgeBrowser.Js(key) + ";");
            StringAssert.Contains(post("import-form", "wrong password"), Resources.Ci_Key_WrongPassword);
            StringAssert.Contains(post("import-form", AdminPassword), Resources.Ci_Key_Imported, "its own key imports");
            Browser.Run("window.__keyFile = 'not a key';");
            StringAssert.Contains(post("import-form", AdminPassword), Resources.Ci_Key_NotAKey);

            var user = Unique("nokey");
            CreateUser(user);
            SignIn(user, UserPassword);
            Go("Ci/Key");
            AssertOnPage("Home/Unauthorized");
            SignInAsAdmin();
        }

        /// <summary>
        /// The real gitlab-runner (BONOBO_E2E_RUNNER: the path of gitlab-runner.exe; deploy/test-edge.sh sets it when
        /// it finds one) runs a pipeline with run-single: shell executor, pwsh, on the computer running the tests.
        /// </summary>
        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void ARealRunnerRunsAPipeline()
        {
            var runnerExe = Environment.GetEnvironmentVariable("BONOBO_E2E_RUNNER");
            if (string.IsNullOrEmpty(runnerExe) || !File.Exists(runnerExe))
            {
                Assert.Inconclusive("Set BONOBO_E2E_RUNNER to gitlab-runner.exe to run this test");
            }
            using (var git = GitClient.Bundled())
            {
                var name = Unique("real");
                var tag = "e2e-" + name;
                var token = CreateRunner(Unique("real runner"), tag, untagged: false);
                var repositoryId = CreateRepository(name);
                Go("Ci/Variables?repositoryId=" + repositoryId);
                SaveVariable("E2E_SECRET", "e2e-secret-" + name, masked: true);

                git.Clone(AdminUrl(name), "work").ExpectSuccess();
                git.Commit(".gitlab-ci.yml",
                    "build:\n  stage: build\n  tags: [" + tag + "]\n  script:\n" +
                    "    - New-Item -ItemType Directory -Force out | Out-Null\n" +
                    "    - Set-Content out/result.txt \"built by job $env:CI_JOB_ID\"\n" +
                    "    - Write-Output \"secret=$env:E2E_SECRET\"\n" +
                    "  artifacts:\n    paths: [out/]\n" +
                    "test:\n  stage: test\n  tags: [" + tag + "]\n  script:\n" +
                    "    - Write-Output \"read=$(Get-Content out/result.txt)\"\n", "CI");
                git.Push().ExpectSuccess();

                var builds = Path.Combine(Path.GetTempPath(), "bonobo-e2e-runner-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                var output = new StringBuilder();
                var start = new System.Diagnostics.ProcessStartInfo(runnerExe,
                    "run-single --url \"" + Site + "\" --token \"" + token + "\" --executor shell --shell pwsh --max-builds 2 --wait-timeout 120 --builds-dir \"" + builds + "\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var runner = System.Diagnostics.Process.Start(start))
                {
                    runner.OutputDataReceived += (o, e) => { lock (output) output.AppendLine(e.Data); };
                    runner.ErrorDataReceived += (o, e) => { lock (output) output.AppendLine(e.Data); };
                    runner.BeginOutputReadLine();
                    runner.BeginErrorReadLine();
                    if (!runner.WaitForExit(240000))
                    {
                        runner.Kill();
                        Assert.Fail("gitlab-runner didn't finish two jobs in 4 minutes:\n" + output);
                    }
                }
                try { Directory.Delete(builds, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }

                Go("Ci/Pipelines?repository=" + name);
                var link = Browser.Property<string>(".ci-pipelines a[href*=\"/Ci/Pipeline/\"]", "href");
                var pipeline = long.Parse(link.Substring(link.LastIndexOf('/') + 1));
                Assert.AreEqual("success", PipelineStatus(pipeline), output.ToString());
                var jobs = Browser.Eval<string>("Array.from(document.querySelectorAll('.ci-stage a[href*=\"/Ci/Job/\"]')).map(a => a.href).join(' ')").Split(' ');
                Func<string, string> log = url => Browser.Eval<string>("fetch(" + EdgeBrowser.Js(url + "?raw=true") + ").then(r => r.text())");
                var buildLog = log(jobs.First());
                StringAssert.Contains(buildLog, "secret=[MASKED]", "the runner masks the CI variable");
                Assert.IsFalse(buildLog.Contains("e2e-secret-"), "the value isn't in the log");
                StringAssert.Contains(buildLog, "201 Created", "artifacts uploaded");
                StringAssert.Contains(log(jobs.Last()), "read=built by job", "the test stage got the build's artifacts");
                Browser.Navigate(jobs.First());
                CollectionAssert.AreEqual(new[] { "out/result.txt" }, Browser.Texts(".ci-artifact-files li a"));
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void APushRunsItsPipeline()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("ci");
                var runner = CreateRunner(Unique("fake"), "e2e-" + name, untagged: false);
                var tag = "e2e-" + name;
                var id = PushCiFile(git, name,
                    "stages: [build, test]\n" +
                    "variables:\n  WHO: file\n" +
                    "build:\n  stage: build\n  tags: [" + tag + "]\n  script:\n    - echo building\n" +
                    "test:\n  tags: [" + tag + "]\n  script:\n    - echo testing\n  after_script:\n    - echo after\n");
                Assert.AreEqual("pending", PipelineStatus(id));
                CollectionAssert.AreEqual(new[] { "build", "test" }, Browser.Texts(".ci-stage .ci-job-name"));

                var build = RequestJob(runner);
                Assert.IsNotNull(build, "a job for the runner");
                Assert.AreEqual("build", (string)build["job_info"]["name"]);
                CollectionAssert.AreEqual(new[] { tag }, build["job_info"]["tag_list"].Values<string>().ToArray(), "the runner logs the job's tags");
                var jobToken = (string)build["token"];
                var jobId = (long)build["id"];
                Assert.AreEqual(name, Variable(build, "CI_PROJECT_PATH"));
                Assert.AreEqual("master", Variable(build, "CI_COMMIT_BRANCH"));
                Assert.AreEqual("file", Variable(build, "WHO"));
                Assert.AreEqual(id.ToString(), Variable(build, "CI_PIPELINE_ID"));
                Assert.AreEqual("echo building", (string)build["steps"][0]["script"][0]);
                StringAssert.Contains((string)build["git_info"]["repo_url"], "gitlab-ci-token:" + jobToken + "@");
                Assert.IsNull(RequestJob(runner), "test waits for build");

                // The job token pulls this repository only, and only while the job runs.
                git.Run("ls-remote " + GitUrl(name, "gitlab-ci-token", jobToken)).ExpectSuccess();
                var other = Unique("other");
                CreateRepository(other);
                Assert.AreNotEqual(0, git.Run("ls-remote " + GitUrl(other, "gitlab-ci-token", jobToken)).ExitCode, "another repository");

                Assert.AreEqual("running", PipelineStatus(id));
                // The job page shows the log as it comes, without reloading, and reloads when the job ends.
                Go("Ci/Job/" + jobId);
                Assert.IsTrue(Browser.Exists("#no-log:not([hidden])"));
                Browser.Run("window.__sameLogPage = true;");
                var log = Encoding.UTF8.GetBytes("2026-11-28T09:00:00.000000Z 00O $ echo building\n2026-11-28T09:00:00.000000Z 00O \u001b[32;1mbuilding\u001b[0;m\n");
                var patch = Call("PATCH", "jobs/" + jobId + "/trace", jobToken: jobToken, raw: log, contentRange: "0-" + (log.Length - 1));
                Assert.AreEqual(202, patch.Status);
                Assert.AreEqual("0-" + log.Length, patch.Headers["Range"]);
                Assert.AreEqual(416, Call("PATCH", "jobs/" + jobId + "/trace", jobToken: jobToken, raw: log, contentRange: "5-10").Status, "out of step");
                Browser.WaitFor("document.querySelectorAll('#log .ci-log-line').length === 2");
                Assert.IsTrue(Browser.Eval<bool>("window.__sameLogPage === true"), "the log came without a reload");
                Assert.AreEqual("building", Browser.Text("#log .ci-fg-2.ci-bold"), "colours");
                var done = Call("PUT", "jobs/" + jobId, new { token = jobToken, state = "success", exit_code = 0 }, jobToken);
                Assert.AreEqual(200, done.Status);
                Assert.IsNull(done.Headers["Job-Status"], "the job is in the state the runner reported: no Job-Status (runner 12.5 reads \"failed\" there as an abort)");
                Assert.AreNotEqual(0, git.Run("ls-remote " + GitUrl(name, "gitlab-ci-token", jobToken)).ExitCode, "the token ends with the job");
                Browser.WaitFor("!window.__sameLogPage && document.readyState === 'complete' && document.querySelector('h1 .ci-status-success')");
                CollectionAssert.AreEqual(new[] { "$ echo building", "building" }, Browser.Texts("#log .ci-log-line"));

                var test = RequestJob(runner);
                Assert.AreEqual("test", (string)test["job_info"]["name"]);
                Assert.AreEqual("echo after", (string)test["steps"][1]["script"][0]);
                Call("PUT", "jobs/" + test["id"], new { token = (string)test["token"], state = "failed", exit_code = 2, failure_reason = "script_failure" }, (string)test["token"]);
                Assert.AreEqual("failed", PipelineStatus(id));
                Go("Ci/Job/" + test["id"]);
                StringAssert.Contains(Browser.Text(".ci-job-facts"), "script_failure");

                // Status icons on the repository's pages.
                Go("Ci/Pipelines?repository=" + name);
                Browser.AndWaitForPage(() => Browser.Click("h1 a"));
                AssertOnPage("Repository/Detail");
                StringAssert.Contains(Browser.Text(".ci-latest"), "#" + id);
                Assert.IsTrue(Browser.Exists(".ci-latest .ci-status-failed"));
                Browser.AndWaitForPage(() => Browser.Click(".repository-menu a.commits"));
                StringAssert.EndsWith(Browser.Property<string>(".commit .ci-badge-link", "href"), "/Ci/Pipeline/" + id);
                Assert.IsTrue(Browser.Exists(".branches .ci-badge-link .ci-status-failed"), "the branch switcher");
                Browser.AndWaitForPage(() => Browser.Click(".repository-menu a.pipelines"));
                AssertOnPage("Ci/Pipelines");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void CancellingTellsTheRunner()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("cancel");
                var runner = CreateRunner(Unique("fake"), "e2e-" + name, untagged: false);
                var id = PushCiFile(git, name, "slow:\n  tags: [e2e-" + name + "]\n  script: [sleep]\nlater:\n  stage: deploy\n  tags: [e2e-" + name + "]\n  script: [x]\n");
                var job = RequestJob(runner);
                var token = (string)job["token"];
                Go("Ci/Pipeline/" + id);
                Submit("Ci/CancelPipeline");
                var update = Call("PUT", "jobs/" + job["id"], new { token, state = "running" }, token);
                Assert.AreEqual("canceling", update.Headers["Job-Status"], "the runner hears it at its next update");
                Call("PUT", "jobs/" + job["id"], new { token, state = "failed", failure_reason = "script_failure" }, token);
                Assert.AreEqual("canceled", PipelineStatus(id));
                Assert.IsNull(RequestJob(runner), "the later job was cancelled too");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void TheHeaderStaysInViewWhileTheLogScrolls()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("header");
                var tag = "e2e-" + name;
                var runner = CreateRunner(Unique("fake"), tag, untagged: false);
                var id = PushCiFile(git, name, "long:\n  tags: [" + tag + "]\n  script: [x]\n");
                var job = RequestJob(runner);
                var token = (string)job["token"];
                var jobId = (long)job["id"];

                // While the pipeline runs, its page has Cancel in the header.
                Go("Ci/Pipeline/" + id);
                Assert.IsTrue(Browser.Exists("#ci-header form[action*=\"CancelPipeline\"] button"), "Cancel pipeline in the header");
                Assert.IsTrue(Browser.Exists("#ci-header .ci-pipeline-summary a[href*=\"Ci/Pipelines?repository=\"]"));

                var lines = new StringBuilder();
                for (var i = 0; i < 300; i++) lines.Append("2026-12-08T09:00:00.000000Z 00O line " + i + "\n");
                var log = Encoding.UTF8.GetBytes(lines.ToString());
                Assert.AreEqual(202, Call("PATCH", "jobs/" + jobId + "/trace", jobToken: token, raw: log, contentRange: "0-" + (log.Length - 1)).Status);
                Call("PUT", "jobs/" + jobId, new { token, state = "failed", exit_code = 1, failure_reason = "script_failure" }, token);

                Go("Ci/Job/" + jobId);
                Assert.IsTrue(Browser.Exists("#ci-header h1 .ci-status-failed"));
                Assert.IsTrue(Browser.Exists("#ci-header form[action*=\"RetryJob\"] button"), "Retry in the header");
                Assert.IsTrue(Browser.Exists("#ci-header a[href*=\"/Ci/Pipeline/" + id + "\"]"), "the pipeline link");
                Assert.IsTrue(Browser.Exists("#ci-header a[href*=\"Ci/Pipelines?repository=\"]"), "the repository's pipelines");

                // Scrolled to the end of the log, the header sits just below the top bar, the rest has gone.
                Browser.Run("window.scrollTo(0, document.body.scrollHeight);");
                Assert.IsTrue(Browser.Eval<bool>("window.scrollY > 1000"), "the page scrolled");
                Assert.IsTrue(Browser.Eval<bool>(
                    "Math.abs(document.getElementById('ci-header').getBoundingClientRect().top - document.querySelector('.topbar').getBoundingClientRect().bottom) < 2"),
                    "the header is right below the top bar");
                Assert.IsTrue(Browser.Eval<bool>("document.querySelector('#ci-header form[action*=\"RetryJob\"] button').getBoundingClientRect().bottom > 0"), "Retry is in view");
                Assert.IsTrue(Browser.Eval<bool>("document.querySelector('.ci-job-facts').getBoundingClientRect().bottom < 0"), "the facts scrolled away");

                // Halfway down, the footer is at the bottom of the window (on every page, not only this one).
                Browser.Run("window.scrollTo(0, document.body.scrollHeight / 2);");
                Assert.IsTrue(Browser.Eval<bool>("Math.abs(document.querySelector('.footer').getBoundingClientRect().bottom - window.innerHeight) < 2"),
                    "the footer stays at the bottom of the window");
                StringAssert.EndsWith(Browser.Property<string>("#footer-version7", "href"), "/agmorion/Bonobo-Git-Server/releases", "the footer links to version 7");

                // On a phone-sized screen the header scrolls with the page.
                try
                {
                    Browser.SetViewport(420, 800);
                    Go("Ci/Job/" + jobId);
                    Browser.Run("window.scrollTo(0, document.body.scrollHeight);");
                    Assert.IsTrue(Browser.Eval<bool>("document.getElementById('ci-header').getBoundingClientRect().bottom < 0"), "the header scrolled away");
                }
                finally
                {
                    Browser.SetViewport(1400, 1000);
                }
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void PipelinesNeedPullPermission()
        {
            using (var git = GitClient.Bundled())
            {
                var name = Unique("secret-ci");
                var id = PushCiFile(git, name, "job:\n  script: [x]\n  tags: [nobody-" + name + "]\n");
                var user = Unique("ciuser");
                CreateUser(user);
                SignIn(user, UserPassword);
                Go("Ci/Pipelines");
                Assert.IsFalse(Browser.Texts(".ci-pipelines td").Contains(name));
                Go("Ci/Pipeline/" + id);
                Assert.IsFalse(Browser.Exists(".ci-stages"), "not shown to someone who can't pull");
                SignOut();
                Go("Ci/Pipeline/" + id);
                AssertOnPage("Home/LogOn");
            }
        }

        [TestMethod, TestCategory(TC.IntegrationTest)]
        public void BrokenFilesShowTheirErrors()
        {
            using (var git = GitClient.Bundled())
            {
                var id = PushCiFile(git, Unique("broken"), "job:\n  script: [x]\n  scirpt: y\n");
                Assert.AreEqual("failed", PipelineStatus(id));
                StringAssert.Contains(Browser.Text(".ci-result-error"), ".gitlab-ci.yml, line 3: job job: unknown keyword scirpt");
            }
        }
    }
}
