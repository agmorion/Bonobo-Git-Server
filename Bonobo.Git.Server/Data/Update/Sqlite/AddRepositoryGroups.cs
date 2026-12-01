using System;

namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>
    /// Adds repository groups (groups/subgroups), group roles for users and teams, repository
    /// redirects, and Repository.Group_Id.
    ///
    /// Repository names become unique per group instead of globally.  SQLite cannot drop the old
    /// UNIQUE(Name) constraint in place, so the Repository table is rebuilt: create the new table,
    /// copy the rows, drop the old table and rename the new one.  This relies on foreign key
    /// enforcement being off (the System.Data.SQLite default, and Bonobo never turns it on), so
    /// dropping the old table leaves the rows in the permission tables that reference it untouched.
    /// SQLite treats NULLs as distinct in unique indexes, so top-level repositories and groups get
    /// a separate partial unique index.
    /// </summary>
    public class AddRepositoryGroups : IUpdateScript
    {
        public string Command { get { return null; } }

        /// <summary>Fails (so the script runs) while Repository has no Group_Id column.</summary>
        public string Precondition
        {
            get { return "SELECT Count([Group_Id]) = -1 FROM Repository"; }
        }

        public void CodeAction(BonoboGitServerContext context)
        {
            var db = context.Database;
            using (var trans = db.BeginTransaction())
            {
                try
                {
                    db.ExecuteSqlCommand(@"
                        CREATE TABLE RepositoryGroup (
                            Id          CHAR(36)      PRIMARY KEY NOT NULL,
                            Name        VARCHAR(255)  NOT NULL,
                            Path        VARCHAR(255)  NOT NULL,
                            Description VARCHAR(255),
                            Parent_Id   CHAR(36)      REFERENCES RepositoryGroup (Id)
                        );
                        CREATE UNIQUE INDEX UNQ_RepositoryGroup_Parent_Path ON RepositoryGroup (Parent_Id, Path COLLATE NOCASE);
                        CREATE UNIQUE INDEX UNQ_RepositoryGroup_Root_Path ON RepositoryGroup (Path COLLATE NOCASE) WHERE Parent_Id IS NULL;

                        CREATE TABLE UserRepositoryGroup_Role (
                            Group_Id CHAR(36) NOT NULL REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            User_Id  CHAR(36) NOT NULL REFERENCES User (Id) ON DELETE CASCADE,
                            Role     INTEGER  NOT NULL,
                            PRIMARY KEY (Group_Id, User_Id)
                        );

                        CREATE TABLE TeamRepositoryGroup_Role (
                            Group_Id CHAR(36) NOT NULL REFERENCES RepositoryGroup (Id) ON DELETE CASCADE,
                            Team_Id  CHAR(36) NOT NULL REFERENCES Team (Id) ON DELETE CASCADE,
                            Role     INTEGER  NOT NULL,
                            PRIMARY KEY (Group_Id, Team_Id)
                        );
                    ");

                    db.ExecuteSqlCommand(string.Format(@"
                        CREATE TABLE Repository_new (
                            Id                 CHAR(36)      PRIMARY KEY NOT NULL,
                            Name               VARCHAR(255)  NOT NULL,
                            Description        VARCHAR(255),
                            Anonymous          BIT           NOT NULL,
                            AuditPushUser      BIT           NOT NULL DEFAULT ('0'),
                            [Group]            VARCHAR(255)  DEFAULT (NULL),
                            Logo               BLOB          DEFAULT (NULL),
                            AllowAnonymousPush INTEGER       DEFAULT ({0}),
                            LinksRegex         VARCHAR(255)  NOT NULL DEFAULT (''),
                            LinksUrl           VARCHAR(255)  NOT NULL DEFAULT (''),
                            LinksUseGlobal     INT           DEFAULT (1),
                            Group_Id           CHAR(36)      REFERENCES RepositoryGroup (Id)
                        );
                        INSERT INTO Repository_new
                              (Id, Name, Description, Anonymous, AuditPushUser, [Group], Logo, AllowAnonymousPush, LinksRegex, LinksUrl, LinksUseGlobal)
                        SELECT Id, Name, Description, Anonymous, AuditPushUser, [Group], Logo, AllowAnonymousPush, LinksRegex, LinksUrl, LinksUseGlobal
                          FROM Repository;
                        DROP TABLE Repository;
                        ALTER TABLE Repository_new RENAME TO Repository;
                        CREATE UNIQUE INDEX UNQ_Repository_Group_Name ON Repository (Group_Id, Name COLLATE NOCASE);
                        CREATE UNIQUE INDEX UNQ_Repository_Root_Name ON Repository (Name COLLATE NOCASE) WHERE Group_Id IS NULL;
                    ", (int)RepositoryPushMode.Global));

                    db.ExecuteSqlCommand(@"
                        CREATE TABLE RepositoryRedirect (
                            OldPath       VARCHAR(800) PRIMARY KEY NOT NULL,
                            Repository_Id CHAR(36)     NOT NULL REFERENCES Repository (Id) ON DELETE CASCADE,
                            Created       DATETIME     NOT NULL
                        );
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
