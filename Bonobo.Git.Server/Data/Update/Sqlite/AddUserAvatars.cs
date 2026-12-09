namespace Bonobo.Git.Server.Data.Update.Sqlite
{
    /// <summary>Adds user pictures (7.4.0): UserAvatar (see Data/UserAvatarData.cs).</summary>
    public class AddUserAvatars : IUpdateScript
    {
        public string Command => @"
            CREATE TABLE UserAvatar (
                User_Id CHAR(36) PRIMARY KEY NOT NULL,
                Image   BLOB     NOT NULL,
                Version BIGINT   NOT NULL
            )";

        /// <summary>Fails (so the script runs) while the table doesn't exist.</summary>
        public string Precondition => "SELECT Count([User_Id]) = -1 FROM UserAvatar";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
