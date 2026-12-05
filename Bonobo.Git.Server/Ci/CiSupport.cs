using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Hosting;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// CI/CD settings.  Whether CI is on and the longest a job may run are on the settings page
    /// (config.xml, read by <see cref="Load"/> at start-up and when the settings are saved); web.config
    /// can switch CI off for good (CiEnabled=false) and move the folder (CiDataPath).  The rest are fixed.
    /// </summary>
    public static class CiSettings
    {
        public const int DefaultMaximumJobTimeoutMinutes = 60;

        /// <summary>web.config's CiEnabled=false switches CI off whatever the settings page says.</summary>
        public static readonly bool AllowedByWebConfig = !"false".Equals(ConfigurationManager.AppSettings["CiEnabled"], StringComparison.OrdinalIgnoreCase);

        /// <summary>Switched off on the settings page.</summary>
        public static bool Disabled;

        /// <summary>Whether pushes create pipelines, runners get jobs, and the repository pages show CI.</summary>
        public static bool Enabled => AllowedByWebConfig && !Disabled;

        /// <summary>The longest a job may run, and the timeout of jobs that don't set one (seconds).</summary>
        public static int MaximumJobTimeoutSeconds = DefaultMaximumJobTimeoutMinutes * 60;

        public const int DefaultMaximumArtifactMegabytes = 100;
        public const int DefaultArtifactExpiryDays = 30;

        /// <summary>The largest artifacts archive a job may upload (bytes).</summary>
        public static long MaximumArtifactBytes = DefaultMaximumArtifactMegabytes * 1024L * 1024;

        /// <summary>How long artifacts are kept when the job doesn't say (artifacts:expire_in).</summary>
        public static int ArtifactExpiryDays = DefaultArtifactExpiryDays;

        /// <summary>Takes the settings page's values.</summary>
        public static void Load(Configuration.UserConfiguration configuration)
        {
            Disabled = configuration.CiDisabled;
            MaximumJobTimeoutSeconds = (configuration.CiMaximumJobTimeoutMinutes > 0 ? configuration.CiMaximumJobTimeoutMinutes : DefaultMaximumJobTimeoutMinutes) * 60;
            MaximumArtifactBytes = (configuration.CiMaximumArtifactMegabytes > 0 ? configuration.CiMaximumArtifactMegabytes : DefaultMaximumArtifactMegabytes) * 1024L * 1024;
            ArtifactExpiryDays = configuration.CiArtifactExpiryDays > 0 ? configuration.CiArtifactExpiryDays : DefaultArtifactExpiryDays;
        }

        /// <summary>A running job the runner hasn't reported on for this long is failed as stuck.</summary>
        public static TimeSpan StuckAfter = TimeSpan.FromMinutes(10);

        /// <summary>A pending job no runner has taken for this long is failed.</summary>
        public static TimeSpan PendingAtMost = TimeSpan.FromHours(24);

        /// <summary>How often the runner sends its log while a job runs (seconds, sent to the runner).</summary>
        public static int TraceUpdateIntervalSeconds = 3;

        /// <summary>The folder for job logs, artifacts and the variable key: CI in the data folder unless
        /// CiDataPath says otherwise.  Outside IIS (unit tests) a relative path means a temporary folder.</summary>
        public static string DataPath
        {
            get
            {
                if (_dataPath == null)
                {
                    var configured = ConfigurationManager.AppSettings["CiDataPath"];
                    if (string.IsNullOrEmpty(configured)) configured = "CI";
                    _dataPath = HostingEnvironment.IsHosted || Path.IsPathRooted(configured)
                        ? Configuration.DataFolder.Resolve(configured)
                        : Path.Combine(Path.GetTempPath(), "bonobo-ci");
                }
                return _dataPath;
            }
            set { _dataPath = value; }
        }

        private static string _dataPath;
    }

    /// <summary>Runner and job tokens: random, shown once, stored only as SHA-256.</summary>
    public static class CiTokens
    {
        /// <summary>The user name a runner uses with a job token to fetch the repository.</summary>
        public const string JobTokenUser = "gitlab-ci-token";

        /// <summary>"glrt-" makes gitlab-runner use the newer registration (runners/verify).</summary>
        public static string NewRunnerToken()
        {
            return "glrt-" + Random(20);
        }

        /// <summary>
        /// Runner registration tokens (docs/design/access-tokens.md).  Not "glrt-": newer runners treat a
        /// glrt- token as an authentication token and skip registration.
        /// </summary>
        public static string NewRegistrationToken()
        {
            return "bnrr_" + Random(20);
        }

        public static string NewJobToken()
        {
            return "glcbt-" + Random(24);
        }

        public static string Hash(string token)
        {
            using (var sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(token ?? "")).Select(b => b.ToString("x2")));
            }
        }

        private static string Random(int bytes)
        {
            var data = new byte[bytes];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(data);
            }
            return string.Concat(data.Select(b => b.ToString("x2")));
        }
    }

    /// <summary>Job logs, one file per job: &lt;DataPath&gt;\logs\&lt;job id&gt;.log.</summary>
    public static class CiFiles
    {
        private static readonly object Lock = new object();

        public static string LogPath(long jobId)
        {
            return Path.Combine(CiSettings.DataPath, "logs", jobId + ".log");
        }

        public static long LogLength(long jobId)
        {
            var file = new FileInfo(LogPath(jobId));
            return file.Exists ? file.Length : 0;
        }

        /// <summary>Appends at <paramref name="offset"/> if that is the current end; returns the new length, or -1 if the offset is wrong.</summary>
        public static long AppendLog(long jobId, long offset, byte[] data)
        {
            lock (Lock)
            {
                var path = LogPath(jobId);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                {
                    if (stream.Length != offset)
                    {
                        return -1;
                    }
                    stream.Seek(0, SeekOrigin.End);
                    stream.Write(data, 0, data.Length);
                    return stream.Length;
                }
            }
        }

        public static byte[] ReadLog(long jobId)
        {
            var path = LogPath(jobId);
            if (!File.Exists(path)) return new byte[0];
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                return copy.ToArray();
            }
        }

        /// <summary>The job's artifacts archive: artifacts\&lt;job id&gt;\artifacts.zip under the CI folder.</summary>
        public static string ArtifactPath(long jobId)
        {
            return Path.Combine(CiSettings.DataPath, "artifacts", jobId.ToString(), "artifacts.zip");
        }

        /// <summary>Deletes the artifacts of these jobs; failures are logged, never thrown.</summary>
        public static void DeleteArtifacts(IEnumerable<long> jobIds)
        {
            foreach (var id in jobIds)
            {
                try
                {
                    var folder = Path.GetDirectoryName(ArtifactPath(id));
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Log.Warning(ex, "Couldn't delete the artifacts of CI job {JobId}", id);
                }
            }
        }

        /// <summary>Deletes the files of jobs that no longer exist; failures are logged, never thrown.</summary>
        public static void DeleteJobFiles(IEnumerable<long> jobIds)
        {
            var ids = jobIds.ToList();
            DeleteArtifacts(ids);
            foreach (var id in ids)
            {
                try
                {
                    var path = LogPath(id);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Log.Warning(ex, "Couldn't delete the log of CI job {JobId}", id);
                }
            }
        }
    }
}
