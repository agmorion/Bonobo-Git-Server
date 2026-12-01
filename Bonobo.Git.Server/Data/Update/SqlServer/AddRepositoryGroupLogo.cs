namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>Adds the group icon column (PNG).</summary>
    public class AddRepositoryGroupLogo : IUpdateScript
    {
        public string Command => "ALTER TABLE [RepositoryGroup] ADD [Logo] [varbinary](max) NULL";

        public string Precondition => @"
            IF EXISTS(SELECT * FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'RepositoryGroup' AND COLUMN_NAME = 'Logo')
                SELECT 0
            ELSE
                SELECT 1
";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
