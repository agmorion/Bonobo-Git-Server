using System;
using System.Collections.Concurrent;
using System.Data.Entity.ModelConfiguration;
using System.Linq;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Data
{
    /// <summary>
    /// A user's picture (7.4.0, docs/design/avatars.md): a PNG of at most 192x192 pixels, made by
    /// <see cref="Helpers.LogoImage"/> from the uploaded file.  A table of its own, keyed by user id,
    /// so it works with Active Directory users too and loading users never loads pictures.
    /// </summary>
    public class UserAvatar
    {
        public Guid UserId { get; set; }
        public byte[] Image { get; set; }
        /// <summary>When the picture was set (UTC ticks); part of its URL, so browsers can cache it for good.</summary>
        public long Version { get; set; }
    }

    public class UserAvatarMap : EntityTypeConfiguration<UserAvatar>
    {
        public UserAvatarMap()
        {
            HasKey(t => t.UserId);
            ToTable("UserAvatar");
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.Image).HasColumnName("Image").IsRequired();
            Property(t => t.Version).HasColumnName("Version");
        }
    }

    public interface IUserAvatarRepository
    {
        /// <summary>The picture's version, or null when the user has none.</summary>
        long? Version(Guid userId);
        /// <summary>The picture (PNG), or null.</summary>
        byte[] Image(Guid userId);
        void Set(Guid userId, byte[] png);
        void Remove(Guid userId);
    }

    /// <summary>
    /// Stores pictures in the database.  Every page asks who has a picture (the top bar, lists,
    /// commits), so the versions are kept in memory; the pictures themselves are read only when a
    /// browser asks for one (and then cached by the browser).
    /// </summary>
    public class EFUserAvatarRepository : IUserAvatarRepository
    {
        private static readonly object LoadLock = new object();
        private static ConcurrentDictionary<Guid, long> _versions;

        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        public long? Version(Guid userId)
        {
            if (userId == Guid.Empty)
            {
                return null;
            }
            long version;
            return Versions().TryGetValue(userId, out version) ? version : (long?)null;
        }

        public byte[] Image(Guid userId)
        {
            using (var db = CreateContext())
            {
                return db.UserAvatars.Where(a => a.UserId == userId).Select(a => a.Image).FirstOrDefault();
            }
        }

        public void Set(Guid userId, byte[] png)
        {
            if (png == null || png.Length == 0)
            {
                throw new ArgumentException("No picture", nameof(png));
            }
            var version = DateTime.UtcNow.Ticks;
            using (var db = CreateContext())
            {
                var row = db.UserAvatars.FirstOrDefault(a => a.UserId == userId);
                if (row == null)
                {
                    row = new UserAvatar { UserId = userId };
                    db.UserAvatars.Add(row);
                }
                // A new version even when set twice within one tick, so browsers never keep the old one.
                row.Version = Math.Max(version, row.Version + 1);
                row.Image = png;
                db.SaveChanges();
                Versions()[userId] = row.Version;
            }
        }

        public void Remove(Guid userId)
        {
            using (var db = CreateContext())
            {
                UserAvatarCleanup.DeleteForUser(db, userId);
            }
            long ignored;
            Versions().TryRemove(userId, out ignored);
        }

        /// <summary>Forgets one user's cached version (the user was deleted).</summary>
        public static void Forget(Guid userId)
        {
            long ignored;
            _versions?.TryRemove(userId, out ignored);
        }

        /// <summary>Forgets the cached versions (tests use a fresh database each time).</summary>
        public static void ClearCache()
        {
            lock (LoadLock)
            {
                _versions = null;
            }
        }

        private ConcurrentDictionary<Guid, long> Versions()
        {
            var versions = _versions;
            if (versions != null)
            {
                return versions;
            }
            lock (LoadLock)
            {
                if (_versions == null)
                {
                    try
                    {
                        using (var db = CreateContext())
                        {
                            _versions = new ConcurrentDictionary<Guid, long>(
                                db.UserAvatars.Select(a => new { a.UserId, a.Version }).ToList()
                                    .Select(a => new System.Collections.Generic.KeyValuePair<Guid, long>(a.UserId, a.Version)));
                        }
                    }
                    catch (Exception ex)
                    {
                        // A missing picture must never stop a page from showing; try again next time.
                        Log.Error(ex, "Couldn't read which users have pictures");
                        return new ConcurrentDictionary<Guid, long>();
                    }
                }
                return _versions;
            }
        }
    }

    /// <summary>Removes a user's picture with plain SQL (deleting a user; SQLite doesn't enforce foreign keys).</summary>
    public static class UserAvatarCleanup
    {
        public static void DeleteForUser(BonoboGitServerContext db, Guid userId)
        {
            db.Database.ExecuteSqlCommand("DELETE FROM UserAvatar WHERE User_Id = {0}", userId);
        }
    }
}
