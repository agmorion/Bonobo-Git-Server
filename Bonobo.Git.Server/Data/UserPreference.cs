using System;
using System.Collections.Concurrent;
using System.Data.Entity.ModelConfiguration;
using System.Linq;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Data
{
    /// <summary>The colour theme a user chose on their profile page.</summary>
    public enum Theme
    {
        /// <summary>Follow the operating system's light or dark setting (the default).</summary>
        Auto,
        Light,
        Dark,
    }

    /// <summary>
    /// A user's Appearance settings (profile page): theme, text sizes, line wrapping in the file view
    /// and tab width.  Sizes are pixels; each setting offers a few steps (<see cref="CodeSizes"/> etc.),
    /// and a value that isn't one of them is read as the default.
    /// </summary>
    public class AppearanceSettings
    {
        public static readonly int[] CodeSizes = { 12, 14, 16, 18, 20, 24 };
        public static readonly int[] PageSizes = { 14, 15, 16, 17, 18, 20 };
        public static readonly int[] TabSizes = { 2, 4, 8 };
        public const int DefaultCodeSize = 16;
        public const int DefaultPageSize = 16;
        public const int DefaultTabSize = 4;

        public Theme Theme { get; set; }
        /// <summary>File contents, diffs, blame, CI logs and the CI file editor.</summary>
        public int CodeSize { get; set; } = DefaultCodeSize;
        /// <summary>Everything else: the whole interface scales with it.</summary>
        public int PageSize { get; set; } = DefaultPageSize;
        /// <summary>Wrap long lines in the file view instead of scrolling sideways.</summary>
        public bool WrapLines { get; set; }
        public int TabSize { get; set; } = DefaultTabSize;

        public static AppearanceSettings Default => new AppearanceSettings();

        /// <summary>The same settings with every value one of the offered steps.</summary>
        public AppearanceSettings Checked()
        {
            return new AppearanceSettings
            {
                Theme = Enum.IsDefined(typeof(Theme), Theme) ? Theme : Theme.Auto,
                CodeSize = CodeSizes.Contains(CodeSize) ? CodeSize : DefaultCodeSize,
                PageSize = PageSizes.Contains(PageSize) ? PageSize : DefaultPageSize,
                WrapLines = WrapLines,
                TabSize = TabSizes.Contains(TabSize) ? TabSize : DefaultTabSize,
            };
        }
    }

    /// <summary>
    /// Per-user preferences.  A table of its own, keyed by user id, so it works with both the
    /// internal user store and Active Directory (whose users aren't in the User table).
    /// Every column but the id may be empty, which means the default.
    /// </summary>
    public class UserPreference
    {
        public Guid UserId { get; set; }
        /// <summary>"light" or "dark"; null for the default (Auto).</summary>
        public string Theme { get; set; }
        public int? CodeSize { get; set; }
        public int? PageSize { get; set; }
        public bool? WrapLines { get; set; }
        public int? TabSize { get; set; }
    }

    public class UserPreferenceMap : EntityTypeConfiguration<UserPreference>
    {
        public UserPreferenceMap()
        {
            HasKey(t => t.UserId);
            ToTable("UserPreference");
            Property(t => t.UserId).HasColumnName("User_Id");
            Property(t => t.Theme).HasColumnName("Theme").HasMaxLength(10);
            Property(t => t.CodeSize).HasColumnName("CodeSize");
            Property(t => t.PageSize).HasColumnName("PageSize");
            Property(t => t.WrapLines).HasColumnName("WrapLines");
            Property(t => t.TabSize).HasColumnName("TabSize");
        }
    }

    public interface IUserPreferenceRepository
    {
        AppearanceSettings GetAppearance(Guid userId);
        void SetAppearance(Guid userId, AppearanceSettings settings);
    }

    /// <summary>
    /// Stores preferences in the database.  Every page needs them, so they are cached in memory
    /// (one application process writes and reads them).
    /// </summary>
    public class EFUserPreferenceRepository : IUserPreferenceRepository
    {
        private static readonly ConcurrentDictionary<Guid, AppearanceSettings> Cache = new ConcurrentDictionary<Guid, AppearanceSettings>();

        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        /// <summary>The user's settings; the defaults for anonymous visitors.  The result is a copy.</summary>
        public AppearanceSettings GetAppearance(Guid userId)
        {
            if (userId == Guid.Empty)
            {
                return AppearanceSettings.Default;
            }
            return Cache.GetOrAdd(userId, id =>
            {
                try
                {
                    using (var db = CreateContext())
                    {
                        return FromRow(db.UserPreferences.FirstOrDefault(p => p.UserId == id));
                    }
                }
                catch (Exception ex)
                {
                    // A missing preference must never stop a page from showing.
                    Log.Error(ex, "Couldn't read the appearance settings of user {UserId}", id);
                    return AppearanceSettings.Default;
                }
            }).Checked();
        }

        public void SetAppearance(Guid userId, AppearanceSettings settings)
        {
            var value = settings.Checked();
            using (var db = CreateContext())
            {
                var preference = db.UserPreferences.FirstOrDefault(p => p.UserId == userId);
                if (preference == null)
                {
                    preference = new UserPreference { UserId = userId };
                    db.UserPreferences.Add(preference);
                }
                // Defaults are stored as no value, so a later change of a default reaches everyone who kept it.
                preference.Theme = value.Theme == Theme.Auto ? null : value.Theme.ToString().ToLowerInvariant();
                preference.CodeSize = value.CodeSize == AppearanceSettings.DefaultCodeSize ? (int?)null : value.CodeSize;
                preference.PageSize = value.PageSize == AppearanceSettings.DefaultPageSize ? (int?)null : value.PageSize;
                preference.WrapLines = value.WrapLines ? true : (bool?)null;
                preference.TabSize = value.TabSize == AppearanceSettings.DefaultTabSize ? (int?)null : value.TabSize;
                db.SaveChanges();
            }
            Cache[userId] = value;
        }

        /// <summary>Forgets cached values (tests use a fresh database each time).</summary>
        public static void ClearCache()
        {
            Cache.Clear();
        }

        private static AppearanceSettings FromRow(UserPreference row)
        {
            if (row == null)
            {
                return AppearanceSettings.Default;
            }
            return new AppearanceSettings
            {
                Theme = row.Theme == "light" ? Theme.Light : row.Theme == "dark" ? Theme.Dark : Theme.Auto,
                CodeSize = row.CodeSize ?? AppearanceSettings.DefaultCodeSize,
                PageSize = row.PageSize ?? AppearanceSettings.DefaultPageSize,
                WrapLines = row.WrapLines ?? false,
                TabSize = row.TabSize ?? AppearanceSettings.DefaultTabSize,
            }.Checked();
        }
    }
}
