using Bonobo.Git.Server.App_Start;
using Bonobo.Git.Server.Attributes;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Controllers;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Git;
using Bonobo.Git.Server.Git.GitService;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook.Durability;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook.Hooks;
using Bonobo.Git.Server.Security;
using Serilog;
using System;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Caching;
using System.Security.Claims;
using System.Threading;
using System.Web;
using System.Web.Configuration;
using System.Web.Helpers;
using System.Web.Hosting;
using System.Web.Mvc;
using System.Web.Optimization;
using System.Web.Routing;
using Unity;
using Unity.AspNet.Mvc;
using Unity.Injection;
using Unity.Resolution;

namespace Bonobo.Git.Server
{
    public class MvcApplication : HttpApplication
    {
        public static ObjectCache Cache = MemoryCache.Default;

        protected void Application_AcquireRequestState(object sender, EventArgs e)
        {
            if (HttpContext.Current.Session == null)
            {
                return;
            }

            var culture = (CultureInfo)Session["Culture"];
            if (culture == null)
            {
                culture = !String.IsNullOrEmpty(UserConfiguration.Current.DefaultLanguage)
                              ? new CultureInfo(UserConfiguration.Current.DefaultLanguage)
                              : null;

                if (culture == null)
                {
                    string langName = "en";

                    if (HttpContext.Current.Request.UserLanguages != null &&
                        HttpContext.Current.Request.UserLanguages.Length != 0 &&
                        HttpContext.Current.Request.UserLanguages[0].Length > 2)
                    {
                        langName = HttpContext.Current.Request.UserLanguages[0].Substring(0, 2);
                    }

                    culture = new CultureInfo(langName);
                    Session["Culture"] = culture;
                }
            }

            Thread.CurrentThread.CurrentUICulture = culture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.CreateSpecificCulture(culture.Name);
        }

        protected void Application_Start()
        {
            ConfigurationErrorsException dataFolderError = null;
            try
            {
                ConfigureLogging(GetLogFileNameFormat());
            }
            catch (ConfigurationErrorsException e)
            {
                // An invalid DataFolder (or LogDirectory): log in App_Data\Logs, so the reason is written somewhere.
                dataFolderError = e;
                ConfigureLogging(Path.Combine(DataFolder.MapApplicationPath(@"~\App_Data\Logs"), "log-{Date}.txt"));
            }
            Log.Information("Bonobo starting");
            if (dataFolderError != null)
            {
                Log.Fatal(dataFolderError, "Bonobo can't start: {Message}", dataFolderError.Message);
                throw dataFolderError;
            }
            // Before anything opens the database: |DataDirectory| in the SQLite connection string.
            DataFolder.Prepare();

            AreaRegistration.RegisterAllAreas();
            BundleConfig.RegisterBundles(BundleTable.Bundles);
            RouteConfig.RegisterRoutes(RouteTable.Routes);
            UserConfiguration.Initialize();
            Ci.CiSettings.Load(UserConfiguration.Current);
            RegisterDependencyResolver();
            GlobalFilters.Filters.Add((AllViewsFilter)DependencyResolver.Current.GetService<AllViewsFilter>());
            GlobalFilters.Filters.Add((DefaultPasswordFilter)DependencyResolver.Current.GetService<DefaultPasswordFilter>());

            var connectionstring = WebConfigurationManager.ConnectionStrings["BonoboGitServerContext"];
            if (connectionstring.ProviderName.ToLowerInvariant() == "system.data.sqlite")
            {
                if (!connectionstring.ConnectionString.ToLowerInvariant().Contains("binaryguid=false"))
                {
                    Log.Error("Please ensure that the sqlite connection string contains 'BinaryGUID=false;'.");
                    throw new ConfigurationErrorsException("Please ensure that the sqlite connection string contains 'BinaryGUID=false;'.");
                }
            }

            try
            {
                AntiForgeryConfig.UniqueClaimTypeIdentifier = ClaimTypes.NameIdentifier;

                new AutomaticUpdater().Run();
                // Once per labelled repository: old free-text labels become real groups.
                GroupLabelConverter.RunAtStartup();
                new RepositorySynchronizer().Run();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Startup exception");
                throw;
            }
        }

