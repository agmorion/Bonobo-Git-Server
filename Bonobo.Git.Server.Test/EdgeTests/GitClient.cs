using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    public class GitResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }

        public GitResult ExpectSuccess()
        {
            Assert.AreEqual(0, ExitCode, "git failed: " + StdErr);
            return this;
        }

        public GitResult ExpectFailure(string message)
        {
            Assert.AreNotEqual(0, ExitCode, "git should have failed: " + StdOut + StdErr);
            StringAssert.Contains(StdErr, message);
            return this;
        }
    }

    /// <summary>
    /// A git program with no configuration and no saved credentials, working in a folder of its own.
    /// </summary>
    public sealed class GitClient : IDisposable
    {
        public const string NeedsSignIn = "could not read Username";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetShortPathName(string path, StringBuilder shortPath, int length);

        private static string ShortPath(string path)
        {
            var result = new StringBuilder(500);
            return GetShortPathName(path, result, result.Capacity) > 0 ? result.ToString() : path;
        }

        private readonly string _git;
        private readonly string _home;

        public string Name { get; private set; }

        /// <summary>The bundled git, and the oldest one the build downloads (Gits\2.6.1).</summary>
        public static IEnumerable<GitClient> All()
        {
            var root = RepositoryRoot();
            var programs = new Dictionary<string, string>
            {
                { "bundled", Path.Combine(root, @"Bonobo.Git.Server\App_Data\Git\cmd\git.exe") },
                { "2.6.1", Path.Combine(root, @"Gits\2.6.1\bin\git.exe") }
            };
            foreach (var program in programs)
            {
                Assert.IsTrue(File.Exists(program.Value), "Build the solution first: there is no " + program.Value);
                yield return new GitClient(program.Key, program.Value);
            }
        }

        public static GitClient Bundled()
        {
            return All().First();
        }

        private static string RepositoryRoot()
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(typeof(GitClient).Assembly.Location));
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Bonobo.Git.Server.sln")))
            {
                folder = folder.Parent;
            }
            Assert.IsNotNull(folder, "Run the tests from inside the source tree");
            return folder.FullName;
        }

        private GitClient(string name, string git)
        {
            Name = name;
            _git = git;
            _home = Path.Combine(Path.GetTempPath(), "bonobo-git-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_home);
            WorkingDirectory = _home;
        }

        public string WorkingDirectory { get; private set; }

        /// <summary>Creates a folder with a new repository in it and works there.</summary>
        public void Init(string folder)
        {
            Run("init " + folder).ExpectSuccess();
            Enter(folder);
            Run("symbolic-ref HEAD refs/heads/master").ExpectSuccess();
        }

        public GitResult Clone(string url, string folder)
        {
            var result = Run("clone " + url + " " + folder);
            if (result.ExitCode == 0)
            {
                Enter(folder);
            }
            return result;
        }

        public void Leave()
        {
            WorkingDirectory = _home;
        }

        /// <summary>
        /// Signs in as most people's git does: with a password from a credential helper (git's
        /// "store" helper here), which git asks for only after the server has answered 401.  A
        /// password in the URL is sent by curl within git's first request instead.
        /// </summary>
        public void StoreCredentials(string site, string user, string password)
        {
            var uri = new Uri(site);
            File.WriteAllText(Path.Combine(_home, ".git-credentials"),
                "http://" + Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(password) + "@" + uri.Host + "\n");
            Run("config --global credential.helper store").ExpectSuccess();
        }

        /// <summary>Works in a folder made earlier by <see cref="Clone"/> or <see cref="Init"/>.</summary>
        public void Enter(string folder)
        {
            WorkingDirectory = Path.Combine(_home, folder);
            Run("config user.name Tester").ExpectSuccess();
            Run("config user.email tester@example.com").ExpectSuccess();
            Run("config core.autocrlf false").ExpectSuccess();
        }

        public void Commit(string file, string content, string message)
        {
            var path = Path.Combine(WorkingDirectory, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            Run("add .").ExpectSuccess();
            Run("commit -m \"" + message + "\"").ExpectSuccess();
        }

        public GitResult Push(string branch = "master")
        {
            return Run("push origin HEAD:refs/heads/" + branch);
        }

        /// <param name="environment">Extra variables, as NAME=value.</param>
        public GitResult Run(string arguments, params string[] environment)
        {
            var start = new ProcessStartInfo
            {
                FileName = _git,
                Arguments = arguments,
                WorkingDirectory = WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            // Nothing from this computer or the test host: no settings, no credential helper, no prompts.
            start.EnvironmentVariables.Clear();
            foreach (var name in new[] { "SystemRoot", "SystemDrive", "ComSpec", "TEMP", "TMP" })
            {
                start.EnvironmentVariables[name] = Environment.GetEnvironmentVariable(name);
            }
            start.EnvironmentVariables["PATH"] = Environment.SystemDirectory;   // git adds its own folders
            // The 2.6.1 launcher fails without a message if the home folder has a space in its name.
            var home = ShortPath(_home);
            start.EnvironmentVariables["HOME"] = home;
            start.EnvironmentVariables["USERPROFILE"] = home;
            start.EnvironmentVariables["XDG_CONFIG_HOME"] = home;
            start.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"] = "1";
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            start.EnvironmentVariables["LC_ALL"] = "C";
            foreach (var variable in environment)
            {
                var equals = variable.IndexOf('=');
                start.EnvironmentVariables[variable.Substring(0, equals)] = variable.Substring(equals + 1);
            }

            var output = new StringBuilder();
            var error = new StringBuilder();
            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) { output.AppendLine(e.Data); } };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { error.AppendLine(e.Data); } };
                process.Start();
                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(120000))
                {
                    process.Kill();
                    Assert.Fail("git timed out");
                }
                process.WaitForExit();   // until the output has all arrived
                return new GitResult { ExitCode = process.ExitCode, StdOut = output.ToString(), StdErr = error.ToString() };
            }
        }

        public void Dispose()
        {
            foreach (var file in new DirectoryInfo(_home).GetFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;   // git's objects are read-only
            }
            try
            {
                Directory.Delete(_home, true);
            }
            catch (IOException)
            {
                // Windows sometimes holds on to a file for a moment; it is in the temporary folder anyway.
            }
        }
    }
}
