using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;

using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Attributes;
using Bonobo.Git.Server.Data;

using LibGit2Sharp;
using System.Web.Mvc;

namespace Bonobo.Git.Server.Models
{
    public class RepositoryModel : INameProperty
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Group { get; set; }
        /// <summary>
        /// The repository group, or null for a top-level repository.  Set on create; Update leaves it
        /// unchanged, because moving a repository also moves its folder and records a redirect.
        /// </summary>
        public Guid? GroupId { get; set; }
        public string Description { get; set; }
        public bool AnonymousAccess { get; set; }
        public RepositoryPushMode AllowAnonymousPush { get; set; }
        public UserModel[] Users { get; set; }
        public UserModel[] Administrators { get; set; }
        public TeamModel[] Teams { get; set; }
        public bool AuditPushUser { get; set; }
        public byte[] Logo { get; set; }
        public bool RemoveLogo { get; set; }
        public string LinksRegex { get; set; }
        public string LinksUrl { get; set; }
        public bool LinksUseGlobal { get; set; }

        public RepositoryModel()
        {
            AllowAnonymousPush = RepositoryPushMode.Global;
            LinksUseGlobal = true;
            LinksUrl = "";
            LinksRegex = "";
        }

        public bool NameIsValid
        {
            get
            {
                // Check for an exact match, not just a substring hit - based on RegularExpressionAttribute
                Match match = Regex.Match(Name, NameValidityRegex);
                return match.Success && match.Index == 0 && match.Length == Name.Length;
            }
        }

        public string DisplayName
        {
            get
            {
                return Name;
            }
        }

        public void EnsureCollectionsAreValid()
        {
            if (Administrators == null)
            {
                Administrators = new UserModel[0];
            }

            if (Users == null)
            {
                Users = new UserModel[0];
            }

            if (Teams == null)
            {
                Teams = new TeamModel[0];
            }
        }

