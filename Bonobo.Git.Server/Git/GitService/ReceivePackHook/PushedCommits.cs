using LibGit2Sharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook
{
    /// <summary>
    /// Works out which commits a finished push added to a repository.
    /// </summary>
    public static class PushedCommits
    {
        /// <summary>
        /// The commits reachable from the references the push set, but not from their old values or from
        /// any other reference: the same commits the client had to send.  A reference that doesn't point
        /// where the push said (git rejected the update, or another push has moved it since) counts for nothing.
        /// </summary>
        /// <returns>Oldest first (by commit date).</returns>
        public static List<Commit> Find(IRepository repository, IEnumerable<ReceivePackPktLine> updates)
        {
            var updateList = updates.ToList();
            var updated = new HashSet<string>(updateList.Select(u => u.RefName), StringComparer.Ordinal);

            var include = new List<Commit>();
            foreach (var update in updateList.Where(u => !IsZero(u.ToCommit)))
            {
                var reference = repository.Refs[update.RefName];
                var target = reference == null ? null : reference.ResolveToDirectReference();
                if (target != null && string.Equals(target.TargetIdentifier, update.ToCommit, StringComparison.OrdinalIgnoreCase))
                {
                    AddCommit(repository, update.ToCommit, include);
                }
            }
            if (include.Count == 0)
            {
                return new List<Commit>();
            }

            var exclude = new List<Commit>();
            foreach (var update in updateList.Where(u => !IsZero(u.FromCommit)))
            {
                AddCommit(repository, update.FromCommit, exclude);
            }
            foreach (var reference in repository.Refs)
            {
                // Symbolic references (HEAD) lead to a reference that is listed anyway, perhaps an updated one.
                if (reference is SymbolicReference || updated.Contains(reference.CanonicalName))
                {
                    continue;
                }
                AddCommit(repository, reference.TargetIdentifier, exclude);
            }

            // Not CommitSortStrategies.Topological: with it, the libgit2 in LibGit2Sharp 0.23 overflows the
            // stack when every commit is hidden (a push that adds none), which ends the whole process.
            return repository.Commits.QueryBy(new CommitFilter
            {
                IncludeReachableFrom = include,
                ExcludeReachableFrom = exclude,
                SortBy = CommitSortStrategies.Time | CommitSortStrategies.Reverse
            }).ToList();
        }

        private static bool IsZero(string id)
        {
            return id.All(c => c == '0');
        }

        /// <summary>Adds the commit an id names, following annotated tags; other objects are ignored.</summary>
        private static void AddCommit(IRepository repository, string id, List<Commit> commits)
        {
            var target = repository.Lookup(id);
            while (target is TagAnnotation)
            {
                target = ((TagAnnotation)target).Target;
            }
            var commit = target as Commit;
            if (commit != null)
            {
                commits.Add(commit);
            }
        }
    }
}
