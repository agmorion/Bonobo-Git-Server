namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>
    /// Adds the CI/CD tables: CiRunner, CiPipeline, CiJob, CiVariable and CiArtifact (see Data/CiData.cs).
    /// SQL Server refuses two cascade paths to one table, so only the owning chain cascades
    /// (Repository > CiPipeline > CiJob > CiArtifact); CiJob.Runner_Id has no foreign key.
    /// Filtered unique indexes treat NULL scopes the same way as the SQLite script, and variable
    /// names are compared case-sensitively (as in SQLite and GitLab).
    /// </summary>
    public class AddCi : IUpdateScript
    {
        public string Precondition
        {
            get
            {
                return @"
                    IF OBJECT_ID('dbo.CiRunner', 'U') IS NOT NULL
                        SELECT 0
                    ELSE
                        SELECT 1";
            }
        }

        public string Command
        {
            get
            {
                return @"
                    SET XACT_ABORT ON;
                    BEGIN TRANSACTION;

                    CREATE TABLE [dbo].[CiRunner] (
                        [Id]                 BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiRunner PRIMARY KEY,
                        [Description]        NVARCHAR(255)    NULL,
                        [TokenHash]          CHAR(64)         NOT NULL CONSTRAINT UNQ_CiRunner_TokenHash UNIQUE,
                        [Scope]              INT              NOT NULL,
                        [RepositoryGroup_Id] UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiRunner_Group REFERENCES [dbo].[RepositoryGroup] ([Id]) ON DELETE CASCADE,
                        [Repository_Id]      UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiRunner_Repository REFERENCES [dbo].[Repository] ([Id]) ON DELETE CASCADE,
                        [Tags]               NVARCHAR(1000)   NOT NULL CONSTRAINT DF_CiRunner_Tags DEFAULT (''),
                        [RunUntagged]        BIT              NOT NULL,
                        [Paused]             BIT              NOT NULL CONSTRAINT DF_CiRunner_Paused DEFAULT (0),
                        [MaximumTimeout]     INT              NULL,
                        [CreatedBy_Id]       UNIQUEIDENTIFIER NULL,
                        [Created]            DATETIME         NOT NULL,
                        [ContactedAt]        DATETIME         NULL,
                        [Version]            NVARCHAR(50)     NULL,
                        [Platform]           NVARCHAR(50)     NULL,
                        [Architecture]       NVARCHAR(50)     NULL,
                        [Executor]           NVARCHAR(50)     NULL,
                        [Shell]              NVARCHAR(50)     NULL,
                        [IpAddress]          NVARCHAR(45)     NULL,
                        [SystemId]           NVARCHAR(100)    NULL
                    );
                    CREATE INDEX IX_CiRunner_Repository ON [dbo].[CiRunner] ([Repository_Id]);
                    CREATE INDEX IX_CiRunner_Group ON [dbo].[CiRunner] ([RepositoryGroup_Id]);

                    CREATE TABLE [dbo].[CiPipeline] (
                        [Id]            BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiPipeline PRIMARY KEY,
                        [Repository_Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_CiPipeline_Repository REFERENCES [dbo].[Repository] ([Id]) ON DELETE CASCADE,
                        [Sha]           VARCHAR(64)      NOT NULL,
                        [BeforeSha]     VARCHAR(64)      NULL,
                        [Ref]           NVARCHAR(255)    NOT NULL,
                        [IsTag]         BIT              NOT NULL,
                        [Source]        VARCHAR(20)      NOT NULL,
                        [User_Id]       UNIQUEIDENTIFIER NULL,
                        [UserName]      NVARCHAR(255)    NULL,
                        [Status]        VARCHAR(20)      NOT NULL,
                        [CiFile]        NVARCHAR(50)     NULL,
                        [Error]         NVARCHAR(MAX)    NULL,
                        [Warnings]      NVARCHAR(MAX)    NULL,
                        [CommitMessage] NVARCHAR(MAX)    NULL,
                        [Created]       DATETIME         NOT NULL,
                        [Started]       DATETIME         NULL,
                        [Finished]      DATETIME         NULL
                    );
                    CREATE INDEX IX_CiPipeline_Repository ON [dbo].[CiPipeline] ([Repository_Id], [Id]);
                    CREATE INDEX IX_CiPipeline_Sha ON [dbo].[CiPipeline] ([Repository_Id], [Sha]);

                    CREATE TABLE [dbo].[CiJob] (
                        [Id]              BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiJob PRIMARY KEY,
                        [Pipeline_Id]     BIGINT           NOT NULL CONSTRAINT FK_CiJob_Pipeline REFERENCES [dbo].[CiPipeline] ([Id]) ON DELETE CASCADE,
                        [Name]            NVARCHAR(255)    NOT NULL,
                        [Stage]           NVARCHAR(255)    NOT NULL,
                        [StageIndex]      INT              NOT NULL,
                        [Status]          VARCHAR(20)      NOT NULL,
                        [When]            VARCHAR(20)      NOT NULL,
                        [AllowFailure]    BIT              NOT NULL,
                        [Tags]            NVARCHAR(1000)   NOT NULL CONSTRAINT DF_CiJob_Tags DEFAULT (''),
                        [Needs]           NVARCHAR(MAX)    NULL,
                        [Definition]      NVARCHAR(MAX)    NOT NULL,
                        [TimeoutSeconds]  INT              NOT NULL,
                        [Runner_Id]       BIGINT           NULL,
                        [TokenHash]       CHAR(64)         NULL,
                        [ExitCode]        INT              NULL,
                        [FailureReason]   VARCHAR(50)      NULL,
                        [TraceLength]     BIGINT           NOT NULL CONSTRAINT DF_CiJob_TraceLength DEFAULT (0),
                        [CancelRequested] BIT              NOT NULL CONSTRAINT DF_CiJob_CancelRequested DEFAULT (0),
                        [RetryOf_Id]      BIGINT           NULL,
                        [Retried]         BIT              NOT NULL CONSTRAINT DF_CiJob_Retried DEFAULT (0),
                        [User_Id]         UNIQUEIDENTIFIER NULL,
                        [UserName]        NVARCHAR(255)    NULL,
                        [Created]         DATETIME         NOT NULL,
                        [Queued]          DATETIME         NULL,
                        [Started]         DATETIME         NULL,
                        [Finished]        DATETIME         NULL,
                        [ContactedAt]     DATETIME         NULL
                    );
                    CREATE INDEX IX_CiJob_Pipeline ON [dbo].[CiJob] ([Pipeline_Id]);
                    CREATE INDEX IX_CiJob_Status ON [dbo].[CiJob] ([Status], [Id]);
                    CREATE UNIQUE INDEX UNQ_CiJob_TokenHash ON [dbo].[CiJob] ([TokenHash]) WHERE [TokenHash] IS NOT NULL;

                    CREATE TABLE [dbo].[CiVariable] (
                        [Id]                 BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiVariable PRIMARY KEY,
                        [Repository_Id]      UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiVariable_Repository REFERENCES [dbo].[Repository] ([Id]) ON DELETE CASCADE,
                        [RepositoryGroup_Id] UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiVariable_Group REFERENCES [dbo].[RepositoryGroup] ([Id]) ON DELETE CASCADE,
                        [Key]                NVARCHAR(255)    COLLATE Latin1_General_CS_AS NOT NULL,
                        [Value]              NVARCHAR(MAX)    NOT NULL,
                        [Masked]             BIT              NOT NULL,
                        [Created]            DATETIME         NOT NULL,
                        [Updated]            DATETIME         NULL
                    );
                    CREATE UNIQUE INDEX UNQ_CiVariable_Repository_Key ON [dbo].[CiVariable] ([Repository_Id], [Key]) WHERE [Repository_Id] IS NOT NULL;
                    CREATE UNIQUE INDEX UNQ_CiVariable_Group_Key ON [dbo].[CiVariable] ([RepositoryGroup_Id], [Key]) WHERE [RepositoryGroup_Id] IS NOT NULL;

                    CREATE TABLE [dbo].[CiArtifact] (
                        [Id]        BIGINT        IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiArtifact PRIMARY KEY,
                        [Job_Id]    BIGINT        NOT NULL CONSTRAINT FK_CiArtifact_Job REFERENCES [dbo].[CiJob] ([Id]) ON DELETE CASCADE,
                        [FileType]  VARCHAR(20)   NOT NULL,
                        [FileName]  NVARCHAR(255) NOT NULL,
                        [Size]      BIGINT        NOT NULL,
                        [Sha256]    CHAR(64)      NULL,
                        [Created]   DATETIME      NOT NULL,
                        [ExpiresAt] DATETIME      NULL
                    );
                    CREATE INDEX IX_CiArtifact_Job ON [dbo].[CiArtifact] ([Job_Id]);
                    CREATE INDEX IX_CiArtifact_ExpiresAt ON [dbo].[CiArtifact] ([ExpiresAt]);

                    COMMIT TRANSACTION;";
            }
        }

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
