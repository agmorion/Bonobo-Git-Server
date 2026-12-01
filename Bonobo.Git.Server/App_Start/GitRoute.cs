using System;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;

namespace Bonobo.Git.Server.App_Start
{
    /// <summary>
    /// Matches git URLs whose repository path may contain groups, e.g.
    /// "tools/build/scripts.git/info/refs".  A normal MVC route can't do this, because a catch-all
    /// parameter must come last.  These routes are only used for incoming requests; they never
    /// generate URLs.
    /// </summary>
    public class GitRoute : RouteBase
    {
        /// <summary>
        /// A repository path followed by ".git" and optionally one of git's smart HTTP endpoints
        /// (or a trailing slash, for a browser).  The repository part is matched lazily, so
        /// "a.git.git/info/refs" gives "a.git".
        /// </summary>
        public static readonly Regex Pattern = new Regex(
            @"^(?<repo>[^/].*?)\.git(?<rest>/info/refs|/git-upload-pack|/git-receive-pack|/)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Repository web pages, e.g. "Repository/{id}/master/Tree/vendor.git": a file or folder
        /// whose name ends in ".git" must not be taken for a git URL.
        /// </summary>
        private static readonly Regex WebPage = new Regex(
            @"^Repository/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(/|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public const string InfoRefs = "/info/refs";
        public const string UploadPack = "/git-upload-pack";
        public const string ReceivePack = "/git-receive-pack";
        public const string BaseUrl = "";

        private readonly string _endpoint;
        private readonly string _action;
        private readonly string _httpMethod;

        public GitRoute(string endpoint, string action, string httpMethod)
        {
            _endpoint = endpoint;
            _action = action;
            _httpMethod = httpMethod;
        }

        /// <summary>The repository path and endpoint of an application-relative path, or false.</summary>
        public static bool TryParse(string path, out string repositoryPath, out string endpoint)
        {
            repositoryPath = endpoint = null;
            var relative = (path ?? "").TrimStart('~').TrimStart('/');
            var match = Pattern.Match(relative);
            if (!match.Success || WebPage.IsMatch(relative))
            {
                return false;
            }
            repositoryPath = match.Groups["repo"].Value;
            endpoint = match.Groups["rest"].Value == "/" ? BaseUrl : match.Groups["rest"].Value;
            return true;
        }

        public override RouteData GetRouteData(HttpContextBase httpContext)
        {
            var request = httpContext.Request;
            if (!string.Equals(request.HttpMethod, _httpMethod, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string repositoryPath, endpoint;
            if (!TryParse(request.AppRelativeCurrentExecutionFilePath + request.PathInfo, out repositoryPath, out endpoint) ||
                !string.Equals(endpoint, _endpoint, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var data = new RouteData(this, new MvcRouteHandler());
            data.Values["controller"] = "Git";
            data.Values["action"] = _action;
            data.Values["repositoryName"] = repositoryPath;
            return data;
        }

        public override VirtualPathData GetVirtualPath(RequestContext requestContext, RouteValueDictionary values)
        {
            return null;
        }
    }
}
