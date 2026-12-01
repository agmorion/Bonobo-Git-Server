namespace Bonobo.Git.Server.Data.Update.SqlServer
{
    /// <summary>Adds CiVariable.VariableType: env_var (a value) or file (CI phase 5).</summary>
    public class AddCiVariableType : IUpdateScript
    {
        public string Command => @"
            ALTER TABLE [dbo].[CiVariable] ADD [VariableType] [nvarchar](10) NOT NULL
                CONSTRAINT DF_CiVariable_VariableType DEFAULT 'env_var'";

        public string Precondition => @"
            IF COL_LENGTH('dbo.CiVariable', 'VariableType') IS NOT NULL
                SELECT 0
            ELSE
                SELECT 1
";

        public void CodeAction(BonoboGitServerContext context) { }
    }
}
