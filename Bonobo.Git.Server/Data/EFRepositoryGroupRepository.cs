using System;
using System.Collections.Generic;
using System.Data.Entity.Core;
using System.Data.Entity.Infrastructure;
using System.Linq;
using Bonobo.Git.Server.Models;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Data
{
    public class EFRepositoryGroupRepository : IRepositoryGroupRepository
    {
        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        // ---- Queries ----
        // Tree operations load all groups: a server has few groups, and this keeps path matching
        // case-insensitive in code, independent of the database provider's collation.

        public IList<RepositoryGroupModel> GetAllGroups()
        {
            using (var db = CreateContext())
            {
                return LoadAll(db).Values.ToList();
            }
        }

        public RepositoryGroupModel GetGroup(Guid id)
        {
            using (var db = CreateContext())
            {
                var group = db.RepositoryGroups.FirstOrDefault(g => g.Id == id);
                return group == null ? null : ToModel(group);
            }
        }

        public IList<RepositoryGroupModel> GetChildGroups(Guid? parentId)
        {
            return GetAllGroups().Where(g => g.ParentId == parentId).OrderBy(g => g.Name).ToList();
        }

        public IList<RepositoryGroupModel> GetAncestry(Guid id)
        {
            using (var db = CreateContext())
            {
                return Ancestry(LoadAll(db), id);
            }
        }

        public string GetFullPath(Guid id)
        {
            var chain = GetAncestry(id);
            return chain.Count == 0 ? null : string.Join("/", chain.Select(g => g.Path));
        }

        public RepositoryGroupModel GetGroupByPath(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }
            var groups = GetAllGroups();
            RepositoryGroupModel current = null;
            foreach (var segment in fullPath.Trim('/').Split('/'))
            {
                var parentId = current?.Id;
                current = groups.FirstOrDefault(g => g.ParentId == parentId && string.Equals(g.Path, segment, StringComparison.OrdinalIgnoreCase));
                if (current == null)
                {
                    return null;
                }
            }
            return current;
        }

        // ---- Changes ----

        public GroupOperationResult Create(RepositoryGroupModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (!RepositoryGroupRules.IsValidPath(model.Path)) return GroupOperationResult.InvalidPath;

            using (var db = CreateContext())
            {
                var groups = LoadAll(db);
                if (model.ParentId.HasValue)
                {
                    if (!groups.ContainsKey(model.ParentId.Value)) return GroupOperationResult.ParentNotFound;
                    if (Ancestry(groups, model.ParentId.Value).Count + 1 > RepositoryGroupRules.MaxDepth) return GroupOperationResult.TooDeep;
                }
                if (PathInUse(db, groups, model.ParentId, model.Path, null)) return GroupOperationResult.PathInUse;

                if (model.Id == Guid.Empty)
                {
                    model.Id = Guid.NewGuid();
                }
                db.RepositoryGroups.Add(new RepositoryGroup
                {
                    Id = model.Id,
                    Name = string.IsNullOrWhiteSpace(model.Name) ? model.Path : model.Name,
                    Path = model.Path,
                    Description = model.Description,
                    ParentId = model.ParentId,
                    Logo = model.Logo,
                });
                return Save(db, "create", model.Path);
            }
        }

        public GroupOperationResult Update(RepositoryGroupModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (!RepositoryGroupRules.IsValidPath(model.Path)) return GroupOperationResult.InvalidPath;

            using (var db = CreateContext())
            {
                var group = db.RepositoryGroups.FirstOrDefault(g => g.Id == model.Id);
                if (group == null) return GroupOperationResult.NotFound;
                if (PathInUse(db, LoadAll(db), group.ParentId, model.Path, group.Id)) return GroupOperationResult.PathInUse;

                group.Name = string.IsNullOrWhiteSpace(model.Name) ? model.Path : model.Name;
                group.Path = model.Path;
                group.Description = model.Description;
                if (model.Logo != null)
                {
                    group.Logo = model.Logo;
                }
                if (model.RemoveLogo)
                {
                    group.Logo = null;
                }
                return Save(db, "update", model.Path);
            }
        }

        public GroupOperationResult Move(Guid id, Guid? newParentId)
        {
            using (var db = CreateContext())
            {
                var groups = LoadAll(db);
                if (!groups.ContainsKey(id)) return GroupOperationResult.NotFound;
                var group = groups[id];
                if (group.ParentId == newParentId) return GroupOperationResult.Success;

                int newDepth = 1;
                if (newParentId.HasValue)
                {
                    if (!groups.ContainsKey(newParentId.Value)) return GroupOperationResult.ParentNotFound;
                    var targetChain = Ancestry(groups, newParentId.Value);
                    if (targetChain.Any(g => g.Id == id)) return GroupOperationResult.WouldCreateCycle;
                    newDepth = targetChain.Count + 1;
                }
                if (newDepth - 1 + SubtreeHeight(groups, id) > RepositoryGroupRules.MaxDepth) return GroupOperationResult.TooDeep;
                if (PathInUse(db, groups, newParentId, group.Path, id)) return GroupOperationResult.PathInUse;

                var entity = db.RepositoryGroups.First(g => g.Id == id);
                entity.ParentId = newParentId;
                return Save(db, "move", group.Path);
            }
        }

        public GroupOperationResult Delete(Guid id)
        {
            using (var db = CreateContext())
            {
                var group = db.RepositoryGroups.FirstOrDefault(g => g.Id == id);
                if (group == null) return GroupOperationResult.NotFound;
                if (db.RepositoryGroups.Any(g => g.ParentId == id) || db.Repositories.Any(r => r.GroupId == id))
                {
                    return GroupOperationResult.NotEmpty;
                }
                // Remove role rows explicitly: SQLite doesn't enforce the ON DELETE CASCADE.
                db.UserRepositoryGroupRoles.RemoveRange(db.UserRepositoryGroupRoles.Where(r => r.GroupId == id));
                db.TeamRepositoryGroupRoles.RemoveRange(db.TeamRepositoryGroupRoles.Where(r => r.GroupId == id));
                CiCleanup.DeleteForGroup(db, id);
                AccessTokenCleanup.DeleteForGroup(db, id);
                db.RepositoryGroups.Remove(group);
                return Save(db, "delete", group.Path);
            }
        }

        // ---- Roles ----

        public IList<GroupMemberModel> GetUserRoles(Guid groupId)
        {
            using (var db = CreateContext())
            {
                return db.UserRepositoryGroupRoles.Where(r => r.GroupId == groupId)
                    .Select(r => new { r.GroupId, r.UserId, r.User.Username, r.Role }).ToList()
                    .Select(r => new GroupMemberModel { GroupId = r.GroupId, MemberId = r.UserId, Name = r.Username, Role = r.Role })
                    .OrderBy(m => m.Name).ToList();
            }
        }

        public IList<GroupMemberModel> GetTeamRoles(Guid groupId)
        {
            using (var db = CreateContext())
            {
                return db.TeamRepositoryGroupRoles.Where(r => r.GroupId == groupId)
                    .Select(r => new { r.GroupId, r.TeamId, r.Team.Name, r.Role }).ToList()
                    .Select(r => new GroupMemberModel { GroupId = r.GroupId, MemberId = r.TeamId, Name = r.Name, Role = r.Role })
                    .OrderBy(m => m.Name).ToList();
            }
        }

        public bool SetUserRole(Guid groupId, Guid userId, GroupRole? role)
        {
            using (var db = CreateContext())
            {
                if (!db.RepositoryGroups.Any(g => g.Id == groupId) || !db.Users.Any(u => u.Id == userId))
                {
                    return false;
                }
                var existing = db.UserRepositoryGroupRoles.FirstOrDefault(r => r.GroupId == groupId && r.UserId == userId);
                if (role == null)
                {
                    if (existing != null) db.UserRepositoryGroupRoles.Remove(existing);
                }
                else if (existing != null)
                {
                    existing.Role = role.Value;
                }
                else
                {
                    db.UserRepositoryGroupRoles.Add(new UserRepositoryGroupRole { GroupId = groupId, UserId = userId, Role = role.Value });
                }
                db.SaveChanges();
                return true;
            }
        }

        public bool SetTeamRole(Guid groupId, Guid teamId, GroupRole? role)
        {
            using (var db = CreateContext())
            {
                if (!db.RepositoryGroups.Any(g => g.Id == groupId) || !db.Teams.Any(t => t.Id == teamId))
                {
                    return false;
                }
                var existing = db.TeamRepositoryGroupRoles.FirstOrDefault(r => r.GroupId == groupId && r.TeamId == teamId);
                if (role == null)
                {
                    if (existing != null) db.TeamRepositoryGroupRoles.Remove(existing);
                }
                else if (existing != null)
                {
                    existing.Role = role.Value;
                }
                else
                {
                    db.TeamRepositoryGroupRoles.Add(new TeamRepositoryGroupRole { GroupId = groupId, TeamId = teamId, Role = role.Value });
                }
                db.SaveChanges();
                return true;
            }
        }

        public IList<GroupRoleGrant> GetGrants(Guid userId, IEnumerable<Guid> teamIds)
        {
            var teams = (teamIds ?? Enumerable.Empty<Guid>()).ToList();
            using (var db = CreateContext())
            {
                var grants = db.UserRepositoryGroupRoles.Where(r => r.UserId == userId)
                    .Select(r => new GroupRoleGrant { GroupId = r.GroupId, Role = r.Role }).ToList();
                if (teams.Count > 0)
                {
                    grants.AddRange(db.TeamRepositoryGroupRoles.Where(r => teams.Contains(r.TeamId))
                        .Select(r => new GroupRoleGrant { GroupId = r.GroupId, Role = r.Role }));
                }
                return grants;
            }
        }

        // ---- Helpers ----

        private static Dictionary<Guid, RepositoryGroupModel> LoadAll(BonoboGitServerContext db)
        {
            return db.RepositoryGroups.ToList().Select(ToModel).ToDictionary(g => g.Id);
        }

        private static RepositoryGroupModel ToModel(RepositoryGroup g)
        {
            return new RepositoryGroupModel { Id = g.Id, Name = g.Name, Path = g.Path, Description = g.Description, ParentId = g.ParentId, Logo = g.Logo };
        }

        /// <summary>Chain from the top-level group down to <paramref name="id"/>; empty if it doesn't exist.</summary>
        private static IList<RepositoryGroupModel> Ancestry(IDictionary<Guid, RepositoryGroupModel> groups, Guid id)
        {
            var chain = new List<RepositoryGroupModel>();
            Guid? current = id;
            while (current.HasValue && groups.ContainsKey(current.Value) && chain.Count <= RepositoryGroupRules.MaxDepth + 1)
            {
                var group = groups[current.Value];
                chain.Insert(0, group);
                current = group.ParentId;
            }
            return chain;
        }

        /// <summary>Levels in the subtree rooted at <paramref name="id"/>, counting the group itself.</summary>
        private static int SubtreeHeight(IDictionary<Guid, RepositoryGroupModel> groups, Guid id)
        {
            var children = groups.Values.Where(g => g.ParentId == id).ToList();
            return 1 + (children.Count == 0 ? 0 : children.Max(c => SubtreeHeight(groups, c.Id)));
        }

        /// <summary>
        /// Groups and repositories at one level share a namespace (both are folders on disk), so a path
        /// is in use if a sibling group or a repository in the same parent has that name.
        /// </summary>
        private static bool PathInUse(BonoboGitServerContext db, IDictionary<Guid, RepositoryGroupModel> groups, Guid? parentId, string path, Guid? ignoreGroupId)
        {
            if (groups.Values.Any(g => g.ParentId == parentId && g.Id != ignoreGroupId && string.Equals(g.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            var repositoryNames = parentId.HasValue
                ? db.Repositories.Where(r => r.GroupId == parentId.Value).Select(r => r.Name).ToList()
                : db.Repositories.Where(r => r.GroupId == null).Select(r => r.Name).ToList();
            return repositoryNames.Any(n => string.Equals(n, path, StringComparison.OrdinalIgnoreCase));
        }

        private static GroupOperationResult Save(BonoboGitServerContext db, string operation, string path)
        {
            try
            {
                db.SaveChanges();
                return GroupOperationResult.Success;
            }
            catch (Exception ex) when (ex is DbUpdateException || ex is UpdateException)
            {
                // A unique index caught a duplicate path that slipped past the check above (e.g. a race).
                Log.Error(ex, "Failed to {Operation} repository group {Path}", operation, path);
                return GroupOperationResult.PathInUse;
            }
        }
    }

    public class EFRepositoryRedirectRepository : IRepositoryRedirectRepository
    {
        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        public void Add(string oldPath, Guid repositoryId)
        {
            var key = Normalize(oldPath);
            using (var db = CreateContext())
            {
                var existing = db.RepositoryRedirects.FirstOrDefault(r => r.OldPath == key);
                if (existing != null)
                {
                    existing.RepositoryId = repositoryId;
                    existing.Created = DateTime.UtcNow;
                }
                else
                {
                    db.RepositoryRedirects.Add(new RepositoryRedirect { OldPath = key, RepositoryId = repositoryId, Created = DateTime.UtcNow });
                }
                db.SaveChanges();
            }
        }

        public Guid? Find(string path)
        {
            var key = Normalize(path);
            using (var db = CreateContext())
            {
                return db.RepositoryRedirects.Where(r => r.OldPath == key).Select(r => (Guid?)r.RepositoryId).FirstOrDefault();
            }
        }

        public IList<RepositoryRedirectModel> GetForRepository(Guid repositoryId)
        {
            using (var db = CreateContext())
            {
                return db.RepositoryRedirects.Where(r => r.RepositoryId == repositoryId).ToList()
                    .Select(r => new RepositoryRedirectModel { OldPath = r.OldPath, RepositoryId = r.RepositoryId, Created = r.Created })
                    .OrderBy(r => r.OldPath).ToList();
            }
        }

        public void Remove(string path)
        {
            var key = Normalize(path);
            using (var db = CreateContext())
            {
                var existing = db.RepositoryRedirects.FirstOrDefault(r => r.OldPath == key);
                if (existing != null)
                {
                    db.RepositoryRedirects.Remove(existing);
                    db.SaveChanges();
                }
            }
        }

        /// <summary>Redirect paths are stored lower-case, without slashes at either end or a ".git" suffix.</summary>
        public static string Normalize(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            var p = path.Trim().Trim('/');
            if (p.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                p = p.Substring(0, p.Length - 4);
            }
            return p.ToLowerInvariant();
        }
    }
}
