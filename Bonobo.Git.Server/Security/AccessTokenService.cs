using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Bonobo.Git.Server.App_GlobalResources;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Configuration;
using Bonobo.Git.Server.Data;
using Serilog;
using Unity;

namespace Bonobo.Git.Server.Security
{
    /// <summary>The scopes a personal access token can have (docs/design/access-tokens.md, "Scopes").</summary>
    public static class AccessTokenScopes
    {
        /// <summary>Clone, fetch and pull.</summary>
        public const string ReadRepository = "read_repository";
        /// <summary>Push; includes read_repository.</summary>
        public const string WriteRepository = "write_repository";
        /// <summary>Push-to-create; includes write_repository.</summary>
        public const string CreateRepository = "create_repository";

        /// <summary>Every scope, in the order pages show them.</summary>
        public static readonly string[] All = { ReadRepository, WriteRepository, CreateRepository };

        /// <summary>The scopes each scope includes directly (write includes read; create includes write).</summary>
        public static readonly IReadOnlyDictionary<string, string> Includes = new Dictionary<string, string>
        {
            { WriteRepository, ReadRepository },
            { CreateRepository, WriteRepository },
        };

        /// <summary>
        /// The known scopes in a stored or posted list, with the scopes they include, in the order of
        /// <see cref="All"/>.  (The form disables an included scope's checkbox, so a browser posts only
        /// the highest one.)
        /// </summary>
        public static List<string> Parse(IEnumerable<string> scopes)
        {
            var given = new HashSet<string>((scopes ?? Enumerable.Empty<string>())
                .SelectMany(s => (s ?? "").Split(','))
                .Select(s => s.Trim().ToLowerInvariant()));
            foreach (var scope in All.Reverse())
            {
                string included;
                if (given.Contains(scope) && Includes.TryGetValue(scope, out included))
                {
                    given.Add(included);
                }
            }
            return All.Where(given.Contains).ToList();
        }

        public static List<string> Parse(string scopes)
        {
            return Parse(new[] { scopes });
        }

        public static string Join(IEnumerable<string> scopes)
        {
            return string.Join(",", Parse(scopes));
        }

        /// <summary>Whether the scopes allow pulling (Pull) or pushing (Push).  Administering is never allowed with a token.</summary>
        public static bool AllowLevel(IEnumerable<string> scopes, RepositoryAccessLevel level)
        {
            var set = Parse(scopes);
            switch (level)
            {
                case RepositoryAccessLevel.Pull:
                    return set.Count > 0;
                case RepositoryAccessLevel.Push:
                    return set.Contains(WriteRepository) || set.Contains(CreateRepository);
                default:
                    return false;
            }
        }

        public static bool AllowCreate(IEnumerable<string> scopes)
        {
            return Parse(scopes).Contains(CreateRepository);
        }
    }

    /// <summary>The settings for personal access tokens (config.xml, Settings page).</summary>
    public static class AccessTokenSettings
    {
        public const int DefaultLifetimeDays = 90;
        public const int DefaultMaximumDays = 365;
        /// <summary>How long expired tokens stay listed (so their owner sees what stopped working).</summary>
        public static readonly TimeSpan KeepExpired = TimeSpan.FromDays(30);

        public static bool Enabled
        {
            get { return UserConfiguration.Current == null || !UserConfiguration.Current.AccessTokensDisabled; }
        }

        public static int MaximumDays
        {
            get
            {
                var days = UserConfiguration.Current == null ? 0 : UserConfiguration.Current.AccessTokenMaximumDays;
                return days > 0 ? days : DefaultMaximumDays;
            }
        }
    }

    /// <summary>A token just created, with its secret (shown once; only its hash is kept).</summary>
    public sealed class NewAccessToken
    {
        public AccessToken Token { get; internal set; }
        public string Secret { get; internal set; }
    }

