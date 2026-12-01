using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using System.Web.Mvc.Html;
using System.Reflection;
using System.Text;
using System.Web.Routing;
using System.Linq.Expressions;
using Bonobo.Git.Server.Models;
using System.ComponentModel.DataAnnotations;

namespace Bonobo.Git.Server.Helpers
{
    public static class CustomHtmlHelpers
    {
        public static IHtmlString AssemblyVersion(this HtmlHelper helper)
        {
            return MvcHtmlString.Create(Assembly.GetExecutingAssembly().GetName().Version.ToString());
        }

        /// <summary>
        /// The signed-in user's colour theme for the html element's data-theme attribute: "light",
        /// "dark" or "auto" (follow the operating system; also for anonymous visitors).
        /// </summary>
        public static string CurrentTheme(this HtmlHelper helper)
        {
            return CurrentAppearance(helper).Theme.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// The signed-in user's Appearance settings (the defaults for anonymous visitors, and when the
        /// preference store isn't available).
        /// </summary>
        public static Data.AppearanceSettings CurrentAppearance(this HtmlHelper helper)
        {
            var user = helper.ViewContext.HttpContext.User;
            if (user == null || !user.Identity.IsAuthenticated)
            {
                return Data.AppearanceSettings.Default;
            }
            var preferences = DependencyResolver.Current.GetService<Data.IUserPreferenceRepository>();
            return preferences == null ? Data.AppearanceSettings.Default : preferences.GetAppearance(user.Id());
        }

        /// <summary>
        /// Attributes for the html element that apply the user's text sizes, tab width and line wrapping
        /// (CSS variables --page-size, --code-size, --tab-size and the class wrap-lines); nothing for the defaults.
        /// </summary>
        public static IHtmlString AppearanceAttributes(this HtmlHelper helper)
        {
            var a = CurrentAppearance(helper);
            var style = new List<string>();
            if (a.PageSize != Data.AppearanceSettings.DefaultPageSize) style.Add("--page-size:" + a.PageSize + "px");
            if (a.CodeSize != Data.AppearanceSettings.DefaultCodeSize) style.Add("--code-size:" + a.CodeSize + "px");
            if (a.TabSize != Data.AppearanceSettings.DefaultTabSize) style.Add("--tab-size:" + a.TabSize);
            var html = "";
            if (style.Count > 0) html += " style=\"" + string.Join(";", style) + "\"";
            if (a.WrapLines) html += " class=\"wrap-lines\"";
            return new HtmlString(html);
        }

        /// <summary>
        /// Renders markdown from a repository to sanitized HTML. Relative links and images are
        /// resolved against <paramref name="baseDirectory"/> and point to the repository's
        /// Blob, Tree and Raw pages for the same branch.
        /// </summary>
        public static IHtmlString MarkdownToHtml(this HtmlHelper helper, string markdownText, Guid repositoryId, string branch, string baseDirectory)
        {
            var url = new UrlHelper(helper.ViewContext.RequestContext);
            var encodedName = PathEncoder.Encode(branch);
            Func<string, MarkdownLinkTarget, string> urlForPath = (path, target) =>
            {
                var encodedPath = PathEncoder.Encode(path, allowSlash: true);
                switch (target)
                {
                    case MarkdownLinkTarget.Image:
                        return url.Action("Raw", "Repository", new { id = repositoryId, encodedName, encodedPath, display = true });
                    case MarkdownLinkTarget.Directory:
                        return url.Action("Tree", "Repository", new { id = repositoryId, encodedName, encodedPath });
                    default:
                        return url.Action("Blob", "Repository", new { id = repositoryId, encodedName, encodedPath });
                }
            };
            return MvcHtmlString.Create(MarkdownRenderer.Render(markdownText, baseDirectory, urlForPath));
        }

        public static MvcHtmlString DisplayEnum(this HtmlHelper helper, Enum e)
        {
            string result = "[[" + e.ToString() + "]]";
            var memberInfo = e.GetType().GetMember(e.ToString()).FirstOrDefault();
            if (memberInfo != null)
            {
                var display = memberInfo.GetCustomAttributes(false)
                    .OfType<DisplayAttribute>()
                    .LastOrDefault();

                if (display != null)
                {
                    result = display.GetName();
                }
            }

            return MvcHtmlString.Create(result);
        }
    }
}
