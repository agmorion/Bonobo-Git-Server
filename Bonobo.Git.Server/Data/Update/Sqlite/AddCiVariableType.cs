namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>Adds CiVariable.VariableType: env_var (a value) or file (CI phase 5).</summary>
    public class AddCiVariableType : IUpdateScript
    {
        public string Command => "ALTER TABLE CiVariable ADD COLUMN VariableType VARCHAR(10) NOT NULL DEFAULT 'env_var'";

        /// <summary>Fails (so the script runs) while the column doesn't exist.</summary>
        public string Precondition => "SELECT Count([VariableType]) = -1 FROM CiVariable";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