    /// <summary>
    /// Personal access tokens: creating, finding (as a git password), checking what a token may reach,
    /// and revoking.  A request made with a token is allowed only if the owner's own rights, the token's
    /// scopes and the token's resources all allow it; this class checks the last two, the callers
    /// check the first with <see cref="IRepositoryPermissionService"/>.
    /// </summary>
    public class AccessTokenService
    {
        /// <summary>Every personal access token starts with this, and no password may.</summary>
        public const string Prefix = "bnpat_";
        public const int MaxNameLength = 100;

        /// <summary>When each token's "last used" was last written, so busy tokens don't write on every request.</summary>
        private static readonly ConcurrentDictionary<long, DateTime> LastRecorded = new ConcurrentDictionary<long, DateTime>();
        private static readonly TimeSpan RecordEvery = TimeSpan.FromMinutes(1);

        [Dependency]
        public Func<BonoboGitServerContext> CreateContext { get; set; }

        [Dependency]
        public IRepositoryRepository RepositoryRepository { get; set; }

        /// <summary>Null in Active Directory mode, which has no groups.</summary>
        [OptionalDependency]
        public IRepositoryGroupRepository GroupRepository { get; set; }

        /// <summary>The current time as the tables store it (tests replace it).</summary>
        public Func<DateTime> Now { get; set; } = () => CiClock.UtcNow;

        /// <summary>Whether tokens work at all (the Settings page switch; tests replace it).</summary>
        public Func<bool> Enabled { get; set; } = () => AccessTokenSettings.Enabled;

        /// <summary>The longest lifetime of a new token in days (tests replace it).</summary>
        public Func<int> MaximumDays { get; set; } = () => AccessTokenSettings.MaximumDays;

        /// <summary>Whether a password is meant as a personal access token.</summary>
        public static bool LooksLikeToken(string password)
        {
            return password != null && password.StartsWith(Prefix, StringComparison.Ordinal);
        }

        public static string NewSecret()
        {
            var data = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(data);
            }
            // base64url without padding: safe in a URL's user-info part and in credential stores.
            return Prefix + Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        // ---- creating ---------------------------------------------------------------------

