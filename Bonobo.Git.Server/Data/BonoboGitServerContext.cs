using System.Data.Common;
using Bonobo.Git.Server.Data.Mapping;
using System.Data.Entity;

namespace Bonobo.Git.Server.Data
{
    public partial class BonoboGitServerContext : DbContext
    {
        public DbSet<Repository> Repositories { get; set; }
        public DbSet<Role> Roles { get; set; }
        public DbSet<Team> Teams { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<RepositoryGroup> RepositoryGroups { get; set; }
        public DbSet<UserRepositoryGroupRole> UserRepositoryGroupRoles { get; set; }
        public DbSet<TeamRepositoryGroupRole> TeamRepositoryGroupRoles { get; set; }
        public DbSet<RepositoryRedirect> RepositoryRedirects { get; set; }
        public DbSet<UserPreference> UserPreferences { get; set; }
        public DbSet<CiRunner> CiRunners { get; set; }
        public DbSet<CiPipeline> CiPipelines { get; set; }
        public DbSet<CiJob> CiJobs { get; set; }
        public DbSet<CiVariable> CiVariables { get; set; }
        public DbSet<CiArtifact> CiArtifacts { get; set; }
        public DbSet<AccessToken> AccessTokens { get; set; }
        public DbSet<AccessTokenResource> AccessTokenResources { get; set; }
        public DbSet<CiRegistrationToken> CiRegistrationTokens { get; set; }
        public DbSet<UserAvatar> UserAvatars { get; set; }


        static BonoboGitServerContext()
        {
            Database.SetInitializer<BonoboGitServerContext>(null);
        }

        public BonoboGitServerContext()
            : base("Name=BonoboGitServerContext")
        {
        }

        // Don't make this public because it confuses Unity
        private BonoboGitServerContext(DbConnection databaseConnection) : base(databaseConnection, false)
        {
        }

        public static BonoboGitServerContext FromDatabase(DbConnection databaseConnection)
        {
            return new BonoboGitServerContext(databaseConnection);
        }

        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            modelBuilder.Configurations.Add(new RepositoryMap());
            modelBuilder.Configurations.Add(new RoleMap());
            modelBuilder.Configurations.Add(new TeamMap());
            modelBuilder.Configurations.Add(new UserMap());
            modelBuilder.Configurations.Add(new RepositoryGroupMap());
            modelBuilder.Configurations.Add(new UserRepositoryGroupRoleMap());
            modelBuilder.Configurations.Add(new TeamRepositoryGroupRoleMap());
            modelBuilder.Configurations.Add(new RepositoryRedirectMap());
            modelBuilder.Configurations.Add(new UserPreferenceMap());
            modelBuilder.Configurations.Add(new CiRunnerMap());
            modelBuilder.Configurations.Add(new CiPipelineMap());
            modelBuilder.Configurations.Add(new CiJobMap());
            modelBuilder.Configurations.Add(new CiVariableMap());
            modelBuilder.Configurations.Add(new CiArtifactMap());
            modelBuilder.Configurations.Add(new AccessTokenMap());
            modelBuilder.Configurations.Add(new AccessTokenResourceMap());
            modelBuilder.Configurations.Add(new CiRegistrationTokenMap());
            modelBuilder.Configurations.Add(new UserAvatarMap());
        }
    }
}
