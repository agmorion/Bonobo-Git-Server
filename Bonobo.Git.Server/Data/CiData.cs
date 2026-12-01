using System;
using System.Linq;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Entity.ModelConfiguration;

namespace Bonobo.Git.Server.Data
{
    // CI/CD tables (docs/design/runners.md, "Data model"), added by the update script AddCi.
    //
    // Conventions:
    // - Ids of runners, pipelines and jobs are 64-bit numbers, as the runner protocol and the
    //   CI_PIPELINE_ID / CI_JOB_ID variables expect.  They are never reused (AUTOINCREMENT in
    //   SQLite), because job logs and artifacts are files named after them.
    // - Times are UTC, stored without a DateTimeKind: take them from CiClock.UtcNow.  System.Data.SQLite
    //   turns a value of kind Utc into local time when it reads it back, so DateTime.UtcNow must
    //   not be stored as it is.
    // - Tokens are stored only as the lower-case hex SHA-256 of the token.
    // - Statuses are stored as the strings the runner protocol and GitLab use (see CiStatus).
    // - SQLite doesn't enforce foreign keys, so deleting a repository or group removes its CI rows
    //   explicitly (CiCleanup).  CiJob.RunnerId deliberately has no foreign key: a job keeps the
    //   number of the runner that ran it after the runner is removed.

    /// <summary>The time CI tables store: UTC, of kind Unspecified, so no provider converts it.</summary>
    public static class CiClock
    {
        public static DateTime UtcNow
        {
            get { return AsStored(DateTime.UtcNow); }
        }

        /// <summary>A UTC time as the CI tables store it.</summary>
        public static DateTime AsStored(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
        }
    }

    /// <summary>Job and pipeline statuses, as stored and as sent to runners.</summary>
    public static class CiStatus
    {
        public const string Created = "created";
        public const string Pending = "pending";
        public const string Running = "running";
        public const string Success = "success";
        public const string Failed = "failed";
        public const string Canceled = "canceled";
        public const string Skipped = "skipped";
        public const string Manual = "manual";

        /// <summary>True for statuses a job or pipeline never leaves (apart from a retry, which makes a new job).</summary>
        public static bool IsFinished(string status)
        {
            return status == Success || status == Failed || status == Canceled || status == Skipped;
        }
    }

    /// <summary>Which repositories a runner takes jobs for.</summary>
    public enum CiRunnerScope
    {
        /// <summary>Every repository (created by system administrators).</summary>
        Instance = 0,
        /// <summary>The repositories of one group and its subgroups (created by the group's Owners).</summary>
        Group = 1,
        /// <summary>One repository (created by its administrators).</summary>
        Repository = 2,
    }

    /// <summary>A registered gitlab-runner.</summary>
    public class CiRunner
    {
        public long Id { get; set; }
        public string Description { get; set; }
        /// <summary>SHA-256 of the runner's authentication token (glrt-...).</summary>
        public string TokenHash { get; set; }
        public CiRunnerScope Scope { get; set; }
        /// <summary>Set for group runners.</summary>
        public Guid? RepositoryGroupId { get; set; }
        /// <summary>Set for repository runners.</summary>
        public Guid? RepositoryId { get; set; }
        /// <summary>Tags, lower-case, separated by commas; empty for none.</summary>
        public string Tags { get; set; }
        /// <summary>Whether the runner also takes jobs without tags.</summary>
        public bool RunUntagged { get; set; }
        public bool Paused { get; set; }
        /// <summary>Limits the timeout of the jobs it runs, in seconds; null for no limit of its own.</summary>
        public int? MaximumTimeout { get; set; }
        public Guid? CreatedById { get; set; }
        public DateTime Created { get; set; }

        // What the runner last reported about itself.
        public DateTime? ContactedAt { get; set; }
        public string Version { get; set; }
        public string Platform { get; set; }
        public string Architecture { get; set; }
        public string Executor { get; set; }
        public string Shell { get; set; }
        public string IpAddress { get; set; }
        /// <summary>The runner manager's system_id (one token can be used by several machines; the last one is kept).</summary>
        public string SystemId { get; set; }
    }

    /// <summary>The jobs created from one commit's CI file.</summary>
    public class CiPipeline
    {
        public long Id { get; set; }
        public Guid RepositoryId { get; set; }
        public string Sha { get; set; }
        /// <summary>The ref's previous commit for a push (all zeros for a new branch); null otherwise.</summary>
        public string BeforeSha { get; set; }
        /// <summary>Branch or tag name, without refs/heads/ or refs/tags/.</summary>
        public string Ref { get; set; }
        public bool IsTag { get; set; }
        /// <summary>"push" or "web" (CI_PIPELINE_SOURCE).</summary>
        public string Source { get; set; }
        /// <summary>Who pushed or started it; null if anonymous.</summary>
        public Guid? UserId { get; set; }
        /// <summary>The user name at the time (also for Active Directory users, who aren't in the User table).</summary>
        public string UserName { get; set; }
        public string Status { get; set; }
        /// <summary>The CI file it was made from: ".bonobo-ci.yml" or ".gitlab-ci.yml".</summary>
        public string CiFile { get; set; }
        /// <summary>Why the pipeline failed before any job ran (an invalid file, an unsupported keyword), with the line.</summary>
        public string Error { get; set; }
        /// <summary>Ignored keywords and similar notes, one per line.</summary>
        public string Warnings { get; set; }
        public string CommitMessage { get; set; }
        public DateTime Created { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
    }

