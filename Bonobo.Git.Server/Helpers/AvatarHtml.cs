using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using System.Web.Mvc;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;

namespace Bonobo.Git.Server.Helpers
{
    /// <summary>
    /// User pictures (docs/design/avatars.md): a user's uploaded picture, or a coloured circle with
    /// their initials.  Commit authors are matched to users by email address.
    /// </summary>
    public static class AvatarHtml
    {
        private const string UsersByEmailKey = "Bonobo.AvatarHtml.UsersByEmail";

        /// <summary>
        /// A user's picture: <paramref name="size"/> is tiny (20px), small (32px), medium (64px) or
        /// large (128px), plus any extra classes.
        /// </summary>
        public static IHtmlString UserAvatar(this HtmlHelper html, Guid userId, string displayName, string size = "small")
        {
            var version = Avatars()?.Version(userId);
            if (version.HasValue)
            {
                var url = new UrlHelper(html.ViewContext.RequestContext).Action("Avatar", "Account", new { id = userId, v = version.Value });
                return new HtmlString(string.Format("<img class=\"user-avatar {0}\" src=\"{1}\" alt=\"\" loading=\"lazy\" />",
                    HttpUtility.HtmlAttributeEncode(size), HttpUtility.HtmlAttributeEncode(url)));
            }
            return Placeholder(displayName, size);
        }

        /// <summary>
        /// A commit author's picture: the picture of the user with that email address; otherwise, when
        /// Settings allow it, the author's picture on gravatar.com; otherwise their initials.
        /// </summary>
        public static IHtmlString AuthorAvatar(this HtmlHelper html, string name, string email, string gravatarUrl, string size = "commit")
        {
            var user = UserByEmail(html, email);
            if (user != null)
            {
                return UserAvatar(html, user.Id, user.DisplayName, size);
            }
            if (UserConfiguration.Current.UsesGravatar && !string.IsNullOrEmpty(gravatarUrl))
            {
                return new HtmlString(string.Format("<img class=\"user-avatar {0}\" src=\"{1}\" alt=\"\" loading=\"lazy\" />",
                    HttpUtility.HtmlAttributeEncode(size), HttpUtility.HtmlAttributeEncode(gravatarUrl)));
            }
            return Placeholder(name, size);
        }

        /// <summary>
        /// A comma-separated list of users, each with a tiny picture, linking to their profiles.  Built in
        /// one piece so that no stray space ends up before a comma; the spacing is in Site.css (.user-list).
        /// </summary>
        public static IHtmlString UserList(this HtmlHelper html, IEnumerable<UserModel> users)
        {
            var list = (users ?? Enumerable.Empty<UserModel>()).ToList();
            var sb = new System.Text.StringBuilder("<span class=\"user-list\">");
            for (var i = 0; i < list.Count; i++)
            {
                var user = list[i];
                sb.Append("<span class=\"user-name\">")
                  .Append(UserAvatar(html, user.Id, user.DisplayName, "tiny"))
                  .Append("<span>")
                  .Append(System.Web.Mvc.Html.LinkExtensions.ActionLink(html, user.DisplayName, "Detail", "Account", new { id = user.Id }, new { title = user.Username }))
                  .Append(i + 1 < list.Count ? "," : "")
                  .Append("</span></span>");
            }
            return new HtmlString(sb.Append("</span>").ToString());
        }

        /// <summary>"Given Surname", or the username when the user has neither (as UserModel.DisplayName).</summary>
        public static string DisplayName(string username, string givenName, string surname)
        {
            var name = ((givenName ?? "") + " " + (surname ?? "")).Trim();
            return name.Length > 0 ? name : username;
        }

        /// <summary>The initials of a name: the first letters of its first and last words ("Ada Lovelace" is AL).</summary>
        public static string Initials(string name)
        {
            var words = (name ?? "").Split(new[] { ' ', '\t', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                return "?";
            }
            var first = FirstLetter(words[0]);
            return words.Length == 1 ? first : first + FirstLetter(words[words.Length - 1]);
        }

        private static string FirstLetter(string word)
        {
            var length = char.IsHighSurrogate(word[0]) && word.Length > 1 ? 2 : 1;
            return word.Substring(0, length).ToUpperInvariant();
        }

        private static IHtmlString Placeholder(string name, string size)
        {
            return new HtmlString(string.Format("<span class=\"user-avatar {0} letter color-{1}\" aria-hidden=\"true\">{2}</span>",
                HttpUtility.HtmlAttributeEncode(size), GroupHtml.ColorIndex(name), HttpUtility.HtmlEncode(Initials(name))));
        }

        private static IUserAvatarRepository Avatars()
        {
            return DependencyResolver.Current.GetService<IUserAvatarRepository>();
        }

        /// <summary>The user with this email address (case-insensitive), looked up once per request.</summary>
        private static UserModel UserByEmail(HtmlHelper html, string email)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                return null;
            }
            var items = html.ViewContext.HttpContext.Items;
            var byEmail = items[UsersByEmailKey] as Dictionary<string, UserModel>;
            if (byEmail == null)
            {
                byEmail = new Dictionary<string, UserModel>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var membership = DependencyResolver.Current.GetService<IMembershipService>();
                    foreach (var user in membership?.GetAllUsers() ?? Enumerable.Empty<UserModel>())
                    {
                        // Two users with one address: neither is guessed.
                        if (string.IsNullOrWhiteSpace(user.Email))
                        {
                            continue;
                        }
                        var key = user.Email.Trim();
                        if (byEmail.ContainsKey(key))
                        {
                            byEmail[key] = null;
                        }
                        else
                        {
                            byEmail[key] = user;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Avatars: couldn't list the users to match commit authors");
                }
                items[UsersByEmailKey] = byEmail;
            }
            UserModel found;
            return byEmail.TryGetValue(email.Trim(), out found) ? found : null;
        }
    }
}
