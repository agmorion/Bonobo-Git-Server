using Bonobo.Git.Server.App_GlobalResources;
using System;
using System.Configuration;
using System.Xml.Serialization;

namespace Bonobo.Git.Server.Configuration
{

    [XmlRoot(ElementName = "Configuration", IsNullable = false)]
    public class UserConfiguration : ConfigurationEntry<UserConfiguration>
    {
        public bool AllowAnonymousPush { get; set; }
        [XmlElement(ElementName = "Repositories")]
        public string RepositoryPath { get; set; }
        public bool AllowUserRepositoryCreation { get; set; }
        /// <summary>Lets users who aren't system administrators create top-level repository groups.</summary>
        public bool AllowUserGroupCreation { get; set; }
        public bool AllowPushToCreate { get; set; }
        public bool AllowAnonymousRegistration { get; set; }
        public string DefaultLanguage { get; set; }
        public string SiteTitle { get; set; }
        public string SiteLogoUrl { get; set; }
        public string SiteFooterMessage { get; set; }
        public string SiteCssUrl { get; set; }
        /// <summary>Pictures next to commit authors: users' own pictures, matched by email address.</summary>
        public bool IsCommitAuthorAvatarVisible { get; set; }
        /// <summary>
        /// gravatar.com pictures for commit authors who aren't users with a picture.  Not set (installations
        /// from before 7.4.0): the same as <see cref="IsCommitAuthorAvatarVisible"/>, which then meant gravatar.com.
        /// </summary>
        public bool? UseGravatar { get; set; }
        /// <summary>
        /// Push auditing: repositories with Audit Pushes record who pushed each new commit as git notes.  Not set
        /// (installations from before 7.4.0): web.config's IsPushAuditEnabled, which used to be the only switch.
        /// </summary>
        public bool? PushAuditEnabled { get; set; }
        public string LinksRegex { get; set; }
        public string LinksUrl { get; set; }
        /// <summary>CI/CD switched off on the settings page (pushes start no pipelines, runners get no jobs).  Off by default, so CI is on.</summary>
        public bool CiDisabled { get; set; }
        /// <summary>The longest a CI job may run, and the timeout of jobs that don't set one; 0 means the default (60).</summary>
        public int CiMaximumJobTimeoutMinutes { get; set; }
        /// <summary>The largest artifacts archive a CI job may upload (MB); 0 means the default (100).</summary>
        public int CiMaximumArtifactMegabytes { get; set; }
        /// <summary>Days artifacts are kept when the job doesn't say; 0 means the default (30).</summary>
        public int CiArtifactExpiryDays { get; set; }
        /// <summary>The longest a CI job's log may grow (MB); the rest of the job's output is discarded.  0 means the default (100).</summary>
        public int CiMaximumLogMegabytes { get; set; }
        /// <summary>Personal access tokens switched off on the settings page (existing tokens stop working but are kept).  Off by default, so tokens are allowed.</summary>
        public bool AccessTokensDisabled { get; set; }
        /// <summary>The longest lifetime of a new personal access token (days); 0 means the default (365).</summary>
        public int AccessTokenMaximumDays { get; set; }

        public string Repositories => PathResolver.Resolve(RepositoryPath);

        public bool HasSiteFooterMessage => !string.IsNullOrWhiteSpace(this.SiteFooterMessage);

        public bool HasCustomSiteLogo => !string.IsNullOrWhiteSpace(this.SiteLogoUrl);

        public bool HasCustomSiteCss => !string.IsNullOrWhiteSpace(SiteCssUrl);

        public bool HasLinks => !string.IsNullOrWhiteSpace(this.LinksRegex);

        [XmlIgnore]
        public bool UsesGravatar => UseGravatar ?? IsCommitAuthorAvatarVisible;

        [XmlIgnore]
        public bool AuditsPushes => PushAuditEnabled ?? AppSettings.IsPushAuditEnabled;

        public string GetSiteTitle() => !string.IsNullOrWhiteSpace(this.SiteTitle) ? this.SiteTitle : Resources.Layout_Title;

        public static void Initialize()
        {
            if (IsInitialized)
            {
                return;
            }

            Current.RepositoryPath = ConfigurationManager.AppSettings["DefaultRepositoriesDirectory"];
            Current.Save();
        }

        private static bool IsInitialized => !String.IsNullOrEmpty(Current.RepositoryPath);
    }
}