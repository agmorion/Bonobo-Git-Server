using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Models;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Mvc;

namespace Bonobo.Git.Server.Data.Update
{
    /// <summary>
    /// Adds repositories that exist in the repositories folder but not in the database, e.g. ones
    /// copied there by hand.  Group folders are searched too: a repository found at
    /// "tools/build/scripts" is added to group "tools/build", and any missing groups are created
    /// (without members, so only system administrators can reach them at first).
    /// </summary>
    public class RepositorySynchronizer
    {
        public IRepositoryRepository RepositoryRepository { get; set; }

        /// <summary>Null in Active Directory mode, where only the top level is searched.</summary>
        public IRepositoryGroupRepository GroupRepository { get; set; }

        public Func<string> RepositoriesRoot { get; set; } = () => UserConfiguration.Current.Repositories;

        public RepositorySynchronizer()
        {
            RepositoryRepository = DependencyResolver.Current.GetService<IRepositoryRepository>();
            try
            {
                GroupRepository = DependencyResolver.Current.GetService<IRepositoryGroupRepository>();
            }
            catch (Exception)
            {
                GroupRepository = null;
            }
        }

        public RepositorySynchronizer(IRepositoryRepository repositories, IRepositoryGroupRepository groups, Func<string> root)
        {
            RepositoryRepository = repositories;
            GroupRepository = groups;
            RepositoriesRoot = root;
        }

        public virtual void Run()
        {
            CheckForNewRepositories();
        }

        private void CheckForNewRepositories()
        {
            var root = RepositoriesRoot();
            if (!Directory.Exists(root))
            {
                // We don't want an exception if the repo dir no longer exists,
                // as this would make it impossible to start the server
                return;
            }

            var maxGroupDepth = GroupRepository == null ? 0 : RepositoryGroupRules.MaxDepth;
            foreach (var fullPath in FindRepositories(root, null, 0, maxGroupDepth))
            {
                try
                {
                    AddIfMissing(fullPath);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Synchronizer: failed to add '{Path}'", fullPath);
                }
            }
        }

        /// <summary>Full paths of the git repositories below a folder.  Repositories aren't searched inside.</summary>
        private static IEnumerable<string> FindRepositories(string directory, string groupPath, int depth, int maxGroupDepth)
        {
            foreach (var subdirectory in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(subdirectory);
                var fullPath = groupPath == null ? name : groupPath + "/" + name;
                if (LibGit2Sharp.Repository.IsValid(subdirectory))
                {
                    yield return fullPath;
                }
                else if (depth < maxGroupDepth && RepositoryGroupRules.IsValidPath(name))
                {
                    foreach (var found in FindRepositories(subdirectory, fullPath, depth + 1, maxGroupDepth))
                    {
                        yield return found;
                    }
                }
            }
        }

        private void AddIfMissing(string fullPath)
        {
            if (RepositoryRepository.GetRepository(fullPath) != null)
            {
                return;
            }

            var segments = fullPath.Split('/');
            var repository = new RepositoryModel
            {
                Id = Guid.NewGuid(),
                Name = segments.Last(),
                Description = "Discovered in file system.",
                AnonymousAccess = false,
                Users = new UserModel[0],
                Teams = new TeamModel[0],
                Administrators = new UserModel[0],
            };
            if (!repository.NameIsValid)
            {
                return;
            }

            // Find or create the groups along the path.
            Guid? parentId = null;
            foreach (var segment in segments.Take(segments.Length - 1))
            {
                var group = GroupRepository.GetChildGroups(parentId)
                    .FirstOrDefault(g => string.Equals(g.Path, segment, StringComparison.OrdinalIgnoreCase));
                if (group == null)
                {
                    group = new RepositoryGroupModel { Name = segment, Path = segment, ParentId = parentId };
                    var result = GroupRepository.Create(group);
                    if (result != GroupOperationResult.Success)
                    {
                        Log.Warning("Synchronizer: can't create group '{Group}' for '{Path}': {Result}", segment, fullPath, result);
                        return;
                    }
                    Log.Information("Synchronizer: created group '{Group}' for '{Path}'", segment, fullPath);
                }
                parentId = group.Id;
            }

            // A group of the same name at that level would share the folder.
            if (GroupRepository != null && GroupRepository.GetChildGroups(parentId)
                    .Any(g => string.Equals(g.Path, repository.Name, StringComparison.OrdinalIgnoreCase)))
            {
                Log.Warning("Synchronizer: '{Path}' has the same path as a group, not added", fullPath);
                return;
            }

            repository.GroupId = parentId;
            if (RepositoryRepository.Create(repository))
            {
                Log.Information("Synchronizer: added '{Path}' found in the repositories folder", fullPath);
            }
        }
    }
}