    /// <summary>One job of a pipeline.  A retry is a new job; the old one is marked Retried.</summary>
    public class CiJob
    {
        public long Id { get; set; }
        public long PipelineId { get; set; }
        public string Name { get; set; }
        public string Stage { get; set; }
        /// <summary>Position of the stage in the pipeline's stage list (0 first).</summary>
        public int StageIndex { get; set; }
        public string Status { get; set; }
        /// <summary>on_success, on_failure, always or manual.</summary>
        public string When { get; set; }
        public bool AllowFailure { get; set; }
        /// <summary>Tags, lower-case, separated by commas; empty for none.</summary>
        public string Tags { get; set; }
        /// <summary>JSON list of job names from "needs"; null when the job waits for the earlier stages.</summary>
        public string Needs { get; set; }
        /// <summary>Everything else the runner needs, as JSON: steps, variables, artifacts, dependencies, cache, image, services, retry.</summary>
        public string Definition { get; set; }
        public int TimeoutSeconds { get; set; }

        public long? RunnerId { get; set; }
        /// <summary>SHA-256 of the job token; set while the job runs.</summary>
        public string TokenHash { get; set; }
        public int? ExitCode { get; set; }
        public string FailureReason { get; set; }
        /// <summary>Bytes of log received so far (the log itself is a file).</summary>
        public long TraceLength { get; set; }
        public bool CancelRequested { get; set; }

        /// <summary>The job this one retries.</summary>
        public long? RetryOfId { get; set; }
        /// <summary>True once a newer job retries this one.</summary>
        public bool Retried { get; set; }
        /// <summary>Who started a manual job or the retry; null otherwise.</summary>
        public Guid? UserId { get; set; }
        public string UserName { get; set; }

        public DateTime Created { get; set; }
        /// <summary>When it became pending.</summary>
        public DateTime? Queued { get; set; }
        public DateTime? Started { get; set; }
        public DateTime? Finished { get; set; }
        /// <summary>Last update or log from the runner (a running job not heard from for long is stuck).</summary>
        public DateTime? ContactedAt { get; set; }

        public virtual CiPipeline Pipeline { get; set; }
    }

    /// <summary>A CI variable on a repository or a group (inherited by the groups and repositories below it).</summary>
    public class CiVariable
    {
        public long Id { get; set; }
        public Guid? RepositoryId { get; set; }
        public Guid? RepositoryGroupId { get; set; }
        public string Key { get; set; }
        public string Value { get; set; }
        /// <summary>The runner hides the value in job logs.</summary>
        public bool Masked { get; set; }
        /// <summary><see cref="CiVariableType.EnvVar"/>, or <see cref="CiVariableType.File"/>: the runner writes the value to a file and the variable holds its path.</summary>
        public string VariableType { get; set; } = CiVariableType.EnvVar;
        public DateTime Created { get; set; }
        public DateTime? Updated { get; set; }
    }

    public static class CiVariableType
    {
        public const string EnvVar = "env_var";
        public const string File = "file";
    }

    /// <summary>A file a job uploaded (its artifacts archive).  The file is stored under App_Data\CI.</summary>
    public class CiArtifact
    {
        public long Id { get; set; }
        public long JobId { get; set; }
        /// <summary>"archive" for the artifacts zip.</summary>
        public string FileType { get; set; }
        /// <summary>The name to download it as.</summary>
        public string FileName { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
        public DateTime Created { get; set; }
        /// <summary>When it is deleted; null to keep it.</summary>
        public DateTime? ExpiresAt { get; set; }

        public virtual CiJob Job { get; set; }
    }

    public class CiRunnerMap : EntityTypeConfiguration<CiRunner>
    {
        public CiRunnerMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiRunner");
            Property(t => t.Description).HasMaxLength(255);
            Property(t => t.TokenHash).IsRequired().HasMaxLength(64);
            Property(t => t.RepositoryGroupId).HasColumnName("RepositoryGroup_Id");
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
            Property(t => t.Tags).IsRequired().HasMaxLength(1000);
            Property(t => t.CreatedById).HasColumnName("CreatedBy_Id");
            Property(t => t.Version).HasMaxLength(50);
            Property(t => t.Platform).HasMaxLength(50);
            Property(t => t.Architecture).HasMaxLength(50);
            Property(t => t.Executor).HasMaxLength(50);
            Property(t => t.Shell).HasMaxLength(50);
            Property(t => t.IpAddress).HasMaxLength(45);
            Property(t => t.SystemId).HasMaxLength(100);
        }
    }

