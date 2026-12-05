using System;
using System.Collections.Generic;
using System.Linq;
using Bonobo.Git.Server.Data;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>A registration token just made, with its secret (shown once; only its hash is kept).</summary>
    public sealed class CiNewRegistrationToken
    {
        public CiRegistrationToken Token { get; internal set; }
        public string Secret { get; internal set; }
    }

    /// <summary>What a runner sends when it registers itself (POST api/v4/runners).</summary>
    public sealed class CiRegistrationRequest
    {
        public string Description;
        public IEnumerable<string> Tags;
        /// <summary>Null when the runner didn't say: then true if there are no tags.</summary>
        public bool? RunUntagged;
        public bool Paused;
        /// <summary>Seconds; null or 0 for no limit of its own.</summary>
        public int? MaximumTimeout;
        public CiRunnerInfo Info;
    }

    // Runner registration tokens (docs/design/access-tokens.md, "Runner registration tokens"): at most
    // one per instance, group or repository.  A runner that presents one with POST api/v4/runners is
    // created at that level, as if it had been created on the level's Runners page.
    public partial class CiService
    {
        private static IQueryable<CiRegistrationToken> AtLevel(BonoboGitServerContext db, CiRunnerScope scope, Guid? groupId, Guid? repositoryId)
        {
            switch (scope)
            {
                case CiRunnerScope.Repository:
                    return db.CiRegistrationTokens.Where(t => t.Scope == CiRunnerScope.Repository && t.RepositoryId == repositoryId);
                case CiRunnerScope.Group:
                    return db.CiRegistrationTokens.Where(t => t.Scope == CiRunnerScope.Group && t.RepositoryGroupId == groupId);
                default:
                    return db.CiRegistrationTokens.Where(t => t.Scope == CiRunnerScope.Instance);
            }
        }

        /// <summary>The level's registration token (without its secret), or null if it has none.</summary>
        public CiRegistrationToken RegistrationToken(CiRunnerScope scope, Guid? groupId, Guid? repositoryId)
        {
            using (var db = CreateContext())
            {
                return AtLevel(db, scope, groupId, repositoryId).FirstOrDefault();
            }
        }

        /// <summary>Makes a new registration token for the level, replacing the old one.</summary>
        public CiNewRegistrationToken ResetRegistrationToken(CiRunnerScope scope, Guid? groupId, Guid? repositoryId, Guid? createdBy)
        {
            if (scope == CiRunnerScope.Group && !groupId.HasValue) throw new ArgumentException("A group registration token needs a group");
            if (scope == CiRunnerScope.Repository && !repositoryId.HasValue) throw new ArgumentException("A repository registration token needs a repository");
            var secret = CiTokens.NewRegistrationToken();
            var token = new CiRegistrationToken
            {
                Scope = scope,
                RepositoryGroupId = scope == CiRunnerScope.Group ? groupId : null,
                RepositoryId = scope == CiRunnerScope.Repository ? repositoryId : null,
                TokenHash = CiTokens.Hash(secret),
                Created = Now(),
                CreatedById = createdBy,
            };
            using (var db = CreateContext())
            {
                db.CiRegistrationTokens.RemoveRange(AtLevel(db, scope, groupId, repositoryId).ToList());
                db.CiRegistrationTokens.Add(token);
                db.SaveChanges();
            }
            Log.Information("CI: registration token {TokenId} made for {Scope} {Group}{Repository} by {User}", token.Id, scope, groupId, repositoryId, createdBy);
            return new CiNewRegistrationToken { Token = token, Secret = secret };
        }

        /// <summary>Removes the level's registration token; runners registered with it stay.</summary>
        public bool RemoveRegistrationToken(CiRunnerScope scope, Guid? groupId, Guid? repositoryId)
        {
            using (var db = CreateContext())
            {
                var tokens = AtLevel(db, scope, groupId, repositoryId).ToList();
                if (tokens.Count == 0) return false;
                db.CiRegistrationTokens.RemoveRange(tokens);
                db.SaveChanges();
                return true;
            }
        }

        public CiRegistrationToken FindRegistrationToken(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return null;
            var hash = CiTokens.Hash(secret);
            using (var db = CreateContext())
            {
                return db.CiRegistrationTokens.FirstOrDefault(t => t.TokenHash == hash);
            }
        }

        /// <summary>Creates a runner at the registration token's level.</summary>
        public CiNewRunner RegisterRunner(CiRegistrationToken registration, CiRegistrationRequest request)
        {
            var tags = (request.Tags ?? Enumerable.Empty<string>()).ToList();
            var runUntagged = request.RunUntagged ?? JoinTags(tags).Length == 0;
            var timeout = request.MaximumTimeout.HasValue && request.MaximumTimeout.Value > 0 ? request.MaximumTimeout : null;
            var created = CreateRunner(registration.Scope, registration.RepositoryGroupId, registration.RepositoryId,
                request.Description, tags, runUntagged, timeout, registration.CreatedById);
            if (request.Paused)
            {
                SetPaused(created.Runner.Id, true);
                created.Runner.Paused = true;
            }
            RecordContact(created.Runner.Id, request.Info);
            Log.Information("CI: runner {RunnerId} '{Description}' registered itself with registration token {TokenId} ({Scope})",
                created.Runner.Id, created.Runner.Description, registration.Id, registration.Scope);
            return created;
        }
    }
}
