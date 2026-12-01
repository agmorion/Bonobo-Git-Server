using System;
using System.Collections.Generic;
using Bonobo.Git.Server.Models;

namespace Bonobo.Git.Server.Data
{
    /// <summary>
    /// Storage for repository groups and the roles users and teams hold on them.  Only the database
    /// (EF) backend implements this; groups are not available in Active Directory mode.
    /// This layer enforces the data rules (valid and unique paths, depth limit, no cycles, delete only
    /// when empty).  Permission checks and moving folders on disk belong to the layers above.
    /// </summary>
    public interface IRepositoryGroupRepository
    {
        IList<RepositoryGroupModel> GetAllGroups();
        RepositoryGroupModel GetGroup(Guid id);
        /// <summary>Direct subgroups of a group, or the top-level groups when parentId is null.</summary>
        IList<RepositoryGroupModel> GetChildGroups(Guid? parentId);
        /// <summary>The group's chain from the top-level group down to the group itself.</summary>
        IList<RepositoryGroupModel> GetAncestry(Guid id);
        /// <summary>The group's full path, e.g. "tools/build", or null if it doesn't exist.</summary>
        string GetFullPath(Guid id);
        /// <summary>Finds a group by its full path, case-insensitively.</summary>
        RepositoryGroupModel GetGroupByPath(string fullPath);

        /// <summary>Creates the group; a new id is assigned when model.Id is empty.</summary>
        GroupOperationResult Create(RepositoryGroupModel model);
        /// <summary>Updates name, path and description.  Use <see cref="Move"/> to change the parent.</summary>
        GroupOperationResult Update(RepositoryGroupModel model);
        GroupOperationResult Move(Guid id, Guid? newParentId);
        GroupOperationResult Delete(Guid id);

        IList<GroupMemberModel> GetUserRoles(Guid groupId);
        IList<GroupMemberModel> GetTeamRoles(Guid groupId);
        /// <summary>Sets a user's role on a group; null removes it.  Returns false if the group or user doesn't exist.</summary>
        bool SetUserRole(Guid groupId, Guid userId, GroupRole? role);
        /// <summary>Sets a team's role on a group; null removes it.  Returns false if the group or team doesn't exist.</summary>
        bool SetTeamRole(Guid groupId, Guid teamId, GroupRole? role);
        /// <summary>All roles granted on groups to the user directly or to any of the given teams.</summary>
        IList<GroupRoleGrant> GetGrants(Guid userId, IEnumerable<Guid> teamIds);
    }

    /// <summary>Old repository paths that redirect to the repository's current location.</summary>
    public interface IRepositoryRedirectRepository
    {
        /// <summary>Records an old path for a repository, replacing any existing redirect for that path.</summary>
        void Add(string oldPath, Guid repositoryId);
        /// <summary>The repository an old path redirects to, or null.</summary>
        Guid? Find(string path);
        IList<RepositoryRedirectModel> GetForRepository(Guid repositoryId);
        void Remove(string path);
    }
}
