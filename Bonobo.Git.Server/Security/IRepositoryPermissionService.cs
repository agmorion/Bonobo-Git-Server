using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using Bonobo.Git.Server.Models;

namespace Bonobo.Git.Server.Security
{
    public enum RepositoryAccessLevel
    {
        /// <summary>
        /// User can read or clone a repository
        /// </summary>
        Pull,
        /// <summary>
        /// User can push to a repository
        /// </summary>
        Push,
        /// <summary>
        /// User can change repository settings
        /// </summary>
        Administer
    }

    public interface IRepositoryPermissionService
    {
        // Used by bonobo
        bool HasPermission(Guid userId, Guid repositoryId, RepositoryAccessLevel requiredLevel);
        bool HasCreatePermission(Guid userId);
        IEnumerable<RepositoryModel> GetAllPermittedRepositories(Guid userId, RepositoryAccessLevel requiredLevel);

        // Used by git clients as they don't have the GUID of the project
        bool HasPermission(Guid userId, string repositoryName, RepositoryAccessLevel requiredLevel);

        // Repository groups.  Roles are inherited from parent groups; system administrators are Owner everywhere.
        /// <summary>The user's effective role on a group, or null if they have none.</summary>
        Data.GroupRole? GetGroupRole(Guid userId, Guid groupId);
        /// <summary>The user's effective role on every group where they have one.</summary>
        System.Collections.Generic.IDictionary<Guid, Data.GroupRole> GetGroupRoles(Guid userId);
        bool HasGroupPermission(Guid userId, Guid groupId, Data.GroupRole requiredRole);
        /// <summary>System administrators always; other named users when AllowUserGroupCreation is set.</summary>
        bool HasCreateTopLevelGroupPermission(Guid userId);
    }
}