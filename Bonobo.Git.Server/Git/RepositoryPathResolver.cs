using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Unity;

namespace Bonobo.Git.Server.Git
{
    /// <summary>
    /// The one place that knows where a repository lives.  A repository's full path is its group
    /// path plus its name ("tools/build/scripts"), or just its name for a top-level repository.
    /// The same full path is used in git URLs and, below the configured repositories folder, on disk.
    /// </summary>
    public interface IRepositoryPathResolver
    {
        /// <summary>Full path with '/' separators, e.g. "tools/build/scripts".</summary>
        string GetFullPath(RepositoryModel repository);

        /// <summary>The repository's folder on disk.</summary>
        string GetDirectory(RepositoryModel repository);

        /// <summary>The folder on disk for a full path such as one taken from a git URL.</summary>
        /// <exception cref="ArgumentException">The path is empty or has an invalid segment.</exception>
        string GetDirectoryForFullPath(string fullPath);

        /// <summary>Whether a full path maps to a usable folder: valid segments and not too long.</summary>
        bool IsUsable(string fullPath);

        /// <summary>
        /// Every group's full path by id, loaded at once.  Pass it to GetFullPath when building many
        /// repositories' paths, e.g. for a list, so the groups are read only once.
        /// </summary>
        IDictionary<Guid, string> GetGroupPaths();

        /// <summary>The full path, using group paths from <see cref="GetGroupPaths"/>.</summary>
        string GetFullPath(RepositoryModel repository, IDictionary<Guid, string> groupPaths);
    }

    public class RepositoryPathResolver : IRepositoryPathResolver
    {
        /// <summary>Null in Active Directory mode, where repositories have no groups.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        /// <summary>
        /// The repositories folder.  Read on every call, because an administrator can change it on
        /// the settings page while the application runs.
        /// </summary>
        public Func<string> RepositoriesRoot { get; set; } = () => UserConfiguration.Current.Repositories;

        public string GetFullPath(RepositoryModel repository)
        {
            if (repository == null) throw new ArgumentNullException(nameof(repository));
            if (!repository.GroupId.HasValue)
            {
                return repository.Name;
            }
            var groupPath = GroupRepository?.GetFullPath(repository.GroupId.Value);
            if (groupPath == null)
            {
                throw new InvalidOperationException(string.Format("Repository '{0}' belongs to group {1}, which can't be found", repository.Name, repository.GroupId));
            }
            return groupPath + "/" + repository.Name;
        }

        public IDictionary<Guid, string> GetGroupPaths()
        {
            var result = new Dictionary<Guid, string>();
            if (GroupRepository == null)
            {
                return result;
            }
            var groups = GroupRepository.GetAllGroups().ToDictionary(g => g.Id);
            foreach (var group in groups.Values)
            {
                var parts = new List<string>();
                var seen = new HashSet<Guid>();
                for (var current = group; current != null && seen.Add(current.Id);
                     current = current.ParentId.HasValue && groups.ContainsKey(current.ParentId.Value) ? groups[current.ParentId.Value] : null)
                {
                    parts.Insert(0, current.Path);
                }
                result[group.Id] = string.Join("/", parts);
            }
            return result;
        }

        public string GetFullPath(RepositoryModel repository, IDictionary<Guid, string> groupPaths)
        {
            if (repository == null) throw new ArgumentNullException(nameof(repository));
            if (!repository.GroupId.HasValue)
            {
                return repository.Name;
            }
            string groupPath;
            return groupPaths != null && groupPaths.TryGetValue(repository.GroupId.Value, out groupPath)
                ? groupPath + "/" + repository.Name
                : GetFullPath(repository);
        }

        public string GetDirectory(RepositoryModel repository)
        {
            return GetDirectoryForFullPath(GetFullPath(repository));
        }

        public string GetDirectoryForFullPath(string fullPath)
        {
            return Combine(RepositoriesRoot(), fullPath);
        }

        /// <summary>
        /// Joins the repositories folder and a '/'-separated full path, refusing anything that could
        /// point outside the folder: empty segments, "." or "..", drive or path separators, and
        /// characters Windows doesn't allow in file names.
        /// </summary>
        public static string Combine(string root, string fullPath)
        {
            if (string.IsNullOrEmpty(root)) throw new ArgumentException("The repositories folder is not configured", nameof(root));
            if (string.IsNullOrWhiteSpace(fullPath)) throw new ArgumentException("Empty repository path", nameof(fullPath));

            var segments = fullPath.Split('/');
            var invalid = Path.GetInvalidFileNameChars();
            foreach (var segment in segments)
            {
                if (segment.Length == 0 || segment == "." || segment == ".." || segment.Trim() != segment ||
                    segment.IndexOfAny(invalid) >= 0 || segment.Contains(Path.DirectorySeparatorChar) || segment.Contains(Path.AltDirectorySeparatorChar))
                {
                    throw new ArgumentException(string.Format("Invalid repository path '{0}'", fullPath), nameof(fullPath));
                }
            }

            var result = Path.Combine(new[] { root }.Concat(segments).ToArray());

            string rootFull, resultFull;
            try
            {
                rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                resultFull = Path.GetFullPath(result);
            }
            catch (PathTooLongException)
            {
                throw new ArgumentException(string.Format("Repository path '{0}' is too long", fullPath), nameof(fullPath));
            }
            if (resultFull.Length > MaxDirectoryLength)
            {
                throw new ArgumentException(string.Format("Repository path '{0}' is too long", fullPath), nameof(fullPath));
            }

            // Belt and braces: the result must stay below the root.
            if (!resultFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(string.Format("Invalid repository path '{0}'", fullPath), nameof(fullPath));
            }
            return result;
        }

        /// <summary>
        /// The longest folder a repository or group may have, including the repositories folder.
        /// Windows paths are limited to 260 characters (the application doesn't opt in to long
        /// paths), and git needs about 65 more for its own files, e.g. objects\pack\pack-{40 hex}.idx.
        /// </summary>
        public const int MaxDirectoryLength = 180;

        /// <summary>Whether a full path maps to a usable folder (valid segments, not too long).</summary>
        public bool IsUsable(string fullPath)
        {
            try
            {
                GetDirectoryForFullPath(fullPath);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
