using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Git
{
    public enum MoveResult
    {
        Success,
        NotFound,
        /// <summary>The new name or path has invalid characters.</summary>
        InvalidName,
        /// <summary>A repository or group already uses the name or path at the destination.</summary>
        NameInUse,
        TooDeep,
        /// <summary>A group can't be moved into itself or one of its subgroups.</summary>
        WouldCreateCycle,
        /// <summary>A folder that isn't known to Bonobo is in the way at the destination.</summary>
        FolderInUse,
        /// <summary>The folder couldn't be moved (e.g. a file in it is open); nothing was changed.</summary>
        FolderError,
        /// <summary>Groups aren't available (Active Directory mode).</summary>
        GroupsUnavailable,
        /// <summary>A folder at the destination would be longer than Windows allows.</summary>
        PathTooLong,
        /// <summary>
        /// The new path is the old path of another repository, which git requests for it still
        /// reach; <see cref="RepositoryMoveService.BlockedOldPath"/> names it.
        /// </summary>
        OldPathOfAnother,
    }

    /// <summary>
    /// Renames and moves repositories and groups.  Each change updates the database, moves the
    /// folder on disk (restoring the database if the folder can't be moved), and records the old
    /// full path of every affected repository as a redirect, so existing clones keep working.
    /// Permission checks are the caller's job.
    /// </summary>
    public class RepositoryMoveService
    {
        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [OptionalDependency]
        public IRepositoryRedirectRepository RedirectRepository { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        /// <summary>After <see cref="MoveResult.OldPathOfAnother"/>: the old path that is in the way.</summary>
        public string BlockedOldPath { get; private set; }

        /// <summary>
        /// The first new path (repository id, its new full path) that another repository's redirect
        /// uses, or null.  Taking such a path over would send the other repository's existing clones
        /// to the moved one, so moves refuse it; a path that redirects to the same repository (moving
        /// it back) is fine.
        /// </summary>
        public string FindOldPathOfAnother(IEnumerable<Tuple<Guid, string>> moves)
        {
            if (RedirectRepository == null)
            {
                return null;
            }
            foreach (var move in moves)
            {
                var owner = RedirectRepository.Find(move.Item2);
                if (owner.HasValue && owner.Value != move.Item1)
                {
                    return move.Item2;
                }
            }
            return null;
        }

        // ---- Repositories ----

        /// <summary>Moves a repository to another group (null: the top level), renaming it if newName is given.</summary>
        public MoveResult MoveRepository(Guid id, Guid? newGroupId, string newName = null)
        {
            var repository = RepositoryRepository.GetAllRepositories().FirstOrDefault(r => r.Id == id);
            if (repository == null)
            {
                return MoveResult.NotFound;
            }
            var name = newName ?? repository.Name;
            if (!new RepositoryModel { Name = name }.NameIsValid || name.Length > PushToCreateService.MaxRepositoryNameLength)
            {
                return MoveResult.InvalidName;
            }
            if (newGroupId.HasValue && (GroupRepository == null || GroupRepository.GetGroup(newGroupId.Value) == null))
            {
                return GroupRepository == null ? MoveResult.GroupsUnavailable : MoveResult.NotFound;
            }
            if (repository.GroupId == newGroupId && repository.Name == name)
            {
                return MoveResult.Success;
            }
            if (!RepositoryRepository.NameIsUnique(name, id, newGroupId))
            {
                return MoveResult.NameInUse;
            }

            var oldPath = PathResolver.GetFullPath(repository);
            var oldFolder = PathResolver.GetDirectory(repository);
            var target = new RepositoryModel { Name = name, GroupId = newGroupId };
            var newPath = PathResolver.GetFullPath(target);
            if (!PathResolver.IsUsable(newPath))
            {
                return MoveResult.PathTooLong;
            }
            BlockedOldPath = FindOldPathOfAnother(new[] { Tuple.Create(id, newPath) });
            if (BlockedOldPath != null)
            {
                return MoveResult.OldPathOfAnother;
            }
            var newFolder = PathResolver.GetDirectory(target);
            if (FolderInTheWay(oldFolder, newFolder))
            {
                return MoveResult.FolderInUse;
            }

            if (!RepositoryRepository.SetLocation(id, newGroupId, name))
            {
                return MoveResult.NameInUse;
            }
            if (!TryMoveFolder(oldFolder, newFolder))
            {
                RepositoryRepository.SetLocation(id, repository.GroupId, repository.Name);
                return MoveResult.FolderError;
            }

            RecordRedirects(new[] { Tuple.Create(id, oldPath, newPath) });
            Log.Information("Move: repository {Old} is now {New}", oldPath, newPath);
            return MoveResult.Success;
        }

        // ---- Groups ----

        /// <summary>Changes a group's path, which changes the git URLs of everything below it.</summary>
        public MoveResult RenameGroup(Guid id, string newPath)
        {
            if (GroupRepository == null) return MoveResult.GroupsUnavailable;
            var group = GroupRepository.GetGroup(id);
            if (group == null) return MoveResult.NotFound;
            if (!RepositoryGroupRules.IsValidPath(newPath)) return MoveResult.InvalidName;
            if (group.Path == newPath) return MoveResult.Success;

            var parentPath = group.ParentId.HasValue ? GroupRepository.GetFullPath(group.ParentId.Value) + "/" : "";
            var oldPath = group.Path;
            return ChangeGroup(id, parentPath + newPath,
                () => { group.Path = newPath; return GroupRepository.Update(group); },
                () => { group.Path = oldPath; GroupRepository.Update(group); });
        }

        /// <summary>Moves a group, with everything in it, below another group (null: the top level).</summary>
        public MoveResult MoveGroup(Guid id, Guid? newParentId)
        {
            if (GroupRepository == null) return MoveResult.GroupsUnavailable;
            var group = GroupRepository.GetGroup(id);
            if (group == null) return MoveResult.NotFound;
            if (group.ParentId == newParentId) return MoveResult.Success;
            if (newParentId.HasValue && GroupRepository.GetGroup(newParentId.Value) == null) return MoveResult.NotFound;

            var newParentPath = newParentId.HasValue ? GroupRepository.GetFullPath(newParentId.Value) + "/" : "";
            var oldParentId = group.ParentId;
            return ChangeGroup(id, newParentPath + group.Path,
                () => GroupRepository.Move(id, newParentId),
                () => GroupRepository.Move(id, oldParentId));
        }

        /// <summary>The common steps of renaming and moving a group.</summary>
        private MoveResult ChangeGroup(Guid id, string newGroupFullPath, Func<GroupOperationResult> change, Action undo)
        {
            var oldGroupFullPath = GroupRepository.GetFullPath(id);

            string oldFolder, newFolder;
            try
            {
                oldFolder = PathResolver.GetDirectoryForFullPath(oldGroupFullPath);
            }
            catch (ArgumentException)
            {
                return MoveResult.InvalidName;
            }
            if (!PathResolver.IsUsable(newGroupFullPath))
            {
                return MoveResult.PathTooLong;
            }
            newFolder = PathResolver.GetDirectoryForFullPath(newGroupFullPath);

            // The repositories below the group, with their current full paths.
            var below = new HashSet<Guid>(Subtree(id));
            var affected = RepositoryRepository.GetAllRepositories()
                .Where(r => r.GroupId.HasValue && below.Contains(r.GroupId.Value))
                .Select(r => new { r.Id, OldPath = PathResolver.GetFullPath(r), Model = r })
                .ToList();

            // Every repository below must still fit after the move, and none may land on another
            // repository's old path.
            foreach (var a in affected)
            {
                if (!PathResolver.IsUsable(newGroupFullPath + a.OldPath.Substring(oldGroupFullPath.Length)))
                {
                    return MoveResult.PathTooLong;
                }
            }
            BlockedOldPath = FindOldPathOfAnother(affected.Select(a => Tuple.Create(a.Id, newGroupFullPath + a.OldPath.Substring(oldGroupFullPath.Length))));
            if (BlockedOldPath != null)
            {
                return MoveResult.OldPathOfAnother;
            }

            // The database change checks names, depth and cycles; a stray folder is checked after it,
            // so a name clash is reported as such.
            var result = change();
            if (result != GroupOperationResult.Success)
            {
                return Map(result);
            }
            if (FolderInTheWay(oldFolder, newFolder))
            {
                undo();
                return MoveResult.FolderInUse;
            }
            if (!TryMoveFolder(oldFolder, newFolder))
            {
                undo();
                return MoveResult.FolderError;
            }

            RecordRedirects(affected.Select(a => Tuple.Create(a.Id, a.OldPath, PathResolver.GetFullPath(a.Model))).ToList());
            Log.Information("Move: group {Old} is now {New} ({Count} repositories)", oldGroupFullPath, newGroupFullPath, affected.Count);
            return MoveResult.Success;
        }

        /// <summary>The group and all groups below it.</summary>
        private IEnumerable<Guid> Subtree(Guid id)
        {
            var groups = GroupRepository.GetAllGroups();
            var result = new List<Guid> { id };
            for (int i = 0; i < result.Count; i++)
            {
                result.AddRange(groups.Where(g => g.ParentId == result[i]).Select(g => g.Id));
            }
            return result;
        }

        private static MoveResult Map(GroupOperationResult result)
        {
            switch (result)
            {
                case GroupOperationResult.Success: return MoveResult.Success;
                case GroupOperationResult.InvalidPath: return MoveResult.InvalidName;
                case GroupOperationResult.PathInUse: return MoveResult.NameInUse;
                case GroupOperationResult.TooDeep: return MoveResult.TooDeep;
                case GroupOperationResult.WouldCreateCycle: return MoveResult.WouldCreateCycle;
                default: return MoveResult.NotFound;
            }
        }

        // ---- Redirects ----

        /// <summary>
        /// Records old path → repository for each change.  Paths that are now in use again (for
        /// example after a case-only rename, or moving a repository back) lose their redirect,
        /// because an existing repository always wins.
        /// </summary>
        private void RecordRedirects(IList<Tuple<Guid, string, string>> changes)
        {
            if (RedirectRepository == null)
            {
                return;
            }
            foreach (var change in changes)
            {
                RedirectRepository.Add(change.Item2, change.Item1);
            }
            foreach (var change in changes)
            {
                RedirectRepository.Remove(change.Item3);
            }
        }

        // ---- Folders ----

        private static bool SameFolder(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Something already exists at the destination (and it isn't the source with different case).</summary>
        private static bool FolderInTheWay(string oldFolder, string newFolder)
        {
            return !SameFolder(oldFolder, newFolder) && (Directory.Exists(newFolder) || File.Exists(newFolder));
        }

        /// <summary>Moves a folder, creating the destination's parents.  A missing source is fine (an empty group has no folder).</summary>
        private static bool TryMoveFolder(string from, string to)
        {
            if (!Directory.Exists(from))
            {
                return true;
            }
            try
            {
                var parent = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                if (SameFolder(from, to))
                {
                    // Directory.Move refuses a change of case only; go through a temporary name.
                    var temp = from.TrimEnd('\\') + ".moving-" + Guid.NewGuid().ToString("N");
                    Directory.Move(from, temp);
                    Directory.Move(temp, to);
                }
                else
                {
                    Directory.Move(from, to);
                }
                return true;
            }
            catch (IOException ex)
            {
                Log.Error(ex, "Move: couldn't move folder {From} to {To}", from, to);
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "Move: couldn't move folder {From} to {To}", from, to);
                return false;
            }
        }
    }
}
