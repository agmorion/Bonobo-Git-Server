using System;
using System.Collections.Generic;
using System.Linq;
using Bonobo.Git.Server.Ci;
using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Data.Update;
using Bonobo.Git.Server.Models;
using Bonobo.Git.Server.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.MembershipTests.EFTests
{
    [TestClass]
    public class EFSqliteAccessTokenTest : EFAccessTokenTest
    {
        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqliteTestConnection();
            InitialiseTestObjects();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _connection.Dispose();
        }
    }

    [TestClass]
    public class EFSqlServerAccessTokenTest : EFAccessTokenTest
    {
        [TestInitialize]
        public void Initialize()
        {
            _connection = new SqlServerTestConnection();
            InitialiseTestObjects();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _connection.Dispose();
        }
    }

    /// <summary>
    /// Personal access tokens (AccessTokenService) and runner registration tokens (CiService) in the
    /// database: docs/design/access-tokens.md.
    /// </summary>
    public abstract class EFAccessTokenTest
    {
        protected IDatabaseTestConnection _connection;
        private AccessTokenService _tokens;
        private CiService _ci;
        private EFRepositoryRepository _repos;
        private EFRepositoryGroupRepository _groups;
        private EFMembershipService _users;
        private DateTime _now = CiClock.AsStored(new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc));
        private bool _enabled = true;
        private Guid _user;

        private static readonly string[] Read = { AccessTokenScopes.ReadRepository };
        private static readonly string[] Write = { AccessTokenScopes.WriteRepository };
        private static readonly string[] Create = { AccessTokenScopes.CreateRepository };

        protected void InitialiseTestObjects()
        {
            Func<BonoboGitServerContext> ctx = () => _connection.GetContext();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            _repos = new EFRepositoryRepository { CreateContext = ctx };
            _groups = new EFRepositoryGroupRepository { CreateContext = ctx };
            _users = new EFMembershipService { CreateContext = ctx };
            _tokens = new AccessTokenService
            {
                CreateContext = ctx,
                RepositoryRepository = _repos,
                GroupRepository = _groups,
                Now = () => _now,
                Enabled = () => _enabled,
                MaximumDays = () => 365,
            };
            _ci = new CiService { CreateContext = ctx, Now = () => _now };
            Assert.IsTrue(_users.CreateUser("fred", "pw-fred-1", "Fred", "Smith", "fred@example.com"));
            _user = _users.GetUserModel("fred").Id;
        }

        // ---- helpers ----

        private Guid Repo(string name, Guid? group = null)
        {
            var model = new RepositoryModel { Name = name, GroupId = group };
            Assert.IsTrue(_repos.Create(model));
            return model.Id;
        }

        private Guid Group(string path, Guid? parent = null)
        {
            var model = new RepositoryGroupModel { Name = path, Path = path, ParentId = parent };
            Assert.AreEqual(GroupOperationResult.Success, _groups.Create(model));
            return model.Id;
        }

        private NewAccessToken Make(string[] scopes = null, AccessTokenResourceKind kind = AccessTokenResourceKind.All,
            Guid[] groups = null, Guid[] repositories = null, int days = 30, Guid? user = null)
        {
            return _tokens.Create(user ?? _user, "test token", _now.AddDays(days), scopes ?? Read, kind,
                groups ?? new Guid[0], repositories ?? new Guid[0]);
        }

        // ---- format ----

        [TestMethod]
        public void SecretsHaveThePrefixAndAreNotStored()
        {
            var made = Make();
            StringAssert.StartsWith(made.Secret, "bnpat_");
            Assert.IsTrue(made.Secret.Length >= 6 + 43, made.Secret);
            Assert.IsTrue(made.Secret.Skip(6).All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'), "URL-safe: " + made.Secret);
            Assert.AreNotEqual(made.Secret, Make().Secret);
            var stored = _tokens.Get(made.Token.Id);
            Assert.AreEqual(CiTokens.Hash(made.Secret), stored.TokenHash);
            Assert.IsFalse(stored.TokenHash.Contains(made.Secret.Substring(6, 10)));
        }

        [TestMethod]
        public void PasswordsStartingWithThePrefixAreRefused()
        {
            var rule = new NotAccessTokenAttribute();
            Assert.IsFalse(rule.IsValid("bnpat_something"));
            Assert.IsTrue(rule.IsValid("Bnpat_something"), "only the exact prefix");
            Assert.IsTrue(rule.IsValid("my bnpat_ password"));
            Assert.IsTrue(rule.IsValid(null), "an empty field is Required's business");
            Assert.IsTrue(AccessTokenService.LooksLikeToken("bnpat_x"));
            Assert.IsFalse(AccessTokenService.LooksLikeToken("glrt-x"));
        }

        // ---- scopes ----

        [TestMethod]
        public void ScopesAreParsedInOrderWithWhatTheyIncludeAndUnknownOnesDropped()
        {
            CollectionAssert.AreEqual(new[] { "read_repository" },
                AccessTokenScopes.Parse(new[] { " READ_repository", "api", "" }));
            Assert.AreEqual("read_repository,write_repository", AccessTokenScopes.Join(new[] { "write_repository,read_repository" }));
            // The form posts only the highest scope (it disables the ones that scope includes).
            Assert.AreEqual("read_repository,write_repository", AccessTokenScopes.Join(new[] { "write_repository" }));
            CollectionAssert.AreEqual(new[] { "read_repository", "write_repository", "create_repository" },
                AccessTokenScopes.Parse(new[] { "create_repository", "api" }));
        }

        [TestMethod]
        public void ScopesAllowLevels()
        {
            Assert.IsTrue(AccessTokenScopes.AllowLevel(Read, RepositoryAccessLevel.Pull));
            Assert.IsFalse(AccessTokenScopes.AllowLevel(Read, RepositoryAccessLevel.Push));
            Assert.IsTrue(AccessTokenScopes.AllowLevel(Write, RepositoryAccessLevel.Pull), "write includes read");
            Assert.IsTrue(AccessTokenScopes.AllowLevel(Write, RepositoryAccessLevel.Push));
            Assert.IsTrue(AccessTokenScopes.AllowLevel(Create, RepositoryAccessLevel.Push), "create includes write");
            Assert.IsFalse(AccessTokenScopes.AllowLevel(Create, RepositoryAccessLevel.Administer), "never administer");
            Assert.IsFalse(AccessTokenScopes.AllowCreate(Write));
            Assert.IsTrue(AccessTokenScopes.AllowCreate(Create));
            Assert.IsFalse(AccessTokenScopes.AllowLevel(new string[0], RepositoryAccessLevel.Pull));
        }

        // ---- creating ----

        [TestMethod]
        public void ProblemsAreFoundBeforeCreating()
        {
            var g = new List<Guid>();
            var r = new List<Guid>();
            Assert.IsNull(_tokens.Problem("ci", _now.AddDays(1), Read, AccessTokenResourceKind.All, g, r));
            Assert.IsNotNull(_tokens.Problem(" ", _now.AddDays(1), Read, AccessTokenResourceKind.All, g, r), "name");
            Assert.IsNotNull(_tokens.Problem(new string('x', 101), _now.AddDays(1), Read, AccessTokenResourceKind.All, g, r), "long name");
            Assert.IsNotNull(_tokens.Problem("ci", _now.AddDays(1), new[] { "api" }, AccessTokenResourceKind.All, g, r), "no known scope");
            Assert.IsNotNull(_tokens.Problem("ci", _now, Read, AccessTokenResourceKind.All, g, r), "already expired");
            Assert.IsNull(_tokens.Problem("ci", _now.AddDays(366), Read, AccessTokenResourceKind.All, g, r), "to the end of the last allowed day");
            Assert.IsNotNull(_tokens.Problem("ci", _now.AddDays(367), Read, AccessTokenResourceKind.All, g, r), "beyond the maximum");
            Assert.IsNotNull(_tokens.Problem("ci", _now.AddDays(1), Read, AccessTokenResourceKind.Groups, g, r), "no group");
            Assert.IsNotNull(_tokens.Problem("ci", _now.AddDays(1), Read, AccessTokenResourceKind.Repositories, g, r), "no repository");
            Assert.IsNotNull(_tokens.Problem("ci", _now.AddDays(1), Read, (AccessTokenResourceKind)7, g, r), "unknown kind");
            try
            {
                Make(scopes: new string[0]);
                Assert.Fail("created without scopes");
            }
            catch (ArgumentException)
            {
            }
        }

        [TestMethod]
        public void TokensAreListedNewestFirstWithTheirResources()
        {
            var repo = Repo("app");
            var group = Group("tools");
            Make();
            _now = _now.AddMinutes(1);
            Make(Write, AccessTokenResourceKind.Groups, groups: new[] { group, group });
            _now = _now.AddMinutes(1);
            Make(Read, AccessTokenResourceKind.Repositories, repositories: new[] { repo });
            var list = _tokens.ForUser(_user);
            Assert.AreEqual(3, list.Count);
            CollectionAssert.AreEqual(new[] { AccessTokenResourceKind.Repositories, AccessTokenResourceKind.Groups, AccessTokenResourceKind.All },
                list.Select(t => t.ResourceKind).ToList());
            Assert.AreEqual(repo, list[0].Resources.Single().RepositoryId);
            Assert.AreEqual(group, list[1].Resources.Single().RepositoryGroupId, "duplicates are stored once");
            Assert.AreEqual(0, list[2].Resources.Count);
            Assert.AreEqual("read_repository,write_repository", list[1].Scopes, "stored with what it includes");
            Assert.AreEqual(0, _tokens.ForUser(Guid.NewGuid()).Count);
        }

        // ---- signing in ----

        [TestMethod]
        public void AuthenticateFindsTheTokenAndRecordsItsUse()
        {
            var made = Make();
            var found = _tokens.Authenticate(made.Secret, "10.0.0.5");
            Assert.IsNotNull(found);
            Assert.AreEqual(made.Token.Id, found.Id);
            Assert.AreEqual(_user, found.UserId);
            var stored = _tokens.Get(made.Token.Id);
            Assert.AreEqual(_now, stored.LastUsedAt);
            Assert.AreEqual("10.0.0.5", stored.LastUsedAddress);

            // Within a minute from the same address nothing is written; from another address it is.
            var first = _now;
            _now = _now.AddSeconds(20);
            Assert.IsNotNull(_tokens.Authenticate(made.Secret, "10.0.0.5"));
            Assert.AreEqual(first, _tokens.Get(made.Token.Id).LastUsedAt);
            Assert.IsNotNull(_tokens.Authenticate(made.Secret, "10.0.0.6"));
            Assert.AreEqual(_now, _tokens.Get(made.Token.Id).LastUsedAt);
            Assert.AreEqual("10.0.0.6", _tokens.Get(made.Token.Id).LastUsedAddress);
        }

        [TestMethod]
        public void UnknownExpiredAndSwitchedOffTokensAreRefused()
        {
            var made = Make(days: 2);
            Assert.IsNull(_tokens.Authenticate(made.Secret + "x", "a"));
            Assert.IsNull(_tokens.Authenticate("bnpat_", "a"));
            Assert.IsNull(_tokens.Authenticate(null, "a"));
            Assert.IsNull(_tokens.Authenticate(made.Secret.Substring(6), "a"), "without the prefix it isn't a token");
            _enabled = false;
            Assert.IsNull(_tokens.Authenticate(made.Secret, "a"), "switched off");
            _enabled = true;
            Assert.IsNotNull(_tokens.Authenticate(made.Secret, "a"), "on again: the token still works");
            _now = _now.AddDays(2);
            Assert.IsNull(_tokens.Authenticate(made.Secret, "a"), "expired at the exact time");
        }

        [TestMethod]
        public void LongExpiredTokensAreForgotten()
        {
            var old = Make(Read, AccessTokenResourceKind.Repositories, repositories: new[] { Repo("app") }, days: 1);
            var current = Make(days: 100);
            _now = _now.AddDays(1 + 29);
            Assert.AreEqual(2, _tokens.ForUser(_user).Count, "expired 29 days ago: still listed");
            _now = _now.AddDays(2);
            var list = _tokens.ForUser(_user);
            Assert.AreEqual(current.Token.Id, list.Single().Id);
            Assert.IsNull(_tokens.Get(old.Token.Id));
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(0, db.AccessTokenResources.Count(), "its resources went with it");
            }
        }

        // ---- revoking ----

        [TestMethod]
        public void RevokeOnlyTheOwnersToken()
        {
            var made = Make(Read, AccessTokenResourceKind.Repositories, repositories: new[] { Repo("app") });
            Assert.IsFalse(_tokens.Revoke(made.Token.Id, Guid.NewGuid()), "someone else's");
            Assert.IsNotNull(_tokens.Authenticate(made.Secret, "a"));
            Assert.IsTrue(_tokens.Revoke(made.Token.Id, _user));
            Assert.IsNull(_tokens.Authenticate(made.Secret, "a"));
            Assert.IsFalse(_tokens.Revoke(made.Token.Id, null), "already gone");
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(0, db.AccessTokenResources.Count());
            }
        }

        [TestMethod]
        public void RevokeAllAndUserDeletionRemoveTheUsersTokens()
        {
            var group = Group("tools");
            Make(kind: AccessTokenResourceKind.Groups, groups: new[] { group });
            Make();
            Assert.IsTrue(_users.CreateUser("ann", "pw-ann-1", "Ann", "Lee", "ann@example.com"));
            var ann = _users.GetUserModel("ann").Id;
            var annsToken = Make(user: ann, kind: AccessTokenResourceKind.Groups, groups: new[] { group });

            Assert.AreEqual(2, _tokens.RevokeAll(_user));
            Assert.AreEqual(0, _tokens.ForUser(_user).Count);
            Assert.AreEqual(1, _tokens.ForUser(ann).Count, "other users keep theirs");

            _users.DeleteUser(ann);
            Assert.IsNull(_tokens.Authenticate(annsToken.Secret, "a"));
            using (var db = _connection.GetContext())
            {
                Assert.AreEqual(0, db.AccessTokens.Count());
                Assert.AreEqual(0, db.AccessTokenResources.Count());
            }
        }

        // ---- what a token reaches ----

        [TestMethod]
        public void AllReachesEverything()
        {
            var token = Make(Write).Token;
            var repo = Repo("app", Group("tools"));
            Assert.IsTrue(_tokens.Reaches(token, repo));
            Assert.IsTrue(_tokens.Allows(token, repo, RepositoryAccessLevel.Push));
            Assert.IsFalse(_tokens.Allows(token, repo, RepositoryAccessLevel.Administer));
            Assert.IsFalse(_tokens.Allows(Make(Read).Token, repo, RepositoryAccessLevel.Push), "read only");
        }

        [TestMethod]
        public void GroupsReachTheirSubgroupsButNotTheirNeighbours()
        {
            var tools = Group("tools");
            var build = Group("build", tools);
            var deep = Group("deep", build);
            var other = Group("other");
            var inTools = Repo("a", tools);
            var inDeep = Repo("b", deep);
            var inOther = Repo("c", other);
            var top = Repo("d");

            var token = Make(Read, AccessTokenResourceKind.Groups, groups: new[] { build }).Token;
            Assert.IsTrue(_tokens.Reaches(token, inDeep), "below the chosen group");
            Assert.IsFalse(_tokens.Reaches(token, inTools), "above it");
            Assert.IsFalse(_tokens.Reaches(token, inOther));
            Assert.IsFalse(_tokens.Reaches(token, top));

            var later = Repo("e", build);
            Assert.IsTrue(_tokens.Reaches(token, later), "repositories added later");

            Assert.AreEqual(GroupOperationResult.Success, _groups.Move(deep, other));
            Assert.IsFalse(_tokens.Reaches(token, inDeep), "moved out of the chosen group");
            Assert.AreEqual(GroupOperationResult.Success, _groups.Move(build, other));
            Assert.IsTrue(_tokens.Reaches(token, later), "the chosen group itself moved: kept by identity");
        }

        [TestMethod]
        public void RepositoriesReachOnlyThemselvesWhereverTheyAre()
        {
            var tools = Group("tools");
            var app = Repo("app", tools);
            var lib = Repo("lib", tools);
            var token = Make(Write, AccessTokenResourceKind.Repositories, repositories: new[] { app }).Token;
            Assert.IsTrue(_tokens.Allows(token, app, RepositoryAccessLevel.Push));
            Assert.IsFalse(_tokens.Reaches(token, lib));
        }

        [TestMethod]
        public void CreatingNeedsTheScopeAndAGroupWithinReach()
        {
            var tools = Group("tools");
            var build = Group("build", tools);
            var other = Group("other");

            var all = Make(Create).Token;
            Assert.IsTrue(_tokens.AllowsCreate(all, null), "top level with all");
            Assert.IsTrue(_tokens.AllowsCreate(all, other));

            var inTools = Make(Create, AccessTokenResourceKind.Groups, groups: new[] { tools }).Token;
            Assert.IsTrue(_tokens.AllowsCreate(inTools, tools));
            Assert.IsTrue(_tokens.AllowsCreate(inTools, build), "subgroups");
            Assert.IsFalse(_tokens.AllowsCreate(inTools, other));
            Assert.IsFalse(_tokens.AllowsCreate(inTools, null), "not at the top level");

            var repoToken = Make(Create, AccessTokenResourceKind.Repositories, repositories: new[] { Repo("app", tools) }).Token;
            Assert.IsFalse(_tokens.AllowsCreate(repoToken, tools), "repository tokens create nothing");

            Assert.IsFalse(_tokens.AllowsCreate(Make(Write).Token, null), "without create_repository");
        }

        [TestMethod]
        public void DeletedGroupsAndRepositoriesDropOut()
        {
            var tools = Group("tools");
            var app = Repo("app");
            var groupToken = Make(Read, AccessTokenResourceKind.Groups, groups: new[] { tools });
            var repoToken = Make(Read, AccessTokenResourceKind.Repositories, repositories: new[] { app });
            Assert.AreEqual(GroupOperationResult.Success, _groups.Delete(tools));
            _repos.Delete(app);
            Assert.AreEqual(0, _tokens.Get(groupToken.Token.Id).Resources.Count);
            Assert.AreEqual(0, _tokens.Get(repoToken.Token.Id).Resources.Count);
            var again = Repo("app");
            Assert.IsFalse(_tokens.Reaches(_tokens.Get(repoToken.Token.Id), again), "a new repository with the old name isn't reached");
        }

        // ---- runner registration tokens ----

        [TestMethod]
        public void RegistrationTokensAreOnePerLevel()
        {
            var group = Group("tools");
            var repo = Repo("app");
            Assert.IsNull(_ci.RegistrationToken(CiRunnerScope.Instance, null, null));
            var instance = _ci.ResetRegistrationToken(CiRunnerScope.Instance, null, null, _user);
            StringAssert.StartsWith(instance.Secret, "bnrr_");
            var groupToken = _ci.ResetRegistrationToken(CiRunnerScope.Group, group, null, _user);
            var repoToken = _ci.ResetRegistrationToken(CiRunnerScope.Repository, null, repo, _user);
            Assert.AreEqual(instance.Token.Id, _ci.RegistrationToken(CiRunnerScope.Instance, null, null).Id);
            Assert.AreEqual(groupToken.Token.Id, _ci.RegistrationToken(CiRunnerScope.Group, group, null).Id);
            Assert.AreEqual(repoToken.Token.Id, _ci.RegistrationToken(CiRunnerScope.Repository, null, repo).Id);
            Assert.IsNull(_ci.RegistrationToken(CiRunnerScope.Group, Guid.NewGuid(), null));

            var reset = _ci.ResetRegistrationToken(CiRunnerScope.Group, group, null, _user);
            Assert.IsNull(_ci.FindRegistrationToken(groupToken.Secret), "the old one stops working");
            Assert.AreEqual(reset.Token.Id, _ci.FindRegistrationToken(reset.Secret).Id);
            Assert.AreEqual(instance.Token.Id, _ci.FindRegistrationToken(instance.Secret).Id, "other levels keep theirs");

            Assert.IsTrue(_ci.RemoveRegistrationToken(CiRunnerScope.Repository, null, repo));
            Assert.IsFalse(_ci.RemoveRegistrationToken(CiRunnerScope.Repository, null, repo));
            Assert.IsNull(_ci.FindRegistrationToken(repoToken.Secret));
            Assert.IsNull(_ci.FindRegistrationToken(null));
        }

        [TestMethod]
        public void RunnersRegisterAtTheTokensLevel()
        {
            var group = Group("tools");
            var token = _ci.ResetRegistrationToken(CiRunnerScope.Group, group, null, _user);
            var created = _ci.RegisterRunner(_ci.FindRegistrationToken(token.Secret), new CiRegistrationRequest
            {
                Description = "xp-runner",
                Tags = new[] { "Windows-XP, vc6" },
                Paused = true,
                MaximumTimeout = 600,
                Info = new CiRunnerInfo { Version = "12.5.0-xp", Platform = "windows", Architecture = "386", Executor = "shell", IpAddress = "10.0.0.9" },
            });
            StringAssert.StartsWith(created.Token, "glrt-");
            var runner = _ci.FindRunner(created.Token);
            Assert.AreEqual(CiRunnerScope.Group, runner.Scope);
            Assert.AreEqual(group, runner.RepositoryGroupId);
            Assert.AreEqual("xp-runner", runner.Description);
            Assert.AreEqual("windows-xp,vc6", runner.Tags);
            Assert.IsFalse(runner.RunUntagged, "tags and nothing said: only tagged jobs");
            Assert.IsTrue(runner.Paused);
            Assert.AreEqual(600, runner.MaximumTimeout);
            Assert.AreEqual(_user, runner.CreatedById, "made by whoever made the registration token");
            Assert.AreEqual("12.5.0-xp", runner.Version);
            Assert.AreEqual("10.0.0.9", runner.IpAddress);
            Assert.AreEqual(_now, runner.ContactedAt);

            var untagged = _ci.RegisterRunner(_ci.FindRegistrationToken(token.Secret), new CiRegistrationRequest());
            var plain = _ci.Runner(untagged.Runner.Id);
            Assert.IsTrue(plain.RunUntagged, "no tags: takes untagged jobs");
            Assert.IsFalse(plain.Paused);
            Assert.IsNull(plain.MaximumTimeout);
        }

        [TestMethod]
        public void RegistrationTokensGoWithTheirGroupOrRepository()
        {
            var group = Group("tools");
            var repo = Repo("app");
            var g = _ci.ResetRegistrationToken(CiRunnerScope.Group, group, null, _user);
            var r = _ci.ResetRegistrationToken(CiRunnerScope.Repository, null, repo, _user);
            Assert.AreEqual(GroupOperationResult.Success, _groups.Delete(group));
            _repos.Delete(repo);
            Assert.IsNull(_ci.FindRegistrationToken(g.Secret));
            Assert.IsNull(_ci.FindRegistrationToken(r.Secret));
        }

        [TestMethod]
        public void TheUpdateScriptRunsOnlyOnce()
        {
            Make();
            new AutomaticUpdater().RunWithContext(_connection.GetContext());
            Assert.AreEqual(1, _tokens.ForUser(_user).Count, "running the updater again keeps the tokens");
        }
    }
}
