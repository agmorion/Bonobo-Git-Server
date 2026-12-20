using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using System.ComponentModel.DataAnnotations;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Attributes;
using System.Web.Mvc;

namespace Bonobo.Git.Server.Models
{
    public class GlobalSettingsModel
    {
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AllowAnonymousPush")]
        public bool AllowAnonymousPush { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AllowAnonymousRegistration")]
        public bool AllowAnonymousRegistration { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AllowUserRepositoryCreation")]
        public bool AllowUserRepositoryCreation { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AllowUserGroupCreation")]
        public bool AllowUserGroupCreation { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AllowPushToCreate")]
        public bool AllowPushToCreate { get; set; }

        [Required(ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Validation_Required")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_RepositoryPath")]
        public string RepositoryPath { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_DefaultLanguage")]
        public string DefaultLanguage { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_SiteTitle")]
        public string SiteTitle { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_SiteLogoUrl")]
        public string SiteLogoUrl { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_SiteFooterMessage")]
        public string SiteFooterMessage { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_SiteCssUrl")]
        public string SiteCssUrl { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_IsCommitAuthorAvatarVisible")]
        public bool IsCommitAuthorAvatarVisible { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_UseGravatar")]
        public bool UseGravatar { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_PushAuditEnabled")]
        public bool PushAuditEnabled { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_LinksUrl")]
        public string LinksUrl { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_CiEnabled")]
        public bool CiEnabled { get; set; }

        [Range(1, 10080, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Settings_Global_CiMaximumJobTimeout_Range")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_CiMaximumJobTimeout")]
        public int CiMaximumJobTimeoutMinutes { get; set; }

        [Range(1, 2047, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Settings_Global_CiMaximumArtifactSize_Range")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_CiMaximumArtifactSize")]
        public int CiMaximumArtifactMegabytes { get; set; }

        [Range(1, 3650, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Settings_Global_CiArtifactExpiry_Range")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_CiArtifactExpiry")]
        public int CiArtifactExpiryDays { get; set; }

        [Range(1, 1024, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Settings_Global_CiMaximumLogSize_Range")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_CiMaximumLogSize")]
        public int CiMaximumLogMegabytes { get; set; }

        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AccessTokensEnabled")]
        public bool AccessTokensEnabled { get; set; }

        [Range(1, 3650, ErrorMessageResourceType = typeof(Resources), ErrorMessageResourceName = "Settings_Global_AccessTokenMaximumDays_Range")]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_AccessTokenMaximumDays")]
        public int AccessTokenMaximumDays { get; set; }

        [Remote("IsValidRegex", "Validation")]
        [IsValidRegex]
        [Display(ResourceType = typeof(Resources), Name = "Settings_Global_LinksRegex")]
        public string LinksRegex { get; set; }
    }
}