    public class CiPipelineMap : EntityTypeConfiguration<CiPipeline>
    {
        public CiPipelineMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiPipeline");
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
            Property(t => t.Sha).IsRequired().HasMaxLength(64);
            Property(t => t.BeforeSha).HasMaxLength(64);
            Property(t => t.Ref).IsRequired().HasMaxLength(255);
            Property(t => t.Source).IsRequired().HasMaxLength(20);
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.UserName).HasMaxLength(255);
            Property(t => t.Status).IsRequired().HasMaxLength(20);
            Property(t => t.CiFile).HasMaxLength(50);
        }
    }

    public class CiJobMap : EntityTypeConfiguration<CiJob>
    {
        public CiJobMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiJob");
            Property(t => t.PipelineId).HasColumnName("Pipeline_Id");
            Property(t => t.Name).IsRequired().HasMaxLength(255);
            Property(t => t.Stage).IsRequired().HasMaxLength(255);
            Property(t => t.Status).IsRequired().HasMaxLength(20);
            Property(t => t.When).IsRequired().HasMaxLength(20);
            Property(t => t.Tags).IsRequired().HasMaxLength(1000);
            Property(t => t.Definition).IsRequired();
            Property(t => t.RunnerId).HasColumnName("Runner_Id");
            Property(t => t.TokenHash).HasMaxLength(64);
            Property(t => t.FailureReason).HasMaxLength(50);
            Property(t => t.RetryOfId).HasColumnName("RetryOf_Id");
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.UserName).HasMaxLength(255);

            HasRequired(t => t.Pipeline).WithMany().HasForeignKey(t => t.PipelineId);
        }
    }

    public class CiVariableMap : EntityTypeConfiguration<CiVariable>
    {
        public CiVariableMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiVariable");
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
            Property(t => t.RepositoryGroupId).HasColumnName("RepositoryGroup_Id");
            Property(t => t.Key).IsRequired().HasMaxLength(255);
            Property(t => t.Value).IsRequired();
            Property(t => t.VariableType).IsRequired().HasMaxLength(10);
        }
    }

    public class CiArtifactMap : EntityTypeConfiguration<CiArtifact>
    {
        public CiArtifactMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiArtifact");
            Property(t => t.JobId).HasColumnName("Job_Id");
            Property(t => t.FileType).IsRequired().HasMaxLength(20);
            Property(t => t.FileName).IsRequired().HasMaxLength(255);
            Property(t => t.Sha256).HasMaxLength(64);

            HasRequired(t => t.Job).WithMany().HasForeignKey(t => t.JobId);
        }
    }

    /// <summary>
    /// Removes CI rows that belong to a repository or group being deleted.  Plain SQL, so a long
    /// pipeline history isn't loaded first; explicit, because SQLite doesn't enforce the foreign keys.
    /// Call it inside the same context before deleting the repository or group.  (The log and
    /// artifact files are removed too.)
    /// </summary>
    public static class CiCleanup
    {
        public static void DeleteForRepository(BonoboGitServerContext db, Guid repositoryId)
        {
            var d = db.Database;
            var jobIds = d.SqlQuery<long>("SELECT j.Id FROM CiJob j INNER JOIN CiPipeline p ON p.Id = j.Pipeline_Id WHERE p.Repository_Id = {0}", repositoryId).ToList();
            d.ExecuteSqlCommand("DELETE FROM CiArtifact WHERE Job_Id IN (SELECT j.Id FROM CiJob j INNER JOIN CiPipeline p ON p.Id = j.Pipeline_Id WHERE p.Repository_Id = {0})", repositoryId);
            d.ExecuteSqlCommand("DELETE FROM CiJob WHERE Pipeline_Id IN (SELECT Id FROM CiPipeline WHERE Repository_Id = {0})", repositoryId);
            d.ExecuteSqlCommand("DELETE FROM CiPipeline WHERE Repository_Id = {0}", repositoryId);
            d.ExecuteSqlCommand("DELETE FROM CiVariable WHERE Repository_Id = {0}", repositoryId);
            d.ExecuteSqlCommand("DELETE FROM CiRunner WHERE Repository_Id = {0}", repositoryId);
            Bonobo.Git.Server.Ci.CiFiles.DeleteJobFiles(jobIds);
        }

        public static void DeleteForGroup(BonoboGitServerContext db, Guid groupId)
        {
            var d = db.Database;
            d.ExecuteSqlCommand("DELETE FROM CiVariable WHERE RepositoryGroup_Id = {0}", groupId);
            d.ExecuteSqlCommand("DELETE FROM CiRunner WHERE RepositoryGroup_Id = {0}", groupId);
        }
    }
}
