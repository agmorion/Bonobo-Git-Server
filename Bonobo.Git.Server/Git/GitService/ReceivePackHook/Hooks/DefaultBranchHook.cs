using System;
using System.Linq;
using Bonobo.Git.Server.Data;
using Serilog;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook.Hooks
{
    /// <summary>
    /// After a successful push into a repository whose default branch (HEAD) doesn't exist, as in a
    /// new repository that never got a "master", makes a pushed branch the default (DefaultBranch.AfterPush).
    /// Never fails the push.
    /// </summary>
    public class DefaultBranchHook : IHookReceivePack
    {
        private readonly IHookReceivePack _next;
        private readonly IRepositoryRepository _repositories;
        private readonly IRepositoryPathResolver _paths;

        public DefaultBranchHook(IHookReceivePack next, IRepositoryRepository repositories, IRepositoryPathResolver paths)
        {
            _next = next;
            _repositories = repositories;
            _paths = paths;
        }

        public void PrePackReceive(ParsedReceivePack receivePack)
        {
            _next.PrePackReceive(receivePack);
        }

        public void PostPackReceive(ParsedReceivePack receivePack, GitExecutionResult result)
        {
            _next.PostPackReceive(receivePack, result);
            if (result.HasError) return;
            try
            {
                var repository = _repositories.GetRepository(receivePack.RepositoryName);
                if (repository == null) return;
                DefaultBranch.AfterPush(_paths.GetDirectory(repository), receivePack.PktLines.Select(l => l.RefName));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Setting the default branch of {Repository} after a push failed", receivePack.RepositoryName);
            }
        }
    }
}
