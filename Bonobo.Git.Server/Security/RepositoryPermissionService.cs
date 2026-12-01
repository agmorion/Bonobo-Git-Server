using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity;

namespace Bonobo.Git.Server.Security
{
    public class RepositoryPermissionService : IRepositoryPermissionService
    {
        [Dependency]
        public IRepositoryRepository Repository { get; set; }

        [Dependency]
        public IRoleProvider RoleProvider { get; set; }

        [Dependency]
        public ITeamRepository TeamRepository { get; set; }

        /// <summary>
        /// Repository groups exist only with the database (EF) backend.  In Active Directory mode
        /// nothing is registered, this stays null, and group roles simply don't apply.
        /// </summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        public bool HasPermission(Guid userId, string repositoryName, RepositoryAccessLevel requiredLevel)
        {
            var repository = Repository.GetRepository(repositoryName);
            return repository != null && HasPermission(userId, repository.Id, requiredLevel);
        }

        public bool HasPermission(Guid userId, Guid repositoryId, RepositoryAccessLevel requiredLevel)
        {
            var userTeams = TeamRepository.GetTeams(userId);
            return HasPermission(userId, userTeams, IsSystemAdministrator(userId), GroupRoles.Load(GroupRepository, userId, userTeams), Repository.GetRepository(repositoryId), requiredLevel);
        }

        public bool HasCreatePermission(Guid userId)
        {
            if (userId == Guid.Empty)
            {
                // Anonymous users cannot create repos
                return false;
            }

            return IsSystemAdministrator(userId) || UserConfiguration.Current.AllowUserRepositoryCreation;
        }

        public IEnumerable<RepositoryModel> GetAllPermittedRepositories(Guid userId, RepositoryAccessLevel requiredLevel)
        {
            var userIsSystemAdministrator = IsSystemAdministrator(userId);
            var userTeams = TeamRepository.GetTeams(userId);
            var groupRoles = GroupRoles.Load(GroupRepository, userId, userTeams);
            return Repository.GetAllRepositories().Where(repo => HasPermission(userId, userTeams, userIsSystemAdministrator, groupRoles, repo, requiredLevel));
        }

        // ---- Groups ----

        public GroupRole? GetGroupRole(Guid userId, Guid groupId)
        {
            if (userId == Guid.Empty || GroupRepository == null)
            {
                return null;
            }
            if (IsSystemAdministrator(userId))
            {
                return GroupRole.Owner;
            }
            return GroupRoles.Load(GroupRepository, userId, TeamRepository.GetTeams(userId)).RoleIn(groupId);
        }

        public IDictionary<Guid, GroupRole> GetGroupRoles(Guid userId)
        {
            var result = new Dictionary<Guid, GroupRole>();
            if (userId == Guid.Empty || GroupRepository == null)
            {
                return result;
            }
            var groups = GroupRepository.GetAllGroups();
            if (IsSystemAdministrator(userId))
            {
                foreach (var group in groups)
                {
                    result[group.Id] = GroupRole.Owner;
                }
                return result;
            }
            var roles = GroupRoles.Load(GroupRepository, userId, TeamRepository.GetTeams(userId));
            foreach (var group in groups)
            {
                var role = roles.RoleIn(group.Id);
                if (role.HasValue)
                {
                    result[group.Id] = role.Value;
                }
            }
            return result;
        }

        public bool HasGroupPermission(Guid userId, Guid groupId, GroupRole requiredRole)
        {
            var role = GetGroupRole(userId, groupId);
            return role.HasValue && role.Value >= requiredRole;
        }

        public bool HasCreateTopLevelGroupPermission(Guid userId)
        {
            if (userId == Guid.Empty || GroupRepository == null)
            {
                return false;
            }
            return IsSystemAdministrator(userId) || UserConfiguration.Current.AllowUserGroupCreation;
        }

        // ---- Repository checks ----

        private bool HasPermission(Guid userId, IList<TeamModel> userTeams, bool userIsSystemAdministrator, GroupRoles groupRoles,
            RepositoryModel repositoryModel, RepositoryAccessLevel requiredLevel)
        {
            // All users can take advantage of the anonymous permissions
            if (CheckAnonymousPermission(repositoryModel, requiredLevel))
            {
                Log.Verbose(
                    "RepoPerms: Permitting user {UserId} anonymous permission {Permission} on repo {RepositoryName}",
                    userId,
                    requiredLevel,
                    repositoryModel.Name);
                return true;
            }

            if (userId == Guid.Empty)
            {
                // We have no named user
                return false;
            }

            // Named users have more possibilities
            return CheckNamedUserPermission(userId, userTeams, userIsSystemAdministrator, groupRoles, repositoryModel, requiredLevel);
        }

