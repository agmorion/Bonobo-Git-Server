using System;
using System.Collections.Generic;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook
{
    /// <summary>
    /// A push: which references it updates, by whom.  Saved as JSON for recovery, so keep the
    /// constructor's parameter names matching the properties.
    /// </summary>
    public class ParsedReceivePack
    {
        public ParsedReceivePack(string packId, string repositoryName, IEnumerable<ReceivePackPktLine> pktLines, string pushedByUser, DateTime timestamp)
        {
            this.PackId = packId;
            this.PktLines = pktLines;
            this.PushedByUser = pushedByUser;
            this.Timestamp = timestamp;
            this.RepositoryName = repositoryName;
        }

        public string PackId { get; private set; }

        public IEnumerable<ReceivePackPktLine> PktLines { get; private set; }

        public string PushedByUser { get; private set; }

        public DateTime Timestamp { get; private set; }

        public string RepositoryName { get; private set; }
    }
}
