using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Mvc;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Serilog;

namespace Bonobo.Git.Server.Data.Update
{
    /// <summary>
    /// Turns the old free-text repository "Group" labels into real top-level groups, once, at
    /// startup.  For each label (compared case-insensitively) it uses a top-level group with that
    /// name or path if one exists, and otherwise creates one, with the label as its name and a path
    /// made from the label.  Each labelled repository is then moved into its group like any other
    /// move, so its folder moves and its old git URL redirects to the new one.
    /// No memberships are created: repositories keep their own users, teams and administrators, so
    /// nobody gains or loses access.  A converted repository's label is cleared (the log records
    /// it), so the step only ever touches repositories that still have a label and no group; one
    /// that can't be moved keeps its label and is tried again at the next start.
    /// </summary>
    public class GroupLabelConverter
    {
        public IRepositoryRepository RepositoryRepository { get; set; }
        public IRepositoryGroupRepository GroupRepository { get; set; }
        public RepositoryMoveService Mover { get; set; }

        /// <summary>Uses the application's registered services; does nothing in Active Directory mode.</summary>
        public static void RunAtStartup()
        {
            IRepositoryGroupRepository groups;
            try
            {
                groups = DependencyResolver.Current.GetService<IRepositoryGroupRepository>();
            }
            catch (Exception)
            {
                groups = null;
            }
            if (groups == null)
            {
                return;
            }
            new GroupLabelConverter
            {
                RepositoryRepository = DependencyResolver.Current.GetService<IRepositoryRepository>(),
                GroupRepository = groups,
                Mover = DependencyResolver.Current.GetService<RepositoryMoveService>(),
            }.Run();
        }

        /// <summary>Converts all remaining labels; returns how many repositories were moved.</summary>
        public int Run()
        {
            var labelled = RepositoryRepository.GetAllRepositories()
                .Where(r => !r.GroupId.HasValue && !string.IsNullOrWhiteSpace(r.Group))
                .ToList();
            if (labelled.Count == 0)
            {
                return 0;
            }
            Log.Information("Labels: converting the labels of {Count} repositories into groups", labelled.Count);

            int moved = 0;
            foreach (var label in labelled.GroupBy(r => r.Group.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    // The most used spelling names the group.
                    var name = label.GroupBy(r => r.Group.Trim()).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
                    var groupId = FindOrCreateGroup(name);
                    if (!groupId.HasValue)
                    {
                        continue;
                    }
                    foreach (var repository in label)
                    {
                        if (Convert(repository, groupId.Value))
                        {
                            moved++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Labels: converting label '{Label:l}' failed", label.Key);
                }
            }
            Log.Information("Labels: {Moved} of {Count} repositories moved into groups", moved, labelled.Count);
            return moved;
        }

        private bool Convert(RepositoryModel repository, Guid groupId)
        {
            var label = repository.Group;
            var result = Mover.MoveRepository(repository.Id, groupId);
            if (result != MoveResult.Success)
            {
                Log.Warning("Labels: repository '{Name:l}' (label '{Label:l}') was not moved: {Result}; it keeps its label and is tried again at the next start",
                    repository.Name, label, result);
                return false;
            }
            var updated = RepositoryRepository.GetRepository(repository.Id);
            updated.Group = null;
            RepositoryRepository.Update(updated);
            Log.Information("Labels: repository '{Name:l}' with label '{Label:l}' moved to group '{Group:l}'",
                repository.Name, label, GroupRepository.GetFullPath(groupId));
            return true;
        }

        /// <summary>
        /// A top-level group whose name or path is the label and on which nobody has a role, or a
        /// new one.  A group with members is never reused: moving a repository into it would give
        /// those members access they didn't have.
        /// </summary>
        private Guid? FindOrCreateGroup(string label)
        {
            var topLevel = GroupRepository.GetChildGroups(null)
                .Where(g => GroupRepository.GetUserRoles(g.Id).Count == 0 && GroupRepository.GetTeamRoles(g.Id).Count == 0)
                .ToList();
            var existing = topLevel.FirstOrDefault(g => string.Equals(g.Name, label, StringComparison.OrdinalIgnoreCase))
                ?? topLevel.FirstOrDefault(g => string.Equals(g.Path, label, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                Log.Information("Labels: label '{Label:l}' uses the existing group '{Path:l}'", label, existing.Path);
                return existing.Id;
            }

            var basePath = PathFromLabel(label);
            var taken = new HashSet<string>(GroupRepository.GetChildGroups(null).Select(g => g.Path), StringComparer.OrdinalIgnoreCase);
            taken.UnionWith(RepositoryRepository.GetAllRepositories().Where(r => !r.GroupId.HasValue).Select(r => r.Name));
            var path = basePath;
            for (int n = 2; taken.Contains(path); n++)
            {
                var suffix = "-" + n;
                path = basePath.Substring(0, Math.Min(basePath.Length, MaxLabelPathLength - suffix.Length)) + suffix;
            }

            var group = new RepositoryGroupModel
            {
                Name = label.Length > RepositoryGroupRules.MaxPathLength ? label.Substring(0, RepositoryGroupRules.MaxPathLength) : label,
                Path = path,
                Description = "Created from the repository label '" + label + "'.",
            };
            var result = GroupRepository.Create(group);
            if (result != GroupOperationResult.Success)
            {
                Log.Warning("Labels: couldn't create group '{Path:l}' for label '{Label:l}': {Result}", path, label, result);
                return null;
            }
            Log.Information("Labels: created group '{Path:l}' for label '{Label:l}'", path, label);
            return group.Id;
        }

        /// <summary>
        /// A valid group path from a label: characters other than letters, digits, '_', '-' and '.'
        /// become '-', runs of them collapse, and the result must not start or end with '.' or '-'
        /// or end in ".git".  "tools/2024 &amp; co!" gives "tools-2024-co".
        /// </summary>
        public const int MaxLabelPathLength = 60;

        public static string PathFromLabel(string label)
        {
            var sb = new StringBuilder();
            foreach (var c in label.Trim())
            {
                bool ok = char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-';
                if (ok)
                {
                    sb.Append(c);
                }
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-')
                {
                    sb.Append('-');
                }
            }
            var path = sb.ToString();
            while (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                path = path.Substring(0, path.Length - 4);
            }
            path = path.Trim('.', '-');
            // Short enough to leave room in the folder path for repository names.
            if (path.Length > MaxLabelPathLength)
            {
                path = path.Substring(0, MaxLabelPathLength).TrimEnd('.', '-');
            }
            if (!RepositoryGroupRules.IsValidPath(path))
            {
                path = "group";
            }
            return path;
        }
    }
}
