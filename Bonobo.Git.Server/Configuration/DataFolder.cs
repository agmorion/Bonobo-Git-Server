using System;
using System.Configuration;
using System.IO;
using System.Web.Hosting;
using Serilog;

namespace Bonobo.Git.Server.Configuration
{
    /// <summary>
    /// The folder that holds an installation's runtime data: the SQLite database, config.xml, the
    /// repositories, logs, recovery files, the Active Directory backend and the CI files.  It is the
    /// web.config app setting <c>DataFolder</c>, the folder the administrator chose; the data itself is
    /// in its <c>bonobo-data</c> subfolder, so it never mixes with other files there (the root of a
    /// drive, say) and can be backed up or removed as one folder.  Empty means <c>~\App_Data</c>,
    /// used as it is, as before 7.1.  The program files (<c>App_Data\Git</c>, <c>App_Data\.gitconfig</c>)
    /// stay in the application.  Design: docs/design/data-folder.md.
    /// </summary>
    public static class DataFolder
    {
        public const string SettingName = "DataFolder";
        public const string ApplicationDefault = @"~\App_Data";
        /// <summary>The subfolder of a chosen data folder that holds the data (lower case on purpose).</summary>
        public const string Subfolder = "bonobo-data";

        private static string _root;

        /// <summary>Maps a path starting with <c>~</c> to the application folder.  Replaced by tests.</summary>
        public static Func<string, string> MapApplicationPath = MapWithHosting;

        /// <summary>The full path of the folder holding the data (the chosen folder's bonobo-data, or App_Data).</summary>
        public static string Root
        {
            get { return _root ?? (_root = ResolveRoot(ConfigurationManager.AppSettings[SettingName])); }
            set { _root = value; }
        }

        /// <summary>The folder the administrator chose (shown on the Settings page), or App_Data.</summary>
        public static string Chosen => ResolveChosen(ConfigurationManager.AppSettings[SettingName]);

        /// <summary>True when web.config doesn't set DataFolder, so the data is in App_Data.</summary>
        public static bool IsApplicationDefault => string.IsNullOrWhiteSpace(ConfigurationManager.AppSettings[SettingName]);

        /// <summary>The folder holding the data for a DataFolder value: App_Data when it is empty,
        /// otherwise the chosen folder's <c>bonobo-data</c> subfolder.</summary>
        public static string ResolveRoot(string configured)
        {
            var chosen = ResolveChosen(configured);
            return string.IsNullOrWhiteSpace(configured) ? chosen : Path.Combine(chosen, Subfolder);
        }

        /// <summary>The full path for a DataFolder value: empty means App_Data, <c>~</c> is the application,
        /// anything else must be a full path (environment variables are expanded).</summary>
        public static string ResolveChosen(string configured)
        {
            if (string.IsNullOrWhiteSpace(configured))
            {
                return MapApplicationPath(ApplicationDefault);
            }
            configured = Environment.ExpandEnvironmentVariables(configured.Trim());
            if (configured.StartsWith("~"))
            {
                return MapApplicationPath(configured);
            }
            if (!IsFullPath(configured))
            {
                throw new ConfigurationErrorsException(
                    $"The web.config setting {SettingName} must be a full path (such as D:\\Bonobo Data) or start with ~, not \"{configured}\".");
            }
            return Path.GetFullPath(configured);
        }

        /// <summary>The full path for a data path setting: a full path stays as it is, one starting with
        /// <c>~</c> is relative to the application (as all settings were before 7.1), anything else is
        /// relative to the data folder.  Empty stays empty.  A path from the root of a drive (<c>\Logs</c>)
        /// is on the application's drive, as before 7.1, where the worker process's drive decided it;
        /// one relative to a drive's current folder (<c>C:Logs</c>) is refused.</summary>
        public static string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
            if (path.StartsWith("~"))
            {
                return MapApplicationPath(path);
            }
            if (IsFullPath(path))
            {
                return path;
            }
            if (path.StartsWith(@"\") || path.StartsWith("/"))
            {
                return Path.Combine(Path.GetPathRoot(MapApplicationPath("~")), path.TrimStart('\\', '/'));
            }
            if (path.Length >= 2 && path[1] == ':')
            {
                throw new ConfigurationErrorsException(
                    $"The path \"{path}\" depends on the current folder of drive {path.Substring(0, 2)}; use a full path such as {path.Substring(0, 2)}\\{path.Substring(2)}.");
            }
            return Path.Combine(Root, path);
        }

        /// <summary>Resolves the app setting <paramref name="key"/>, or <paramref name="fallback"/> when it isn't set.</summary>
        public static string ResolveSetting(string key, string fallback)
        {
            var value = ConfigurationManager.AppSettings[key];
            return Resolve(string.IsNullOrWhiteSpace(value) ? fallback : value);
        }

        /// <summary>At start-up, before anything opens the database: creates the folder if it's missing,
        /// and points <c>|DataDirectory|</c> (the SQLite connection string) at it.</summary>
        public static void Prepare()
        {
            var root = Root;
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (Exception e)
            {
                // The pool's account may not be allowed to create it; the database then reports the real problem.
                Log.Error(e, "Could not create the data folder {DataFolder}", root);
            }
            AppDomain.CurrentDomain.SetData("DataDirectory", root);
            Log.Information("Data folder: {DataFolder}", root);
        }

        // Path.IsPathRooted is also true for "\folder" and "C:folder", which depend on the current drive or folder.
        private static bool IsFullPath(string path)
        {
            return path.StartsWith(@"\\") ||
                (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
        }

        private static string MapWithHosting(string path)
        {
            if (HostingEnvironment.IsHosted)
            {
                return HostingEnvironment.MapPath(path);
            }
            var relative = path.TrimStart('~').TrimStart('/', '\\');
            return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative));
        }
    }
}
