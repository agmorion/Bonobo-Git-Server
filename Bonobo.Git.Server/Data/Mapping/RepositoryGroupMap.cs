using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Entity.ModelConfiguration;

namespace Bonobo.Git.Server.Data.Mapping
{
    public class RepositoryGroupMap : EntityTypeConfiguration<RepositoryGroup>
    {
        public RepositoryGroupMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.None);

            ToTable("RepositoryGroup");
            Property(t => t.Id).HasColumnName("Id");
            Property(t => t.Name).HasColumnName("Name").IsRequired().HasMaxLength(255);
            Property(t => t.Path).HasColumnName("Path").IsRequired().HasMaxLength(255);
            Property(t => t.Description).HasColumnName("Description").HasMaxLength(255);
            Property(t => t.ParentId).HasColumnName("Parent_Id");
            Property(t => t.Logo).HasColumnName("Logo");

            HasOptional(t => t.Parent)
                .WithMany(t => t.Children)
                .HasForeignKey(t => t.ParentId)
                .WillCascadeOnDelete(false);
        }
    }

    public class UserRepositoryGroupRoleMap : EntityTypeConfiguration<UserRepositoryGroupRole>
    {
        public UserRepositoryGroupRoleMap()
        {
            HasKey(t => new { t.GroupId, t.UserId });

            ToTable("UserRepositoryGroup_Role");
            Property(t => t.GroupId).HasColumnName("Group_Id");
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.Role).HasColumnName("Role");

            HasRequired(t => t.Group).WithMany().HasForeignKey(t => t.GroupId);
            HasRequired(t => t.User).WithMany().HasForeignKey(t => t.UserId);
        }
    }

    public class TeamRepositoryGroupRoleMap : EntityTypeConfiguration<TeamRepositoryGroupRole>
    {
        public TeamRepositoryGroupRoleMap()
        {
            HasKey(t => new { t.GroupId, t.TeamId });

            ToTable("TeamRepositoryGroup_Role");
            Property(t => t.GroupId).HasColumnName("Group_Id");
            Property(t => t.TeamId).HasColumnName("Team_Id");
            Property(t => t.Role).HasColumnName("Role");

            HasRequired(t => t.Group).WithMany().HasForeignKey(t => t.GroupId);
            HasRequired(t => t.Team).WithMany().HasForeignKey(t => t.TeamId);
        }
    }

    public class RepositoryRedirectMap : EntityTypeConfiguration<RepositoryRedirect>
    {
        public RepositoryRedirectMap()
        {
            HasKey(t => t.OldPath);

            ToTable("RepositoryRedirect");
            Property(t => t.OldPath).HasColumnName("OldPath").IsRequired().HasMaxLength(800);
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
            Property(t => t.Created).HasColumnName("Created");

            HasRequired(t => t.Repository).WithMany().HasForeignKey(t => t.RepositoryId);
        }
    }
}
