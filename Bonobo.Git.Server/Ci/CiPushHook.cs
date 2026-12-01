using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Git.GitService;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using LibGit2Sharp;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// Creates pipelines for one commit of a branch or tag: reads the CI file, applies the rules and
    /// stores the result.  Used by pushes (and later by the Run pipeline button).
    /// </summary>
    public class CiPipelineFactory
    {
        private static readonly Regex SkipCi = new Regex(@"\[(skip ci|ci skip)\]", RegexOptions.IgnoreCase);

        private readonly CiService _ci;

        public CiPipelineFactory(CiService ci)
        {
            _ci = ci;
        }

        /// <summary>A repository group's chain from the top-level group down (for the groups' CI variables); none if not set.</summary>
        public Func<Guid, IList<Guid>> GroupChain { get; set; }

        /// <summary>
        /// The repository's and its groups' CI variables for rules (as in GitLab, rules see them).  If one
        /// can't be decrypted, rules see none and the jobs fail when they start, saying why.
        /// </summary>
        private Dictionary<string, string> SettingsVariables(RepositoryModel repository)
        {
            var result = new Dictionary<string, string>();
            try
            {
                var groups = repository.GroupId.HasValue && GroupChain != null ? GroupChain(repository.GroupId.Value) : new List<Guid>();
                foreach (var v in _ci.VariablesForJob(repository.Id, groups))
                {
                    result[v.Key] = v.Value;
                }
            }
            catch (CiSecrets.UnreadableException ex)
            {
                Log.Warning("CI: rules of {Repository} see no CI variables: {Message}", repository.Name, ex.Message);
                result.Clear();
            }
            return result;
        }

        public static bool IsZero(string sha)
        {
            return string.IsNullOrEmpty(sha) || sha.All(c => c == '0');
        }

        /// <summary>
        /// Creates the pipeline for <paramref name="sha"/> (a commit or an annotated tag) on a branch or
        /// tag.  Returns null when no pipeline is due: no CI file, [skip ci], or rules that leave
        /// nothing to run.  A broken file gives a failed pipeline that says why.
        /// </summary>
        public CiPipeline Create(RepositoryModel repository, string repositoryPath, string directory, string refName, bool isTag,
            string sha, string beforeSha, string source, Guid? userId, string userName)
        {
            using (var git = new LibGit2Sharp.Repository(directory))
            {
                var commit = PeelToCommit(git, sha);
                if (commit == null)
                {
                    Log.Warning("CI: {Sha} on {Ref} of {Repository} isn't a commit; no pipeline", sha, refName, repositoryPath);
                    return null;
                }
                if (SkipCi.IsMatch(commit.Message ?? ""))
                {
                    Log.Information("CI: [skip ci] in {Sha} on {Ref} of {Repository}", commit.Sha, refName, repositoryPath);
                    return null;
                }
                var files = new CiCommitFileSource(commit);
                var ciFile = CiConfigReader.FindCiFile(files);
                if (ciFile == null) return null;

                var context = CiContext.For(repositoryPath, refName, isTag, source, commit.Sha, git.Head?.FriendlyName, commit.Message);
                context.ChangedPaths = ChangedPaths(git, commit, isTag ? null : beforeSha);
                context.Settings = SettingsVariables(repository);

                var request = new CiPipelineRequest
                {
                    RepositoryId = repository.Id,
                    Sha = commit.Sha,
                    BeforeSha = IsZero(beforeSha) ? null : beforeSha,
                    Ref = refName,
                    IsTag = isTag,
                    Source = source,
                    CiFile = ciFile,
                    CommitMessage = commit.Message,
                    UserId = userId,
                    UserName = userName,
                };
                var read = CiConfigReader.Read(files, ciFile, context);
                request.Warnings.AddRange(read.Warnings);
                if (!read.IsValid)
                {
                    request.Errors.AddRange(read.Errors);
                }
                else
                {
                    request.Plan = CiPlanner.Plan(read.Config, context, files);
                    if (!request.Plan.Created && request.Plan.Errors.Count == 0)
                    {
                        Log.Information("CI: no pipeline for {Ref} of {Repository}: {Reason}", refName, repositoryPath, request.Plan.Reason);
                        return null;
                    }
                }
                var pipeline = _ci.CreatePipeline(request);
                Log.Information("CI: pipeline {PipelineId} ({Status}) for {Ref} {Sha} of {Repository}", pipeline.Id, pipeline.Status, refName, commit.Sha, repositoryPath);
                return pipeline;
            }
        }

        /// <summary>The commit an id names, following annotated tags; null if it isn't one.</summary>
        public static Commit PeelToCommit(LibGit2Sharp.Repository git, string sha)
        {
            GitObject target = git.Lookup(sha);
            for (var depth = 0; target is TagAnnotation && depth < 10; depth++)
            {
                target = ((TagAnnotation)target).Target;
            }
            return target as Commit;
        }

        /// <summary>Files changed between the ref's old and new commit; null when unknown (new branch, tag).</summary>
        private static IList<string> ChangedPaths(LibGit2Sharp.Repository git, Commit commit, string beforeSha)
        {
            if (IsZero(beforeSha)) return null;
            try
            {
                var before = PeelToCommit(git, beforeSha);
                if (before == null) return null;
                var changes = git.Diff.Compare<TreeChanges>(before.Tree, commit.Tree);
                return changes.SelectMany(c => new[] { c.Path, c.OldPath }).Where(p => !string.IsNullOrEmpty(p))
                    .Select(p => p.Replace(System.IO.Path.DirectorySeparatorChar, (char)47)).Distinct().ToList();   // LibGit2Sharp uses the system separator
            }
            catch (LibGit2SharpException ex)
            {
                Log.Warning(ex, "CI: couldn't compare {Before} and {After}", beforeSha, commit.Sha);
                return null;
            }
        }
    }

    /// <summary>
    /// After a successful push: one pipeline per branch or tag pushed (not for deletions).  Never fails
    /// the push; problems are logged or become failed pipelines.
    /// </summary>
    public class CiPushHook : IHookReceivePack
    {
        private readonly IHookReceivePack _next;
        private readonly IRepositoryRepository _repositories;
        private readonly IRepositoryPathResolver _paths;
        private readonly IMembershipService _users;
        private readonly CiPipelineFactory _factory;

        public CiPushHook(IHookReceivePack next, IRepositoryRepository repositories, IRepositoryPathResolver paths, IMembershipService users, CiService ci,
            IRepositoryGroupRepository groups = null)
        {
            _next = next;
            _repositories = repositories;
            _paths = paths;
            _users = users;
            _factory = new CiPipelineFactory(ci);
            if (groups != null) _factory.GroupChain = id => groups.GetAncestry(id).Select(g => g.Id).ToList();
        }

        /// <summary>
        /// Whether the reference now points where the push put it.  Not so when git refused that update
        /// ("ng": a lost lock, a hook, denyNonFastForwards), although the push as a whole succeeded.
        /// </summary>
        public static bool PointsAt(string directory, string refName, string sha)
        {
            using (var git = new LibGit2Sharp.Repository(directory))
            {
                var target = git.Refs[refName]?.ResolveToDirectReference();
                return target != null && string.Equals(target.TargetIdentifier, sha, StringComparison.OrdinalIgnoreCase);
            }
        }

        public void PrePackReceive(ParsedReceivePack receivePack)
        {
            _next.PrePackReceive(receivePack);
        }

        public void PostPackReceive(ParsedReceivePack receivePack, GitExecutionResult result)
        {
            _next.PostPackReceive(receivePack, result);
            if (result.HasError || !CiSettings.Enabled) return;

            var repository = _repositories.GetRepository(receivePack.RepositoryName);
            if (repository == null) return;
            var path = _paths.GetFullPath(repository);
            var directory = _paths.GetDirectory(repository);
            Guid? userId = null;
            var userName = string.IsNullOrEmpty(receivePack.PushedByUser) ? null : receivePack.PushedByUser;
            if (userName != null)
            {
                try
                {
                    userId = _users.GetUserModel(userName)?.Id;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "CI: couldn't look up user {User}", userName);
                }
            }

            foreach (var update in receivePack.PktLines)
            {
                if (CiPipelineFactory.IsZero(update.ToCommit)) continue;   // deleted
                string name;
                bool isTag;
                if (update.RefName.StartsWith("refs/heads/", StringComparison.Ordinal))
                {
                    name = update.RefName.Substring("refs/heads/".Length);
                    isTag = false;
                }
                else if (update.RefName.StartsWith("refs/tags/", StringComparison.Ordinal))
                {
                    name = update.RefName.Substring("refs/tags/".Length);
                    isTag = true;
                }
                else
                {
                    continue;   // notes and other references
                }
                try
                {
                    if (!PointsAt(directory, update.RefName, update.ToCommit))
                    {
                        Log.Information("CI: {Ref} of {Repository} doesn't point at {Sha} (git refused the update, or a later push moved it); no pipeline", update.RefName, path, update.ToCommit);
                        continue;
                    }
                    _factory.Create(repository, path, directory, name, isTag, update.ToCommit, update.FromCommit, "push", userId, userName);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "CI: creating the pipeline for {Ref} of {Repository} failed", update.RefName, path);
                }
            }
        }
    }
}