        public const string NameValidityRegex = @"([\w\.-])*([\w])$";
    }

    public class RepositoryDetailModel
    {
        /// <summary>The old path a system administrator confirmed taking over (it must match the new repository's path).</summary>
        public string TakeOverOldPath { get; set; }

        public RepositoryDetailModel()
        {
            AllowAnonymousPush = RepositoryPushMode.Global;
            LinksUseGlobal = true;
        }

        public Guid Id { get; set; }

        [Remote("UniqueNameRepo", "Validation", AdditionalFields="Id,GroupId", ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_Duplicate_Name")]
        [UniqueRepoName]
        [RegularExpression(RepositoryModel.NameValidityRegex, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_FileName_Regex")]
        [FileName(ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_FileName")]
        [StringLength(50, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Name")]
        public string Name { get; set; }

        [AllowHtml]
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Group")]
        [StringLength(255, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        public string Group { get; set; }

        [AllowHtml]
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Description")]
        [StringLength(255, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_StringLength")]
        public string Description { get; set; }

        /// <summary>The branch HEAD names (Edit page); kept in the repository, not the database.</summary>
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_DefaultBranch")]
        public string DefaultBranch { get; set; }
        /// <summary>The repository's branches, for the Edit page's list; null if it has none.</summary>
        public IList<string> Branches { get; set; }


        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Users")]
        public UserModel[] Users { get; set; }
        public Guid[] PostedSelectedUsers { get; set; }
        public UserModel[] AllUsers { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Teams")]
        public TeamModel[] Teams { get; set; }
        public Guid[] PostedSelectedTeams { get; set; }
        public TeamModel[] AllTeams { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Administrators")]
        public UserModel[] Administrators { get; set; }
        public Guid[] PostedSelectedAdministrators { get; set; }
        public UserModel[] AllAdministrators { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_IsCurrentUserAdmin")]
        public bool IsCurrentUserAdministrator { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Anonymous")]
        public bool AllowAnonymous { get; set; }

        [EnumDataType(typeof(RepositoryPushMode), ErrorMessageResourceType=typeof(Resources), ErrorMessageResourceName="Repository_Edit_InvalidAnonymousPushMode")]
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_AllowAnonymousPush")]
        public RepositoryPushMode AllowAnonymousPush { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Status")]
        public RepositoryDetailStatus Status { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_AuditPushUser")]
        public bool AuditPushUser { get; set; }

        public RepositoryLogoDetailModel Logo { get; set; }
        /// <summary>Group path and name, e.g. "tools/build/scripts"; just the name for a top-level repository.</summary>
        public string FullPath { get; set; }

        /// <summary>The repository's group, or null at the top level.</summary>
        [Display(ResourceType = typeof(Resources), Name = "Group_Repository_Group")]
        public Guid? GroupId { get; set; }

        /// <summary>Old full paths that redirect here (Detail page only).</summary>
        public IList<string> OldPaths { get; set; }

        /// <summary>The current user may move the repository (Detail page only).</summary>
        public bool CanMove { get; set; }

        /// <summary>The groups a new repository can be created in (Create page only).</summary>
        public IEnumerable<SelectListItem> AvailableGroups { get; set; }
        public string GitUrl { get; set; }
        public string PersonalGitUrl { get; set; }

        [Remote("IsValidRegex", "Validation")]
        [IsValidRegex]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_LinksRegex")]
        public string LinksRegex { get; set; }
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_LinksUrl")]
        public string LinksUrl { get; set; }
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_LinksUseGlobal")]
        public bool LinksUseGlobal { get; set; }
    }

    public enum RepositoryDetailStatus
    {
        Unknown = 0,
        Valid,
        Missing
    }

    public class RepositoryTreeDetailModel
    {
        [Display(ResourceType = typeof(Resources), Name = "Repository_Tree_Name")]
        public string Name { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Tree_CommitMessage")]
        public string CommitMessage { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Tree_CommitDate")]
        public DateTime? CommitDate { get; set; }
        public string CommitDateString { get { return CommitDate.HasValue ? CommitDate.Value.ToString() : CommitDate.ToString(); } }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Tree_Author")]
        public string Author { get; set; }
        public bool IsTree { get; set; }
        public bool IsLink { get; set; }
        public string TreeName { get; set; }
        public bool IsImage { get; set; }
        public bool IsText { get; set; }
        public bool IsMarkdown { get; set; }
        public string Path { get; set; }
        public byte[] Data { get; set; }
        public string Text { get; set; }
        public string TextBrush { get; set; }
        public Encoding Encoding { get; set; }
        public RepositoryLogoDetailModel Logo { get; set; }
    }

    public class RepositoryTreeModel
    {
        public string Name { get; set; }
        public string Branch { get; set; }
        public string Path { get; set; }
        public string Readme { get; set; }
        public string ReadmeName { get; set; }
        public string ReadmePath { get; set; }
        public bool ReadmeIsMarkdown { get; set; }
        public RepositoryLogoDetailModel Logo { get; set; }
        public IEnumerable<RepositoryTreeDetailModel> Files { get; set; }
    }

    public class RepositoryCommitsModel
    {
        public string Name { get; set; }
        public RepositoryLogoDetailModel Logo { get; set; }
        public IEnumerable<RepositoryCommitModel> Commits { get; set; }
    }

    public class RepositoryCommitChangeModel
    {
        public string ChangeId { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public ChangeKind Status { get; set; }
        public int LinesAdded { get; set; }
        public int LinesDeleted { get; set; }
        public int LinesChanged { get { return LinesAdded + LinesDeleted; } }
        public string Patch { get; set; }
    }

    public class RepositoryCommitNoteModel
    {
        public RepositoryCommitNoteModel(string message, string @namespace)
        {
            this.Message = message;
            this.Namespace = @namespace;
        }

        public string Message { get; set; }

        public string Namespace { get; set; }
    }

    public class RepositoryCommitModel
    {
        public RepositoryCommitModel()
        {
            Links = new List<string>();
        }

        public string Name { get; set; }
        public RepositoryLogoDetailModel Logo { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_ID")]
        public string ID { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_TreeID")]
        public string TreeID { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_Parents")]
        public string[] Parents { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_Author")]
        public string Author { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_AuthorEmail")]
        public string AuthorEmail { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_AuthorAvatar")]
        public string AuthorAvatar { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_Date")]
        public DateTime Date { get; set; }

        private string _message;
        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_Message")]

        public string Message
        {
            get
            {
                if (String.IsNullOrEmpty(_message))
                {
                    return Resources.Repository_Commit_NoMessageDeclared;
                }
                else
                {
                    return _message;
                }
            }
            set
            {
                _message = value;
            }
        }

        public string MessageShort { get; set; }

        public IEnumerable<string> Tags { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Commit_Changes")]
        public IEnumerable<RepositoryCommitChangeModel> Changes { get; set; }

        public IEnumerable<RepositoryCommitNoteModel> Notes { get; set; }

        public IEnumerable<string> Links { get; set; }
    }

    public class RepositoryBlameModel
    {
        public string Name { get; set; }
        public string TreeName { get; set; }
        public string Path { get; set; }
        public RepositoryLogoDetailModel Logo { get; set; }
        public long FileSize { get; set; }
        public long LineCount { get; set; }
        public IEnumerable<RepositoryBlameHunkModel> Hunks { get; set; }
    }

    public class RepositoryBlameHunkModel
    {
        public RepositoryCommitModel Commit { get; set; }
        public string[] Lines { get; set; }
    }

    public class RepositoryLogoDetailModel
    {
        byte[] _data;

        public RepositoryLogoDetailModel() { }

        public RepositoryLogoDetailModel(byte[] data)
        {
            this._data = data;
        }

        [Bonobo.Git.Server.Helpers.ValidLogo]
        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_Logo_PostedFile")]
        public HttpPostedFileWrapper PostedFile { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Repository_Detail_RemoveLogo")]
        public bool RemoveLogo { get; set; }

        public bool Exists
        {
            get
            {
                return BinaryData != null;
            }
        }

        public byte[] BinaryData
        {
            get
            {
                if (_data == null && PostedFile != null && PostedFile.ContentLength > 0)
                {
                    // Same rules as group icons; ValidLogo has already rejected anything unusable.
                    byte[] png;
                    if (Bonobo.Git.Server.Helpers.LogoImage.Convert(PostedFile.InputStream, out png) == Bonobo.Git.Server.Helpers.LogoImage.Check.Ok)
                    {
                        _data = png;
                    }
                }

                return _data;
            }
        }

        public string Base64Image
        {
            get
            {
                if (_data != null)
                    return Convert.ToBase64String(_data);

                return null;
            }
        }
    }
}
