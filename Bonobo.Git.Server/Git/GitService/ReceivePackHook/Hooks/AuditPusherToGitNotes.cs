using System;
using LibGit2Sharp;
using Bonobo.Git.Server.Security;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook.Hooks
{
    /// <summary>
    /// Records who pushed each new commit as a git note (refs/notes/pusher) in repositories that have
    /// "Audit Pushes" switched on.  See them with: git fetch origin refs/notes/*:refs/notes/* and
    /// git log --notes=pusher.
    /// </summary>
    public class AuditPusherToGitNotes : IHookReceivePack
    {
        public const string EMPTY_USER = "anonymous";
        public const string NotesNamespace = "pusher";

        private readonly IGitRepositoryLocator repoLocator;
        private readonly IHookReceivePack next;
        private readonly Bonobo.Git.Server.Data.IRepositoryRepository repoConfig;
        private readonly IMembershipService userRepo;

        public AuditPusherToGitNotes(IHookReceivePack next, IGitRepositoryLocator repoLocator, Bonobo.Git.Server.Data.IRepositoryRepository repoConfig, IMembershipService userRepo)
        {
            this.next = next;
            this.repoLocator = repoLocator;
            this.repoConfig = repoConfig;
            this.userRepo = userRepo;
        }

        public void PostPackReceive(ParsedReceivePack receivePack, GitExecutionResult result)
        {
            next.PostPackReceive(receivePack, result);

            // Settings > Allow push auditing, read on every push so that a change needs no restart.
            if (result.HasError || !Bonobo.Git.Server.Configuration.UserConfiguration.Current.AuditsPushes)
            {
                return;
            }

            var repo = repoConfig.GetRepository(receivePack.RepositoryName);
            if (repo == null || !repo.AuditPushUser)
            {
                return;
            }

            var user = receivePack.PushedByUser;
            var email = "";
            if (string.IsNullOrEmpty(user))
            {
                user = EMPTY_USER;
            }
            else
            {
                var userData = userRepo.GetUserModel(user);
                if (userData != null && userData.Email != null)
                {
                    email = userData.Email;
                }
            }

            using (var gitRepo = new Repository(repoLocator.GetRepositoryDirectoryPath(receivePack.RepositoryName).FullName))
            {
                // The note's own author; LibGit2Sharp refuses an empty email, and accounts may have none.
                var signature = new Signature(user, email == "" ? user : email, DateTimeOffset.Now);
                foreach (var commit in PushedCommits.Find(gitRepo, receivePack.PktLines))
                {
                    gitRepo.Notes.Add(commit.Id, user, signature, signature, NotesNamespace);
                }
            }
        }

        public void PrePackReceive(ParsedReceivePack receivePack)
        {
            next.PrePackReceive(receivePack);
        }
    }
}
