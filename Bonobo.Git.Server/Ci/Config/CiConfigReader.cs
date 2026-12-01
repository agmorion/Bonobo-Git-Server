using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>
    /// Reads .bonobo-ci.yml / .gitlab-ci.yml (docs/design/runners.md, "The CI file").
    /// The order follows GitLab: YAML (anchors and merge keys) > include > extends > !reference >
    /// defaults > job keywords > parallel > checks of stages, needs and dependencies.  Rules are
    /// not evaluated here (except include:rules); <see cref="CiPlanner"/> does that for one ref.
    /// Nothing in the file is ever executed by Bonobo.
    /// </summary>
    public static class CiConfigReader
    {
        public const string BonoboFile = ".bonobo-ci.yml";
        public const string GitLabFile = ".gitlab-ci.yml";

        public const int MaximumIncludes = 150;
        public const int MaximumIncludeDepth = 100;
        public const int MaximumExtendsDepth = 11;
        public const int MaximumReferenceDepth = 10;
        public const int MaximumParallel = 200;
        public const int MaximumNeeds = 50;

        public static readonly string[] DefaultStages = { "build", "test", "deploy" };

        /// <summary>.bonobo-ci.yml if the commit has it, otherwise .gitlab-ci.yml, otherwise null.</summary>
        public static string FindCiFile(ICiFileSource source)
        {
            if (Exists(source, BonoboFile)) return BonoboFile;
            if (Exists(source, GitLabFile)) return GitLabFile;
            return null;
        }

        private static bool Exists(ICiFileSource source, string path)
        {
            try
            {
                return source.ReadFile(path) != null;
            }
            catch (CiConfigException)
            {
                return true;   // there, but unreadable (too large): Read reports why
            }
        }

        public static CiReadResult Read(ICiFileSource source, string mainFile, CiContext context)
        {
            var result = new CiReadResult();
            try
            {
                result.Config = new Reader(source, context ?? new CiContext(), result).Run(mainFile);
            }
            catch (CiConfigException ex)
            {
                result.Errors.Add(ex.Problem);
            }
            catch (Exception ex)
            {
                // A file must never break a push or a page; report it like any other problem.
                Serilog.Log.Error(ex, "Reading CI file {File} failed", mainFile);
                result.Errors.Add(new CiMessage(mainFile, 0, "Bonobo couldn't read the file (" + ex.GetType().Name + ": " + ex.Message + ")"));
            }
            if (result.Errors.Count > 0)
            {
                result.Config = null;
            }
            return result;
        }

        // Keywords --------------------------------------------------------------------------

        private static readonly HashSet<string> TopLevelKeywords = new HashSet<string>
        {
            "default", "include", "stages", "types", "variables", "workflow",
            "image", "services", "cache", "before_script", "after_script", "spec"
        };

        private static readonly HashSet<string> DefaultKeywords = new HashSet<string>
        {
            "after_script", "artifacts", "before_script", "cache", "hooks", "id_tokens",
            "image", "interruptible", "retry", "services", "tags", "timeout"
        };

        /// <summary>Accepted and ignored with a warning: they are about GitLab features Bonobo doesn't have, and the job runs the same without them.</summary>
        private static readonly Dictionary<string, string> IgnoredJobKeywords = new Dictionary<string, string>
        {
            { "environment", "Bonobo has no environments or deployments" },
            { "release", "Bonobo has no releases" },
            { "resource_group", "jobs aren't limited to one at a time per resource group" },
            { "coverage", "coverage isn't shown" },
            { "interruptible", "pipelines aren't cancelled automatically by newer ones" },
            { "pages", "Bonobo has no Pages sites" },
            { "manual_confirmation", "manual jobs start without a confirmation message" },
            { "hooks", "runner hooks aren't passed on" },
            { "dast_configuration", "Bonobo has no security scanning" },
            { "start_in", "delayed jobs start at once" },
            { "identity", "there are no cloud identities" },
        };

        /// <summary>Refused: ignoring them would run something different from what the file says.</summary>
        private static readonly Dictionary<string, string> UnsupportedJobKeywords = new Dictionary<string, string>
        {
            { "trigger", "child and multi-project pipelines (trigger) aren't supported" },
            { "run", "CI steps (run) aren't supported; use script" },
            { "secrets", "external secrets (secrets) aren't supported; use CI variables" },
            { "id_tokens", "ID tokens (id_tokens) aren't supported" },
            { "inputs", "job inputs aren't supported" },
        };

        private static readonly HashSet<string> JobKeywords = new HashSet<string>
        {
            "script", "before_script", "after_script", "stage", "type", "variables", "tags", "when",
            "allow_failure", "timeout", "extends", "dependencies", "needs", "artifacts", "retry",
            "parallel", "rules", "only", "except", "cache", "image", "services", "inherit"
        };

        private static readonly string[] RetryReasons =
        {
            "always", "unknown_failure", "script_failure", "api_failure", "stuck_or_timeout_failure",
            "runner_system_failure", "runner_unsupported", "stale_schedule", "job_execution_timeout",
            "archived_failure", "unmet_prerequisites", "scheduler_failure", "data_integrity_failure"
        };

        private static readonly Regex VariableName = new Regex("^[A-Za-z0-9_]+$");

        // Reading ---------------------------------------------------------------------------

        private sealed class Reader
        {
            private readonly ICiFileSource _source;
            private readonly CiContext _context;
            private readonly CiReadResult _result;
            private readonly CiConfig _config = new CiConfig();
            private readonly HashSet<string> _included = new HashSet<string>(StringComparer.Ordinal);
            private int _includeCount;

            private Dictionary<string, CiMap> _rawJobs;
            private readonly Dictionary<string, CiMap> _extended = new Dictionary<string, CiMap>();
            private CiMap _root;

            public Reader(ICiFileSource source, CiContext context, CiReadResult result)
            {
                _source = source;
                _context = context;
                _result = result;
            }

            private void Warn(CiNode at, string text)
            {
                _result.Warnings.Add(new CiMessage(at?.File, at?.Line ?? 0, text));
            }

            private static CiConfigException Error(CiNode at, string text)
            {
                return new CiConfigException(at, text);
            }

            public CiConfig Run(string mainFile)
            {
                _config.FileName = mainFile;
                var text = _source.ReadFile(mainFile);
                if (text == null)
                {
                    throw new CiConfigException(new CiMessage(mainFile, 0, "the file doesn't exist"));
                }
                _included.Add(Normalize(mainFile));
                _config.Files.Add(mainFile);
                _root = ExpandIncludes(LoadFile(mainFile, text), 0);

                _rawJobs = new Dictionary<string, CiMap>(StringComparer.Ordinal);
                var jobOrder = new List<string>();
                foreach (var entry in _root.Entries)
                {
                    if (TopLevelKeywords.Contains(entry.Key)) continue;
                    var job = entry.Value as CiMap;
                    if (job == null && entry.Key.StartsWith("."))
                    {
                        continue;   // a hidden value, e.g. an anchored list
                    }
                    if (job == null)
                    {
                        throw Error(_root.KeyNode(entry.Key), "\"" + entry.Key + "\" isn't a keyword, so it is read as a job, but it is " + entry.Value.KindName + " instead of a mapping");
                    }
                    if (entry.Key.Length > 255)
                    {
                        throw Error(_root.KeyNode(entry.Key), "job names can be at most 255 characters long");
                    }
                    _rawJobs[entry.Key] = job;
                    jobOrder.Add(entry.Key);
                }
                if (_root.Has("spec"))
                {
                    throw Error(_root.KeyNode("spec"), "spec (inputs) isn't supported");
                }

                ReadStages();
                ReadVariables(_root["variables"], _config.Variables, true);
                ReadWorkflow();
                var defaults = ReadDefaults();

                var visible = jobOrder.Where(n => !n.StartsWith(".")).ToList();
                if (visible.Count == 0)
                {
                    throw Error(_root, "the file has no jobs (names starting with \".\" are hidden templates, not jobs)");
                }
                foreach (var name in visible)
                {
                    try
                    {
                        var job = ResolveReferences(Extend(name, new List<string>()), 0);
                        _config.Jobs.AddRange(ReadJob(name, job, defaults, _root.KeyNode(name)));
                    }
                    catch (CiConfigException ex)
                    {
                        _result.Errors.Add(ex.Problem);
                    }
                }
                if (_result.Errors.Count == 0)
                {
                    CheckNeedsAndDependencies();
                }
                return _config;
            }

            // ---- files and include ----

            private static string Normalize(string path)
            {
                return path.Replace('\\', '/').TrimStart('/');
            }

            private CiMap LoadFile(string file, string text)
            {
                var documents = CiYaml.Load(text, file, _result.Warnings);
                if (documents.Count == 0 || (documents[0] as CiScalar)?.IsNull == true)
                {
                    throw new CiConfigException(new CiMessage(file, 0, "the file is empty"));
                }
                var first = documents[0] as CiMap;
                if (documents.Count > 1)
                {
                    if (first != null && first.Has("spec"))
                    {
                        throw Error(first, "spec (inputs) isn't supported");
                    }
                    throw Error(documents[1], "the file has more than one YAML document (\"---\")");
                }
                if (first == null)
                {
                    throw Error(documents[0], "the file must be a mapping of keywords and jobs, not " + documents[0].KindName);
                }
                return first;
            }

            private CiMap ExpandIncludes(CiMap map, int depth)
            {
                var include = map["include"];
                if (include == null)
                {
                    return map;
                }
                var entries = include is CiSeq ? ((CiSeq)include).Items : new[] { include };
                CiMap merged = null;
                foreach (var entry in entries)
                {
                    foreach (var path in IncludePaths(entry))
                    {
                        if (!_included.Add(path))
                        {
                            continue;   // already part of the configuration
                        }
                        if (++_includeCount > MaximumIncludes)
                        {
                            throw Error(entry, "more than " + MaximumIncludes + " files are included");
                        }
                        if (depth + 1 > MaximumIncludeDepth)
                        {
                            throw Error(entry, "includes are nested more than " + MaximumIncludeDepth + " levels deep");
                        }
                        var text = _source.ReadFile(path);
                        if (text == null)
                        {
                            throw Error(entry, "the included file " + path + " doesn't exist");
                        }
                        _config.Files.Add(path);
                        var included = ExpandIncludes(LoadFile(path, text), depth + 1);
                        merged = merged == null ? included : CiMap.DeepMerge(merged, included);
                    }
                }
                var rest = map.Without("include");
                return merged == null ? rest : CiMap.DeepMerge(merged, rest);
            }

            private IEnumerable<string> IncludePaths(CiNode entry)
            {
                string local;
                var scalar = entry as CiScalar;
                if (scalar != null)
                {
                    local = scalar.Text;
                    if (local == null) throw Error(entry, "include needs a file name");
                    if (Regex.IsMatch(local, "^[a-zA-Z][a-zA-Z0-9+.-]*://"))
                    {
                        throw Error(entry, "include of a URL (" + local + ") isn't supported: only files from the same repository (include: local)");
                    }
                }
                else
                {
                    var map = entry as CiMap;
                    if (map == null) throw Error(entry, "include entries must be a file name or a mapping such as { local: ci/build.yml }");
                    foreach (var key in map.Keys)
                    {
                        switch (key)
                        {
                            case "local":
                            case "rules":
                                break;
                            case "remote":
                                throw Error(map.KeyNode(key), "include: remote (a URL) isn't supported: only files from the same repository (include: local)");
                            case "template":
                                throw Error(map.KeyNode(key), "include: template isn't supported: GitLab's templates aren't part of Bonobo");
                            case "component":
                                throw Error(map.KeyNode(key), "include: component isn't supported");
                            case "project":
                            case "file":
                            case "ref":
                                throw Error(map.KeyNode(key), "include: project/file (files from another repository) isn't supported: only files from the same repository (include: local)");
                            case "inputs":
                                throw Error(map.KeyNode(key), "include: inputs isn't supported");
                            case "artifact":
                            case "job":
                                throw Error(map.KeyNode(key), "include: artifact (child pipelines) isn't supported");
                            default:
                                throw Error(map.KeyNode(key), "unknown include keyword " + key);
                        }
                    }
                    if (map["local"] == null) throw Error(map, "include needs local: with a file name");
                    local = Text(map["local"], "include: local");
                    if (map["rules"] != null && !IncludeRulesMatch(map["rules"]))
                    {
                        return Enumerable.Empty<string>();
                    }
                }
                var path = Normalize(local);
                if (path.Split('/').Any(s => s == ".." || s == "."))
                {
                    throw Error(entry, "include paths are relative to the repository root and can't contain . or ..");
                }
                if (!path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                {
                    throw Error(entry, "included files must end in .yml or .yaml: " + local);
                }
                if (!CiGlob.HasWildcards(path))
                {
                    return new[] { path };
                }
                var matches = CiGlob.Filter(path, _source.AllFiles()).OrderBy(p => p, StringComparer.Ordinal).ToList();
                if (matches.Count == 0)
                {
                    throw Error(entry, "no files match " + local);
                }
                return matches;
            }

            private bool IncludeRulesMatch(CiNode node)
            {
                var rules = ReadRules(node, RuleKind.Include);
                var variables = new Dictionary<string, string>(_context.Predefined);
                foreach (var s in _context.Settings) variables[s.Key] = s.Value;
                foreach (var rule in rules)
                {
                    if (CiPlanner.RuleMatches(rule, variables, _context, _source))
                    {
                        return rule.When != "never";
                    }
                }
                return false;
            }

            // ---- extends and !reference ----

            private CiMap Extend(string name, List<string> chain)
            {
                CiMap done;
                if (_extended.TryGetValue(name, out done)) return done;
                var job = _rawJobs[name];
                var extendsNode = job["extends"];
                if (extendsNode == null)
                {
                    _extended[name] = job;
                    return job;
                }
                if (chain.Contains(name))
                {
                    throw Error(extendsNode, "extends goes round in a circle: " + string.Join(" > ", chain) + " > " + name);
                }
                if (chain.Count >= MaximumExtendsDepth)
                {
                    throw Error(extendsNode, "extends is nested more than " + MaximumExtendsDepth + " levels deep");
                }
                var parents = StringList(extendsNode, "extends", allowSingle: true);
                chain.Add(name);
                CiMap merged = null;
                foreach (var parent in parents)
                {
                    if (!_rawJobs.ContainsKey(parent))
                    {
                        throw Error(extendsNode, "job " + name + ": extends refers to " + parent + ", which isn't defined");
                    }
                    var p = Extend(parent, chain);
                    merged = merged == null ? p : CiMap.DeepMerge(merged, p);
                }
                chain.RemoveAt(chain.Count - 1);
                var own = job.Without("extends");
                var result = merged == null ? own : CiMap.DeepMerge(merged, own);
                _extended[name] = result;
                return result;
            }

            private CiNode Lookup(CiSeq reference)
            {
                var keys = reference.Items.Select(i => (i as CiScalar)?.Text).ToList();
                if (keys.Count == 0 || keys.Any(k => k == null))
                {
                    throw Error(reference, "!reference needs a list of names, for example !reference [.setup, script]");
                }
                CiNode current;
                if (_rawJobs.ContainsKey(keys[0]))
                {
                    current = Extend(keys[0], new List<string>());
                }
                else
                {
                    current = _root[keys[0]];
                }
                foreach (var key in keys.Skip(1))
                {
                    current = (current as CiMap)?[key];
                    if (current == null) break;
                }
                if (current == null)
                {
                    throw Error(reference, "!reference [" + string.Join(", ", keys) + "] refers to something that isn't defined");
                }
                return current;
            }

            private CiNode ResolveReferences(CiNode node, int depth)
            {
                var seq = node as CiSeq;
                if (seq != null && seq.Tag == "!reference")
                {
                    if (depth >= MaximumReferenceDepth)
                    {
                        throw Error(seq, "!reference is nested more than " + MaximumReferenceDepth + " levels deep");
                    }
                    return ResolveReferences(Lookup(seq), depth + 1);
                }
                if (seq != null)
                {
                    var items = seq.Items.Select(i => ResolveReferences(i, depth)).ToList();
                    if (items.SequenceEqual(seq.Items)) return seq;
                    var copy = new CiSeq().Place<CiSeq>(seq);
                    foreach (var i in items) copy.Add(i);
                    return copy;
                }
                var map = node as CiMap;
                if (map != null)
                {
                    CiMap copy = null;
                    foreach (var e in map.Entries.ToList())
                    {
                        var resolved = ResolveReferences(e.Value, depth);
                        if (!ReferenceEquals(resolved, e.Value))
                        {
                            copy = copy ?? map.Copy();
                            copy.Set(e.Key, resolved);
                        }
                    }
                    return copy ?? map;
                }
                return node;
            }

            private CiNode Top(string key)
            {
                var node = _root[key];
                return node == null ? null : ResolveReferences(node, 0);
            }

            // ---- top level ----

            private void ReadStages()
            {
                var node = Top("stages") ?? Top("types");
                if (_root.Has("types") && !_root.Has("stages"))
                {
                    Warn(_root.KeyNode("types"), "types is the old name of stages");
                }
                var stages = node == null ? DefaultStages.ToList() : FlatStrings(node, "stages");
                _config.Stages.Add(".pre");
                foreach (var s in stages)
                {
                    if (s == ".pre" || s == ".post") continue;
                    if (_config.Stages.Contains(s))
                    {
                        Warn(node, "stage " + s + " is listed twice");
                        continue;
                    }
                    _config.Stages.Add(s);
                }
                _config.Stages.Add(".post");
            }

            private void ReadWorkflow()
            {
                var node = Top("workflow");
                if (node == null) return;
                var map = node as CiMap;
                if (map == null) throw Error(node, "workflow must be a mapping (workflow: rules: ...)");
                foreach (var key in map.Keys)
                {
                    switch (key)
                    {
                        case "rules":
                            _config.WorkflowRules = ReadRules(map[key], RuleKind.Workflow);
                            break;
                        case "name":
                            Warn(map.KeyNode(key), "workflow: name is ignored: pipelines aren't named");
                            break;
                        case "auto_cancel":
                            Warn(map.KeyNode(key), "workflow: auto_cancel is ignored: pipelines aren't cancelled automatically");
                            break;
                        default:
                            throw Error(map.KeyNode(key), "unknown workflow keyword " + key);
                    }
                }
            }

            private CiMap ReadDefaults()
            {
                var defaults = new CiMap();
                // The old top-level forms, then default: on top.
                foreach (var key in new[] { "image", "services", "cache", "before_script", "after_script" })
                {
                    var value = Top(key);
                    if (value != null) defaults.Set(key, value);
                }
                var node = Top("default");
                if (node == null) return defaults;
                var map = node as CiMap;
                if (map == null) throw Error(node, "default must be a mapping");
                foreach (var e in map.Entries)
                {
                    if (!DefaultKeywords.Contains(e.Key))
                    {
                        throw Error(map.KeyNode(e.Key), "default can't contain " + e.Key + " (allowed: " + string.Join(", ", DefaultKeywords.OrderBy(k => k)) + ")");
                    }
                    if (e.Key == "id_tokens") throw Error(map.KeyNode(e.Key), UnsupportedJobKeywords["id_tokens"]);
                    defaults.Set(e.Key, e.Value);
                }
                return defaults;
            }

            // ---- jobs ----

            private IEnumerable<CiJobDefinition> ReadJob(string name, CiNode node, CiMap defaults, CiNode nameNode)
            {
                var map = (CiMap)node;
                // Messages about the whole job point at its name (an extended or included job keeps the line of its own name).
                var job = new CiJobDefinition { Name = name, BaseName = name, File = nameNode.File, Line = nameNode.Line };

                // inherit decides which defaults apply
                var inheritDefault = (HashSet<string>)null;   // null = all
                var useDefaults = true;
                var inherit = map["inherit"];
                if (inherit != null)
                {
                    var im = inherit as CiMap;
                    if (im == null) throw Error(inherit, "job " + name + ": inherit must be a mapping (default:, variables:)");
                    foreach (var e in im.Entries)
                    {
                        bool? all;
                        HashSet<string> some;
                        InheritValue(e.Value, "inherit: " + e.Key, out all, out some);
                        if (e.Key == "default")
                        {
                            useDefaults = all ?? true;
                            inheritDefault = some;
                        }
                        else if (e.Key == "variables")
                        {
                            job.InheritedVariables = all == false ? new HashSet<string>() : some;
                        }
                        else
                        {
                            throw Error(im.KeyNode(e.Key), "job " + name + ": inherit can contain default and variables, not " + e.Key);
                        }
                    }
                }
                if (useDefaults)
                {
                    var withDefaults = map.Copy();
                    foreach (var d in defaults.Entries)
                    {
                        if ((inheritDefault == null || inheritDefault.Contains(d.Key)) && !map.Has(d.Key))
                        {
                            withDefaults.Set(d.Key, d.Value);
                        }
                    }
                    map = withDefaults;
                }

                if (map.Has("rules") && (map.Has("only") || map.Has("except")))
                {
                    throw Error(map.KeyNode("rules"), "job " + name + ": rules can't be used together with only or except");
                }

                CiNode parallel = null;
                CiNode parallelKey = null;
                foreach (var e in map.Entries)
                {
                    var key = e.Key;
                    var value = e.Value;
                    var at = map.KeyNode(key);
                    string reason;
                    if (UnsupportedJobKeywords.TryGetValue(key, out reason))
                    {
                        throw Error(at, "job " + name + ": " + reason);
                    }
                    if (IgnoredJobKeywords.TryGetValue(key, out reason))
                    {
                        Warn(at, "job " + name + ": " + key + " is ignored: " + reason);
                        continue;
                    }
                    if (!JobKeywords.Contains(key))
                    {
                        throw Error(at, "job " + name + ": unknown keyword " + key);
                    }
                    var what = "job " + name + ": " + key;
                    switch (key)
                    {
                        case "script": job.Script = Script(value, what); break;
                        case "before_script": job.BeforeScript = Script(value, what); break;
                        case "after_script": job.AfterScript = Script(value, what); break;
                        case "stage":
                        case "type":
                            if (key == "type") Warn(at, what + " is the old name of stage");
                            job.Stage = Text(value, what);
                            break;
                        case "variables": ReadVariables(value, job.Variables, false); break;
                        case "tags": job.Tags = FlatStrings(value, what); break;
                        case "when":
                            job.When = When(value, what, new[] { "on_success", "on_failure", "always", "manual", "delayed" });
                            if (job.When == "delayed")
                            {
                                Warn(value, what + ": delayed jobs start at once");
                                job.When = "on_success";
                            }
                            break;
                        case "allow_failure": ReadAllowFailure(value, job, what); break;
                        case "timeout": job.TimeoutSeconds = Duration(value, what); break;
                        case "dependencies": job.Dependencies = FlatStrings(value, what); break;
                        case "needs": job.Needs = Needs(value, what); break;
                        case "artifacts": job.Artifacts = Artifacts(value, what); break;
                        case "retry": job.Retry = Retry(value, what); break;
                        case "parallel": parallel = value; parallelKey = at; break;
                        case "rules": job.Rules = ReadRules(value, RuleKind.Job); break;
                        case "only": job.Only = RefFilter(value, what); break;
                        case "except": job.Except = RefFilter(value, what); break;
                        case "cache": job.Cache = Cache(value, what); break;
                        case "image": job.Image = Image(value, what); break;
                        case "services": job.Services = Services(value, what); break;
                        case "inherit": break;
                    }
                }

                if (job.Script.Count == 0)
                {
                    throw Error(nameNode, "job " + name + " has no script");
                }
                job.Stage = job.Stage ?? "test";
                job.StageIndex = _config.Stages.IndexOf(job.Stage);
                if (job.StageIndex < 0)
                {
                    throw Error(map["stage"] ?? nameNode, "job " + name + ": stage " + job.Stage + " isn't in stages (" + string.Join(", ", _config.Stages) + ")");
                }
                return parallel == null ? new[] { job } : Parallel(job, parallel, parallelKey);
            }

            private void InheritValue(CiNode node, string what, out bool? all, out HashSet<string> some)
            {
                all = null;
                some = null;
                var scalar = node as CiScalar;
                if (scalar != null && scalar.Boolean.HasValue)
                {
                    all = scalar.Boolean.Value;
                    return;
                }
                some = new HashSet<string>(FlatStrings(node, what));
            }

            private IEnumerable<CiJobDefinition> Parallel(CiJobDefinition job, CiNode node, CiNode key)
            {
                var scalar = node as CiScalar;
                if (scalar != null)
                {
                    var n = scalar.Integer;
                    if (!n.HasValue || n < 1 || n > MaximumParallel)
                    {
                        throw Error(key, "job " + job.Name + ": parallel must be a number from 1 to " + MaximumParallel + ", or matrix:");
                    }
                    return Enumerable.Range(1, (int)n.Value).Select(i => Copy(job, job.Name + " " + i + "/" + n, i, (int)n.Value, null)).ToList();
                }
                var map = node as CiMap;
                if (map == null || map["matrix"] == null || map.Count != 1)
                {
                    throw Error(node, "job " + job.Name + ": parallel must be a number or matrix: (a list of variable combinations)");
                }
                var matrix = map["matrix"] as CiSeq;
                if (matrix == null || matrix.Items.Count == 0)
                {
                    throw Error(map["matrix"], "job " + job.Name + ": parallel: matrix must be a list of mappings");
                }
                var combinations = new List<List<CiVariableDefinition>>();
                foreach (var item in matrix.Items)
                {
                    var entry = item as CiMap;
                    if (entry == null || entry.Count == 0)
                    {
                        throw Error(item, "job " + job.Name + ": each parallel: matrix entry must be a mapping of variable names to values");
                    }
                    var partial = new List<List<CiVariableDefinition>> { new List<CiVariableDefinition>() };
                    foreach (var e in entry.Entries)
                    {
                        if (!VariableName.IsMatch(e.Key))
                        {
                            throw Error(entry.KeyNode(e.Key), "job " + job.Name + ": invalid variable name " + e.Key);
                        }
                        var values = e.Value is CiSeq ? FlatStrings(e.Value, "parallel: matrix " + e.Key) : new List<string> { Text(e.Value, "parallel: matrix " + e.Key) };
                        partial = partial.SelectMany(p => values.Select(v => p.Concat(new[] { new CiVariableDefinition(e.Key, v) }).ToList())).ToList();
                        if (partial.Count > MaximumParallel) break;
                    }
                    combinations.AddRange(partial);
                    if (combinations.Count > MaximumParallel)
                    {
                        throw Error(key, "job " + job.Name + ": parallel: matrix makes more than " + MaximumParallel + " jobs");
                    }
                }
                var total = combinations.Count;
                return combinations.Select((c, i) => Copy(job, job.Name + ": [" + string.Join(", ", c.Select(v => v.Value)) + "]", i + 1, total, c)).ToList();
            }

            private static CiJobDefinition Copy(CiJobDefinition job, string name, int index, int total, List<CiVariableDefinition> matrix)
            {
                var extra = (matrix ?? new List<CiVariableDefinition>()).Concat(new[]
                {
                    new CiVariableDefinition("CI_NODE_INDEX", index.ToString()),
                    new CiVariableDefinition("CI_NODE_TOTAL", total.ToString())
                });
                return job.Copy(name, index, total, extra);
            }

            private void CheckNeedsAndDependencies()
            {
                var byName = _config.Jobs.ToDictionary(j => j.Name, StringComparer.Ordinal);
                var byBase = _config.Jobs.ToLookup(j => j.BaseName, StringComparer.Ordinal);
                Func<string, List<CiJobDefinition>> find = n =>
                {
                    CiJobDefinition exact;
                    if (byName.TryGetValue(n, out exact)) return new List<CiJobDefinition> { exact };
                    return byBase[n].ToList();
                };
                foreach (var job in _config.Jobs)
                {
                    var at = new CiMessage(job.File, job.Line, "");
                    var needs = (job.Needs ?? new List<CiNeed>()).Concat((job.Rules ?? new List<CiRule>()).Where(r => r.Needs != null).SelectMany(r => r.Needs));
                    foreach (var need in needs)
                    {
                        var targets = find(need.Job);
                        if (targets.Count == 0 && !need.Optional)
                        {
                            _result.Errors.Add(new CiMessage(at.File, at.Line, "job " + job.Name + " needs " + need.Job + ", which isn't defined"));
                        }
                        if (targets.Any(t => t.BaseName == job.BaseName))
                        {
                            _result.Errors.Add(new CiMessage(at.File, at.Line, "job " + job.Name + " can't need itself"));
                        }
                    }
                    foreach (var dependency in job.Dependencies ?? new List<string>())
                    {
                        var targets = find(dependency);
                        if (targets.Count == 0 || targets.Any(t => t.StageIndex >= job.StageIndex) && job.Needs == null)
                        {
                            _result.Errors.Add(new CiMessage(at.File, at.Line, "job " + job.Name + ": dependencies: " + dependency + " isn't a job of an earlier stage"));
                        }
                        else if (job.Needs != null && !job.Needs.Any(n => find(n.Job).Any(t => targets.Contains(t))))
                        {
                            _result.Errors.Add(new CiMessage(at.File, at.Line, "job " + job.Name + ": dependencies: " + dependency + " must also be in needs"));
                        }
                    }
                }
                // needs must not go round in a circle
                var state = new Dictionary<string, int>();
                Action<CiJobDefinition, List<string>> visit = null;
                visit = (job, path) =>
                {
                    int s;
                    state.TryGetValue(job.Name, out s);
                    if (s == 2) return;
                    if (s == 1)
                    {
                        throw new CiConfigException(new CiMessage(job.File, job.Line, "needs go round in a circle: " + string.Join(" > ", path.Concat(new[] { job.Name }))));
                    }
                    state[job.Name] = 1;
                    path.Add(job.Name);
                    foreach (var need in job.Needs ?? new List<CiNeed>())
                    {
                        foreach (var target in find(need.Job)) visit(target, path);
                    }
                    path.RemoveAt(path.Count - 1);
                    state[job.Name] = 2;
                };
                foreach (var job in _config.Jobs) visit(job, new List<string>());
            }

            // ---- values ----

            private static string Text(CiNode node, string what)
            {
                var scalar = node as CiScalar;
                if (scalar == null || scalar.Text == null)
                {
                    throw new CiConfigException(node, what + " must be a value, not " + (node?.KindName ?? "nothing"));
                }
                return scalar.Text;
            }

            private static List<string> StringList(CiNode node, string what, bool allowSingle)
            {
                if (allowSingle && node is CiScalar) return new List<string> { Text(node, what) };
                return FlatStrings(node, what);
            }

            /// <summary>A list of values; lists inside the list (from aliases or !reference) are flattened, up to 10 levels as in GitLab.</summary>
            private static List<string> FlatStrings(CiNode node, string what, int depth = 0)
            {
                var seq = node as CiSeq;
                if (seq == null)
                {
                    throw new CiConfigException(node, what + " must be a list");
                }
                var list = new List<string>();
                foreach (var item in seq.Items)
                {
                    if (item is CiSeq)
                    {
                        if (depth >= 10) throw new CiConfigException(item, what + ": lists are nested more than 10 levels deep");
                        list.AddRange(FlatStrings(item, what, depth + 1));
                    }
                    else
                    {
                        list.Add(Text(item, what));
                    }
                }
                return list;
            }

            private static List<string> Script(CiNode node, string what)
            {
                if (node is CiScalar) return new List<string> { Text(node, what) };
                var seq = node as CiSeq;
                if (seq == null) throw new CiConfigException(node, what + " must be a command or a list of commands");
                foreach (var item in Flatten(seq, 0))
                {
                    if (item is CiMap)
                    {
                        throw new CiConfigException(item, what + ": this line was read as a mapping; put a command that contains \": \" in quotes");
                    }
                }
                return FlatStrings(node, what);
            }

            private static IEnumerable<CiNode> Flatten(CiSeq seq, int depth)
            {
                foreach (var item in seq.Items)
                {
                    var inner = item as CiSeq;
                    if (inner != null && depth < 10)
                    {
                        foreach (var i in Flatten(inner, depth + 1)) yield return i;
                    }
                    else
                    {
                        yield return item;
                    }
                }
            }

            private static string When(CiNode node, string what, string[] allowed)
            {
                var value = Text(node, what);
                if (!allowed.Contains(value))
                {
                    throw new CiConfigException(node, what + " must be one of " + string.Join(", ", allowed) + ", not " + value);
                }
                return value;
            }

            private static bool Bool(CiNode node, string what)
            {
                var b = (node as CiScalar)?.Boolean;
                if (!b.HasValue) throw new CiConfigException(node, what + " must be true or false");
                return b.Value;
            }

            private static long Duration(CiNode node, string what)
            {
                var text = Text(node, what);
                var seconds = CiDuration.ParseSeconds(text);
                if (!seconds.HasValue || seconds.Value <= 0)
                {
                    throw new CiConfigException(node, what + ": \"" + text + "\" isn't a duration (for example 30 minutes, 1h 30m, 3600)");
                }
                return seconds.Value;
            }

            private static List<int> Integers(CiNode node, string what)
            {
                var items = node is CiSeq ? Flatten((CiSeq)node, 0).ToList() : new List<CiNode> { node };
                return items.Select(i =>
                {
                    var n = (i as CiScalar)?.Integer;
                    if (!n.HasValue || n < int.MinValue || n > int.MaxValue) throw new CiConfigException(i, what + " must be whole numbers");
                    return (int)n.Value;
                }).ToList();
            }

            private void ReadVariables(CiNode node, List<CiVariableDefinition> into, bool global)
            {
                if (node == null) return;
                node = ResolveReferences(node, 0);
                var map = node as CiMap;
                if (map == null) throw Error(node, "variables must be a mapping of names to values");
                foreach (var e in map.Entries)
                {
                    if (!VariableName.IsMatch(e.Key))
                    {
                        throw Error(map.KeyNode(e.Key), "invalid variable name \"" + e.Key + "\" (letters, digits and _ only)");
                    }
                    var expand = true;
                    string value;
                    var vm = e.Value as CiMap;
                    if (vm != null)
                    {
                        value = "";
                        foreach (var k in vm.Keys)
                        {
                            switch (k)
                            {
                                case "value": value = vm[k] is CiScalar && ((CiScalar)vm[k]).IsNull ? "" : Text(vm[k], "variable " + e.Key + ": value"); break;
                                case "expand": expand = Bool(vm[k], "variable " + e.Key + ": expand"); break;
                                case "description":
                                case "options":
                                    if (!global) throw Error(vm.KeyNode(k), "variable " + e.Key + ": " + k + " is only allowed for variables at the top of the file");
                                    break;
                                default:
                                    throw Error(vm.KeyNode(k), "variable " + e.Key + ": unknown keyword " + k + " (value, expand" + (global ? ", description, options" : "") + ")");
                            }
                        }
                    }
                    else
                    {
                        var scalar = e.Value as CiScalar;
                        if (scalar == null) throw Error(e.Value, "variable " + e.Key + " must be a value, not " + e.Value.KindName);
                        value = scalar.Text ?? "";
                    }
                    into.RemoveAll(v => v.Key == e.Key);
                    into.Add(new CiVariableDefinition(e.Key, value, expand));
                }
            }

            private static void ReadAllowFailure(CiNode node, CiJobDefinition job, string what)
            {
                var map = node as CiMap;
                if (map == null)
                {
                    job.AllowFailure = Bool(node, what);
                    return;
                }
                if (map["exit_codes"] == null || map.Count != 1)
                {
                    throw new CiConfigException(node, what + " must be true, false or exit_codes:");
                }
                job.AllowFailure = false;
                job.AllowFailureExitCodes = Integers(map["exit_codes"], what + ": exit_codes");
            }

            private static List<CiNeed> Needs(CiNode node, string what)
            {
                var seq = node as CiSeq;
                if (seq == null) throw new CiConfigException(node, what + " must be a list of job names");
                var needs = new List<CiNeed>();
                foreach (var item in Flatten(seq, 0))
                {
                    var map = item as CiMap;
                    if (map == null)
                    {
                        needs.Add(new CiNeed { Job = Text(item, what) });
                        continue;
                    }
                    var need = new CiNeed();
                    foreach (var key in map.Keys)
                    {
                        switch (key)
                        {
                            case "job": need.Job = Text(map[key], what + ": job"); break;
                            case "artifacts": need.Artifacts = Bool(map[key], what + ": artifacts"); break;
                            case "optional": need.Optional = Bool(map[key], what + ": optional"); break;
                            case "pipeline":
                            case "project":
                            case "ref":
                                throw new CiConfigException(map.KeyNode(key), what + ": " + key + " (jobs of other pipelines or repositories) isn't supported");
                            case "parallel":
                                throw new CiConfigException(map.KeyNode(key), what + ": parallel (needing some parallel copies) isn't supported; name the job to need all its copies");
                            default:
                                throw new CiConfigException(map.KeyNode(key), what + ": unknown keyword " + key);
                        }
                    }
                    if (need.Job == null) throw new CiConfigException(map, what + ": job: is missing");
                    needs.Add(need);
                }
                if (needs.Count > MaximumNeeds) throw new CiConfigException(node, what + ": a job can need at most " + MaximumNeeds + " jobs");
                return needs;
            }

            private void Warning(CiNode at, string text)
            {
                Warn(at, text);
            }

            private CiArtifactsDefinition Artifacts(CiNode node, string what)
            {
                var map = node as CiMap;
                if (map == null) throw Error(node, what + " must be a mapping (paths:, when:, expire_in:, ...)");
                var a = new CiArtifactsDefinition();
                foreach (var key in map.Keys)
                {
                    var value = map[key];
                    switch (key)
                    {
                        case "paths": a.Paths.AddRange(FlatStrings(value, what + ": paths")); break;
                        case "exclude": a.Exclude.AddRange(FlatStrings(value, what + ": exclude")); break;
                        case "name": a.Name = Text(value, what + ": name"); break;
                        case "when": a.When = When(value, what + ": when", new[] { "on_success", "on_failure", "always" }); break;
                        case "untracked": a.Untracked = Bool(value, what + ": untracked"); break;
                        case "expire_in":
                            var text = Text(value, what + ": expire_in");
                            a.ExpireIn = text;
                            if (text.Trim().Equals("never", StringComparison.OrdinalIgnoreCase))
                            {
                                a.Never = true;
                            }
                            else
                            {
                                a.ExpireInSeconds = Duration(value, what + ": expire_in");
                            }
                            break;
                        case "reports":
                        case "expose_as":
                        case "public":
                        case "access":
                            Warning(map.KeyNode(key), what + ": " + key + " is ignored");
                            break;
                        default:
                            throw Error(map.KeyNode(key), what + ": unknown keyword " + key);
                    }
                }
                return a;
            }

            private static CiRetryDefinition Retry(CiNode node, string what)
            {
                var r = new CiRetryDefinition();
                var map = node as CiMap;
                if (map == null)
                {
                    r.Max = RetryMax(node, what);
                    return r;
                }
                foreach (var key in map.Keys)
                {
                    switch (key)
                    {
                        case "max": r.Max = RetryMax(map[key], what + ": max"); break;
                        case "when":
                            var reasons = map[key] is CiScalar ? new List<string> { Text(map[key], what + ": when") } : FlatStrings(map[key], what + ": when");
                            foreach (var reason in reasons)
                            {
                                if (!RetryReasons.Contains(reason)) throw new CiConfigException(map[key], what + ": when: unknown failure reason " + reason);
                            }
                            r.When.AddRange(reasons);
                            break;
                        case "exit_codes": r.ExitCodes.AddRange(Integers(map[key], what + ": exit_codes")); break;
                        default: throw new CiConfigException(map.KeyNode(key), what + ": unknown keyword " + key);
                    }
                }
                return r;
            }

            private static int RetryMax(CiNode node, string what)
            {
                var n = (node as CiScalar)?.Integer;
                if (!n.HasValue || n < 0 || n > 2) throw new CiConfigException(node, what + " must be 0, 1 or 2");
                return (int)n.Value;
            }

            private CiRefFilter RefFilter(CiNode node, string what)
            {
                var filter = new CiRefFilter();
                var map = node as CiMap;
                if (map == null)
                {
                    filter.Refs = StringList(node, what, allowSingle: true);
                    return filter;
                }
                foreach (var key in map.Keys)
                {
                    var value = map[key];
                    switch (key)
                    {
                        case "refs": filter.Refs = StringList(value, what + ": refs", allowSingle: true); break;
                        case "changes": filter.Changes = StringList(value, what + ": changes", allowSingle: true); break;
                        case "variables":
                            filter.Variables = StringList(value, what + ": variables", allowSingle: true).Select(t => ParseExpression(t, value, what + ": variables")).ToList();
                            break;
                        case "kubernetes":
                            throw Error(map.KeyNode(key), what + ": kubernetes isn't supported");
                        default:
                            throw Error(map.KeyNode(key), what + ": unknown keyword " + key + " (refs, variables, changes)");
                    }
                }
                return filter;
            }

            private static CiExpression ParseExpression(string text, CiNode at, string what)
            {
                try
                {
                    return CiExpression.Parse(text);
                }
                catch (FormatException ex)
                {
                    throw new CiConfigException(at, what + ": " + ex.Message);
                }
            }

            private enum RuleKind { Job, Workflow, Include }

            private List<CiRule> ReadRules(CiNode node, RuleKind kind)
            {
                node = ResolveReferences(node, 0);
                var seq = node as CiSeq;
                var what = kind == RuleKind.Workflow ? "workflow: rules" : kind == RuleKind.Include ? "include: rules" : "rules";
                if (seq == null) throw Error(node, what + " must be a list");
                var rules = new List<CiRule>();
                foreach (var item in Flatten(seq, 0))
                {
                    var map = item as CiMap;
                    if (map == null) throw Error(item, what + ": each rule must be a mapping (if:, changes:, exists:, when:)");
                    var rule = new CiRule { File = map.File, Line = map.Line };
                    foreach (var key in map.Keys)
                    {
                        var value = map[key];
                        var at = map.KeyNode(key);
                        switch (key)
                        {
                            case "if":
                                rule.If = ParseExpression(Text(value, what + ": if"), value, what + ": if");
                                break;
                            case "changes":
                                rule.Changes = Paths(value, what + ": changes", "compare_to");
                                break;
                            case "exists":
                                rule.Exists = Paths(value, what + ": exists", "project");
                                break;
                            case "when":
                                var allowed = kind == RuleKind.Job
                                    ? new[] { "on_success", "on_failure", "always", "manual", "delayed", "never" }
                                    : new[] { "always", "never" };
                                rule.When = When(value, what + ": when", allowed);
                                if (rule.When == "delayed")
                                {
                                    Warn(value, what + ": delayed jobs start at once");
                                    rule.When = "on_success";
                                }
                                break;
                            case "allow_failure":
                                if (kind != RuleKind.Job) goto default;
                                rule.AllowFailure = Bool(value, what + ": allow_failure");
                                break;
                            case "variables":
                                if (kind == RuleKind.Include) goto default;
                                ReadVariables(value, rule.Variables, false);
                                break;
                            case "needs":
                                if (kind != RuleKind.Job) goto default;
                                rule.Needs = Needs(value, what + ": needs");
                                break;
                            case "start_in":
                            case "interruptible":
                            case "auto_cancel":
                                Warn(at, what + ": " + key + " is ignored");
                                break;
                            default:
                                throw Error(at, what + ": unknown keyword " + key);
                        }
                    }
                    rules.Add(rule);
                }
                return rules;
            }

            private List<string> Paths(CiNode node, string what, string unsupported)
            {
                var map = node as CiMap;
                if (map == null) return FlatStrings(node, what);
                if (map.Has(unsupported)) throw Error(map.KeyNode(unsupported), what + ": " + unsupported + " isn't supported");
                if (map["paths"] == null || map.Count != 1) throw Error(node, what + " must be a list of paths, or paths:");
                return FlatStrings(map["paths"], what + ": paths");
            }

            private JToken Cache(CiNode node, string what)
            {
                var items = node is CiSeq ? ((CiSeq)node).Items.ToList() : new List<CiNode> { node };
                if (items.Count > 4) throw Error(node, what + ": at most 4 caches");
                foreach (var item in items)
                {
                    if (!(item is CiMap)) throw Error(item, what + " must be a mapping (key:, paths:, ...) or a list of them");
                }
                return new JArray(items.Select(CiYaml.ToJson));
            }

            private static JToken Image(CiNode node, string what)
            {
                if (node is CiScalar) return new JObject { ["name"] = Text(node, what) };
                var map = node as CiMap;
                if (map == null || map["name"] == null) throw new CiConfigException(node, what + " must be an image name or a mapping with name:");
                return CiYaml.ToJson(map);
            }

            private static JToken Services(CiNode node, string what)
            {
                var seq = node as CiSeq;
                if (seq == null) throw new CiConfigException(node, what + " must be a list");
                return new JArray(Flatten(seq, 0).Select(i => Image(i, what)));
            }
        }
    }
}
