using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Entity.ModelConfiguration;

namespace Bonobo.Git.Server.Data
{
    // Access token tables (docs/design/access-tokens.md, "Data model"), added by the update script
    // AddAccessTokens.  Same conventions as the CI tables (Data/CiData.cs): 64-bit ids that are never
    // reused, UTC times of kind Unspecified (CiClock), tokens stored only as their SHA-256 hash.
    // User_Id has no foreign key: in Active Directory mode users aren't in the User table.  SQLite
    // doesn't enforce foreign keys, so AccessTokenCleanup removes rows explicitly.

    /// <summary>What a personal access token reaches.</summary>
    public enum AccessTokenResourceKind
    {
        /// <summary>Every repository its owner can reach, now and later.</summary>
        All = 0,
        /// <summary>The chosen groups with their subgroups and their repositories.</summary>
        Groups = 1,
        /// <summary>The chosen repositories.</summary>
        Repositories = 2,
    }

    /// <summary>A personal access token: used as the password for git over HTTPS.</summary>
    public class AccessToken
    {
        public long Id { get; set; }
        public Guid UserId { get; set; }
        public string Name { get; set; }
        public string TokenHash { get; set; }
        /// <summary>Scope names separated by commas (AccessTokenScopes).</summary>
        public string Scopes { get; set; }
        public AccessTokenResourceKind ResourceKind { get; set; }
        public DateTime Created { get; set; }
        /// <summary>The token stops working at this time.</summary>
        public DateTime ExpiresAt { get; set; }
        public DateTime? LastUsedAt { get; set; }
        public string LastUsedAddress { get; set; }

        public virtual ICollection<AccessTokenResource> Resources { get; set; } = new List<AccessTokenResource>();
    }

    /// <summary>One chosen group or repository of a token.</summary>
    public class AccessTokenResource
    {
        public long Id { get; set; }
        public long AccessTokenId { get; set; }
        public Guid? RepositoryGroupId { get; set; }
        public Guid? RepositoryId { get; set; }

        public virtual AccessToken AccessToken { get; set; }
    }

    /// <summary>A runner registration token of the instance, a group or a repository.</summary>
    public class CiRegistrationToken
    {
        public long Id { get; set; }
        public CiRunnerScope Scope { get; set; }
        public Guid? RepositoryGroupId { get; set; }
        public Guid? RepositoryId { get; set; }
        public string TokenHash { get; set; }
        public DateTime Created { get; set; }
        public Guid? CreatedById { get; set; }
    }

    public class AccessTokenMap : EntityTypeConfiguration<AccessToken>
    {
        public AccessTokenMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("AccessToken");
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.Name).IsRequired().HasMaxLength(100);
            Property(t => t.TokenHash).IsRequired().HasMaxLength(64);
            Property(t => t.Scopes).IsRequired().HasMaxLength(255);
            Property(t => t.LastUsedAddress).HasMaxLength(45);
            HasMany(t => t.Resources).WithRequired(r => r.AccessToken).HasForeignKey(r => r.AccessTokenId).WillCascadeOnDelete(true);
        }
    }

    public class AccessTokenResourceMap : EntityTypeConfiguration<AccessTokenResource>
    {
        public AccessTokenResourceMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("AccessTokenResource");
            Property(t => t.AccessTokenId).HasColumnName("AccessToken_Id");
            Property(t => t.RepositoryGroupId).HasColumnName("RepositoryGroup_Id");
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
        }
    }

    public class CiRegistrationTokenMap : EntityTypeConfiguration<CiRegistrationToken>
    {
        public CiRegistrationTokenMap()
        {
            HasKey(t => t.Id);
            Property(t => t.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            ToTable("CiRegistrationToken");
            Property(t => t.RepositoryGroupId).HasColumnName("RepositoryGroup_Id");
            Property(t => t.RepositoryId).HasColumnName("Repository_Id");
            Property(t => t.TokenHash).IsRequired().HasMaxLength(64);
            Property(t => t.CreatedById).HasColumnName("CreatedBy_Id");
        }
    }

    /// <summary>Removes token rows that belong to a deleted user, repository or group.</summary>
    public static class AccessTokenCleanup
    {
        public static void DeleteForUser(BonoboGitServerContext db, Guid userId)
        {
            var d = db.Database;
            d.ExecuteSqlCommand("DELETE FROM AccessTokenResource WHERE AccessToken_Id IN (SELECT Id FROM AccessToken WHERE User_Id = {0})", userId);
            d.ExecuteSqlCommand("DELETE FROM AccessToken WHERE User_Id = {0}", userId);
        }

        public static void DeleteForRepository(BonoboGitServerContext db, Guid repositoryId)
        {
            var d = db.Database;
            d.ExecuteSqlCommand("DELETE FROM AccessTokenResource WHERE Repository_Id = {0}", repositoryId);
            d.ExecuteSqlCommand("DELETE FROM CiRegistrationToken WHERE Repository_Id = {0}", repositoryId);
        }

        public static void DeleteForGroup(BonoboGitServerContext db, Guid groupId)
        {
            var d = db.Database;
            d.ExecuteSqlCommand("DELETE FROM AccessTokenResource WHERE RepositoryGroup_Id = {0}", groupId);
            d.ExecuteSqlCommand("DELETE FROM CiRegistrationToken WHERE RepositoryGroup_Id = {0}", groupId);
        }
    }
}