        private bool CheckAnonymousPermission(RepositoryModel repository, RepositoryAccessLevel requiredLevel)
        {
            if (!repository.AnonymousAccess)
            {
                // There's no anon access at all to this repo
                return false;
            }

            switch (requiredLevel)
            {
                case RepositoryAccessLevel.Pull:
                    return true;
                case RepositoryAccessLevel.Push:
                    return repository.AllowAnonymousPush == RepositoryPushMode.Yes || (repository.AllowAnonymousPush == RepositoryPushMode.Global && UserConfiguration.Current.AllowAnonymousPush);
                case RepositoryAccessLevel.Administer:
                    // No anonymous administrators ever
                    return false;
                default:
                    throw new ArgumentOutOfRangeException("requiredLevel", requiredLevel, null);
            }
        }

        private bool CheckNamedUserPermission(Guid userId, IList<TeamModel> userTeams, bool userIsSystemAdministrator, GroupRoles groupRoles, RepositoryModel repository, RepositoryAccessLevel requiredLevel)
        {
            if (userId == Guid.Empty) { throw new ArgumentException("Do not pass anonymous user id", "userId"); }

            bool userIsAnAdministrator = userIsSystemAdministrator || repository.Administrators.Any(x => x.Id == userId);

            // The highest role the user holds on the repository's group or any group above it,
            // directly or through a team.
            var groupRole = repository.GroupId.HasValue ? groupRoles.RoleIn(repository.GroupId.Value) : null;

            Log.Verbose("RepoPerms: Checking user {UserId} (admin? {IsAdmin}, group role {GroupRole}) has permission {Permission} on repo {RepositoryName}",
                userId,
                userIsAnAdministrator,
                groupRole,
                requiredLevel,
                repository.Name);

            switch (requiredLevel)
            {
                case RepositoryAccessLevel.Pull:
                    return userIsAnAdministrator ||
                        UserIsARepoUser(userId, repository) ||
                        UserIsATeamMember(userTeams, repository) ||
                        groupRole >= GroupRole.Reporter;
                case RepositoryAccessLevel.Push:
                    return userIsAnAdministrator ||
                        UserIsARepoUser(userId, repository) ||
                        UserIsATeamMember(userTeams, repository) ||
                        groupRole >= GroupRole.Developer;
                case RepositoryAccessLevel.Administer:
                    return userIsAnAdministrator ||
                        groupRole >= GroupRole.Maintainer;
                default:
                    throw new ArgumentOutOfRangeException("requiredLevel", requiredLevel, null);
            }
        }

        private static bool UserIsARepoUser(Guid userId, RepositoryModel repository)
        {
            return repository.Users.Any(x => x.Id == userId);
        }

        private static bool UserIsATeamMember(IList<TeamModel> userTeams, RepositoryModel repository)
        {
            return userTeams
                .Any(x => repository.Teams.Select(y => y.Name).Contains(x.Name, StringComparer.OrdinalIgnoreCase));
        }

        private bool IsSystemAdministrator(Guid userId)
        {
            return RoleProvider.GetRolesForUser(userId).Contains(Definitions.Roles.Administrator);
        }

        /// <summary>
        /// A user's group roles, loaded once per check (or once for a whole repository list): the
        /// grants to the user and their teams, plus each group's parent so roles can be inherited.
        /// </summary>
        private class GroupRoles
        {
            private static readonly GroupRoles None = new GroupRoles(new Dictionary<Guid, GroupRole>(), new Dictionary<Guid, Guid?>());

            private readonly Dictionary<Guid, GroupRole> _granted;   // highest role granted directly on each group
            private readonly Dictionary<Guid, Guid?> _parents;

            private GroupRoles(Dictionary<Guid, GroupRole> granted, Dictionary<Guid, Guid?> parents)
            {
                _granted = granted;
                _parents = parents;
            }

            public static GroupRoles Load(IRepositoryGroupRepository groups, Guid userId, IEnumerable<TeamModel> userTeams)
            {
                if (groups == null || userId == Guid.Empty)
                {
                    return None;
                }
                var grants = groups.GetGrants(userId, (userTeams ?? Enumerable.Empty<TeamModel>()).Select(t => t.Id));
                if (grants.Count == 0)
                {
                    return None;
                }
                var granted = grants.GroupBy(g => g.GroupId).ToDictionary(g => g.Key, g => g.Max(x => x.Role));
                var parents = groups.GetAllGroups().ToDictionary(g => g.Id, g => g.ParentId);
                return new GroupRoles(granted, parents);
            }

            /// <summary>The highest role on the group or any of its ancestors, or null.</summary>
            public GroupRole? RoleIn(Guid groupId)
            {
                GroupRole? best = null;
                Guid? current = groupId;
                // The depth guard protects against a corrupt parent chain looping forever.
                for (int depth = 0; current.HasValue && depth <= RepositoryGroupRules.MaxDepth; depth++)
                {
                    GroupRole role;
                    if (_granted.TryGetValue(current.Value, out role) && (best == null || role > best))
                    {
                        best = role;
                    }
                    Guid? parent;
                    current = _parents.TryGetValue(current.Value, out parent) ? parent : null;
                }
                return best;
            }
        }
    }
}
