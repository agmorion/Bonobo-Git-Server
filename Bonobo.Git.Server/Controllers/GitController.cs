using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Git.GitService;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Web.Mvc;
using Unity;
using Repository = LibGit2Sharp.Repository;

namespace Bonobo.Git.Server.Controllers
{
    [GitAuthorize]
    [RepositoryNameNormalizer("repositoryName")]
    public class GitController : Controller
    {
        [Dependency]
        public IRepositoryPermissionService RepositoryPermissionService { get; set; }

        [Dependency]
        public IRepositoryPathResolver PathResolver { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        [Dependency]
        public IMembershipService MembershipService { get; set; }

        [Dependency]
        public IGitService GitService { get; set; }

        [Dependency]
        public PushToCreateService PushToCreate { get; set; }

        [Dependency]
        public AccessTokenService AccessTokens { get; set; }

        /// <summary>The personal access token this request was made with, or null (see GitAuthorizeAttribute).</summary>
        private AccessToken RequestToken
        {
            get
            {
                var token = HttpContext == null ? null : HttpContext.Items[GitAuthorizeAttribute.AccessTokenItem] as AccessToken;
                if (token != null) return token;
                var principal = User as System.Security.Claims.ClaimsPrincipal;
                var claim = principal == null ? null : principal.FindFirst(GitAuthorizeAttribute.AccessTokenClaim);
                long id;
                return claim != null && long.TryParse(claim.Value, out id) ? AccessTokens.Get(id) : null;
            }
        }

        /// <summary>Old paths of moved and renamed repositories; null in Active Directory mode.</summary>
        [OptionalDependency]
        public IRepositoryRedirectRepository RedirectRepository { get; set; }

        public ActionResult SecureGetInfoRefs(String repositoryName, String service)
        {
            bool isPush = String.Equals("git-receive-pack", service, StringComparison.OrdinalIgnoreCase);

            if (UsesDefaultPassword())
            {
                Log.Warning("GitC: refusing a git request made with the default admin password");
                return GitError(service, App_GlobalResources.Resources.DefaultPassword_Git);
            }

            if (!RepositoryIsValid(repositoryName))
            {
                // An old path of a moved or renamed repository: send git to the current one.  Git
                // follows the redirect for this request, but uses the new URL for the rest (and
                // prints "redirecting to") only when the redirect is its very first answer: an
                // anonymous clone, or a password given in the URL.  After a 401 and a password from
                // a credential helper, which is how every push signs in, git still sends the next
                // request (the POST) to the old path, so those are served there as well (see
                // CurrentRepository).
                var currentPath = RedirectTarget(repositoryName);
                if (currentPath != null)
                {
                    Log.Information("GitC: redirecting {OldPath} to {NewPath}", repositoryName, currentPath);
                    return RedirectPermanent(AbsoluteGitUrl(currentPath, "/info/refs") + Request.Url.Query);
                }

                // This isn't a real repo - but we might consider allowing creation
                if (isPush && UserConfiguration.Current.AllowPushToCreate)
                {
                    // The old path of a repository this user can't see: refuse with an explanation
                    // rather than take the path over (which would break the redirect for others).
                    // The repository isn't named, since the user may not know it exists.
                    // (Git requests carry a ClaimsIdentity without an authentication type, so
                    // IsAuthenticated is always false here; a signed-in user has an id.)
                    if (User.Id() != Guid.Empty && PushToCreate.IsOldPath(repositoryName))
                    {
                        Log.Information("GitC: refusing push-to-create of {Path} by {User}: old path of a moved repository", repositoryName, User.Username());
                        return GitError(service, string.Format(App_GlobalResources.Resources.PushToCreate_OldPath, repositoryName.TrimEnd('/')));
                    }
                    // A personal access token needs create_repository, and creates only within its resources.
                    var token = RequestToken;
                    if (token != null && !AccessTokenScopes.AllowCreate(AccessTokenScopes.Parse(token.Scopes)))
                    {
                        Log.Information("GitC: refusing push-to-create of {Path}: access token {TokenId} lacks create_repository", repositoryName, token.Id);
                        return GitError(service, App_GlobalResources.Resources.Tokens_Git_NoCreate);
                    }
                    // Checks the permissions for the repository and any groups it needs.
                    Func<Guid?, bool> tokenAllows = null;
                    if (token != null) tokenAllows = parent => AccessTokens.AllowsCreate(token, parent);
                    if (PushToCreate.TryCreate(User.Id(), repositoryName, tokenAllows) == null)
                    {
                        if (token != null)
                        {
                            return GitError(service, App_GlobalResources.Resources.Tokens_Git_NoCreateHere);
                        }
                        return UnauthorizedResult();
                    }
                }
                else
                {
                    return new HttpNotFoundResult();
                }
            }

            var requiredLevel = isPush ? RepositoryAccessLevel.Push : RepositoryAccessLevel.Pull;
            if (MayAccess(repositoryName, requiredLevel))
            {
                return GetInfoRefs(repositoryName, service);
            }
            else
            {
                var token = RequestToken;
                if (token != null && RepositoryPermissionService.HasPermission(User.Id(), repositoryName, requiredLevel))
                {
                    // The owner may, the token may not: say so, rather than ask for a password again.
                    Log.Warning("GitC: access token {TokenId} of {User} doesn't allow {Permission} on {RepositoryName}",
                        token.Id, User.Username(), requiredLevel, repositoryName);
                    return GitError(service, string.Format(App_GlobalResources.Resources.Tokens_Git_NotAllowed,
                        isPush ? AccessTokenScopes.WriteRepository : AccessTokenScopes.ReadRepository));
                }
                Log.Warning("GitC: SecureGetInfoRefs unauth because User {UserId} doesn't have permission {Permission} on  repo {RepositoryName}",
                    User.Id(),
                    requiredLevel,
                    repositoryName);
                return UnauthorizedResult();
            }
        }

        [HttpPost]
        public ActionResult SecureUploadPack(String repositoryName)
        {
            if (!HasGitContentType("git-upload-pack"))
            {
                return new HttpStatusCodeResult(System.Net.HttpStatusCode.UnsupportedMediaType);
            }
            if (UsesDefaultPassword())
            {
                return new HttpStatusCodeResult(System.Net.HttpStatusCode.Forbidden);
            }
            string oldPath;
            repositoryName = CurrentRepository(repositoryName, "upload-pack", out oldPath);
            if (repositoryName == null)
            {
                return new HttpNotFoundResult();
            }

            if (MayAccess(repositoryName, RepositoryAccessLevel.Pull))
            {
                return ExecuteUploadPack(repositoryName);
            }
            else
            {
                return UnauthorizedResult();
            }
        }

        [HttpPost]
        public ActionResult SecureReceivePack(String repositoryName)
        {
            if (!HasGitContentType("git-receive-pack"))
            {
                return new HttpStatusCodeResult(System.Net.HttpStatusCode.UnsupportedMediaType);
            }
            if (UsesDefaultPassword())
            {
                return new HttpStatusCodeResult(System.Net.HttpStatusCode.Forbidden);
            }
            string oldPath;
            repositoryName = CurrentRepository(repositoryName, "receive-pack", out oldPath);
            if (repositoryName == null)
            {
                return new HttpNotFoundResult();
            }

            if (MayAccess(repositoryName, RepositoryAccessLevel.Push))
            {
                // Pushed through an old path: tell the user where the repository is now.
                var note = oldPath == null ? null : string.Format(App_GlobalResources.Resources.Git_RepositoryMoved, AbsoluteGitUrl(repositoryName, ""));
                return ExecuteReceivePack(repositoryName, note);
            }
            else
            {
                return UnauthorizedResult();
            }
        }

        /// <summary>
        /// git sends its own content type with every pack request.  A web page can't send that type
        /// to another site without the site's consent (CORS), so requiring it stops cross-site
        /// requests that would ride on a signed-in user's sign-in cookie.
        /// </summary>
        private bool HasGitContentType(string service)
        {
            var type = Request.ContentType ?? "";
            var semicolon = type.IndexOf(';');
            if (semicolon >= 0)
            {
                type = type.Substring(0, semicolon);
            }
            if (string.Equals(type.Trim(), "application/x-" + service + "-request", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            Log.Warning("GitC: {Service} request with content type {ContentType} refused", service, Request.ContentType);
            return false;
        }

        /// <summary>
        /// A CI job token (see GitAuthorizeAttribute) may only pull its job's repository; everyone else
        /// gets their permissions, limited by the scopes and resources of a personal access token.
        /// </summary>
        private bool MayAccess(string repositoryName, RepositoryAccessLevel level)
        {
            var principal = User as System.Security.Claims.ClaimsPrincipal;
            var jobRepository = principal == null ? null : principal.FindFirst(GitAuthorizeAttribute.CiJobRepositoryClaim);
            if (jobRepository != null)
            {
                if (level != RepositoryAccessLevel.Pull) return false;
                var repository = RepositoryRepository.GetRepository(repositoryName);
                return repository != null && repository.Id.ToString() == jobRepository.Value;
            }
            var token = RequestToken;
            if (token != null)
            {
                var repository = RepositoryRepository.GetRepository(repositoryName);
                if (repository == null || !AccessTokens.Allows(token, repository.Id, level)) return false;
            }
            return RepositoryPermissionService.HasPermission(User.Id(), repositoryName, level);
        }

        /// <summary>The request was made as the admin account, which still has its default password.</summary>
        private bool UsesDefaultPassword()
        {
            return DefaultPassword.IsInUse(MembershipService, User.Id(), User.Username());
        }

        /// <summary>
        /// This is the action invoked if you browse to a .git URL
        /// We just redirect to the repo details page, which is basically what GitHub does
        /// </summary>
        public ActionResult GitUrl(string repositoryName)
        {
            var repository = RepositoryRepository.GetRepository(repositoryName);
            if (repository == null)
            {
                var currentPath = RedirectTarget(repositoryName);
                repository = currentPath == null ? null : RepositoryRepository.GetRepository(currentPath);
            }
            if (repository == null)
            {
                return new HttpNotFoundResult();
            }
            return RedirectPermanent(Url.Action("Detail", "Repository", new { id = repository.Id }));
        }

        /// <summary>
        /// The current full path of the repository an old path redirects to, or null.  Only users who
        /// may pull the repository learn where it went; to everyone else the old path doesn't exist.
        /// </summary>
        private string RedirectTarget(string oldPath)
        {
            if (RedirectRepository == null || string.IsNullOrEmpty(oldPath))
            {
                return null;
            }
            var id = RedirectRepository.Find(oldPath);
            if (!id.HasValue || !RepositoryPermissionService.HasPermission(User.Id(), id.Value, RepositoryAccessLevel.Pull))
            {
                return null;
            }
            // A personal access token learns where a repository went only if the repository is within its reach.
            var token = RequestToken;
            if (token != null && !AccessTokens.Reaches(token, id.Value))
            {
                return null;
            }
            var repository = RepositoryRepository.GetAllRepositories().FirstOrDefault(r => r.Id == id.Value);
            return repository == null ? null : PathResolver.GetFullPath(repository);
        }

        /// <summary>
        /// The repository a pack request (fetch or push) is for: the path itself, or for an old path
        /// of a moved or renamed repository its current path (only for users who may pull it, as
        /// with the redirect), or null if neither is a repository.  Everything after this (the
        /// permission checks, git, the push hooks) works on the repository's current path, as if
        /// the request had been made there.
        /// </summary>
        /// <param name="oldPath">The old path the request was made to, or null.</param>
        private string CurrentRepository(string repositoryName, string service, out string oldPath)
        {
            oldPath = null;
            if (RepositoryIsValid(repositoryName))
            {
                return repositoryName;
            }
            var currentPath = RedirectTarget(repositoryName);
            if (currentPath == null || !RepositoryIsValid(currentPath))
            {
                return null;
            }
            Log.Information("GitC: {Service} for the old path {OldPath} served by {NewPath}", service, repositoryName, currentPath);
            oldPath = repositoryName;
            return currentPath;
        }

        private string AbsoluteGitUrl(string fullPath, string endpoint)
        {
            return new Uri(Request.Url, Url.Content("~/" + fullPath + ".git" + endpoint)).AbsoluteUri;
        }

        /// <param name="note">A message for the user, shown by git as "remote: ..." lines; or null.</param>
        private ActionResult ExecuteReceivePack(string repositoryName, string note = null)
        {
            return new GitCmdResult(
                "application/x-git-receive-pack-result",
                (outStream) =>
                {
                    var input = GetInputStream(disableBuffer: true);
                    if (note != null)
                    {
                        // The message goes ahead of git's answer on side-band channel 2, if the
                        // client asked for side-band (all git versions since 1.6 do when pushing).
                        string capabilities;
                        input = ReceivePackParser.ReadCommands(input, new List<ReceivePackPktLine>(), out capabilities);
                        var packets = SidebandMessage.For(capabilities, note);
                        if (packets != null)
                        {
                            outStream.Write(packets, 0, packets.Length);
                        }
                    }
                    GitService.ExecuteGitReceivePack(
                        Guid.NewGuid().ToString("N"),
                        repositoryName,
                        input,
                        outStream);
                });
        }

        private ActionResult ExecuteUploadPack(string repositoryName)
        {
            return new GitCmdResult(
                "application/x-git-upload-pack-result",
                (outStream) =>
                {
                    GitService.ExecuteGitUploadPack(
                        Guid.NewGuid().ToString("N"),
                        repositoryName,
                        GetInputStream(),
                        outStream);
                });
        }

        private ActionResult GetInfoRefs(String repositoryName, String service)
        {
            Response.StatusCode = 200;

            string contentType = String.Format("application/x-{0}-advertisement", service);
            string serviceName = service.Substring(4);
            string advertiseRefsContent = FormatMessage(String.Format("# service={0}\n", service)) + FlushMessage();

            return new GitCmdResult(
                contentType,
                (outStream) =>
                {
                    GitService.ExecuteServiceByName(
                        Guid.NewGuid().ToString("N"),
                        repositoryName,
                        serviceName,
                        new ExecutionOptions() { AdvertiseRefs = true },
                        GetInputStream(),
                        outStream
                    );
                },
                advertiseRefsContent);
        }

        /// <summary>
        /// Answers git's first request with an error message, which git prints as
        /// "fatal: remote error: ..." (an ERR line in the reference advertisement).
        /// </summary>
        private ActionResult GitError(string service, string message)
        {
            var body = PacketLine("# service=" + service + "\n") + "0000" + PacketLine("ERR " + message.Replace('\n', ' '));
            Response.AddHeader("Cache-Control", "no-cache");
            return Content(body, "application/x-" + service + "-advertisement", new System.Text.UTF8Encoding(false));
        }

        private static string PacketLine(string text)
        {
            return (System.Text.Encoding.UTF8.GetByteCount(text) + 4).ToString("x4") + text;
        }

        private ActionResult UnauthorizedResult()
        {
            Response.Clear();
            Response.AddHeader("WWW-Authenticate", "Basic realm=\"Bonobo Git\"");

            return new HttpStatusCodeResult(401);
        }

        private static String FormatMessage(String input)
        {
            return (input.Length + 4).ToString("X").PadLeft(4, '0') + input;
        }

        private static String FlushMessage()
        {
            return "0000";
        }

        private DirectoryInfo GetDirectoryInfo(String repositoryName)
        {
            return new DirectoryInfo(PathResolver.GetDirectoryForFullPath(repositoryName));
        }

        private bool RepositoryIsValid(string repositoryName)
        {
            DirectoryInfo directory;
            try
            {
                directory = GetDirectoryInfo(repositoryName);
            }
            catch (ArgumentException)
            {
                Log.Warning("GitC: Invalid repo path {RepositoryName}", repositoryName);
                return false;
            }
            var isValid = Repository.IsValid(directory.FullName);
            if (!isValid)
            {
                Log.Warning("GitC: Invalid repo {RepositoryName}", repositoryName);
            }
            return isValid;
        }

        private Stream GetInputStream(bool disableBuffer = false)
        {
            // For really large uploads we need to get a bufferless input stream and disable the max
            // request length.
            Stream requestStream = disableBuffer ?
                Request.GetBufferlessInputStream(disableMaxRequestLength: true) :
                Request.GetBufferedInputStream();

            return Request.Headers["Content-Encoding"] == "gzip" ?
                new GZipStream(requestStream, CompressionMode.Decompress) :
                requestStream;
        }

        protected override void OnException(ExceptionContext filterContext)
        {
            Exception exception = filterContext.Exception;
            Log.Error(exception, "Error caught in GitController");
            // The details stay in the log: they show the server's folders and code.
            filterContext.Result = new ContentResult { Content = "Internal server error; the details are in the server's log." };

            filterContext.ExceptionHandled = true;

            filterContext.HttpContext.Response.Clear();
            filterContext.HttpContext.Response.StatusCode = 500;
            filterContext.HttpContext.Response.StatusDescription = "Exception in GitController";
            filterContext.HttpContext.Response.TrySkipIisCustomErrors = true;
        }
    }
}
