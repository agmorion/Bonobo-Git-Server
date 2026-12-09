using System;
using System.Web;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Helpers;
using Bonobo.Git.Server.Security;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>User pictures (docs/design/avatars.md): shown on the profile, set by the user or a system administrator.</summary>
    public partial class AccountController
    {
        [Dependency]
        public IUserAvatarRepository Avatars { get; set; }

        /// <summary>
        /// Account/Avatar/{id}?v={version}: the picture as PNG.  Anyone may fetch it (commits of public
        /// repositories show it to anonymous visitors too).  With the version the browser keeps it for a
        /// year, since a new picture gets a new version and so a new address.
        /// </summary>
        [HttpGet]
        public ActionResult Avatar(Guid id, long? v)
        {
            var png = Avatars.Image(id);
            if (png == null)
            {
                return HttpNotFound();
            }
            Response.AppendHeader("X-Content-Type-Options", "nosniff");
            if (v.HasValue && v == Avatars.Version(id))
            {
                Response.Cache.SetCacheability(HttpCacheability.Public);
                Response.Cache.SetMaxAge(TimeSpan.FromDays(365));
            }
            else
            {
                Response.Cache.SetCacheability(HttpCacheability.NoCache);
            }
            return File(png, "image/png");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult UploadAvatar(Guid id, HttpPostedFileBase picture)
        {
            if (!MayChangeAvatar(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            if (picture == null || picture.ContentLength == 0)
            {
                TempData["AvatarError"] = Resources.Avatar_NoFile;
                return BackToProfile(id);
            }
            byte[] png = null;
            var check = picture.ContentLength > LogoImage.MaxFileBytes
                ? LogoImage.Check.TooLarge
                : LogoImage.Convert(picture.InputStream, out png);
            if (check != LogoImage.Check.Ok)
            {
                TempData["AvatarError"] = LogoImage.Message(check);
                return BackToProfile(id);
            }
            Avatars.Set(id, png);
            Log.Information("Account: {User} set the picture of user {UserId}", User.Username(), id);
            TempData["AvatarSaved"] = Resources.Avatar_Saved;
            return BackToProfile(id);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult RemoveAvatar(Guid id)
        {
            if (!MayChangeAvatar(id))
            {
                return RedirectToAction("Unauthorized", "Home");
            }
            Avatars.Remove(id);
            Log.Information("Account: {User} removed the picture of user {UserId}", User.Username(), id);
            TempData["AvatarSaved"] = Resources.Avatar_Removed;
            return BackToProfile(id);
        }

        /// <summary>Users change their own picture; system administrators anyone's (to take down an unsuitable one).</summary>
        private bool MayChangeAvatar(Guid id)
        {
            return id != Guid.Empty && (id == User.Id() || User.IsInRole(Definitions.Roles.Administrator));
        }

        private ActionResult BackToProfile(Guid id)
        {
            var page = MembershipService.IsReadOnly() ? "Detail" : "Edit";
            return Redirect(Url.Action(page, new { id }) + "#picture");
        }
    }

    /// <summary>The Picture section of a profile (Views/Account/_Picture.cshtml).</summary>
    public class PictureModel
    {
        public Guid Id { get; set; }
        /// <summary>The user's name, for the initials when there is no picture.</summary>
        public string Name { get; set; }
    }
}
