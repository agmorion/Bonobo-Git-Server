using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Mvc;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Unity;

namespace Bonobo.Git.Server.Controllers
{
    /// <summary>
    /// Personal access tokens on the profile (Account/Tokens; docs/design/access-tokens.md, "Pages").
    /// Users make and revoke their own tokens; system administrators can see and revoke anyone's.
    /// </summary>
    public partial class AccountController
    {
        [Dependency]
        public AccessTokenService AccessTokens { get; set; }

        [Dependency]
        public IRepositoryPermissionService PermissionService { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        /// <summary>Null in Active Directory mode, which has no groups.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        private bool IsAdministrator
        {
            get { return User.IsInRole(Definitions.Roles.Administrator); }
        }

        /// <summary>The token page of a user (the signed-in user when id is empty), or null if not allowed.</summary>
        private AccessTokensModel TokensPage(Guid? id)
        {
            var ownerId = id ?? User.Id();
            if (ownerId != User.Id() && !IsAdministrator) return null;
            var owner = MembershipService.GetUserModel(ownerId);
            if (owner == null) return null;

            var model = new AccessTokensModel
            {
                OwnerId = owner.Id,
                OwnerName = owner.Username,
                IsSelf = owner.Id == User.Id(),
                Enabled = AccessTokenSettings.Enabled,
                MaximumDays = AccessTokenSettings.MaximumDays,
                GroupsAvailable = GroupRepository != null,
                ProfileReadOnly = MembershipService.IsReadOnly(),
                Name = "",
                Expires = DateTime.UtcNow.Date.AddDays(AccessTokenSettings.DefaultLifetimeDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Scopes = new List<string> { AccessTokenScopes.ReadRepository },
                Kind = AccessTokenResourceKind.All,
            };
            model.Today = DateTime.UtcNow.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            model.LastDay = DateTime.UtcNow.Date.AddDays(model.MaximumDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var now = AccessTokens.Now();
            foreach (var token in AccessTokens.ForUser(owner.Id))
            {
                model.Tokens.Add(new AccessTokenRow
                {
                    Token = token,
                    Scopes = AccessTokenScopes.Parse(token.Scopes),
                    Expired = token.ExpiresAt <= now,
                    DaysLeft = (int)Math.Ceiling((token.ExpiresAt - now).TotalDays),
                    Resources = DescribeResources(token),
                });
            }

            if (model.IsSelf)
            {
                // What the owner can choose from: groups where they have a role, repositories they can pull.
                if (GroupRepository != null)
                {
                    var roles = PermissionService.GetGroupRoles(owner.Id);
                    model.GroupChoices = roles.Keys
                        .Select(g => new KeyValuePair<Guid, string>(g, GroupRepository.GetFullPath(g)))
                        .Where(g => g.Value != null)
                        .OrderBy(g => g.Value, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                model.RepositoryChoices = PermissionService.GetAllPermittedRepositories(owner.Id, RepositoryAccessLevel.Pull)
                    .Select(r => new KeyValuePair<Guid, string>(r.Id, PathResolver.GetFullPath(r)))
                    .OrderBy(r => r.Value, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            return model;
        }

        private List<string> DescribeResources(AccessToken token)
        {
            var result = new List<string>();
            foreach (var resource in token.Resources)
            {
                if (resource.RepositoryGroupId.HasValue)
                {
                    var path = GroupRepository?.GetFullPath(resource.RepositoryGroupId.Value);
                    if (path != null) result.Add(string.Format(Resources.Tokens_GroupAndBelow, path));
                }
                else if (resource.RepositoryId.HasValue)
                {
                    var repository = RepositoryRepository.GetRepository(resource.RepositoryId.Value);
                    if (repository != null) result.Add(PathResolver.GetFullPath(repository));
                }
            }
            return result.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Account/Tokens, Account/Tokens/<user id> (administrators)
        [WebAuthorize]
        public ActionResult Tokens(Guid? id)
        {
            var model = TokensPage(id);
            return model == null ? (ActionResult)RedirectToAction("Unauthorized", "Home") : View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult CreateToken(string name, string expires, string[] scopes, AccessTokenResourceKind kind = AccessTokenResourceKind.All,
            Guid[] groups = null, Guid[] repositories = null)
        {
            var model = TokensPage(null);
            if (model == null) return RedirectToAction("Unauthorized", "Home");
            if (!model.Enabled) return RedirectToAction("Tokens");

            model.Name = name ?? "";
            model.Expires = expires ?? "";
            model.Scopes = AccessTokenScopes.Parse(scopes);
            model.Kind = kind;
            // Only what the owner can reach is accepted (the pages offer nothing else).
            var groupIds = (groups ?? new Guid[0]).Where(g => model.GroupChoices.Any(c => c.Key == g)).Distinct().ToList();
            var repositoryIds = (repositories ?? new Guid[0]).Where(r => model.RepositoryChoices.Any(c => c.Key == r)).Distinct().ToList();
            model.ChosenGroups = groupIds;
            model.ChosenRepositories = repositoryIds;
            if (kind == AccessTokenResourceKind.Groups && !model.GroupsAvailable)
            {
                kind = AccessTokenResourceKind.Repositories;
            }

            DateTime date;
            if (!DateTime.TryParseExact(expires ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                model.Error = string.Format(Resources.Tokens_Error_Expiry, model.MaximumDays);
                return View("Tokens", model);
            }
            // The token works until the end of the chosen day (UTC).
            var expiresAt = date.Date.AddDays(1);
            model.Error = AccessTokens.Problem(name, expiresAt, model.Scopes, kind, groupIds, repositoryIds);
            if (model.Error != null)
            {
                return View("Tokens", model);
            }

            var created = AccessTokens.Create(User.Id(), name, expiresAt, model.Scopes, kind, groupIds, repositoryIds);
            var page = TokensPage(null);
            page.Created = created;
            page.ExampleUrl = ExampleCloneUrl(page.OwnerName, page.RepositoryChoices, created.Token);
            return View("Tokens", page);
        }

        /// <summary>
        /// An example clone URL for a repository the token reaches, with the user name but not the token:
        /// git asks for the password, and a token written into a URL ends up in .git/config.
        /// </summary>
        private string ExampleCloneUrl(string username, List<KeyValuePair<Guid, string>> repositories, AccessToken token)
        {
            var path = repositories.Where(r => AccessTokens.Reaches(token, r.Key)).Select(r => r.Value).FirstOrDefault() ?? "repository";
            var uri = new Uri(Request.Url, Url.Content("~/" + path + ".git"));
            return uri.Scheme + "://" + Uri.EscapeDataString(username) + "@" + uri.Authority + uri.PathAndQuery;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult RevokeToken(long tokenId, Guid? id)
        {
            var model = TokensPage(id);
            if (model == null) return RedirectToAction("Unauthorized", "Home");
            AccessTokens.Revoke(tokenId, model.OwnerId);
            return RedirectToAction("Tokens", new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [WebAuthorize]
        public ActionResult RevokeAllTokens(Guid? id)
        {
            var model = TokensPage(id);
            if (model == null) return RedirectToAction("Unauthorized", "Home");
            AccessTokens.RevokeAll(model.OwnerId);
            return RedirectToAction("Tokens", new { id });
        }
    }

    public class AccessTokenRow
    {
        public AccessToken Token { get; set; }
        public List<string> Scopes { get; set; }
        public bool Expired { get; set; }
        public int DaysLeft { get; set; }
        /// <summary>The chosen groups and repositories that still exist, as paths (empty for "all").</summary>
        public List<string> Resources { get; set; }
    }

    public class AccessTokensModel
    {
        public Guid OwnerId { get; set; }
        public string OwnerName { get; set; }
        /// <summary>The signed-in user's own page (only then can tokens be made).</summary>
        public bool IsSelf { get; set; }
        public bool Enabled { get; set; }
        public int MaximumDays { get; set; }
        public bool GroupsAvailable { get; set; }
        /// <summary>Active Directory mode: the profile is the Detail page, not Edit.</summary>
        public bool ProfileReadOnly { get; set; }
        public List<AccessTokenRow> Tokens { get; } = new List<AccessTokenRow>();
        public List<KeyValuePair<Guid, string>> GroupChoices { get; set; } = new List<KeyValuePair<Guid, string>>();
        public List<KeyValuePair<Guid, string>> RepositoryChoices { get; set; } = new List<KeyValuePair<Guid, string>>();

        // The form (kept when it is shown again with an error).
        public string Name { get; set; }
        public string Expires { get; set; }
        public string Today { get; set; }
        public string LastDay { get; set; }
        public List<string> Scopes { get; set; }
        public AccessTokenResourceKind Kind { get; set; }
        public List<Guid> ChosenGroups { get; set; } = new List<Guid>();
        public List<Guid> ChosenRepositories { get; set; } = new List<Guid>();
        public string Error { get; set; }

        /// <summary>Set right after a token was made: its secret is shown this once.</summary>
        public NewAccessToken Created { get; set; }
        public string ExampleUrl { get; set; }
    }
}
