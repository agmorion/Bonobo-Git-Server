using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>The result of reading a CI file: either <see cref="Config"/> or <see cref="Errors"/>.</summary>
    public sealed class CiReadResult
    {
        public CiConfig Config { get; internal set; }
        public List<CiMessage> Errors { get; } = new List<CiMessage>();
        public List<CiMessage> Warnings { get; } = new List<CiMessage>();
        public bool IsValid => Errors.Count == 0 && Config != null;
    }

    /// <summary>A CI file after include, extends, !reference, defaults and parallel have been applied.</summary>
    public sealed class CiConfig
    {
        /// <summary>".bonobo-ci.yml" or ".gitlab-ci.yml" (or whatever the main file was).</summary>
        public string FileName { get; internal set; }
        /// <summary>Every file read, the main file first.</summary>
        public List<string> Files { get; } = new List<string>();
        /// <summary>Stages in order, starting with .pre and ending with .post.</summary>
        public List<string> Stages { get; } = new List<string>();
        public List<CiVariableDefinition> Variables { get; } = new List<CiVariableDefinition>();
        /// <summary>workflow:rules; null if there are none (every pipeline is created).</summary>
        public List<CiRule> WorkflowRules { get; internal set; }
        /// <summary>Visible jobs (hidden jobs are only templates), parallel copies already expanded.</summary>
        public List<CiJobDefinition> Jobs { get; } = new List<CiJobDefinition>();
    }

    public sealed class CiVariableDefinition
    {
        public CiVariableDefinition(string key, string value, bool expand = true)
        {
            Key = key;
            Value = value;
            Expand = expand;
        }

        public string Key { get; }
        public string Value { get; }
        /// <summary>False for expand: false (the runner doesn't expand $references in the value).</summary>
        public bool Expand { get; }

        public override string ToString()
        {
            return Key + "=" + Value;
        }
    }

    public sealed class CiNeed
    {
        public string Job { get; internal set; }
        /// <summary>Download the job's artifacts (needs:artifacts, true by default).</summary>
        public bool Artifacts { get; internal set; } = true;
        /// <summary>Don't fail if the job isn't in the pipeline.</summary>
        public bool Optional { get; internal set; }
    }

    public sealed class CiArtifactsDefinition
    {
        public List<string> Paths { get; } = new List<string>();
        public List<string> Exclude { get; } = new List<string>();
        public string Name { get; internal set; }
        /// <summary>on_success (default), on_failure or always.</summary>
        public string When { get; internal set; } = "on_success";
        /// <summary>Seconds; null means the instance default; <see cref="Never"/> keeps them.</summary>
        public long? ExpireInSeconds { get; internal set; }
        public string ExpireIn { get; internal set; }
        public bool Never { get; internal set; }
        public bool Untracked { get; internal set; }
    }

    public sealed class CiRetryDefinition
    {
        public int Max { get; internal set; }
        /// <summary>Failure reasons to retry on (always, script_failure, ...); empty for always.</summary>
        public List<string> When { get; } = new List<string>();
        public List<int> ExitCodes { get; } = new List<int>();
    }

    public sealed class CiRule
    {
        public string File { get; internal set; }
        public int Line { get; internal set; }
        public CiExpression If { get; internal set; }
        public List<string> Changes { get; internal set; }
        public List<string> Exists { get; internal set; }
        /// <summary>The rule's when, or null to use the job's.</summary>
        public string When { get; internal set; }
        public bool? AllowFailure { get; internal set; }
        public List<CiVariableDefinition> Variables { get; } = new List<CiVariableDefinition>();
        /// <summary>Replaces the job's needs when the rule matches; null to keep them.</summary>
        public List<CiNeed> Needs { get; internal set; }
    }

    /// <summary>only: or except: (the older way of choosing jobs).</summary>
    public sealed class CiRefFilter
    {
        public List<string> Refs { get; internal set; }
        public List<CiExpression> Variables { get; internal set; }
        public List<string> Changes { get; internal set; }
    }

    public sealed class CiJobDefinition
    {
        public string Name { get; internal set; }
        /// <summary>The name in the file; differs from <see cref="Name"/> for parallel copies.</summary>
        public string BaseName { get; internal set; }
        public int? NodeIndex { get; internal set; }
        public int? NodeTotal { get; internal set; }
        public string File { get; internal set; }
        public int Line { get; internal set; }

        public string Stage { get; internal set; }
        public int StageIndex { get; internal set; }
        public List<string> BeforeScript { get; internal set; } = new List<string>();
        public List<string> Script { get; internal set; } = new List<string>();
        public List<string> AfterScript { get; internal set; } = new List<string>();
        /// <summary>The job's own variables (including matrix values and CI_NODE_INDEX/CI_NODE_TOTAL).</summary>
        public List<CiVariableDefinition> Variables { get; private set; } = new List<CiVariableDefinition>();
        /// <summary>Which global variables the job gets: null for all, otherwise these names (inherit:variables).</summary>
        public HashSet<string> InheritedVariables { get; internal set; }
        public List<string> Tags { get; internal set; } = new List<string>();
        /// <summary>The job's when, or null if it didn't say (on_success).</summary>
        public string When { get; internal set; }
        public bool? AllowFailure { get; internal set; }
        public List<int> AllowFailureExitCodes { get; internal set; } = new List<int>();
        public long? TimeoutSeconds { get; internal set; }
        /// <summary>null when the job didn't use needs (it waits for the earlier stages).</summary>
        public List<CiNeed> Needs { get; internal set; }
        /// <summary>null for the artifacts of every job of earlier stages.</summary>
        public List<string> Dependencies { get; internal set; }
        public CiArtifactsDefinition Artifacts { get; internal set; }
        public CiRetryDefinition Retry { get; internal set; }
        public JToken Cache { get; internal set; }
        public JToken Image { get; internal set; }
        public JToken Services { get; internal set; }

        /// <summary>rules:, or null if the job uses only/except (or neither).</summary>
        public List<CiRule> Rules { get; internal set; }
        public CiRefFilter Only { get; internal set; }
        public CiRefFilter Except { get; internal set; }

        public string EffectiveWhen => When ?? "on_success";

        /// <summary>A parallel copy: the same job with another name and extra variables.</summary>
        internal CiJobDefinition Copy(string name, int index, int total, IEnumerable<CiVariableDefinition> extra)
        {
            var copy = (CiJobDefinition)MemberwiseClone();
            copy.Name = name;
            copy.NodeIndex = index;
            copy.NodeTotal = total;
            copy.Variables = Variables.Concat(extra).ToList();
            return copy;
        }
    }

    /// <summary>What the pipeline is for, used by rules, only/except and include:rules.</summary>
    public sealed class CiContext
    {
        /// <summary>Branch or tag name.</summary>
        public string Ref { get; set; } = "master";
        public bool IsTag { get; set; }
        /// <summary>push or web.</summary>
        public string Source { get; set; } = "push";
        /// <summary>The repository's full path (group/subgroup/name), for only: refs written as name@path.</summary>
        public string RepositoryPath { get; set; } = "";
        /// <summary>Predefined variables (CI_COMMIT_BRANCH and so on), overridden by the file's variables.</summary>
        public Dictionary<string, string> Predefined { get; set; } = new Dictionary<string, string>();
        /// <summary>Variables set on the repository and its groups, which override the file's.</summary>
        public Dictionary<string, string> Settings { get; set; } = new Dictionary<string, string>();
        /// <summary>Files changed by the push; null when unknown (a new branch, a tag, a pipeline started on the page), so rules:changes match.</summary>
        public IList<string> ChangedPaths { get; set; }

        /// <summary>The predefined variables Bonobo sets for rules, as GitLab does.</summary>
        public static CiContext For(string repositoryPath, string refName, bool isTag, string source, string sha, string defaultBranch, string commitMessage)
        {
            var context = new CiContext { Ref = refName, IsTag = isTag, Source = source, RepositoryPath = repositoryPath ?? "" };
            var v = context.Predefined;
            v["CI"] = "true";
            v["GITLAB_CI"] = "true";
            v["CI_PIPELINE_SOURCE"] = source;
            v["CI_COMMIT_REF_NAME"] = refName;
            v["CI_COMMIT_REF_SLUG"] = Slug(refName);
            if (isTag) v["CI_COMMIT_TAG"] = refName; else v["CI_COMMIT_BRANCH"] = refName;
            if (sha != null)
            {
                v["CI_COMMIT_SHA"] = sha;
                v["CI_COMMIT_SHORT_SHA"] = sha.Length > 8 ? sha.Substring(0, 8) : sha;
            }
            if (defaultBranch != null) v["CI_DEFAULT_BRANCH"] = defaultBranch;
            if (commitMessage != null)
            {
                v["CI_COMMIT_MESSAGE"] = commitMessage;
                v["CI_COMMIT_TITLE"] = commitMessage.Split('\n')[0].TrimEnd('\r');
            }
            if (!string.IsNullOrEmpty(repositoryPath))
            {
                v["CI_PROJECT_PATH"] = repositoryPath;
                v["CI_PROJECT_NAME"] = repositoryPath.Split('/').Last();
                var slash = repositoryPath.LastIndexOf('/');
                v["CI_PROJECT_NAMESPACE"] = slash > 0 ? repositoryPath.Substring(0, slash) : "";
            }
            return context;
        }

        /// <summary>CI_COMMIT_REF_SLUG: lower case, anything but a-z and 0-9 becomes "-", at most 63 characters, no "-" at either end.</summary>
        public static string Slug(string value)
        {
            var chars = (value ?? "").ToLowerInvariant().Select(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ? c : '-').ToArray();
            var slug = new string(chars);
            if (slug.Length > 63) slug = slug.Substring(0, 63);
            return slug.Trim('-');
        }
    }

    /// <summary>The files of one commit, for reading the CI file and its includes.</summary>
    public interface ICiFileSource
    {
        /// <summary>The file's text, or null if there is no such file.  Paths are relative to the repository root, with "/".</summary>
        string ReadFile(string path);
        /// <summary>Every file path in the commit (for wildcards in include and rules:exists).</summary>
        IEnumerable<string> AllFiles();
    }

    /// <summary>Files held in memory (tests, and a file pasted on the Validate page).</summary>
    public sealed class CiDictionaryFileSource : ICiFileSource
    {
        private readonly Dictionary<string, string> _files = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly ICiFileSource _fallback;

        public CiDictionaryFileSource(IDictionary<string, string> files = null, ICiFileSource fallback = null)
        {
            if (files != null)
            {
                foreach (var f in files) _files[f.Key.TrimStart('/')] = f.Value;
            }
            _fallback = fallback;
        }

        public string ReadFile(string path)
        {
            string text;
            return _files.TryGetValue(path.TrimStart('/'), out text) ? text : _fallback?.ReadFile(path);
        }

        public IEnumerable<string> AllFiles()
        {
            var all = _fallback == null ? Enumerable.Empty<string>() : _fallback.AllFiles();
            return _files.Keys.Union(all).OrderBy(p => p, StringComparer.Ordinal);
        }
    }

    /// <summary>The files of a commit in a git repository.</summary>
    public sealed class CiCommitFileSource : ICiFileSource
    {
        /// <summary>CI files larger than this aren't read.</summary>
        public const int MaximumFileSize = 1024 * 1024;

        private readonly LibGit2Sharp.Commit _commit;
        private List<string> _all;

        public CiCommitFileSource(LibGit2Sharp.Commit commit)
        {
            _commit = commit;
        }

        public string ReadFile(string path)
        {
            var entry = _commit[path.TrimStart('/')];
            var blob = entry?.Target as LibGit2Sharp.Blob;
            if (blob == null) return null;
            if (blob.Size > MaximumFileSize) throw new CiConfigException(new CiMessage(path, 0, "the file is larger than 1 MB"));
            return blob.GetContentText();
        }

        public IEnumerable<string> AllFiles()
        {
            if (_all == null)
            {
                _all = new List<string>();
                Walk(_commit.Tree, "");
            }
            return _all;
        }

        private void Walk(LibGit2Sharp.Tree tree, string prefix)
        {
            foreach (var e in tree)
            {
                if (e.TargetType == LibGit2Sharp.TreeEntryTargetType.Tree)
                {
                    Walk((LibGit2Sharp.Tree)e.Target, prefix + e.Name + "/");
                }
                else if (e.TargetType == LibGit2Sharp.TreeEntryTargetType.Blob)
                {
                    _all.Add(prefix + e.Name);
                }
            }
        }
    }
}
