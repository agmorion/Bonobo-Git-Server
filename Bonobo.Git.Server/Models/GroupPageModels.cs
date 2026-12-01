using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Helpers;

namespace Bonobo.Git.Server.Models
{
    /// <summary>A repository as shown in a group tree.</summary>
    public class GroupTreeRepository
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public byte[] Logo { get; set; }
    }

    /// <summary>A group with the subgroups and repositories the current user can see.</summary>
    public class GroupTreeNode
    {
        public RepositoryGroupModel Group { get; set; }
        public string FullPath { get; set; }
        /// <summary>The current user's effective role, or null if they only see the group because of something inside it.</summary>
        public GroupRole? Role { get; set; }
        public List<GroupTreeNode> Subgroups { get; } = new List<GroupTreeNode>();
        public List<GroupTreeRepository> Repositories { get; } = new List<GroupTreeRepository>();
        public bool IsEmpty => Subgroups.Count == 0 && Repositories.Count == 0;
    }

    /// <summary>The subgroups and repositories shown at one level of a group tree.</summary>
    public class GroupTreeListModel
    {
        public IList<GroupTreeNode> Subgroups { get; set; }
        public IList<GroupTreeRepository> Repositories { get; set; }
        /// <summary>The group these items are in (null: the top level).</summary>
        public Guid? ContainerId { get; set; }
        /// <summary>The user's role on that group; Owner there lets them move its repositories.</summary>
        public GroupRole? ContainerRole { get; set; }
        /// <summary>Show the selection checkboxes and drag handles (the user is Owner somewhere).</summary>
        public bool MoveEnabled { get; set; }
    }

    /// <summary>What the drag and drop moves on a page need to know.</summary>
    public class GroupMovePageModel
    {
        /// <summary>The user is Owner somewhere, so something may be movable.</summary>
        public bool Enabled { get; set; }
        /// <summary>The group the page shows (null: the Groups page).</summary>
        public Guid? PageGroupId { get; set; }
        public bool TopLevelTakesRepositories { get; set; }
        public bool TopLevelTakesGroups { get; set; }
    }

    public class GroupIndexModel
    {
        public List<GroupTreeNode> Groups { get; set; }
        public bool CanCreateTopLevelGroup { get; set; }
        public GroupMovePageModel Move { get; set; }
    }

    public class GroupDetailModel
    {
        public GroupTreeNode Node { get; set; }
        public IList<RepositoryGroupModel> Breadcrumbs { get; set; }
        public IList<GroupMemberModel> Users { get; set; }
        public IList<GroupMemberModel> Teams { get; set; }
        /// <summary>Owner: edit, members, subgroups, delete.</summary>
        public bool CanManage { get; set; }
        /// <summary>Maintainer or higher: new repositories.</summary>
        public bool CanCreateRepository { get; set; }
        /// <summary>The group has no subgroups or repositories at all, including ones the user can't see.</summary>
        public bool IsEmpty { get; set; }
        public GroupMovePageModel Move { get; set; }
    }

    public class GroupEditModel
    {
        public Guid Id { get; set; }
        public Guid? ParentId { get; set; }
        /// <summary>The parent group's full path, for display; empty for a top-level group.</summary>
        public string ParentPath { get; set; }
        public IList<RepositoryGroupModel> Breadcrumbs { get; set; }

        [Required(ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_Required")]
        [StringLength(RepositoryGroupRules.MaxPathLength, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        [Display(ResourceType = typeof(Resources), Name = "Group_Name")]
        public string Name { get; set; }

        [Required(ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_Required")]
        [StringLength(RepositoryGroupRules.MaxPathLength, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        [Display(ResourceType = typeof(Resources), Name = "Group_Path")]
        public string Path { get; set; }

        [StringLength(255, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        [Display(ResourceType = typeof(Resources), Name = "Group_Description")]
        public string Description { get; set; }

        [ValidLogo]
        [Display(ResourceType = typeof(Resources), Name = "Group_Icon")]
        public HttpPostedFileWrapper Icon { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Group_RemoveIcon")]
        public bool RemoveIcon { get; set; }

        /// <summary>The stored icon, for display on the edit page.</summary>
        public byte[] ExistingIcon { get; set; }
    }

    public class GroupMembersModel
    {
        public RepositoryGroupModel Group { get; set; }
        public string FullPath { get; set; }
        public IList<RepositoryGroupModel> Breadcrumbs { get; set; }
        public IList<GroupMemberModel> Users { get; set; }
        public IList<GroupMemberModel> Teams { get; set; }
        /// <summary>Roles inherited from parent groups, shown for information.</summary>
        public IList<InheritedGroupMember> Inherited { get; set; }
        public IEnumerable<SelectListItem> OtherUsers { get; set; }
        public IEnumerable<SelectListItem> OtherTeams { get; set; }
        public string Message { get; set; }
        public bool IsError { get; set; }
    }

    public class InheritedGroupMember
    {
        public string Name { get; set; }
        public bool IsTeam { get; set; }
        public GroupRole Role { get; set; }
        public RepositoryGroupModel From { get; set; }
    }

    /// <summary>One change on the members page.</summary>
    public class GroupMemberChange
    {
        public Guid Id { get; set; }
        /// <summary>"user" or "team".</summary>
        public string Kind { get; set; }
        public Guid MemberId { get; set; }
        /// <summary>The new role; null removes the member.</summary>
        public GroupRole? Role { get; set; }
    }

    public static class GroupRoleNames
    {
        public static string Display(GroupRole role)
        {
            switch (role)
            {
                case GroupRole.Reporter: return Resources.Group_Role_Reporter;
                case GroupRole.Developer: return Resources.Group_Role_Developer;
                case GroupRole.Maintainer: return Resources.Group_Role_Maintainer;
                case GroupRole.Owner: return Resources.Group_Role_Owner;
                default: return role.ToString();
            }
        }

        public static IEnumerable<SelectListItem> Options(GroupRole? selected)
        {
            return Enum.GetValues(typeof(GroupRole)).Cast<GroupRole>().Select(r => new SelectListItem
            {
                Value = r.ToString(),
                Text = Display(r),
                Selected = r == selected,
            });
        }
    }
}

namespace Bonobo.Git.Server.Models
{
    public class RepositoryMoveModel
    {
        public System.Guid Id { get; set; }
        public string Name { get; set; }
        public string FullPath { get; set; }
        public System.Collections.Generic.IList<System.Web.Mvc.SelectListItem> Destinations { get; set; }
        public string Error { get; set; }
    }

    public class GroupMoveModel
    {
        public System.Guid Id { get; set; }
        public string Name { get; set; }
        public string FullPath { get; set; }
        public System.Collections.Generic.IList<RepositoryGroupModel> Breadcrumbs { get; set; }
        public System.Collections.Generic.IList<System.Web.Mvc.SelectListItem> Destinations { get; set; }
        public string Error { get; set; }
    }
}
