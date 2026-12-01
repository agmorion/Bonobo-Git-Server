using System;
using System.Collections.Generic;
using System.Linq;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Unity;

namespace Bonobo.Git.Server.Security
{
    /// <summary>
    /// Builds the group tree a user may see.  A group is visible when the user has a role on it
    /// (directly, through a team, or inherited from a parent group), or when it contains, at any
    /// depth, a repository the user can pull.  The parents of a visible group are therefore always
    /// visible, so the tree stays connected.  Only repositories the user can pull are listed.
    /// </summary>
    public class GroupTreeBuilder
    {
        /// <summary>Optional so that controllers using this still resolve in Active Directory mode (they then answer 404).</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        /// <summary>Visible groups by id, each with its visible subgroups and repositories.</summary>
        public IDictionary<Guid, GroupTreeNode> Build(Guid userId)
        {
            var groups = GroupRepository.GetAllGroups();
            var roles = PermissionService.GetGroupRoles(userId);
            var nodes = groups.ToDictionary(g => g.Id, g => new GroupTreeNode
            {
                Group = g,
                Role = roles.TryGetValue(g.Id, out var role) ? role : (GroupRole?)null,
            });

            foreach (var node in nodes.Values)
            {
                node.FullPath = FullPath(nodes, node);
            }

            foreach (var repository in PermissionService.GetAllPermittedRepositories(userId, RepositoryAccessLevel.Pull))
            {
                if (repository.GroupId.HasValue && nodes.TryGetValue(repository.GroupId.Value, out var parent))
                {
                    parent.Repositories.Add(new GroupTreeRepository
                    {
                        Id = repository.Id,
                        Name = repository.Name,
                        Description = repository.Description,
                        Logo = repository.Logo,
                    });
                }
            }

            // Mark visible groups and everything above them.
            var visible = new HashSet<Guid>();
            foreach (var node in nodes.Values.Where(n => n.Role.HasValue || n.Repositories.Count > 0))
            {
                for (Guid? id = node.Group.Id; id.HasValue && nodes.ContainsKey(id.Value) && visible.Add(id.Value); id = nodes[id.Value].Group.ParentId)
                {
                }
            }

            foreach (var node in nodes.Values.Where(n => visible.Contains(n.Group.Id)).OrderBy(n => n.Group.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (node.Group.ParentId.HasValue && nodes.TryGetValue(node.Group.ParentId.Value, out var parent))
                {
                    parent.Subgroups.Add(node);
                }
                node.Repositories.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            }

            return nodes.Where(n => visible.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value);
        }

        /// <summary>The visible top-level groups, sorted by name.</summary>
        public static List<GroupTreeNode> TopLevel(IDictionary<Guid, GroupTreeNode> tree)
        {
            return tree.Values.Where(n => !n.Group.ParentId.HasValue)
                .OrderBy(n => n.Group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static string FullPath(IDictionary<Guid, GroupTreeNode> nodes, GroupTreeNode node)
        {
            var parts = new List<string>();
            var seen = new HashSet<Guid>();
            for (var current = node; current != null && seen.Add(current.Group.Id);
                 current = current.Group.ParentId.HasValue && nodes.ContainsKey(current.Group.ParentId.Value) ? nodes[current.Group.ParentId.Value] : null)
            {
                parts.Insert(0, current.Group.Path);
            }
            return string.Join("/", parts);
        }
    }
}
