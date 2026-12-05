using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Git
{
    /// <summary>
    /// Creates a repository, and any groups missing from its path, when a user pushes to a path that
    /// doesn't exist yet (the "allow push to create" setting).  For a push to "a/b/c/repo":
    /// <list type="bullet">
    /// <item>a top-level repository needs the existing repository creation permission;</item>
    /// <item>a new top-level group needs permission to create top-level groups, and the pusher becomes its Owner;</item>
    /// <item>new subgroups need Owner on the deepest existing group, and inherit that ownership;</item>
    /// <item>a new repository in an existing group needs Maintainer there.</item>
    /// </list>
    /// Every check runs before anything is created.
    /// </summary>
    public class PushToCreateService
    {
        public const int MaxRepositoryNameLength = 50;

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        /// <summary>Null in Active Directory mode, where only top-level repositories can be created.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        [Dependency]
        public IMembershipService MembershipService { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        /// <summary>Old paths of moved and renamed repositories; null in Active Directory mode.</summary>
        [OptionalDependency]
        public IRepositoryRedirectRepository RedirectRepository { get; set; }

        /// <summary>
        /// The path is the old path of a moved or renamed repository.  Push-to-create never takes
        /// such a path: creating a repository there would delete the redirect and break the old URL
        /// for everyone who still uses it.  (Users who may pull that repository never get here; git
        /// is redirected to it.)
        /// </summary>
        public bool IsOldPath(string fullPath)
        {
            return RedirectRepository != null && !string.IsNullOrEmpty(fullPath) && RedirectRepository.Find(fullPath).HasValue;
        }

        /// <summary>
        /// Creates the repository and returns it, or returns null and logs why it can't.
        /// <paramref name="tokenAllows"/>, for a push made with a personal access token, says whether the
        /// token may create under a group (the deepest existing group of the path; null for the top level).
        /// </summary>
        public RepositoryModel TryCreate(Guid userId, string fullPath, Func<Guid?, bool> tokenAllows = null)
        {
            if (userId == Guid.Empty)
            {
                Log.Warning("PushToCreate: anonymous users can't create '{Path}'", fullPath);
                return null;
            }

            if (IsOldPath(fullPath))
            {
                Log.Warning("PushToCreate: '{Path}' is the old path of a moved or renamed repository; not creating it", fullPath);
                return null;
            }

            string directory;
            try
            {
                directory = PathResolver.GetDirectoryForFullPath(fullPath);
            }
            catch (ArgumentException)
            {
                Log.Warning("PushToCreate: invalid path '{Path}'", fullPath);
                return null;
            }

            var segments = fullPath.Split('/');
            var name = segments.Last();
            var groupSegments = segments.Take(segments.Length - 1).ToArray();

            var repository = new RepositoryModel { Name = name };
            if (!repository.NameIsValid || name.Length > MaxRepositoryNameLength)
            {
                Log.Warning("PushToCreate: can't create '{Path}' - the name is invalid", fullPath);
                return null;
            }
            if (Directory.Exists(directory))
            {
                Log.Warning("PushToCreate: can't create '{Path}' - the folder already exists", fullPath);
                return null;
            }

            Guid? parentId = null;
            var missing = new List<string>();
            if (groupSegments.Length > 0)
            {
                if (GroupRepository == null)
                {
                    Log.Warning("PushToCreate: can't create '{Path}' - groups aren't available", fullPath);
                    return null;
                }
                if (groupSegments.Length > RepositoryGroupRules.MaxDepth)
                {
                    Log.Warning("PushToCreate: can't create '{Path}' - more than {Max} groups deep", fullPath, RepositoryGroupRules.MaxDepth);
                    return null;
                }
                if (groupSegments.Any(s => !RepositoryGroupRules.IsValidPath(s)))
                {
                    Log.Warning("PushToCreate: can't create '{Path}' - a group path is invalid", fullPath);
                    return null;
                }

                // Find the deepest group that already exists.
                var groups = GroupRepository.GetAllGroups();
                int existing = 0;
                foreach (var segment in groupSegments)
                {
                    var group = groups.FirstOrDefault(g => g.ParentId == parentId && string.Equals(g.Path, segment, StringComparison.OrdinalIgnoreCase));
                    if (group == null)
                    {
                        break;
                    }
                    parentId = group.Id;
                    existing++;
                }
                missing.AddRange(groupSegments.Skip(existing));

                // The first new group shares a namespace (and a folder level) with the repositories beside it.
                if (missing.Count > 0 && RepositoryAt(parentId, missing[0]) != null)
                {
                    Log.Warning("PushToCreate: can't create '{Path}' - a repository named '{Name}' is in the way", fullPath, missing[0]);
                    return null;
                }

                bool allowed;
                if (existing == 0)
                {
                    allowed = PermissionService.HasCreateTopLevelGroupPermission(userId);
                }
                else if (missing.Count > 0)
                {
                    allowed = PermissionService.HasGroupPermission(userId, parentId.Value, GroupRole.Owner);
                }
                else
                {
                    allowed = PermissionService.HasGroupPermission(userId, parentId.Value, GroupRole.Maintainer);
                }
                if (!allowed)
                {
                    Log.Warning("PushToCreate: user {UserId} may not create '{Path}'", userId, fullPath);
                    return null;
                }
            }
            else if (!PermissionService.HasCreatePermission(userId))
            {
                Log.Warning("PushToCreate: user {UserId} may not create repositories", userId);
                return null;
            }

            // The repository's own name must not clash with a group beside it.
            if (missing.Count == 0 && GroupRepository != null &&
                GroupRepository.GetChildGroups(parentId).Any(g => string.Equals(g.Path, name, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Warning("PushToCreate: can't create '{Path}' - a group with that name is in the way", fullPath);
                return null;
            }

            if (tokenAllows != null && !tokenAllows(parentId))
            {
                Log.Warning("PushToCreate: the access token of user {UserId} may not create '{Path}'", userId, fullPath);
                return null;
            }

            // All checks passed: create the missing groups, then the repository.
            bool newTopLevel = groupSegments.Length > 0 && parentId == null;
            foreach (var segment in missing)
            {
                var group = new RepositoryGroupModel { Name = segment, Path = segment, ParentId = parentId };
                var result = GroupRepository.Create(group);
                if (result != GroupOperationResult.Success)
                {
                    Log.Warning("PushToCreate: can't create group '{Group}' for '{Path}': {Result}", segment, fullPath, result);
                    return null;
                }
                Log.Information("PushToCreate: created group '{Group}' for '{Path}'", segment, fullPath);
                if (newTopLevel)
                {
                    GroupRepository.SetUserRole(group.Id, userId, GroupRole.Owner);
                    newTopLevel = false;
                }
                parentId = group.Id;
            }

            var user = MembershipService.GetUserModel(userId);
            repository.GroupId = parentId;
            repository.Description = "Auto-created by push for " + user.DisplayName;
            repository.AnonymousAccess = false;
            repository.Administrators = new[] { user };
            if (!RepositoryRepository.Create(repository))
            {
                Log.Warning("PushToCreate: can't create '{Path}' - storing the repository failed", fullPath);
                return null;
            }

            LibGit2Sharp.Repository.Init(PathResolver.GetDirectory(repository), true);
            Log.Information("PushToCreate: '{Path}' created", fullPath);
            return repository;
        }

        private RepositoryModel RepositoryAt(Guid? groupId, string name)
        {
            return RepositoryRepository.GetAllRepositories()
                .FirstOrDefault(r => r.GroupId == groupId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
