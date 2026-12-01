namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>Adds the group icon column (PNG).</summary>
    public class AddRepositoryGroupLogo : IUpdateScript
    {
        public string Command => "ALTER TABLE RepositoryGroup ADD COLUMN [Logo] Blob DEFAULT(NULL)";

        public string Precondition => "SELECT Count([Logo]) = -1 FROM RepositoryGroup";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
