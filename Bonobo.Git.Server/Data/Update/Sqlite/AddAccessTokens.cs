namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>
    /// Adds personal access tokens and runner registration tokens (7.3.0): AccessToken,
    /// AccessTokenResource and CiRegistrationToken (see Data/AccessTokenData.cs).
    /// </summary>
    public class AddAccessTokens : IUpdateScript
    {
        public string Command { get { return null; } }

        /// <summary>Fails (so the script runs) while the AccessToken table doesn't exist.</summary>
        public string Precondition
        {
            get { return "SELECT Count([Id]) = -1 FROM AccessToken"; }
        }

        public void CodeAction(BonoboGitServerContext context)
        {
            var db = context.Database;
            using (var trans = db.BeginTransaction())
            {
                try
                {
                    db.ExecuteSqlCommand(@"
                        CREATE TABLE AccessToken (
                            Id              INTEGER      PRIMARY KEY AUTOINCREMENT NOT NULL,
                            User_Id         CHAR(36)     NOT NULL,
                            Name            VARCHAR(100) NOT NULL,
                            TokenHash       CHAR(64)     NOT NULL,
                            Scopes          VARCHAR(255) NOT NULL,
                            ResourceKind    INTEGER      NOT NULL,
                            Created         DATETIME     NOT NULL,
                            ExpiresAt       DATETIME     NOT NULL,
                            LastUsedAt      DATETIME,
                            LastUsedAddress VARCHAR(45)
                        );
                        CREATE UNIQUE INDEX UNQ_AccessToken_TokenHash ON AccessToken (TokenHash);
                        CREATE INDEX IX_AccessToken_User ON AccessToken (User_Id);

                        CREATE TABLE AccessTokenResource (
                            Id                 INTEGER  PRIMARY KEY AUTOINCREMENT NOT NULL,
                            AccessToken_Id     INTEGER  NOT NULL REFERENCES AccessToken (Id) ON DELETE CASCADE,
                            RepositoryGroup_Id CHAR(36) REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            Repository_Id      CHAR(36) REFERENCES Repository (Id) ON DELETE CASCADE
                        );
                        CREATE INDEX IX_AccessTokenResource_Token ON AccessTokenResource (AccessToken_Id);

                        CREATE TABLE CiRegistrationToken (
                            Id                 INTEGER  PRIMARY KEY AUTOINCREMENT NOT NULL,
                            Scope              INTEGER  NOT NULL,
                            RepositoryGroup_Id CHAR(36) REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            Repository_Id      CHAR(36) REFERENCES Repository (Id) ON DELETE CASCADE,
                            TokenHash          CHAR(64) NOT NULL,
                            Created            DATETIME NOT NULL,
                            CreatedBy_Id       CHAR(36)
                        );
                        CREATE UNIQUE INDEX UNQ_CiRegistrationToken_TokenHash ON CiRegistrationToken (TokenHash);
                        ");
                    trans.Commit();
                }
                catch
                {
                    trans.Rollback();
                    throw;
                }
            }
        }
    }
}
