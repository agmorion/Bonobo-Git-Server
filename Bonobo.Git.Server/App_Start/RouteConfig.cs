using System;
using System.Web.Mvc;
using System.Web.Routing;

namespace Bonobo.Git.Server.App_Start
{
    public class RouteConfig
    {
        public static void RegisterRoutes(RouteCollection routes)
        {
            // Git URLs come first, so "group/repo.git" is never taken for a controller and action.
            // The repository path may include groups: "tools/build/scripts.git/info/refs".
            routes.Add("SecureInfoRefs", new GitRoute(GitRoute.InfoRefs, "SecureGetInfoRefs", "GET"));
            routes.Add("SecureUploadPack", new GitRoute(GitRoute.UploadPack, "SecureUploadPack", "POST"));
            routes.Add("SecureReceivePack", new GitRoute(GitRoute.ReceivePack, "SecureReceivePack", "POST"));
            routes.Add("GitBaseUrl", new GitRoute(GitRoute.BaseUrl, "GitUrl", "GET"));

            // The interface gitlab-runner calls (docs/design/runners.md).
            routes.MapRoute("RunnerVerify", "api/v4/runners/verify", new { controller = "RunnerApi", action = "Verify" });
            // gitlab-runner unregister: DELETE runners/managers for tokens created on a page, DELETE runners for older ones.
            routes.MapRoute("RunnerUnregisterManager", "api/v4/runners/managers", new { controller = "RunnerApi", action = "UnregisterManager" });
            // POST runners: registration with a registration token; DELETE runners: unregister (older runners).
            routes.MapRoute("RunnerRegister", "api/v4/runners", new { controller = "RunnerApi", action = "Register" },
                new { method = new System.Web.Routing.HttpMethodConstraint("POST") });
            routes.MapRoute("RunnerUnregister", "api/v4/runners", new { controller = "RunnerApi", action = "Unregister" },
                new { method = new System.Web.Routing.HttpMethodConstraint("DELETE") });
            routes.MapRoute("RunnerRequestJob", "api/v4/jobs/request", new { controller = "RunnerApi", action = "RequestJob" });
            routes.MapRoute("RunnerTrace", "api/v4/jobs/{id}/trace", new { controller = "RunnerApi", action = "PatchTrace" }, new { id = @"\d+" });
            routes.MapRoute("RunnerUploadArtifacts", "api/v4/jobs/{id}/artifacts", new { controller = "RunnerApi", action = "UploadArtifacts" },
                new { id = @"\d+", method = new System.Web.Routing.HttpMethodConstraint("POST") });
            routes.MapRoute("RunnerDownloadArtifacts", "api/v4/jobs/{id}/artifacts", new { controller = "RunnerApi", action = "DownloadArtifacts" },
                new { id = @"\d+", method = new System.Web.Routing.HttpMethodConstraint("GET", "HEAD") });
            routes.MapRoute("RunnerUpdateJob", "api/v4/jobs/{id}", new { controller = "RunnerApi", action = "UpdateJob" }, new { id = @"\d+" });

            routes.MapRoute("IndexRoute",
                            "{controller}/Index/",
                            new { action = "Index" });

            routes.MapRoute("CreateRoute",
                            "{controller}/Create/",
                            new { action = "Create" });

            routes.MapRoute("RepositoryTree",
                            "Repository/{id}/{encodedName}/Tree/{*encodedPath}",
                            new { controller = "Repository", action = "Tree" });

            routes.MapRoute("RepositoryBlob",
                            "Repository/{id}/{encodedName}/Blob/{*encodedPath}",
                            new { controller = "Repository", action = "Blob" },
                            new { id = @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}" });

            routes.MapRoute("RepositoryRaw",
                            "Repository/{id}/{encodedName}/Raw/{*encodedPath}",
                            new { controller = "Repository", action = "Raw" });

            routes.MapRoute("RepositoryBlame",
                            "Repository/{id}/{encodedName}/Blame/{*encodedPath}",
                            new { controller = "Repository", action = "Blame" });

            routes.MapRoute("RepositoryDownload",
                            "Repository/{id}/{encodedName}/Download/{*encodedPath}",
                            new { controller = "Repository", action = "Download" });

            routes.MapRoute("RepositoryCommits",
                            "Repository/{id}/{encodedName}/Commits",
                            new { controller = "Repository", action = "Commits" });

            routes.MapRoute("RepositoryCommit",
                            "Repository/{id}/{encodedName}/Commit/{commit}/",
                            new { controller = "Repository", action = "Commit" });

            routes.MapRoute("RepositoryHistory",
                "Repository/{id}/{encodedName}/History/{*encodedPath}",
                new { controller = "Repository", action = "History" },
                new { id = @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}" });

            routes.MapRoute("Repository",
                            "Repository/{id}/{action}/{reponame}",
                            new { controller = "Repository", action = "Detail", reponame = UrlParameter.Optional },
                            new { id = @"\d+" });

            routes.MapRoute("Account",
                            "Account/{id}/{action}/{username}",
                            new { controller = "Account", action = "Detail", username = UrlParameter.Optional },
                            new { id = @"\d+" });

            routes.MapRoute("Team",
                            "Team/{id}/{action}/{teamname}",
                            new { controller = "Team", action = "Detail", teamname = UrlParameter.Optional },
                            new { id = @"\d+" });


            routes.MapRoute("Validation", "Validation/{action}", new { controller = "Validation", action = String.Empty });

            routes.MapRoute("RepoCommits",
                            "Repository/Commits/{id}",
                            new { controller = "Repository", action = "Commits", id = string.Empty});

            routes.MapRoute("Default",
                            "{controller}/{action}/{id}",
                            new { controller = "Home", action = "Index", id = String.Empty });

            routes.IgnoreRoute("{*favicon}", new { favicon = @"(.*/)?favicon.ico(/.*)?" });

            routes.IgnoreRoute("{resource}.axd/{*pathInfo}");
        }
    }
}