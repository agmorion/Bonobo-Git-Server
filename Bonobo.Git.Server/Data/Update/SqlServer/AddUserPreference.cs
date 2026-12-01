namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>Adds per-user preferences (the colour theme).</summary>
    public class AddUserPreference : IUpdateScript
    {
        public string Command => @"
            CREATE TABLE [dbo].[UserPreference] (
                [User_Id] [uniqueidentifier] NOT NULL PRIMARY KEY,
                [Theme]   [nvarchar](10)     NULL
            )";

        public string Precondition => @"
            IF OBJECT_ID('dbo.UserPreference', 'U') IS NOT NULL
                SELECT 0
            ELSE
                SELECT 1
";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
