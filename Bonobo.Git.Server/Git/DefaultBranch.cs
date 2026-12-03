using System;
using System.Collections.Generic;
using System.Linq;
using LibGit2Sharp;
using Serilog;

namespace Bonobo.Git.Server.Git
{
    /// <summary>
    /// A repository's default branch (HEAD): what the repository browser and clones open on.  git
    /// points HEAD of a new, empty repository at "master" whether or not such a branch is ever
    /// pushed; as in GitLab and GitHub, a push into a repository whose HEAD names no existing branch
    /// makes a pushed branch the default.
    /// </summary>
    public static class DefaultBranch
    {
        private const string Heads = "refs/heads/";

        // Preferred when several branches come at once (git push --all), and as the fallback.
        private static readonly string[] Preferred = { "main", "master" };

        /// <summary>The branch HEAD names, whether or not it exists ("master" in a new repository).</summary>
        public static string Configured(Repository repository)
        {
            var target = repository.Refs.Head?.TargetIdentifier;
            return target != null && target.StartsWith(Heads, StringComparison.Ordinal) ? target.Substring(Heads.Length) : null;
        }

        /// <summary>True if HEAD names a branch that exists.</summary>
        public static bool Exists(Repository repository)
        {
            var name = Configured(repository);
            return name != null && repository.Branches[name]?.Tip != null;
        }

        /// <summary>The branch to show when HEAD names none that exists: main, then master, then the
        /// first by name; null in a repository without branches.</summary>
        public static string Fallback(Repository repository)
        {
            var names = repository.Branches.Where(b => !b.IsRemote && b.Tip != null).Select(b => b.FriendlyName).ToList();
            return Preferred.FirstOrDefault(names.Contains) ?? names.OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        }

        /// <summary>
        /// After a push: if HEAD names no existing branch, points it at one of the branches just pushed
        /// (main or master if among them, otherwise the first).  Returns the branch chosen, or null if
        /// nothing changed.
        /// </summary>
        public static string AfterPush(string directory, IEnumerable<string> pushedRefs)
        {
            using (var repository = new Repository(directory))
            {
                if (Exists(repository)) return null;
                var pushed = pushedRefs.Where(r => r.StartsWith(Heads, StringComparison.Ordinal))
                    .Select(r => r.Substring(Heads.Length))
                    .Where(n => repository.Branches[n]?.Tip != null)
                    .ToList();
                var choice = Preferred.FirstOrDefault(pushed.Contains) ?? pushed.FirstOrDefault();
                if (choice == null) return null;
                Point(repository, choice);
                return choice;
            }
        }

        /// <summary>Points HEAD at an existing branch; false if there is no such branch.</summary>
        public static bool Set(string directory, string branch)
        {
            using (var repository = new Repository(directory))
            {
                if (string.IsNullOrEmpty(branch)) return false;
                // The lookup also accepts "refs/heads/x" and "HEAD"; only a short branch name will do.
                var found = repository.Branches[branch];
                if (found?.Tip == null || found.IsRemote || found.CanonicalName != Heads + branch) return false;
                if (Configured(repository) != branch) Point(repository, branch);
                return true;
            }
        }

        /// <summary>The branch names and the current default, for the Edit page.</summary>
        public static IList<string> Branches(string directory, out string current)
        {
            using (var repository = new Repository(directory))
            {
                current = Exists(repository) ? Configured(repository) : Fallback(repository);
                return repository.Branches.Where(b => !b.IsRemote && b.Tip != null).Select(b => b.FriendlyName)
                    .OrderBy(n => n, StringComparer.Ordinal).ToList();
            }
        }

        private static void Point(Repository repository, string branch)
        {
            // HEAD stays a symbolic reference; it now names the branch.
            repository.Refs.UpdateTarget("HEAD", Heads + branch);
            Log.Information("Default branch of {Repository} is now {Branch}", repository.Info.Path, branch);
        }
    }
}
