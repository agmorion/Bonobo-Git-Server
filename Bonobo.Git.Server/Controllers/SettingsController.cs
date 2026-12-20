using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web;
using System.Web.Configuration;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Models;

namespace Bonobo.Git.Server.Controllers
{
    public class SettingsController : Controller
    {
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        public ActionResult Index()
        {
            return View(new GlobalSettingsModel
            {
                AllowAnonymousPush = UserConfiguration.Current.AllowAnonymousPush,
                RepositoryPath = UserConfiguration.Current.RepositoryPath,
                AllowAnonymousRegistration = UserConfiguration.Current.AllowAnonymousRegistration,
                AllowUserRepositoryCreation = UserConfiguration.Current.AllowUserRepositoryCreation,
                AllowUserGroupCreation = UserConfiguration.Current.AllowUserGroupCreation,
                AllowPushToCreate = UserConfiguration.Current.AllowPushToCreate,
                DefaultLanguage = UserConfiguration.Current.DefaultLanguage,
                SiteTitle = UserConfiguration.Current.SiteTitle,
                SiteLogoUrl = UserConfiguration.Current.SiteLogoUrl,
                SiteFooterMessage = UserConfiguration.Current.SiteFooterMessage,
                SiteCssUrl = UserConfiguration.Current.SiteCssUrl,
                IsCommitAuthorAvatarVisible = UserConfiguration.Current.IsCommitAuthorAvatarVisible,
                UseGravatar = UserConfiguration.Current.UsesGravatar,
                PushAuditEnabled = UserConfiguration.Current.AuditsPushes,
                LinksRegex = UserConfiguration.Current.LinksRegex,
                LinksUrl = UserConfiguration.Current.LinksUrl,
                CiEnabled = !UserConfiguration.Current.CiDisabled,
                CiMaximumJobTimeoutMinutes = UserConfiguration.Current.CiMaximumJobTimeoutMinutes > 0
                    ? UserConfiguration.Current.CiMaximumJobTimeoutMinutes : Ci.CiSettings.DefaultMaximumJobTimeoutMinutes,
                CiMaximumArtifactMegabytes = UserConfiguration.Current.CiMaximumArtifactMegabytes > 0
                    ? UserConfiguration.Current.CiMaximumArtifactMegabytes : Ci.CiSettings.DefaultMaximumArtifactMegabytes,
                CiArtifactExpiryDays = UserConfiguration.Current.CiArtifactExpiryDays > 0
                    ? UserConfiguration.Current.CiArtifactExpiryDays : Ci.CiSettings.DefaultArtifactExpiryDays,
                CiMaximumLogMegabytes = UserConfiguration.Current.CiMaximumLogMegabytes > 0
                    ? UserConfiguration.Current.CiMaximumLogMegabytes : Ci.CiSettings.DefaultMaximumLogMegabytes,
                AccessTokensEnabled = !UserConfiguration.Current.AccessTokensDisabled,
                AccessTokenMaximumDays = Security.AccessTokenSettings.MaximumDays,
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize(Roles = Definitions.Roles.Administrator)]
        public ActionResult Index(GlobalSettingsModel model)
        {
            if (AuthenticationSettings.DemoModeActive)
            {
                return RedirectToAction("Unauthorized", "Home");
            }

            if (ModelState.IsValid)
            {
                try
                {
                    if (Directory.Exists(DataFolder.Resolve(model.RepositoryPath)))
                    {
                        UserConfiguration.Current.AllowAnonymousPush = model.AllowAnonymousPush;
                        UserConfiguration.Current.RepositoryPath = model.RepositoryPath;
                        UserConfiguration.Current.AllowAnonymousRegistration = model.AllowAnonymousRegistration;
                        UserConfiguration.Current.AllowUserRepositoryCreation = model.AllowUserRepositoryCreation;
                        UserConfiguration.Current.AllowUserGroupCreation = model.AllowUserGroupCreation;
                        UserConfiguration.Current.AllowPushToCreate = model.AllowPushToCreate;
                        UserConfiguration.Current.DefaultLanguage = SupportedLanguages.IsSupported(model.DefaultLanguage) ? model.DefaultLanguage : null;
                        UserConfiguration.Current.SiteTitle = model.SiteTitle;
                        UserConfiguration.Current.SiteLogoUrl = model.SiteLogoUrl;
                        UserConfiguration.Current.SiteFooterMessage = model.SiteFooterMessage;
                        UserConfiguration.Current.SiteCssUrl = model.SiteCssUrl;
                        UserConfiguration.Current.IsCommitAuthorAvatarVisible = model.IsCommitAuthorAvatarVisible;
                        UserConfiguration.Current.UseGravatar = model.UseGravatar;
                        UserConfiguration.Current.PushAuditEnabled = model.PushAuditEnabled;
                        UserConfiguration.Current.LinksRegex = model.LinksRegex;
                        UserConfiguration.Current.LinksUrl = model.LinksUrl;
                        UserConfiguration.Current.CiDisabled = !model.CiEnabled;
                        UserConfiguration.Current.CiMaximumJobTimeoutMinutes = model.CiMaximumJobTimeoutMinutes;
                        UserConfiguration.Current.CiMaximumArtifactMegabytes = model.CiMaximumArtifactMegabytes;
                        UserConfiguration.Current.CiArtifactExpiryDays = model.CiArtifactExpiryDays;
                        UserConfiguration.Current.CiMaximumLogMegabytes = model.CiMaximumLogMegabytes;
                        UserConfiguration.Current.AccessTokensDisabled = !model.AccessTokensEnabled;
                        UserConfiguration.Current.AccessTokenMaximumDays = model.AccessTokenMaximumDays;
                        UserConfiguration.Current.Save();
                        Ci.CiSettings.Load(UserConfiguration.Current);

                        // Empty: each visitor's browser language (Global.asax); otherwise that language.
                        if (SupportedLanguages.IsSupported(model.DefaultLanguage))
                        {
                            this.Session["Culture"] = new CultureInfo(model.DefaultLanguage);
                        }
                        else
                        {
                            this.Session.Remove("Culture");
                        }

                        TempData["UpdateSuccess"] = true;
                        return RedirectToAction("Index");
                    }
                    else
                    {
                        ModelState.AddModelError("RepositoryPath", Resources.Settings_RepositoryPathNotExists);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    ModelState.AddModelError("RepositoryPath", Resources.Settings_RepositoryPathUnauthorized);
                }
                catch (System.Configuration.ConfigurationErrorsException)
                {
                    // A path such as C:Repositories, which depends on the drive's current folder.
                    ModelState.AddModelError("RepositoryPath", Resources.Settings_RepositoryPathNotExists);
                }
            }

            return View(model);
        }
    }
}
