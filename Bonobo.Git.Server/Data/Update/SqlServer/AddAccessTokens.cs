namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>
    /// Adds personal access tokens and runner registration tokens (7.3.0): AccessToken,
    /// AccessTokenResource and CiRegistrationToken (see Data/AccessTokenData.cs).  SQL Server refuses
    /// two cascade paths to one table, so AccessTokenResource cascades only from its token; rows of
    /// deleted groups and repositories are removed by AccessTokenCleanup, as on SQLite.
    /// </summary>
    public class AddAccessTokens : IUpdateScript
    {
        public string Precondition
        {
            get
            {
                return @"
                    IF OBJECT_ID('dbo.AccessToken', 'U') IS NOT NULL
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

                    CREATE TABLE [dbo].[AccessToken] (
                        [Id]              BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccessToken PRIMARY KEY,
                        [User_Id]         UNIQUEIDENTIFIER NOT NULL,
                        [Name]            NVARCHAR(100)    NOT NULL,
                        [TokenHash]       CHAR(64)         NOT NULL CONSTRAINT UNQ_AccessToken_TokenHash UNIQUE,
                        [Scopes]          NVARCHAR(255)    NOT NULL,
                        [ResourceKind]    INT              NOT NULL,
                        [Created]         DATETIME         NOT NULL,
                        [ExpiresAt]       DATETIME         NOT NULL,
                        [LastUsedAt]      DATETIME         NULL,
                        [LastUsedAddress] NVARCHAR(45)     NULL
                    );
                    CREATE INDEX IX_AccessToken_User ON [dbo].[AccessToken] ([User_Id]);

                    CREATE TABLE [dbo].[AccessTokenResource] (
                        [Id]                 BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_AccessTokenResource PRIMARY KEY,
                        [AccessToken_Id]     BIGINT           NOT NULL CONSTRAINT FK_AccessTokenResource_Token REFERENCES [dbo].[AccessToken] ([Id]) ON DELETE CASCADE,
                        [RepositoryGroup_Id] UNIQUEIDENTIFIER NULL,
                        [Repository_Id]      UNIQUEIDENTIFIER NULL
                    );
                    CREATE INDEX IX_AccessTokenResource_Token ON [dbo].[AccessTokenResource] ([AccessToken_Id]);

                    CREATE TABLE [dbo].[CiRegistrationToken] (
                        [Id]                 BIGINT           IDENTITY(1,1) NOT NULL CONSTRAINT PK_CiRegistrationToken PRIMARY KEY,
                        [Scope]              INT              NOT NULL,
                        [RepositoryGroup_Id] UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiRegistrationToken_Group REFERENCES [dbo].[RepositoryGroup] ([Id]) ON DELETE CASCADE,
                        [Repository_Id]      UNIQUEIDENTIFIER NULL CONSTRAINT FK_CiRegistrationToken_Repository REFERENCES [dbo].[Repository] ([Id]) ON DELETE CASCADE,
                        [TokenHash]          CHAR(64)         NOT NULL CONSTRAINT UNQ_CiRegistrationToken_TokenHash UNIQUE,
                        [Created]            DATETIME         NOT NULL,
                        [CreatedBy_Id]       UNIQUEIDENTIFIER NULL
                    );

                    COMMIT TRANSACTION;";
            }
        }

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
