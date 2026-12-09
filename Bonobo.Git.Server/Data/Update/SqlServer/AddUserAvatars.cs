namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>Adds user pictures (7.4.0): UserAvatar (see Data/UserAvatarData.cs).</summary>
    public class AddUserAvatars : IUpdateScript
    {
        public string Command => @"
            CREATE TABLE [dbo].[UserAvatar] (
                [User_Id] [uniqueidentifier] NOT NULL PRIMARY KEY,
                [Image]   [varbinary](max)   NOT NULL,
                [Version] [bigint]           NOT NULL
            )";

        public string Precondition => @"
            IF OBJECT_ID('dbo.UserAvatar', 'U') IS NOT NULL
                SELECT 0
            ELSE
                SELECT 1
";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
