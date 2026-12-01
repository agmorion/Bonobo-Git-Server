using System;
using System.Collections.Generic;

namespace Bonobo.Git.Server.Data
{
    /// <summary>
    /// Roles a user or team can hold on a repository group (GitLab-style).  A role applies to the
    /// group, all of its subgroups and all repositories below it; the highest applicable role wins.
    /// The numeric values follow GitLab's access levels and are stored in the database.
    /// </summary>
    public enum GroupRole
    {
        /// <summary>Pull only.</summary>
        Reporter = 20,
        /// <summary>Pull and push.</summary>
        Developer = 30,
        /// <summary>Administer the group's repositories and create repositories in it.</summary>
        Maintainer = 40,
        /// <summary>Also manage the group itself: settings, members, subgroups, moves, deletion.</summary>
        Owner = 50,
    }

    /// <summary>
    /// A group of repositories, possibly nested below a parent group.  Its <see cref="Path"/> is one
    /// segment of the repositories' git URLs and of their folders on disk.
    /// </summary>
    public class RepositoryGroup
    {
        private ICollection<RepositoryGroup> _children;
        private ICollection<Repository> _repositories;

        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public string Description { get; set; }
        public Guid? ParentId { get; set; }
        /// <summary>The group's icon as PNG, or null.</summary>
        public byte[] Logo { get; set; }

        public virtual RepositoryGroup Parent { get; set; }

        public virtual ICollection<RepositoryGroup> Children
        {
            get { return _children ?? (_children = new List<RepositoryGroup>()); }
            set { _children = value; }
        }

        public virtual ICollection<Repository> Repositories
        {
            get { return _repositories ?? (_repositories = new List<Repository>()); }
            set { _repositories = value; }
        }
    }

    /// <summary>A user's role on a group.</summary>
    public class UserRepositoryGroupRole
    {
        public Guid GroupId { get; set; }
        public Guid UserId { get; set; }
        public GroupRole Role { get; set; }

        public virtual RepositoryGroup Group { get; set; }
        public virtual User User { get; set; }
    }

    /// <summary>A team's role on a group; every member of the team holds it.</summary>
    public class TeamRepositoryGroupRole
    {
        public Guid GroupId { get; set; }
        public Guid TeamId { get; set; }
        public GroupRole Role { get; set; }

        public virtual RepositoryGroup Group { get; set; }
        public virtual Team Team { get; set; }
    }

    /// <summary>
    /// A full path a repository used to have before a move or rename.  Git requests for the old path
    /// are redirected to the repository's current path.  <see cref="OldPath"/> is stored lower-case
    /// so lookups are case-insensitive on every database provider.
    /// </summary>
    public class RepositoryRedirect
    {
        public string OldPath { get; set; }
        public Guid RepositoryId { get; set; }
        public DateTime Created { get; set; }

        public virtual Repository Repository { get; set; }
    }
}
