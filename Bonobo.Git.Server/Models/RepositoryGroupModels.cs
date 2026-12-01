using System;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.Data;

namespace Bonobo.Git.Server.Models
{
    public class RepositoryGroupModel
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string Description { get; set; }
        public Guid? ParentId { get; set; }
        /// <summary>The group's icon as PNG, or null.  <see cref="IRepositoryGroupRepository.Update"/> keeps the stored icon when this is null, unless <see cref="RemoveLogo"/> is set.</summary>
        public byte[] Logo { get; set; }
        public bool RemoveLogo { get; set; }
    }

    /// <summary>A user's or team's role on a group.</summary>
    public class GroupMemberModel
    {
        public Guid GroupId { get; set; }
        /// <summary>The user's or team's id.</summary>
        public Guid MemberId { get; set; }
        /// <summary>The username or team name.</summary>
        public string Name { get; set; }
        public GroupRole Role { get; set; }
    }

    /// <summary>A role granted on a group, as returned when collecting a user's grants.</summary>
    public class GroupRoleGrant
    {
        public Guid GroupId { get; set; }
        public GroupRole Role { get; set; }
    }

    public class RepositoryRedirectModel
    {
        public string OldPath { get; set; }
        public Guid RepositoryId { get; set; }
        public DateTime Created { get; set; }
    }

    public enum GroupOperationResult
    {
        Success,
        NotFound,
        /// <summary>The path has invalid characters, is too long, or ends in ".git".</summary>
        InvalidPath,
        /// <summary>A sibling group or a repository at the same level already uses the path.</summary>
        PathInUse,
        ParentNotFound,
        /// <summary>The group would be nested deeper than <see cref="RepositoryGroupRules.MaxDepth"/>.</summary>
        TooDeep,
        /// <summary>A group can't be moved below itself.</summary>
        WouldCreateCycle,
        /// <summary>Only groups without subgroups or repositories can be deleted.</summary>
        NotEmpty,
    }

    public static class RepositoryGroupRules
    {
        /// <summary>Maximum nesting depth; a top-level group has depth 1.  Same limit as GitLab.</summary>
        public const int MaxDepth = 20;

        public const int MaxPathLength = 255;

        /// <summary>
        /// A group path follows the repository name rules (letters, digits, underscore, '.', '-',
        /// ending in a letter, digit or underscore) and must not end in ".git", which would make git
        /// URLs ambiguous.
        /// </summary>
        public static bool IsValidPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength)
            {
                return false;
            }
            if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var match = Regex.Match(path, RepositoryModel.NameValidityRegex);
            return match.Success && match.Index == 0 && match.Length == path.Length;
        }
    }
}
