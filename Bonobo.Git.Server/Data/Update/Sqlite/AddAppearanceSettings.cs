namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>Adds the Appearance settings beyond the theme: text sizes, line wrapping, tab width (all optional).</summary>
    public class AddAppearanceSettings : IUpdateScript
    {
        public string Command => @"
            ALTER TABLE UserPreference ADD COLUMN CodeSize INTEGER NULL;
            ALTER TABLE UserPreference ADD COLUMN PageSize INTEGER NULL;
            ALTER TABLE UserPreference ADD COLUMN WrapLines BIT NULL;
            ALTER TABLE UserPreference ADD COLUMN TabSize INTEGER NULL;";

        /// <summary>Fails (so the script runs) while the columns don't exist.</summary>
        public string Precondition => "SELECT Count([CodeSize]) = -1 FROM UserPreference";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
