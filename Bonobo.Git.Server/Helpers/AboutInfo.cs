using System;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Bonobo.Git.Server.Helpers
{
    /// <summary>
    /// What the About page shows: the installed version and commit, the license and the third-party
    /// notices.  license.md and THIRD-PARTY-NOTICES.md (at the root of the source tree) are embedded in
    /// the assembly, so the page always shows the texts of the build that is running.
    /// </summary>
    public static class AboutInfo
    {
        public const string LicenseResource = "Bonobo.license.md";
        public const string NoticesResource = "Bonobo.THIRD-PARTY-NOTICES.md";

        private static readonly Assembly Assembly = typeof(AboutInfo).Assembly;

        /// <summary>The four-part version, e.g. 7.4.0.1302.</summary>
        public static string Version => Assembly.GetName().Version.ToString();

        /// <summary>The commit the build was made from (e.g. 8653a29, or 8653a29-dirty), or null.</summary>
        public static string Commit => CommitOf(Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

        /// <summary>The part of an informational version ("7.4.0.1302+8653a29") after the +, or null.</summary>
        public static string CommitOf(string informationalVersion)
        {
            var plus = informationalVersion?.IndexOf('+') ?? -1;
            return plus < 0 || plus == informationalVersion.Length - 1 ? null : informationalVersion.Substring(plus + 1);
        }

        public static string License => ReadResource(LicenseResource);

        public static string Notices => ReadResource(NoticesResource);

        /// <summary>The notices without their own title (the page has a translated heading).</summary>
        public static string NoticesBody
        {
            get
            {
                var lines = Notices.Replace("\r\n", "\n").Split('\n').ToList();
                if (lines.Count > 1 && lines[1].StartsWith("==="))
                {
                    lines.RemoveRange(0, 2);
                }
                return string.Join("\n", lines).TrimStart('\n');
            }
        }

        public static string ReadResource(string name)
        {
            using (var stream = Assembly.GetManifestResourceStream(name))
            {
                if (stream == null)
                {
                    return "";
                }
                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        /// <summary>The .NET runtime, e.g. ".NET Framework 4.8.9310.0".</summary>
        public static string Runtime => RuntimeInformation.FrameworkDescription;

        /// <summary>"SQLite" or "SQL Server", from the connection string's provider.</summary>
        public static string Database
        {
            get
            {
                var provider = ConfigurationManager.ConnectionStrings["BonoboGitServerContext"]?.ProviderName ?? "";
                if (provider.IndexOf("SQLite", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return "SQLite";
                }
                return provider == "System.Data.SqlClient" ? "SQL Server" : provider;
            }
        }
    }
}