        private static void ConfigureLogging(string logFileNameFormat)
        {
            Log.Logger = new LoggerConfiguration()
                .ReadFrom.AppSettings()
                .WriteTo.RollingFile(logFileNameFormat)
                .CreateLogger();
        }

        public static string GetLogFileNameFormat()
        {
            return Path.Combine(DataFolder.ResolveSetting("LogDirectory", "Logs"), "log-{Date}.txt");
        }

        private static void RegisterDependencyResolver()
        {
            var container = new UnityContainer();

            /* 
                The UnityDecoratorContainerExtension breaks resolving named type registrations, like:

                container.RegisterType<IMembershipService, ADMembershipService>("ActiveDirectory");
                container.RegisterType<IMembershipService, EFMembershipService>("Internal");
                IMembershipService membershipService = container.Resolve<IMembershipService>(AuthenticationSettings.MembershipService);

                Until this issue is resolved, the following two switch hacks will have to do
            */

            switch (AuthenticationSettings.MembershipService.ToLowerInvariant())
            {
                case "activedirectory":
                    container.RegisterType<IMembershipService, ADMembershipService>();
                    container.RegisterType<IRoleProvider, ADRoleProvider>();
                    container.RegisterType<ITeamRepository, ADTeamRepository>();
                    container.RegisterType<IRepositoryRepository, ADRepositoryRepository>();
                    container.RegisterType<IRepositoryPermissionService, RepositoryPermissionService>();
                    break;
                case "internal":
                    container.RegisterType<IMembershipService, EFMembershipService>();
                    container.RegisterType<IRoleProvider, EFRoleProvider>();
                    container.RegisterType<ITeamRepository, EFTeamRepository>();
                    container.RegisterType<IRepositoryRepository, EFRepositoryRepository>();
                    container.RegisterType<IRepositoryGroupRepository, EFRepositoryGroupRepository>();
                    container.RegisterType<IRepositoryRedirectRepository, EFRepositoryRedirectRepository>();
                    container.RegisterType<IRepositoryPermissionService, RepositoryPermissionService>();
                    break;
                default:
                    throw new ArgumentException("Missing declaration in web.config", "MembershipService");
            }

            switch (AuthenticationSettings.AuthenticationProvider.ToLowerInvariant())
            {
                case "windows":
                    container.RegisterType<IAuthenticationProvider, WindowsAuthenticationProvider>();
                    break;
                case "cookies":
                    container.RegisterType<IAuthenticationProvider, CookieAuthenticationProvider>();
                    break;
                case "federation":
                    container.RegisterType<IAuthenticationProvider, FederationAuthenticationProvider>();
                    break;
                default:
                    throw new ArgumentException("Missing declaration in web.config", "AuthenticationProvider");
            }

            container.RegisterType<IRepositoryPathResolver, RepositoryPathResolver>();
            // In both membership modes: preferences are keyed by user id, not stored with the users.
            container.RegisterType<IUserPreferenceRepository, EFUserPreferenceRepository>();
            container.RegisterFactory<IGitRepositoryLocator>((ctr, type, name) => new ConfigurationBasedRepositoryLocator(UserConfiguration.Current.Repositories));

            container.RegisterInstance(
                new GitServiceExecutorParams()
                {
                    GitPath = GetRootPath(ConfigurationManager.AppSettings["GitPath"]),
                    GitHomePath = GetRootPath(ConfigurationManager.AppSettings["GitHomePath"]),
                });

            container.RegisterType<IDatabaseResetManager, DatabaseResetManager>();

            container.RegisterType<IGitService, GitServiceExecutor>();

            EnableReceivePackHooks(container);

            DependencyResolver.SetResolver(new UnityDependencyResolver(container));

            var oldProvider = FilterProviders.Providers.Single(f => f is FilterAttributeFilterProvider);
            FilterProviders.Providers.Remove(oldProvider);

            var provider = new UnityFilterAttributeFilterProvider(container);
            FilterProviders.Providers.Add(provider);
        }

