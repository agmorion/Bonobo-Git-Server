namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>Adds the Appearance settings beyond the theme: text sizes, line wrapping, tab width (all optional).</summary>
    public class AddAppearanceSettings : IUpdateScript
    {
        public string Command => @"
            ALTER TABLE [dbo].[UserPreference] ADD
                [CodeSize]  [int] NULL,
                [PageSize]  [int] NULL,
                [WrapLines] [bit] NULL,
                [TabSize]   [int] NULL";

        public string Precondition => @"
            IF COL_LENGTH('dbo.UserPreference', 'CodeSize') IS NOT NULL
                SELECT 0
            ELSE
                SELECT 1
";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
