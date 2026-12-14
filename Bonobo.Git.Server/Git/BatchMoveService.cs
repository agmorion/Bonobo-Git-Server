using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Git
{
    public enum MoveItemKind
    {
        Repository,
        Group,
    }

    /// <summary>One selected item: a repository or a group.</summary>
    public class MoveItem
    {
        public MoveItemKind Kind { get; set; }
        public Guid Id { get; set; }
    }

    /// <summary>What happens to one item of a batch move.</summary>
    public class BatchMoveEntry
    {
        public MoveItemKind Kind { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; }
        /// <summary>Full path now, e.g. tools/build/scripts (no ".git").</summary>
        public string OldPath { get; set; }
        /// <summary>Full path after the move.</summary>
        public string NewPath { get; set; }
        /// <summary>For a group: the number of repositories below it, which move with it.</summary>
        public int RepositoriesInside { get; set; }
        /// <summary>Why this item can't be moved (checking), or why it wasn't moved (moving); null if fine.</summary>
        public string Problem { get; set; }
    }

    /// <summary>The checked batch: what would move where, and anything that stops it.</summary>
    public class BatchMovePlan
    {
        public Guid? DestinationId { get; set; }
        /// <summary>The destination group's full path; empty for the top level.</summary>
        public string DestinationPath { get; set; }
        /// <summary>The items that move, in order.</summary>
        public List<BatchMoveEntry> Items { get; } = new List<BatchMoveEntry>();
        /// <summary>Selected items that move with a selected group, so they aren't moved on their own.</summary>
        public List<BatchMoveEntry> MovingWithTheirGroup { get; } = new List<BatchMoveEntry>();
        /// <summary>Selected items that are already at the destination.</summary>
        public List<BatchMoveEntry> AlreadyThere { get; } = new List<BatchMoveEntry>();
        /// <summary>Problems that aren't about a single item (e.g. the destination).</summary>
        public List<string> Problems { get; } = new List<string>();

        public bool CanMove => Problems.Count == 0 && Items.Count > 0 && Items.All(i => i.Problem == null);
    }

    /// <summary>The outcome of a batch move.</summary>
    public class BatchMoveResult
    {
        public BatchMovePlan Plan { get; set; }
        /// <summary>False if the checks failed (nothing was moved).</summary>
        public bool Checked { get; set; }
        public List<BatchMoveEntry> Moved { get; } = new List<BatchMoveEntry>();
        /// <summary>Items that failed while moving, with the reason; the ones before them stay moved.</summary>
        public List<BatchMoveEntry> NotMoved { get; } = new List<BatchMoveEntry>();
    }

    /// <summary>
    /// Moves several repositories and groups into one destination group (or to the top level).
    /// The whole batch is checked first (permissions, names, depth, path length, cycles, stray
    /// folders), and nothing moves if any check fails.  The items are then moved one by one with
    /// <see cref="RepositoryMoveService"/>; an unexpected failure partway leaves the earlier moves
    /// done and is reported (there is no automatic undo).
    /// </summary>
    public class BatchMoveService
    {
        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        [Dependency]
        public RepositoryMoveService Mover { get; set; }

        // ---- Permissions (the same rules as the single Move pages) ----

        /// <summary>Owner on the repository's group, or for a top-level repository the right to administer it.</summary>
        public bool CanMoveRepository(Guid userId, RepositoryModel repository)
        {
            return repository.GroupId.HasValue
                ? PermissionService.HasGroupPermission(userId, repository.GroupId.Value, GroupRole.Owner)
                : PermissionService.HasPermission(userId, repository.Id, RepositoryAccessLevel.Administer);
        }

        /// <summary>Owner on the group.</summary>
        public bool CanMoveGroup(Guid userId, Guid groupId)
        {
            return PermissionService.HasGroupPermission(userId, groupId, GroupRole.Owner);
        }

        /// <summary>Maintainer on the destination group, or the right to create top-level repositories.</summary>
        public bool CanReceiveRepositories(Guid userId, Guid? destinationId)
        {
            return destinationId.HasValue
                ? PermissionService.HasGroupPermission(userId, destinationId.Value, GroupRole.Maintainer)
                : PermissionService.HasCreatePermission(userId);
        }

        /// <summary>Owner on the destination group, or the right to create top-level groups.</summary>
        public bool CanReceiveGroups(Guid userId, Guid? destinationId)
        {
            return destinationId.HasValue
                ? PermissionService.HasGroupPermission(userId, destinationId.Value, GroupRole.Owner)
                : PermissionService.HasCreateTopLevelGroupPermission(userId);
        }

        // ---- Checking ----

        /// <summary>Checks the whole batch without changing anything.</summary>
        public BatchMovePlan Check(Guid userId, IEnumerable<MoveItem> selection, Guid? destinationId)
        {
            var plan = new BatchMovePlan { DestinationId = destinationId, DestinationPath = "" };
            var items = (selection ?? Enumerable.Empty<MoveItem>())
                .Where(i => i != null)
                .GroupBy(i => new { i.Kind, i.Id })
                .Select(g => g.First())
                .ToList();
            if (items.Count == 0)
            {
                plan.Problems.Add(Resources.BatchMove_NothingSelected);
                return plan;
            }

            if (GroupRepository == null)
            {
                plan.Problems.Add(Resources.Move_NotFound);
                return plan;
            }

            var groups = GroupRepository.GetAllGroups().ToDictionary(g => g.Id);
            var repositories = RepositoryRepository.GetAllRepositories().ToDictionary(r => r.Id);
            var roles = PermissionService.GetGroupRoles(userId);

            if (destinationId.HasValue)
            {
                if (!groups.ContainsKey(destinationId.Value) || !CanSeeGroup(userId, roles, groups, repositories, destinationId.Value))
                {
                    plan.Problems.Add(Resources.BatchMove_DestinationNotFound);
                    return plan;
                }
                plan.DestinationPath = GroupRepository.GetFullPath(destinationId.Value);
            }
            var destinationChain = destinationId.HasValue ? Ancestry(groups, destinationId.Value) : new List<Guid>();

            // Selected groups, so that anything inside one of them moves with it.
            var selectedGroups = new HashSet<Guid>(items.Where(i => i.Kind == MoveItemKind.Group && groups.ContainsKey(i.Id)).Select(i => i.Id));
            Func<Guid?, Guid?> selectedAncestor = start =>
            {
                for (var id = start; id.HasValue && groups.ContainsKey(id.Value); id = groups[id.Value].ParentId)
                {
                    if (selectedGroups.Contains(id.Value)) return id;
                }
                return null;
            };

            bool? mayReceiveRepositories = null, mayReceiveGroups = null;
            foreach (var item in items)
            {
                var entry = new BatchMoveEntry { Kind = item.Kind, Id = item.Id };
                if (item.Kind == MoveItemKind.Repository)
                {
                    if (!repositories.TryGetValue(item.Id, out var repository) || !PermissionService.HasPermission(userId, item.Id, RepositoryAccessLevel.Pull))
                    {
                        entry.Name = entry.OldPath = entry.NewPath = "?";
                        entry.Problem = Resources.Move_NotFound;
                        plan.Items.Add(entry);
                        continue;
                    }
                    entry.Name = repository.Name;
                    entry.OldPath = PathResolver.GetFullPath(repository);
                    entry.NewPath = Combine(plan.DestinationPath, repository.Name);
                    if (selectedAncestor(repository.GroupId).HasValue)
                    {
                        plan.MovingWithTheirGroup.Add(entry);
                        continue;
                    }
                    if (repository.GroupId == destinationId)
                    {
                        plan.AlreadyThere.Add(entry);
                        continue;
                    }
                    if (!CanMoveRepository(userId, repository))
                    {
                        entry.Problem = Resources.BatchMove_NotAllowed;
                    }
                    else if (!(mayReceiveRepositories ?? (mayReceiveRepositories = CanReceiveRepositories(userId, destinationId)).Value))
                    {
                        entry.Problem = Resources.BatchMove_DestinationNotAllowedForRepositories;
                    }
                    else if (!RepositoryRepository.NameIsUnique(repository.Name, repository.Id, destinationId))
                    {
                        entry.Problem = Resources.Move_NameInUse;
                    }
                    else if (!PathResolver.IsUsable(entry.NewPath))
                    {
                        entry.Problem = Resources.Path_TooLong;
                    }
                    else if (Mover.FindOldPathOfAnother(new[] { Tuple.Create(repository.Id, entry.NewPath) }) is string taken)
                    {
                        entry.Problem = MoveMessage(MoveResult.OldPathOfAnother, taken);
                    }
                    else if (FolderInTheWay(PathResolver.GetDirectory(repository), PathResolver.GetDirectory(new RepositoryModel { Name = repository.Name, GroupId = destinationId })))
                    {
                        entry.Problem = Resources.Move_FolderInUse;
                    }
                    plan.Items.Add(entry);
                }
                else
                {
                    if (!groups.TryGetValue(item.Id, out var group) || !CanSeeGroup(userId, roles, groups, repositories, item.Id))
                    {
                        entry.Name = entry.OldPath = entry.NewPath = "?";
                        entry.Problem = Resources.Move_NotFound;
                        plan.Items.Add(entry);
                        continue;
                    }
                    entry.Name = group.Name;
                    entry.OldPath = GroupRepository.GetFullPath(group.Id);
                    entry.NewPath = Combine(plan.DestinationPath, group.Path);
                    var subtree = Subtree(groups, group.Id);
                    var inside = repositories.Values.Where(r => r.GroupId.HasValue && subtree.Contains(r.GroupId.Value)).ToList();
                    entry.RepositoriesInside = inside.Count;
                    if (selectedAncestor(group.ParentId).HasValue)
                    {
                        plan.MovingWithTheirGroup.Add(entry);
                        continue;
                    }
                    if (group.ParentId == destinationId)
                    {
                        plan.AlreadyThere.Add(entry);
                        continue;
                    }
                    if (!CanMoveGroup(userId, group.Id))
                    {
                        entry.Problem = Resources.BatchMove_NotAllowed;
                    }
                    else if (destinationChain.Contains(group.Id))
                    {
                        entry.Problem = Resources.Move_WouldCreateCycle;
                    }
                    else if (!(mayReceiveGroups ?? (mayReceiveGroups = CanReceiveGroups(userId, destinationId)).Value))
                    {
                        entry.Problem = Resources.BatchMove_DestinationNotAllowedForGroups;
                    }
                    else if (destinationChain.Count + SubtreeHeight(groups, group.Id) > RepositoryGroupRules.MaxDepth)
                    {
                        entry.Problem = Resources.Group_TooDeep;
                    }
                    else if (NameTakenAt(groups, repositories, destinationId, group.Path))
                    {
                        entry.Problem = Resources.Move_NameInUse;
                    }
                    else if (!PathResolver.IsUsable(entry.NewPath) ||
                        inside.Any(r => !PathResolver.IsUsable(entry.NewPath + PathResolver.GetFullPath(r).Substring(entry.OldPath.Length))))
                    {
                        entry.Problem = Resources.Path_TooLong;
                    }
                    else if (Mover.FindOldPathOfAnother(inside.Select(r => Tuple.Create(r.Id, entry.NewPath + PathResolver.GetFullPath(r).Substring(entry.OldPath.Length)))) is string taken)
                    {
                        entry.Problem = MoveMessage(MoveResult.OldPathOfAnother, taken);
                    }
                    else if (FolderInTheWay(PathResolver.GetDirectoryForFullPath(entry.OldPath), PathResolver.GetDirectoryForFullPath(entry.NewPath)))
                    {
                        entry.Problem = Resources.Move_FolderInUse;
                    }
                    plan.Items.Add(entry);
                }
            }

            // Two items with the same name can't both go to the same place.
            foreach (var clash in plan.Items.Where(i => i.Problem == null)
                .GroupBy(i => LastSegment(i.NewPath), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1))
            {
                foreach (var entry in clash)
                {
                    entry.Problem = Resources.BatchMove_SameNameInSelection;
                }
            }

            if (plan.Items.Count == 0 && plan.Problems.Count == 0)
            {
                plan.Problems.Add(Resources.BatchMove_NothingToMove);
            }
            return plan;
        }

        // ---- Moving ----

        /// <summary>Checks the batch and, if every check passes, moves the items one by one.</summary>
        public BatchMoveResult Move(Guid userId, IEnumerable<MoveItem> selection, Guid? destinationId)
        {
            var plan = Check(userId, selection, destinationId);
            var result = new BatchMoveResult { Plan = plan, Checked = plan.CanMove };
            if (!plan.CanMove)
            {
                return result;
            }

            Log.Information("Batch move: {Count} items to {Destination}", plan.Items.Count, destinationId.HasValue ? plan.DestinationPath : "(top level)");
            foreach (var entry in plan.Items)
            {
                MoveResult outcome;
                try
                {
                    outcome = entry.Kind == MoveItemKind.Repository
                        ? Mover.MoveRepository(entry.Id, destinationId)
                        : Mover.MoveGroup(entry.Id, destinationId);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Batch move: moving {Path} failed", entry.OldPath);
                    outcome = MoveResult.FolderError;
                }

                if (outcome == MoveResult.Success)
                {
                    if (entry.Kind == MoveItemKind.Group && !destinationId.HasValue)
                    {
                        KeepAnOwner(userId, entry.Id);
                    }
                    result.Moved.Add(entry);
                }
                else
                {
                    entry.Problem = MoveMessage(outcome, Mover.BlockedOldPath);
                    result.NotMoved.Add(entry);
                }
            }
            return result;
        }

        /// <summary>A group that becomes top-level keeps the mover as Owner if nobody else is, as on the single Move page.</summary>
        private void KeepAnOwner(Guid userId, Guid groupId)
        {
            if (!GroupRepository.GetUserRoles(groupId).Any(m => m.Role == GroupRole.Owner) &&
                !GroupRepository.GetTeamRoles(groupId).Any(m => m.Role == GroupRole.Owner))
            {
                GroupRepository.SetUserRole(groupId, userId, GroupRole.Owner);
            }
        }

        /// <summary>The message for a failed move; blockedOldPath names the path for OldPathOfAnother.</summary>
        public static string MoveMessage(MoveResult result, string blockedOldPath = null)
        {
            switch (result)
            {
                case MoveResult.OldPathOfAnother: return string.Format(Resources.Repository_Create_OldPathRefused, blockedOldPath ?? "?");
                case MoveResult.InvalidName: return Resources.Move_InvalidName;
                case MoveResult.NameInUse: return Resources.Move_NameInUse;
                case MoveResult.TooDeep: return Resources.Group_TooDeep;
                case MoveResult.PathTooLong: return Resources.Path_TooLong;
                case MoveResult.WouldCreateCycle: return Resources.Move_WouldCreateCycle;
                case MoveResult.FolderInUse: return Resources.Move_FolderInUse;
                case MoveResult.FolderError: return Resources.Move_FolderError;
                default: return Resources.Move_NotFound;
            }
        }

        // ---- Helpers ----

        /// <summary>
        /// A group is visible with a role on it (or inherited), or with a pullable repository
        /// somewhere below it, the same rule as the group tree.  Items the user can't see are
        /// reported as not found, so their names don't leak.
        /// </summary>
        private bool CanSeeGroup(Guid userId, IDictionary<Guid, GroupRole> roles, IDictionary<Guid, RepositoryGroupModel> groups,
            IDictionary<Guid, RepositoryModel> repositories, Guid groupId)
        {
            if (roles.ContainsKey(groupId))
            {
                return true;
            }
            var subtree = Subtree(groups, groupId);
            return repositories.Values.Any(r => r.GroupId.HasValue && subtree.Contains(r.GroupId.Value) &&
                PermissionService.HasPermission(userId, r.Id, RepositoryAccessLevel.Pull));
        }

        private static string Combine(string parent, string name)
        {
            return string.IsNullOrEmpty(parent) ? name : parent + "/" + name;
        }

        private static string LastSegment(string path)
        {
            var slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        /// <summary>The group ids from the top level down to and including <paramref name="id"/>.</summary>
        private static List<Guid> Ancestry(IDictionary<Guid, RepositoryGroupModel> groups, Guid id)
        {
            var chain = new List<Guid>();
            for (Guid? current = id; current.HasValue && groups.ContainsKey(current.Value) && chain.Count <= RepositoryGroupRules.MaxDepth + 1; current = groups[current.Value].ParentId)
            {
                chain.Insert(0, current.Value);
            }
            return chain;
        }

        /// <summary>The group and every group below it.</summary>
        private static HashSet<Guid> Subtree(IDictionary<Guid, RepositoryGroupModel> groups, Guid id)
        {
            var result = new List<Guid> { id };
            for (int i = 0; i < result.Count; i++)
            {
                result.AddRange(groups.Values.Where(g => g.ParentId == result[i]).Select(g => g.Id));
            }
            return new HashSet<Guid>(result);
        }

        /// <summary>Levels in the subtree, counting the group itself.</summary>
        private static int SubtreeHeight(IDictionary<Guid, RepositoryGroupModel> groups, Guid id)
        {
            var children = groups.Values.Where(g => g.ParentId == id).ToList();
            return 1 + (children.Count == 0 ? 0 : children.Max(c => SubtreeHeight(groups, c.Id)));
        }

        /// <summary>A group or repository at the destination already has the name (groups and repositories share folders).</summary>
        private static bool NameTakenAt(IDictionary<Guid, RepositoryGroupModel> groups, IDictionary<Guid, RepositoryModel> repositories, Guid? parentId, string name)
        {
            return groups.Values.Any(g => g.ParentId == parentId && string.Equals(g.Path, name, StringComparison.OrdinalIgnoreCase)) ||
                repositories.Values.Any(r => r.GroupId == parentId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static bool FolderInTheWay(string oldFolder, string newFolder)
        {
            var same = string.Equals(Path.GetFullPath(oldFolder).TrimEnd('\\'), Path.GetFullPath(newFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            return !same && (Directory.Exists(newFolder) || File.Exists(newFolder));
        }
    }
}
