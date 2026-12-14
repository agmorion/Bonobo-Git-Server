using Bonobo.Git.Server.App_Start;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Helpers;
using Bonobo.Git.Server.Security;
using Serilog;
using System;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Web;
using System.Web.Mvc;
using Unity;

namespace Bonobo.Git.Server
{
    public class GitAuthorizeAttribute : AuthorizeAttribute
    {
        /// <summary>Set for a CI job token: the id of the only repository it may pull.</summary>
        public const string CiJobRepositoryClaim = "bonobo:ci-job-repository";

        /// <summary>Set when the password was a personal access token: the token's id.</summary>
        public const string AccessTokenClaim = "bonobo:access-token";

        /// <summary>HttpContext.Items key of the <see cref="Data.AccessToken"/> a request was made with.</summary>
        public const string AccessTokenItem = "bonobo:access-token";

        [Dependency]
        public IMembershipService MembershipService { get; set; }

        [Dependency]
        public IAuthenticationProvider AuthenticationProvider { get; set; }

        [Dependency]
        public IRepositoryPermissionService RepositoryPermissionService { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [OptionalDependency]
        public IRepositoryRedirectRepository RedirectRepository { get; set; }

        [Dependency]
        public Ci.CiService Ci { get; set; }

        [Dependency]
        public AccessTokenService AccessTokens { get; set; }

        /// <summary>
        /// Anonymous pull is allowed for the repository at the path, or for the repository an old
        /// path redirects to (so anonymous clones of a moved public repository follow it).
        /// </summary>
        private bool AnonymousMayPull(string repoName)
        {
            if (RepositoryPermissionService.HasPermission(Guid.Empty, repoName, RepositoryAccessLevel.Pull))
            {
                return true;
            }
            if (RedirectRepository == null || string.IsNullOrEmpty(repoName) || RepositoryRepository.GetRepository(repoName) != null)
            {
                return false;
            }
            var id = RedirectRepository.Find(repoName);
            return id.HasValue && RepositoryPermissionService.HasPermission(Guid.Empty, id.Value, RepositoryAccessLevel.Pull);
        }

        /// <summary>
        /// The repository's full path from a git request path, e.g. "/app/tools/repo.git/info/refs"
        /// gives "tools/repo".  Returns null if the path isn't a git URL.
        /// </summary>
        public static string GetRepoPath(string path, string applicationPath)
        {
            var relative = path ?? "";
            var app = (applicationPath ?? "").TrimEnd('/');
            if (app.Length > 0 && relative.StartsWith(app + "/", StringComparison.OrdinalIgnoreCase))
            {
                relative = relative.Substring(app.Length);
            }
            string repositoryPath, endpoint;
            return GitRoute.TryParse(relative, out repositoryPath, out endpoint) ? repositoryPath : null;
        }

        public override void OnAuthorization(System.Web.Mvc.AuthorizationContext filterContext)
        {
            if (filterContext == null)
            {
                throw new ArgumentNullException("filterContext");
            }

            HttpContextBase httpContext = filterContext.HttpContext;

            string incomingRepoName = GetRepoPath(httpContext.Request.Path, httpContext.Request.ApplicationPath) ?? "";
            string repoName = Repository.NormalizeRepositoryName(incomingRepoName, RepositoryRepository);

            // Add header to prevent redirection to login page even if we fail auth later (see IAuthenticationProvider.Configure)
            // If we don't fail auth later, then this is benign
            httpContext.Request.Headers.Add("AuthNoRedirect", "1");

            if (httpContext.Request.IsAuthenticated && httpContext.User != null && httpContext.User.Identity is System.Security.Claims.ClaimsIdentity)
            {
                // We already have a claims id, we don't need to worry about the rest of these checks
                Log.Verbose("GitAuth: User {username} already has identity", httpContext.User.DisplayName());
                return;
            }

            string authHeader = httpContext.Request.Headers["Authorization"];

            if (String.IsNullOrEmpty(authHeader))
            {
                // We don't have an auth header, but if we're doing an anonymous operation, that's OK
                if (AnonymousMayPull(repoName))
                {
                    // Allow this through.  If it turns out they're actually trying to do an anon push and that's not allowed for this repo
                    // then the GitController will reject them in there
                    Log.Information("GitAuth: No auth header, anon operation may be allowed");
                    return;
                }
                else
                {
                    // If we're not even allowed to do an anonymous pull, then we should bounce this now, 
                    // and tell the other end to try again with an auth header included next time
                    httpContext.Response.Headers.Add("WWW-Authenticate", "Basic realm=\"Bonobo Git\"");
                    filterContext.Result = new HttpStatusCodeResult(HttpStatusCode.Unauthorized);

                    Log.Warning("GitAuth: No auth header, anon operations not allowed");
                    return;
                }
            }

            // Process the auth header and see if we've been given valid credentials
            if (!IsUserAuthorized(authHeader, httpContext))
            {
                filterContext.Result = new HttpStatusCodeResult(HttpStatusCode.Unauthorized);
            }
        }

        private bool IsUserAuthorized(string authHeader, HttpContextBase httpContext)
        {
            string username, password;
            if (!TryParseBasic(authHeader, out username, out password))
            {
                Log.Warning("GitAuth: the Authorization header isn't valid Basic authentication - failing auth");
                return false;
            }

            Log.Verbose("GitAuth: Trying to auth user {username}", username);

            if (username == Bonobo.Git.Server.Ci.CiTokens.JobTokenUser)
            {
                // A runner fetching the repository of the job it runs: pull on that repository only, while the job runs.
                var job = Ci.RunningJobByToken(password);
                if (job == null)
                {
                    Log.Warning("GitAuth: unknown or finished CI job token");
                    return false;
                }
                httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.Name, username),
                    new Claim(CiJobRepositoryClaim, job.Pipeline.RepositoryId.ToString())
                }));
                return true;
            }

            if (AccessTokenService.LooksLikeToken(password))
            {
                // A personal access token: it identifies its owner, whatever user name was typed.  Never
                // tried as a password (no password can start with the prefix).
                return AuthorizeAccessToken(password, httpContext);
            }

            if (!String.IsNullOrEmpty(username) && !String.IsNullOrEmpty(password))
            {
                if (AuthenticationProvider is WindowsAuthenticationProvider && MembershipService is EFMembershipService)
                {
                    Log.Verbose("GitAuth: Going to windows auth (EF Membership) for user {username}", username);
                    if (ADHelper.ValidateUser(username, password))
                    {
                        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(AuthenticationProvider.GetClaimsForUser(username)));
                        Log.Verbose("GitAuth: User {username} authorised by direct windows auth", username);
                        return true;
                    }
                }
                else
                {
                    Log.Verbose("GitAuth: Going to membership service for user {username}", username);

                    if (MembershipService.ValidateUser(username, password) == ValidationResult.Success)
                    {
                        httpContext.User =
                            new ClaimsPrincipal(new ClaimsIdentity(AuthenticationProvider.GetClaimsForUser(username)));
                        Log.Verbose("GitAuth: User {username} authorised by membership service", username);
                        return true;
                    }
                    Log.Warning("GitAuth: Membership service failed auth for {username}", username);
                }
            }
            else
            {
                Log.Warning("GitAuth: Blank name or password {username}", username);
            }
            Log.Warning("GitAuth: User {username} not authorized", username);
            return false;
        }

        /// <summary>
        /// Reads "Basic base64(user:password)".  git encodes the text as UTF-8.  Anything else (another
        /// scheme, bad base64, no colon) is refused, which answers 401 rather than an error page.
        /// </summary>
        public static bool TryParseBasic(string header, out string username, out string password)
        {
            username = password = null;
            const string scheme = "Basic ";
            if (header == null || !header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string value;
            try
            {
                value = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(header.Substring(scheme.Length).Trim()));
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                // Not valid UTF-8 (DecoderFallbackException).
                return false;
            }
            var colon = value.IndexOf(':');
            if (colon == -1)
            {
                return false;
            }
            username = value.Substring(0, colon);
            password = value.Substring(colon + 1);
            return true;
        }

        private bool AuthorizeAccessToken(string secret, HttpContextBase httpContext)
        {
            var token = AccessTokens.Authenticate(secret, httpContext.Request.UserHostAddress);
            if (token == null)
            {
                return false;
            }
            var owner = MembershipService.GetUserModel(token.UserId);
            var claims = owner == null ? null : AuthenticationProvider.GetClaimsForUser(owner.Username);
            if (claims == null)
            {
                Log.Warning("GitAuth: the owner {UserId} of access token {TokenId} no longer exists", token.UserId, token.Id);
                return false;
            }
            var identity = new ClaimsIdentity(claims);
            identity.AddClaim(new Claim(AccessTokenClaim, token.Id.ToString()));
            httpContext.User = new ClaimsPrincipal(identity);
            httpContext.Items[AccessTokenItem] = token;
            Log.Verbose("GitAuth: User {username} authorised by access token {TokenId}", owner.Username, token.Id);
            return true;
        }
    }
}