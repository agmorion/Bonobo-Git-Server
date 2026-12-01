using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>The pipeline a CI file gives for one ref: which jobs, and how each starts.</summary>
    public sealed class CiPlan
    {
        /// <summary>False when workflow rules or job rules leave nothing to run, or the file has errors.</summary>
        public bool Created { get; internal set; }
        /// <summary>Why no pipeline is created (when <see cref="Created"/> is false and there are no errors).</summary>
        public string Reason { get; internal set; }
        public List<CiMessage> Errors { get; } = new List<CiMessage>();
        /// <summary>Stages that have jobs, in order.</summary>
        public List<string> Stages { get; } = new List<string>();
        public List<CiPlannedJob> Jobs { get; } = new List<CiPlannedJob>();
        /// <summary>The file's global variables plus those of the matching workflow rule.</summary>
        public List<CiVariableDefinition> Variables { get; } = new List<CiVariableDefinition>();
    }

    public sealed class CiPlannedJob
    {
        public CiJobDefinition Job { get; internal set; }
        public string Name => Job.Name;
        /// <summary>on_success, on_failure, always or manual.</summary>
        public string When { get; internal set; }
        public bool AllowFailure { get; internal set; }
        /// <summary>The variables from the file the job gets: inherited global ones, its own, its rule's.</summary>
        public List<CiVariableDefinition> Variables { get; } = new List<CiVariableDefinition>();
        /// <summary>Jobs (by their full names) it waits for; null to wait for the earlier stages.</summary>
        public List<CiNeed> Needs { get; internal set; }
        /// <summary>Jobs whose artifacts it downloads; null for every job of the earlier stages.</summary>
        public List<string> Dependencies { get; internal set; }
        /// <summary>The rule that selected it (null with only/except).</summary>
        public CiRule Rule { get; internal set; }
    }

    /// <summary>
    /// Applies workflow:rules, rules, only and except for one ref, then checks that every need and
    /// dependency is still in the pipeline.  Variable precedence while rules are evaluated, lowest
    /// first: predefined, the file's global variables, the job's variables, the repository's and
    /// groups' CI variables.
    /// </summary>
    public static class CiPlanner
    {
        private static readonly string[] SourceKeywords = { "api", "schedules", "triggers", "pipelines", "merge_requests", "external", "external_pull_requests", "chat" };

        public static CiPlan Plan(CiConfig config, CiContext context, ICiFileSource files)
        {
            var plan = new CiPlan();
            var globals = config.Variables.ToList();

            var variables = Combine(context, globals, null);
            if (config.WorkflowRules != null)
            {
                var rule = config.WorkflowRules.FirstOrDefault(r => RuleMatches(r, variables, context, files));
                if (rule == null || rule.When == "never")
                {
                    plan.Reason = rule == null ? "no workflow rule matches, so no pipeline is created" : "a workflow rule (line " + rule.Line + ") says never";
                    return plan;
                }
                foreach (var v in rule.Variables)
                {
                    globals.RemoveAll(g => g.Key == v.Key);
                    globals.Add(v);
                }
            }
            plan.Variables.AddRange(globals);

            foreach (var job in config.Jobs)
            {
                var inherited = job.InheritedVariables == null ? globals : globals.Where(g => job.InheritedVariables.Contains(g.Key)).ToList();
                var own = Merge(inherited, job.Variables);
                var jobVariables = Combine(context, own, null);
                var planned = new CiPlannedJob { Job = job, Needs = job.Needs, Dependencies = job.Dependencies };
                if (job.Rules != null)
                {
                    var rule = job.Rules.FirstOrDefault(r => RuleMatches(r, jobVariables, context, files));
                    if (rule == null || rule.When == "never") continue;
                    planned.Rule = rule;
                    planned.When = rule.When ?? job.When ?? "on_success";
                    planned.AllowFailure = rule.AllowFailure ?? job.AllowFailure ?? (rule.When == null && planned.When == "manual");
                    if (rule.Needs != null) planned.Needs = rule.Needs;
                    own = Merge(own, rule.Variables);
                }
                else
                {
                    var only = job.Only ?? new CiRefFilter { Refs = new List<string> { "branches", "tags" } };
                    if (only.Refs == null && only.Variables == null && only.Changes == null)
                    {
                        only.Refs = new List<string> { "branches", "tags" };
                    }
                    if (!FilterMatches(only, jobVariables, context)) continue;
                    if (job.Except != null && FilterMatches(job.Except, jobVariables, context)) continue;
                    planned.When = job.EffectiveWhen;
                    planned.AllowFailure = job.AllowFailure ?? planned.When == "manual";
                }
                planned.Variables.AddRange(own);
                plan.Jobs.Add(planned);
            }

            // Needs and dependencies must still be in the pipeline after rules have left jobs out.
            var present = plan.Jobs.Select(j => j.Job).ToList();
            Func<string, List<string>> find = n =>
            {
                var exact = present.Where(j => j.Name == n).Select(j => j.Name).ToList();
                return exact.Count > 0 ? exact : present.Where(j => j.BaseName == n).Select(j => j.Name).ToList();
            };
            foreach (var job in plan.Jobs)
            {
                if (job.Needs != null)
                {
                    var resolved = new List<CiNeed>();
                    foreach (var need in job.Needs)
                    {
                        var names = find(need.Job);
                        if (names.Count == 0 && !need.Optional)
                        {
                            plan.Errors.Add(new CiMessage(job.Job.File, job.Job.Line, "job " + job.Name + " needs " + need.Job + ", but the rules leave " + need.Job + " out of this pipeline (use optional: true if that is expected)"));
                        }
                        resolved.AddRange(names.Select(n => new CiNeed { Job = n, Artifacts = need.Artifacts, Optional = need.Optional }));
                    }
                    job.Needs = resolved;
                }
                if (job.Dependencies != null)
                {
                    var resolved = new List<string>();
                    foreach (var dependency in job.Dependencies)
                    {
                        var names = find(dependency);
                        if (names.Count == 0)
                        {
                            plan.Errors.Add(new CiMessage(job.Job.File, job.Job.Line, "job " + job.Name + " depends on " + dependency + ", but the rules leave " + dependency + " out of this pipeline"));
                        }
                        resolved.AddRange(names);
                    }
                    job.Dependencies = resolved;
                }
            }
            if (plan.Errors.Count > 0)
            {
                return plan;
            }
            if (plan.Jobs.Count == 0)
            {
                plan.Reason = "no job runs for " + (context.IsTag ? "tag " : "branch ") + context.Ref + " (rules, only and except leave every job out)";
                return plan;
            }
            if (plan.Jobs.All(j => j.Job.Stage == ".pre" || j.Job.Stage == ".post"))
            {
                plan.Reason = "only .pre and .post jobs would run, so no pipeline is created";
                plan.Jobs.Clear();
                return plan;
            }
            plan.Stages.AddRange(config.Stages.Where(s => plan.Jobs.Any(j => j.Job.Stage == s)));
            plan.Created = true;
            return plan;
        }

        private static List<CiVariableDefinition> Merge(IEnumerable<CiVariableDefinition> under, IEnumerable<CiVariableDefinition> over)
        {
            var result = under.ToList();
            foreach (var v in over)
            {
                result.RemoveAll(r => r.Key == v.Key);
                result.Add(v);
            }
            return result;
        }

        private static readonly Regex Reference = new Regex(@"\$(?:\{([A-Za-z0-9_]+)\}|([A-Za-z0-9_]+))");

        /// <summary>The variables rules see: predefined, then the file's (with $references expanded), then the repository's settings.</summary>
        internal static Dictionary<string, string> Combine(CiContext context, IEnumerable<CiVariableDefinition> file, IEnumerable<CiVariableDefinition> extra)
        {
            var result = new Dictionary<string, string>(context.Predefined, StringComparer.Ordinal);
            foreach (var v in file.Concat(extra ?? Enumerable.Empty<CiVariableDefinition>()))
            {
                result[v.Key] = v.Expand ? Expand(v.Value, result, context.Settings) : v.Value;
            }
            foreach (var s in context.Settings)
            {
                result[s.Key] = s.Value;
            }
            return result;
        }

        private static string Expand(string value, Dictionary<string, string> known, Dictionary<string, string> settings)
        {
            return Reference.Replace(value ?? "", m =>
            {
                var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                string v;
                if (settings.TryGetValue(name, out v) || known.TryGetValue(name, out v)) return v;
                return "";
            });
        }

        /// <summary>Whether every clause of a rule (if, changes, exists) holds.  A rule with none always matches.</summary>
        public static bool RuleMatches(CiRule rule, IReadOnlyDictionary<string, string> variables, CiContext context, ICiFileSource files)
        {
            if (rule.If != null && !rule.If.Evaluate(variables)) return false;
            if (rule.Changes != null && !ChangesMatch(rule.Changes, context)) return false;
            if (rule.Exists != null)
            {
                var all = files?.AllFiles() ?? Enumerable.Empty<string>();
                if (!rule.Exists.Any(p => CiGlob.Filter(p, all).Any())) return false;
            }
            return true;
        }

        private static bool ChangesMatch(IEnumerable<string> patterns, CiContext context)
        {
            if (context.ChangedPaths == null) return true;   // unknown: GitLab treats it as changed
            return patterns.Any(p => CiGlob.Filter(p, context.ChangedPaths).Any());
        }

        /// <summary>only/except: every kind of condition given (refs, variables, changes) must have one that holds.</summary>
        private static bool FilterMatches(CiRefFilter filter, IReadOnlyDictionary<string, string> variables, CiContext context)
        {
            if (filter.Refs != null && !filter.Refs.Any(r => RefMatches(r, context))) return false;
            if (filter.Variables != null && !filter.Variables.Any(e => e.Evaluate(variables))) return false;
            if (filter.Changes != null && !ChangesMatch(filter.Changes, context)) return false;
            return true;
        }

        public static bool RefMatches(string pattern, CiContext context)
        {
            var at = pattern.LastIndexOf('@');
            if (at > 0 && !pattern.EndsWith("/"))
            {
                var path = pattern.Substring(at + 1);
                if (!string.Equals(path, context.RepositoryPath, StringComparison.OrdinalIgnoreCase)) return false;
                pattern = pattern.Substring(0, at);
            }
            switch (pattern)
            {
                case "branches": return !context.IsTag;
                case "tags": return context.IsTag;
                case "pushes": return context.Source == "push";
                case "web": return context.Source == "web";
            }
            if (SourceKeywords.Contains(pattern)) return false;
            if (pattern.Length > 2 && pattern[0] == '/' && pattern.LastIndexOf('/') > 0)
            {
                var end = pattern.LastIndexOf('/');
                var options = pattern.Substring(end + 1).Contains("i") ? RegexOptions.IgnoreCase : RegexOptions.None;
                try
                {
                    return new Regex(pattern.Substring(1, end - 1), options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).IsMatch(context.Ref);
                }
                catch (ArgumentException)
                {
                    return false;
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }
            }
            return pattern == context.Ref;
        }

        /// <summary>A short description of the plan for logs and tests.</summary>
        public static string Describe(CiPlan plan)
        {
            if (!plan.Created) return plan.Errors.Count > 0 ? "errors: " + string.Join("; ", plan.Errors) : "no pipeline: " + plan.Reason;
            var sb = new StringBuilder();
            foreach (var stage in plan.Stages)
            {
                sb.Append(stage).Append(": ");
                sb.Append(string.Join(", ", plan.Jobs.Where(j => j.Job.Stage == stage).Select(j => j.Name + (j.When != "on_success" ? " (" + j.When + ")" : "") + (j.AllowFailure ? " [may fail]" : ""))));
                sb.Append("\n");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
