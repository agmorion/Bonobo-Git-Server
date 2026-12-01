using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci.Config;
using Bonobo.Git.Server.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>An earlier job whose artifacts a job downloads.</summary>
    public sealed class CiDependency
    {
        public CiJob Job { get; internal set; }
        public CiArtifact Artifact { get; internal set; }
    }

    /// <summary>A CI variable as a job gets it (decrypted).</summary>
    public sealed class CiJobVariable
    {
        public string Key { get; internal set; }
        public string Value { get; internal set; }
        public bool Masked { get; internal set; }
        public bool File { get; internal set; }
    }

    /// <summary>CI variables and artifacts (docs/design/runners.md).</summary>
    public partial class CiService
    {
        // ---- CI variables -----------------------------------------------------------------

        /// <summary>Variable names as GitLab allows them.</summary>
        public static readonly Regex VariableKey = new Regex("^[A-Za-z0-9_]{1,255}$", RegexOptions.CultureInvariant);

        /// <summary>The variables set on a repository or on a group (values encrypted), by name.</summary>
        public List<CiVariable> Variables(Guid? repositoryId, Guid? groupId)
        {
            using (var db = CreateContext())
            {
                var query = repositoryId.HasValue
                    ? db.CiVariables.Where(v => v.RepositoryId == repositoryId)
                    : db.CiVariables.Where(v => v.RepositoryGroupId == groupId && v.RepositoryId == null);
                return query.ToList().OrderBy(v => v.Key, StringComparer.Ordinal).ToList();
            }
        }

        public CiVariable Variable(long id)
        {
            using (var db = CreateContext())
            {
                return db.CiVariables.FirstOrDefault(v => v.Id == id);
            }
        }

        /// <summary>
        /// Adds a variable (id null) or changes one.  A null value keeps the stored one (masked values
        /// aren't shown again on the page).  Returns an error message, or null when saved.
        /// </summary>
        public string SaveVariable(Guid? repositoryId, Guid? groupId, long? id, string key, string value, bool masked, string type)
        {
            if (repositoryId.HasValue == groupId.HasValue) throw new ArgumentException("A variable belongs to a repository or to a group");
            key = (key ?? "").Trim();
            if (!VariableKey.IsMatch(key)) return Resources.Ci_Variables_BadKey;
            type = type == CiVariableType.File ? CiVariableType.File : CiVariableType.EnvVar;
            using (var db = CreateContext())
            {
                var scope = repositoryId.HasValue
                    ? db.CiVariables.Where(v => v.RepositoryId == repositoryId)
                    : db.CiVariables.Where(v => v.RepositoryGroupId == groupId && v.RepositoryId == null);
                var variable = id.HasValue ? scope.FirstOrDefault(v => v.Id == id.Value) : null;
                if (id.HasValue && variable == null) return Resources.Ci_Variables_Gone;
                if (scope.Any(v => v.Key == key && v.Id != (id ?? 0))) return string.Format(Resources.Ci_Variables_Duplicate, key);
                if (value == null)
                {
                    if (variable == null) return Resources.Ci_Variables_NoValue;
                    try
                    {
                        value = CiSecrets.Decrypt(variable.Value);
                    }
                    catch (CiSecrets.UnreadableException)
                    {
                        return Resources.Ci_Variables_UnreadableKeep;
                    }
                }
                if (masked)
                {
                    var problem = MaskProblem(value);
                    if (problem != null) return problem;
                }
                var now = Now();
                if (variable == null)
                {
                    variable = new CiVariable { RepositoryId = repositoryId, RepositoryGroupId = repositoryId.HasValue ? null : groupId, Created = now };
                    db.CiVariables.Add(variable);
                }
                else
                {
                    variable.Updated = now;
                }
                string encrypted;
                try
                {
                    encrypted = CiSecrets.Encrypt(value);
                }
                catch (CiSecrets.UnreadableException)
                {
                    return Resources.Ci_Variables_KeyUnreadable;
                }
                variable.Key = key;
                variable.Value = encrypted;
                variable.Masked = masked;
                variable.VariableType = type;
                db.SaveChanges();
                return null;
            }
        }

        /// <summary>Why a value can't be masked (the runner can only hide values it can find in the log), or null.</summary>
        public static string MaskProblem(string value)
        {
            if (value == null || value.Length < 8) return Resources.Ci_Variables_MaskShort;
            if (value.IndexOfAny(new[] { '\r', '\n' }) >= 0) return Resources.Ci_Variables_MaskLines;
            return null;
        }

        public void DeleteVariable(long id)
        {
            using (var db = CreateContext())
            {
                var variable = db.CiVariables.FirstOrDefault(v => v.Id == id);
                if (variable == null) return;
                db.CiVariables.Remove(variable);
                db.SaveChanges();
            }
        }

        /// <summary>Every stored value (encrypted), to check an imported key against.</summary>
        public List<string> AllVariableValues()
        {
            using (var db = CreateContext())
            {
                return db.CiVariables.Select(v => v.Value).ToList();
            }
        }

        /// <summary>
        /// The CI variables a job of the repository gets, decrypted: those of its groups from the top
        /// down, then its own; a name set lower down wins (the runner takes the last one).  Throws
        /// <see cref="CiSecrets.UnreadableException"/> naming the variable when one can't be decrypted.
        /// </summary>
        public List<CiJobVariable> VariablesForJob(Guid repositoryId, IList<Guid> groupsTopDown)
        {
            using (var db = CreateContext())
            {
                var groupIds = groupsTopDown ?? new List<Guid>();
                var all = db.CiVariables.Where(v => v.RepositoryId == repositoryId
                    || (v.RepositoryId == null && v.RepositoryGroupId.HasValue && groupIds.Contains(v.RepositoryGroupId.Value))).ToList();
                var ordered = groupIds.SelectMany(g => all.Where(v => v.RepositoryId == null && v.RepositoryGroupId == g).OrderBy(v => v.Key, StringComparer.Ordinal))
                    .Concat(all.Where(v => v.RepositoryId == repositoryId).OrderBy(v => v.Key, StringComparer.Ordinal));
                var result = new List<CiJobVariable>();
                foreach (var v in ordered)
                {
                    string value;
                    try
                    {
                        value = CiSecrets.Decrypt(v.Value);
                    }
                    catch (CiSecrets.UnreadableException ex)
                    {
                        throw new CiSecrets.UnreadableException(string.Format(Resources.Ci_Variables_UnreadableForJob, v.Key, ex.Message), ex);
                    }
                    result.Add(new CiJobVariable { Key = v.Key, Value = value, Masked = v.Masked, File = v.VariableType == CiVariableType.File });
                }
                return result;
            }
        }

        // ---- artifacts --------------------------------------------------------------------

        public const string ArchiveType = "archive";

        /// <summary>The job's artifacts archive, or null.</summary>
        public CiArtifact Artifact(long jobId)
        {
            using (var db = CreateContext())
            {
                return db.CiArtifacts.FirstOrDefault(a => a.JobId == jobId && a.FileType == ArchiveType);
            }
        }

        /// <summary>The artifacts of these jobs, by job id.</summary>
        public Dictionary<long, CiArtifact> Artifacts(ICollection<long> jobIds)
        {
            using (var db = CreateContext())
            {
                return db.CiArtifacts.Where(a => jobIds.Contains(a.JobId) && a.FileType == ArchiveType).ToList()
                    .GroupBy(a => a.JobId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());
            }
        }

        /// <summary>
        /// When an archive uploaded now expires: <paramref name="expireIn"/> as the runner passes it from the
        /// job's artifacts:expire_in ("never" keeps it), otherwise the default from the settings page.
        /// </summary>
        public DateTime? ExpiryFor(string expireIn)
        {
            if (!string.IsNullOrWhiteSpace(expireIn))
            {
                if (string.Equals(expireIn.Trim(), "never", StringComparison.OrdinalIgnoreCase)) return null;
                var seconds = CiDuration.ParseSeconds(expireIn);
                if (seconds.HasValue) return Now().AddSeconds(Math.Min(seconds.Value, 100L * 365 * 86400));
            }
            return Now().AddDays(CiSettings.ArtifactExpiryDays);
        }

        /// <summary>Records the archive a job uploaded (replacing an earlier upload of the same job).</summary>
        public CiArtifact SaveArtifact(long jobId, string fileName, long size, string sha256, string expireIn)
        {
            using (var db = CreateContext())
            {
                foreach (var old in db.CiArtifacts.Where(a => a.JobId == jobId && a.FileType == ArchiveType).ToList())
                {
                    db.CiArtifacts.Remove(old);
                }
                var name = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "artifacts.zip" : fileName);
                var artifact = new CiArtifact
                {
                    JobId = jobId,
                    FileType = ArchiveType,
                    FileName = name.Length > 255 ? name.Substring(name.Length - 255) : name,
                    Size = size,
                    Sha256 = sha256,
                    Created = Now(),
                    ExpiresAt = ExpiryFor(expireIn),
                };
                db.CiArtifacts.Add(artifact);
                db.SaveChanges();
                return artifact;
            }
        }

        /// <summary>
        /// The earlier jobs whose artifacts a job gets, as GitLab chooses them: with needs, the jobs it
        /// names (unless artifacts: false); otherwise every job of the earlier stages, or only those
        /// named in dependencies.  The newest attempt of each, and only those with an archive.
        /// </summary>
        public List<CiDependency> Dependencies(CiJob job)
        {
            using (var db = CreateContext())
            {
                var others = db.CiJobs.Where(j => j.PipelineId == job.PipelineId && !j.Retried && j.Id != job.Id).ToList();
                IEnumerable<CiJob> chosen;
                if (job.Needs != null)
                {
                    var names = JsonConvert.DeserializeObject<List<Need>>(job.Needs).Where(n => n.Artifacts).Select(n => n.Job).ToList();
                    chosen = others.Where(o => names.Contains(o.Name));
                }
                else
                {
                    chosen = others.Where(o => o.StageIndex < job.StageIndex);
                    var listed = (JObject.Parse(job.Definition)["dependencies"] as JArray)?.Values<string>().ToList();
                    if (listed != null) chosen = chosen.Where(o => listed.Contains(o.Name));
                }
                var jobs = chosen.OrderBy(o => o.StageIndex).ThenBy(o => o.Id).ToList();
                var ids = jobs.Select(o => o.Id).ToList();
                var artifacts = db.CiArtifacts.Where(a => ids.Contains(a.JobId) && a.FileType == ArchiveType).ToList();
                return jobs.Select(o => new CiDependency { Job = o, Artifact = artifacts.Where(a => a.JobId == o.Id).OrderByDescending(a => a.Id).FirstOrDefault() })
                    .Where(d => d.Artifact != null && File.Exists(CiFiles.ArtifactPath(d.Job.Id)))
                    .ToList();
            }
        }

        /// <summary>
        /// The pipelines whose artifacts are kept past their expiry (user decision, 2026-11-28, as in
        /// GitLab): the newest successful pipeline of each branch of each repository.
        /// </summary>
        public HashSet<long> PipelinesKeepingArtifacts(BonoboGitServerContext db)
        {
            return new HashSet<long>(db.CiPipelines.Where(p => !p.IsTag && p.Status == CiStatus.Success)
                .GroupBy(p => new { p.RepositoryId, p.Ref }).Select(g => g.Max(p => p.Id)).ToList());
        }

        /// <summary>Whether this pipeline's artifacts are kept past their expiry (see <see cref="PipelinesKeepingArtifacts"/>).</summary>
        public bool KeepsArtifacts(long pipelineId)
        {
            using (var db = CreateContext())
            {
                return PipelinesKeepingArtifacts(db).Contains(pipelineId);
            }
        }

        /// <summary>Deletes expired artifacts (rows and files), except those of the pipelines that keep theirs.  Returns how many.</summary>
        public int ExpireArtifacts()
        {
            var now = Now();
            using (var db = CreateContext())
            {
                var expired = db.CiArtifacts.Where(a => a.ExpiresAt.HasValue && a.ExpiresAt.Value < now)
                    .Select(a => new { Artifact = a, a.Job.PipelineId }).ToList();
                if (expired.Count == 0) return 0;
                var keep = PipelinesKeepingArtifacts(db);
                var gone = expired.Where(e => !keep.Contains(e.PipelineId)).Select(e => e.Artifact).ToList();
                if (gone.Count == 0) return 0;
                foreach (var artifact in gone) db.CiArtifacts.Remove(artifact);
                db.SaveChanges();
                CiFiles.DeleteArtifacts(gone.Select(a => a.JobId).Distinct());
                Log.Information("CI: deleted {Count} expired artifact archives", gone.Count);
                return gone.Count;
            }
        }
    }
}