        /// <summary>Why a token with these settings can't be created, or null if it can.</summary>
        public string Problem(string name, DateTime expiresAt, IEnumerable<string> scopes, AccessTokenResourceKind kind,
            ICollection<Guid> groupIds, ICollection<Guid> repositoryIds)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength)
            {
                return string.Format(Resources.Tokens_Error_Name, MaxNameLength);
            }
            if (AccessTokenScopes.Parse(scopes).Count == 0)
            {
                return Resources.Tokens_Error_Scopes;
            }
            var now = Now();
            if (expiresAt <= now || expiresAt > now.AddDays(MaximumDays()).AddDays(1))
            {
                return string.Format(Resources.Tokens_Error_Expiry, MaximumDays());
            }
            if (kind == AccessTokenResourceKind.Groups && (groupIds == null || groupIds.Count == 0))
            {
                return Resources.Tokens_Error_Groups;
            }
            if (kind == AccessTokenResourceKind.Repositories && (repositoryIds == null || repositoryIds.Count == 0))
            {
                return Resources.Tokens_Error_Repositories;
            }
            if (!Enum.IsDefined(typeof(AccessTokenResourceKind), kind))
            {
                return Resources.Tokens_Error_Repositories;
            }
            return null;
        }

        /// <summary>
        /// Creates a token.  The caller has checked that the owner may reach the chosen groups and
        /// repositories (only for showing them: the owner's rights are checked again on every use).
        /// </summary>
        public NewAccessToken Create(Guid userId, string name, DateTime expiresAt, IEnumerable<string> scopes,
            AccessTokenResourceKind kind, ICollection<Guid> groupIds, ICollection<Guid> repositoryIds)
        {
            var problem = Problem(name, expiresAt, scopes, kind, groupIds, repositoryIds);
            if (problem != null) throw new ArgumentException(problem);

            var secret = NewSecret();
            var token = new AccessToken
            {
                UserId = userId,
                Name = name.Trim(),
                TokenHash = CiTokens.Hash(secret),
                Scopes = AccessTokenScopes.Join(scopes),
                ResourceKind = kind,
                Created = Now(),
                ExpiresAt = CiClock.AsStored(expiresAt),
            };
            if (kind == AccessTokenResourceKind.Groups)
            {
                foreach (var id in groupIds.Distinct()) token.Resources.Add(new AccessTokenResource { RepositoryGroupId = id });
            }
            else if (kind == AccessTokenResourceKind.Repositories)
            {
                foreach (var id in repositoryIds.Distinct()) token.Resources.Add(new AccessTokenResource { RepositoryId = id });
            }
            using (var db = CreateContext())
            {
                db.AccessTokens.Add(token);
                db.SaveChanges();
            }
            Log.Information("Tokens: user {UserId} created access token {TokenId} '{Name}' ({Scopes}, {Kind}, expires {ExpiresAt:yyyy-MM-dd})",
                userId, token.Id, token.Name, token.Scopes, kind, token.ExpiresAt);
            return new NewAccessToken { Token = token, Secret = secret };
        }

        // ---- reading ----------------------------------------------------------------------

        /// <summary>A user's tokens, newest first.  Tokens that expired more than 30 days ago are deleted first.</summary>
        public List<AccessToken> ForUser(Guid userId)
        {
            var forgetBefore = Now() - AccessTokenSettings.KeepExpired;
            using (var db = CreateContext())
            {
                var old = db.AccessTokens.Where(t => t.UserId == userId && t.ExpiresAt < forgetBefore).Select(t => t.Id).ToList();
                if (old.Count > 0)
                {
                    // SQLite doesn't enforce the cascade: remove the resources first.
                    db.AccessTokenResources.RemoveRange(db.AccessTokenResources.Where(r => old.Contains(r.AccessTokenId)));
                    db.AccessTokens.RemoveRange(db.AccessTokens.Where(t => old.Contains(t.Id)));
                    db.SaveChanges();
                }
                return db.AccessTokens.Include("Resources").Where(t => t.UserId == userId)
                    .OrderByDescending(t => t.Created).ThenByDescending(t => t.Id).ToList();
            }
        }

        public AccessToken Get(long id)
        {
            using (var db = CreateContext())
            {
                return db.AccessTokens.Include("Resources").FirstOrDefault(t => t.Id == id);
            }
        }

        public bool IsExpired(AccessToken token)
        {
            return token.ExpiresAt <= Now();
        }

        /// <summary>
        /// The token a git password stands for, or null if it is unknown, expired, or tokens are switched
        /// off.  Records when and from where it was used.
        /// </summary>
        public AccessToken Authenticate(string secret, string address)
        {
            if (!LooksLikeToken(secret)) return null;
            if (!Enabled())
            {
                Log.Warning("Tokens: an access token was used from {Address}, but tokens are switched off", address);
                return null;
            }
            var hash = CiTokens.Hash(secret);
            AccessToken token;
            using (var db = CreateContext())
            {
                token = db.AccessTokens.Include("Resources").FirstOrDefault(t => t.TokenHash == hash);
            }
            if (token == null)
            {
                Log.Warning("Tokens: unknown access token used from {Address}", address);
                return null;
            }
            if (IsExpired(token))
            {
                Log.Warning("Tokens: expired access token {TokenId} '{Name}' used from {Address}", token.Id, token.Name, address);
                return null;
            }
            RecordUse(token, address);
            return token;
        }

        private void RecordUse(AccessToken token, string address)
        {
            var now = Now();
            DateTime last;
            if (LastRecorded.TryGetValue(token.Id, out last) && now - last < RecordEvery && token.LastUsedAddress == address)
            {
                return;
            }
            LastRecorded[token.Id] = now;
            try
            {
                using (var db = CreateContext())
                {
                    var stored = db.AccessTokens.FirstOrDefault(t => t.Id == token.Id);
                    if (stored == null) return;
                    stored.LastUsedAt = now;
                    stored.LastUsedAddress = address != null && address.Length > 45 ? address.Substring(0, 45) : address;
                    db.SaveChanges();
                }
            }
            catch (Exception ex)
            {
                // Never fail a git request because the time couldn't be written.
                Log.Warning(ex, "Tokens: couldn't record the use of access token {TokenId}", token.Id);
            }
        }

        // ---- revoking ---------------------------------------------------------------------

        /// <summary>Deletes a token.  With an owner, only if it belongs to that user.</summary>
        public bool Revoke(long id, Guid? ownerId)
        {
            using (var db = CreateContext())
            {
                var token = db.AccessTokens.FirstOrDefault(t => t.Id == id);
                if (token == null || (ownerId.HasValue && token.UserId != ownerId.Value)) return false;
                db.AccessTokenResources.RemoveRange(db.AccessTokenResources.Where(r => r.AccessTokenId == id));
                db.AccessTokens.Remove(token);
                db.SaveChanges();
                Log.Information("Tokens: access token {TokenId} '{Name}' of user {UserId} revoked", id, token.Name, token.UserId);
                return true;
            }
        }

        /// <summary>Deletes all of a user's tokens; returns how many there were.</summary>
        public int RevokeAll(Guid userId)
        {
            using (var db = CreateContext())
            {
                var count = db.AccessTokens.Count(t => t.UserId == userId);
                AccessTokenCleanup.DeleteForUser(db, userId);
                Log.Information("Tokens: all {Count} access tokens of user {UserId} revoked", count, userId);
                return count;
            }
        }

        // ---- what a token reaches -----------------------------------------------------------

        private HashSet<Guid> ChosenGroups(AccessToken token)
        {
            return new HashSet<Guid>(token.Resources.Where(r => r.RepositoryGroupId.HasValue).Select(r => r.RepositoryGroupId.Value));
        }

        /// <summary>Whether a group, or one of the groups above it, is among the token's chosen groups.</summary>
        private bool InChosenGroups(AccessToken token, Guid? groupId)
        {
            if (!groupId.HasValue || GroupRepository == null) return false;
            var chosen = ChosenGroups(token);
            return GroupRepository.GetAncestry(groupId.Value).Any(g => chosen.Contains(g.Id));
        }

        /// <summary>Whether the repository is within the token's resources (its scopes aside).</summary>
        public bool Reaches(AccessToken token, Guid repositoryId)
        {
            switch (token.ResourceKind)
            {
                case AccessTokenResourceKind.All:
                    return true;
                case AccessTokenResourceKind.Repositories:
                    return token.Resources.Any(r => r.RepositoryId == repositoryId);
                case AccessTokenResourceKind.Groups:
                    var repository = RepositoryRepository.FindRepository(repositoryId);
                    return repository != null && InChosenGroups(token, repository.GroupId);
                default:
                    return false;
            }
        }

        /// <summary>Whether the token's scopes and resources allow this access to the repository.</summary>
        public bool Allows(AccessToken token, Guid repositoryId, RepositoryAccessLevel level)
        {
            return AccessTokenScopes.AllowLevel(AccessTokenScopes.Parse(token.Scopes), level) && Reaches(token, repositoryId);
        }

        /// <summary>
        /// Whether the token may create a repository (push-to-create) under this group, or at the top
        /// level when the group is null.  Groups created on the way are below that group.
        /// </summary>
        public bool AllowsCreate(AccessToken token, Guid? parentGroupId)
        {
            if (!AccessTokenScopes.AllowCreate(AccessTokenScopes.Parse(token.Scopes))) return false;
            switch (token.ResourceKind)
            {
                case AccessTokenResourceKind.All:
                    return true;
                case AccessTokenResourceKind.Groups:
                    return InChosenGroups(token, parentGroupId);
                default:
                    return false;
            }
        }
    }
}