        /// <summary>
        /// The receive-pack hooks run around git for every push: CI pipelines, and push auditing when
        /// IsPushAuditEnabled is set.  With RecoveryDataPath set, the "after" hooks of pushes that were
        /// interrupted run later.  Each wrapper is built here explicitly: Unity registrations of the same
        /// interface replace each other, they don't wrap each other.
        /// </summary>
        private static void EnableReceivePackHooks(IUnityContainer container)
        {
            var recoveryPath = ConfigurationManager.AppSettings["RecoveryDataPath"];
            IRecoveryFilePathBuilder recoveryFiles = null;
            if (!string.IsNullOrEmpty(recoveryPath))
            {
                recoveryFiles = new AutoCreateMissingRecoveryDirectories(new OneFolderRecoveryFilePathBuilder(
                    new NamedArguments.ReceivePackRecoveryDirectory(DataFolder.Resolve(recoveryPath))));
            }

            Func<IUnityContainer, TimeSpan, IHookReceivePack> hooks = (c, wait) =>
            {
                IHookReceivePack hook = new NullReceivePackHook();
                if (AppSettings.IsPushAuditEnabled)
                {
                    hook = new AuditPusherToGitNotes(hook, c.Resolve<IGitRepositoryLocator>(), c.Resolve<IRepositoryRepository>(), c.Resolve<IMembershipService>());
                }
                // Before CI (the wrappers call the inner hook first), so pipelines see the new default branch.
                hook = new DefaultBranchHook(hook, c.Resolve<IRepositoryRepository>(), c.Resolve<IRepositoryPathResolver>());
                hook = new Ci.CiPushHook(hook,c.Resolve<IRepositoryRepository>(), c.Resolve<IRepositoryPathResolver>(), c.Resolve<IMembershipService>(), c.Resolve<Ci.CiService>(),
                    c.IsRegistered<IRepositoryGroupRepository>() ? c.Resolve<IRepositoryGroupRepository>() : null);
                return recoveryFiles == null ? hook :
                    new ReceivePackRecovery(hook, new NamedArguments.FailedPackWaitTimeBeforeExecution(wait), recoveryFiles, new GitServiceResultParser());
            };

            container.RegisterFactory<IGitService>(c =>
            {
                IGitService git = c.Resolve<GitServiceExecutor>();
                if (recoveryFiles != null)
                {
                    git = new DurableGitServiceResult(git, recoveryFiles);
                }
                return new ReceivePackParser(git, hooks(c, TimeSpan.FromMinutes(5)), new GitServiceResultParser());
            });

            if (recoveryFiles != null)
            {
                try
                {
                    // At startup every waiting push is retried, however recent.
                    ((ReceivePackRecovery)hooks(container, TimeSpan.Zero)).RecoverAll();
                }
                catch (Exception e)
                {
                    // don't let a failed recovery attempt stop start-up process
                    Log.Error(e, "Receive-pack recovery at startup failed");
                }
            }
        }


        protected void Application_Error(object sender, EventArgs e)
        {
            Exception exception = Server.GetLastError();
            if (exception != null)
            {
                Response.Clear();
                HttpException httpException = exception as HttpException;

                RouteData routeData = new RouteData();
                routeData.Values.Add("controller", "Home");
                if (httpException == null)
                {
                    routeData.Values.Add("action", "Error");
                    if (exception != null)
                    {
                        Log.Error(exception, "Exception caught in Global.asax1");
                    }
                }
                else
                {
                    switch (httpException.GetHttpCode())
                    {
                        case 404:
                            routeData.Values.Add("action", "PageNotFound");
                            break;
                        case 500:
                            routeData.Values.Add("action", "ServerError");
                            Log.Error(exception, "500 Exception caught in Global.asax");
                            break;
                        default:
                            routeData.Values.Add("action", "Error");
                            Log.Error(exception, "Exception caught in Global.asax (code {Code})", httpException.GetHttpCode());
                            break;
                    }
                }
                Server.ClearError();
                Response.TrySkipIisCustomErrors = true;
                IController errorController = new HomeController();
                errorController.Execute(new RequestContext(new HttpContextWrapper(Context), routeData));
            }
        }

        private static string GetRootPath(string path)
        {
            return Path.IsPathRooted(path) ?
                path :
                HttpContext.Current.Server.MapPath(path);
        }

    }
}
