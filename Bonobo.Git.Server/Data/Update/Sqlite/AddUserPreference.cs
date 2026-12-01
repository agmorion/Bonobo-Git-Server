namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>Adds per-user preferences (the colour theme).</summary>
    public class AddUserPreference : IUpdateScript
    {
        public string Command => @"
            CREATE TABLE UserPreference (
                User_Id CHAR(36)    PRIMARY KEY NOT NULL,
                Theme   VARCHAR(10) NULL
            )";

        /// <summary>Fails (so the script runs) while the table doesn't exist.</summary>
        public string Precondition => "SELECT Count([User_Id]) = -1 FROM UserPreference";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
