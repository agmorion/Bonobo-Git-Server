using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Models;

namespace Bonobo.Git.Server.Helpers
{
    public static class GroupHtml
    {
        private const int Colors = 7;

        /// <summary>
        /// A group's icon, or GitLab's placeholder when it has none: a colored square with the
        /// group's first letter.  The color is fixed per name.
        /// </summary>
        public static IHtmlString GroupAvatar(this HtmlHelper html, string name, byte[] logo, string size = "small")
        {
            if (logo != null && logo.Length > 0)
            {
                return new HtmlString(string.Format("<img class=\"group-avatar {0}\" src=\"data:image/png;base64,{1}\" alt=\"\" />",
                    size, Convert.ToBase64String(logo)));
            }
            var text = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, char.IsSurrogate(name[0]) && name.Length > 1 ? 2 : 1).ToUpperInvariant();
            return new HtmlString(string.Format("<span class=\"group-avatar {0} letter color-{1}\" aria-hidden=\"true\">{2}</span>",
                size, ColorIndex(name), HttpUtility.HtmlEncode(text)));
        }

        /// <summary>A repository's logo, or the letter placeholder.</summary>
        public static IHtmlString RepositoryAvatar(this HtmlHelper html, string name, byte[] logo, string size = "small")
        {
            return GroupAvatar(html, name, logo, size + " repository");
        }

        /// <summary>
        /// The breadcrumb trail: "Groups › tools › build" followed by the current item.  For a
        /// top-level repository (no groups) the trail starts with "Repositories" instead.
        /// </summary>
        public static IHtmlString GroupBreadcrumbs(this HtmlHelper html, IEnumerable<RepositoryGroupModel> groups, string current, bool currentIsRepository)
        {
            var url = new UrlHelper(html.ViewContext.RequestContext);
            var trail = (groups ?? Enumerable.Empty<RepositoryGroupModel>()).ToList();
            var sb = new StringBuilder("<nav class=\"breadcrumbs\" aria-label=\"Breadcrumb\"><ol>");

            if (trail.Count == 0 && currentIsRepository)
            {
                sb.AppendFormat("<li><a href=\"{0}\">{1}</a></li>", url.Action("Index", "Repository"), HttpUtility.HtmlEncode(Resources.Layout_Repositories));
            }
            else
            {
                sb.AppendFormat("<li><a href=\"{0}\">{1}</a></li>", url.Action("Index", "Group"), HttpUtility.HtmlEncode(Resources.Group_Index_Title));
            }
            foreach (var group in trail)
            {
                sb.AppendFormat("<li><a href=\"{0}\" title=\"{1}\">{2}</a></li>",
                    url.Action("Detail", "Group", new { id = group.Id }),
                    HttpUtility.HtmlAttributeEncode(group.Path),
                    HttpUtility.HtmlEncode(group.Name));
            }
            if (!string.IsNullOrEmpty(current))
            {
                sb.AppendFormat("<li aria-current=\"page\">{0}</li>", HttpUtility.HtmlEncode(current));
            }
            sb.Append("</ol></nav>");
            return new HtmlString(sb.ToString());
        }

        public static string RoleName(this HtmlHelper html, Data.GroupRole? role)
        {
            return role.HasValue ? GroupRoleNames.Display(role.Value) : "";
        }

        internal static int ColorIndex(string name)
        {
            // A stable hash (string.GetHashCode differs between processes).
            unchecked
            {
                int hash = 17;
                foreach (var c in (name ?? "").ToLowerInvariant())
                {
                    hash = hash * 31 + c;
                }
                return Math.Abs(hash % Colors);
            }
        }
    }
}
