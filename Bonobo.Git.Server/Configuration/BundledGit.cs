using System;
using System.IO;
using Microsoft.Win32;

namespace Bonobo.Git.Server.Configuration
{
    /// <summary>
    /// Chooses the git Bonobo runs.  The package carries two copies of MinGit: a current one in
    /// <c>App_Data\Git</c> and 2.46.2 in <c>App_Data\Git-Windows7</c>, the last Git for Windows that
    /// runs on Windows 7 and 8 (2.47 dropped them, and 2.56 dropped 8.1).  The installers put only
    /// one of them on a machine: the current one from Windows 10 on, the Windows 7 one before.  The
    /// default GitPath means whichever fits: the Windows 7 copy on Windows before 10, and also when
    /// the current one is missing (Windows 7 upgraded in place to 10: 2.46.2 runs there too, until
    /// the next Bonobo upgrade installs the current one).  The choice is made at every start.  A
    /// GitPath an administrator changed is always used as it is.
    /// </summary>
    public static class BundledGit
    {
        public const string DefaultPath = @"~\App_Data\Git\cmd\git.exe";
        public const string Windows7Path = @"~\App_Data\Git-Windows7\cmd\git.exe";

        /// <summary>The full path of the git to run, for the GitPath setting.</summary>
        public static string Resolve(string configured, Func<string, string> mapPath)
        {
            return Resolve(configured, mapPath, IsBeforeWindows10(), File.Exists);
        }

        public static string Resolve(string configured, Func<string, string> mapPath, bool beforeWindows10, Func<string, bool> exists)
        {
            if (IsDefault(configured))
            {
                var windows7 = mapPath(Windows7Path);
                if (exists(windows7) && (beforeWindows10 || !exists(mapPath(DefaultPath))))
                {
                    return windows7;
                }
            }
            return Path.IsPathRooted(configured) ? configured : mapPath(configured);
        }

        public static bool IsDefault(string configured)
        {
            return configured != null &&
                string.Equals(configured.Trim().Replace('/', '\\'), DefaultPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True on Windows 7, 8 and 8.1 (and their server versions).  Environment.OSVersion can't tell:
        /// without a manifest that names Windows 10 it reports 6.2 there too.  CurrentMajorVersionNumber
        /// exists in the registry from Windows 10 on.
        /// </summary>
        public static bool IsBeforeWindows10()
        {
            try
            {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    return key != null && key.GetValue("CurrentMajorVersionNumber") == null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
