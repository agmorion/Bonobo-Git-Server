using System;

namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>
    /// Adds the CI/CD tables: CiRunner, CiPipeline, CiJob, CiVariable and CiArtifact (see Data/CiData.cs).
    /// AUTOINCREMENT keeps ids from being reused after deletions.  SQLite treats NULLs as distinct
    /// in unique indexes, so variable names get one partial unique index per scope.
    /// </summary>
    public class AddCi : IUpdateScript
    {
        public string Command { get { return null; } }

        /// <summary>Fails (so the script runs) while the CiRunner table doesn't exist.</summary>
        public string Precondition
        {
            get { return "SELECT Count([Id]) = -1 FROM CiRunner"; }
        }

        public void CodeAction(BonoboGitServerContext context)
        {
            var db = context.Database;
            using (var trans = db.BeginTransaction())
            {
                try
                {
                    db.ExecuteSqlCommand(@"
                        CREATE TABLE CiRunner (
                            Id                 INTEGER       PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Description        VARCHAR(255),
                            TokenHash          CHAR(64)      NOT NULL,
                            Scope              INTEGER       NOT NULL,
                            RepositoryGroup_Id CHAR(36)      REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            Repository_Id      CHAR(36)      REFERENCES Repository (Id) ON DELETE CASCADE,
                            Tags               VARCHAR(1000) NOT NULL DEFAULT (''),
                            RunUntagged        BIT           NOT NULL,
                            Paused             BIT           NOT NULL DEFAULT ('0'),
                            MaximumTimeout     INTEGER,
                            CreatedBy_Id       CHAR(36),
                            Created            DATETIME      NOT NULL,
                            ContactedAt        DATETIME,
                            Version            VARCHAR(50),
                            Platform           VARCHAR(50),
                            Architecture       VARCHAR(50),
                            Executor           VARCHAR(50),
                            Shell              VARCHAR(50),
                            IpAddress          VARCHAR(45),
                            SystemId           VARCHAR(100)
                        );
                        CREATE UNIQUE INDEX UNQ_CiRunner_TokenHash ON CiRunner (TokenHash);
                        CREATE INDEX IX_CiRunner_Repository ON CiRunner (Repository_Id);
                        CREATE INDEX IX_CiRunner_Group ON CiRunner (RepositoryGroup_Id);

                        CREATE TABLE CiPipeline (
                            Id            INTEGER      PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Repository_Id CHAR(36)     NOT NULL REFERENCES Repository (Id) ON DELETE CASCADE,
                            Sha           VARCHAR(64)  NOT NULL,
                            BeforeSha     VARCHAR(64),
                            Ref           VARCHAR(255) NOT NULL,
                            IsTag         BIT          NOT NULL,
                            Source        VARCHAR(20)  NOT NULL,
                            User_Id       CHAR(36),
                            UserName      VARCHAR(255),
                            Status        VARCHAR(20)  NOT NULL,
                            CiFile        VARCHAR(50),
                            Error         TEXT,
                            Warnings      TEXT,
                            CommitMessage TEXT,
                            Created       DATETIME     NOT NULL,
                            Started       DATETIME,
                            Finished      DATETIME
                        );
                        CREATE INDEX IX_CiPipeline_Repository ON CiPipeline (Repository_Id, Id);
                        CREATE INDEX IX_CiPipeline_Sha ON CiPipeline (Repository_Id, Sha);

                        CREATE TABLE CiJob (
                            Id              INTEGER       PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Pipeline_Id     INTEGER       NOT NULL REFERENCES CiPipeline (Id) ON DELETE CASCADE,
                            Name            VARCHAR(255)  NOT NULL,
                            Stage           VARCHAR(255)  NOT NULL,
                            StageIndex      INTEGER       NOT NULL,
                            Status          VARCHAR(20)   NOT NULL,
                            [When]          VARCHAR(20)   NOT NULL,
                            AllowFailure    BIT           NOT NULL,
                            Tags            VARCHAR(1000) NOT NULL DEFAULT (''),
                            Needs           TEXT,
                            Definition      TEXT          NOT NULL,
                            TimeoutSeconds  INTEGER       NOT NULL,
                            Runner_Id       INTEGER,
                            TokenHash       CHAR(64),
                            ExitCode        INTEGER,
                            FailureReason   VARCHAR(50),
                            TraceLength     INTEGER       NOT NULL DEFAULT (0),
                            CancelRequested BIT           NOT NULL DEFAULT ('0'),
                            RetryOf_Id      INTEGER,
                            Retried         BIT           NOT NULL DEFAULT ('0'),
                            User_Id         CHAR(36),
                            UserName        VARCHAR(255),
                            Created         DATETIME      NOT NULL,
                            Queued          DATETIME,
                            Started         DATETIME,
                            Finished        DATETIME,
                            ContactedAt     DATETIME
                        );
                        CREATE INDEX IX_CiJob_Pipeline ON CiJob (Pipeline_Id);
                        CREATE INDEX IX_CiJob_Status ON CiJob (Status, Id);
                        CREATE UNIQUE INDEX UNQ_CiJob_TokenHash ON CiJob (TokenHash) WHERE TokenHash IS NOT NULL;

                        CREATE TABLE CiVariable (
                            Id                 INTEGER      PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Repository_Id      CHAR(36)     REFERENCES Repository (Id) ON DELETE CASCADE,
                            RepositoryGroup_Id CHAR(36)     REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            [Key]              VARCHAR(255) NOT NULL,
                            Value              TEXT         NOT NULL,
                            Masked             BIT          NOT NULL,
                            Created            DATETIME     NOT NULL,
                            Updated            DATETIME
                        );
                        CREATE UNIQUE INDEX UNQ_CiVariable_Repository_Key ON CiVariable (Repository_Id, [Key]) WHERE Repository_Id IS NOT NULL;
                        CREATE UNIQUE INDEX UNQ_CiVariable_Group_Key ON CiVariable (RepositoryGroup_Id, [Key]) WHERE RepositoryGroup_Id IS NOT NULL;

                        CREATE TABLE CiArtifact (
                            Id        INTEGER      PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Job_Id    INTEGER      NOT NULL REFERENCES CiJob (Id) ON DELETE CASCADE,
                            FileType  VARCHAR(20)  NOT NULL,
                            FileName  VARCHAR(255) NOT NULL,
                            Size      INTEGER      NOT NULL,
                            Sha256    CHAR(64),
                            Created   DATETIME     NOT NULL,
                            ExpiresAt DATETIME
                        );
                        CREATE INDEX IX_CiArtifact_Job ON CiArtifact (Job_Id);
                        CREATE INDEX IX_CiArtifact_ExpiresAt ON CiArtifact (ExpiresAt);
                    ");
                    trans.Commit();
                }
                catch (Exception)
                {
                    trans.Rollback();
                    throw;
                }
            }
        }
    }
}
