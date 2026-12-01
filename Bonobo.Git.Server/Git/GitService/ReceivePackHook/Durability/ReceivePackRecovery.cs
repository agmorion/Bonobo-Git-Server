using Bonobo.Git.Server.Data;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using Newtonsoft.Json;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook.Durability
{
    /// <summary>
    /// Provides at least once execution guarantee to PostPackReceive hook method
    /// </summary>
    public class ReceivePackRecovery : IHookReceivePack
    {
        private readonly TimeSpan failedPackWaitTimeBeforeExecution;
        private readonly IHookReceivePack next;
        private readonly IRecoveryFilePathBuilder recoveryFilePathBuilder;
        private readonly GitServiceResultParser resultFileParser;

        public ReceivePackRecovery(
            IHookReceivePack next, 
            NamedArguments.FailedPackWaitTimeBeforeExecution failedPackWaitTimeBeforeExecution,
            IRecoveryFilePathBuilder recoveryFilePathBuilder,
            GitServiceResultParser resultFileParser)
        {
            this.next = next;
            this.failedPackWaitTimeBeforeExecution = failedPackWaitTimeBeforeExecution.Value;
            this.recoveryFilePathBuilder = recoveryFilePathBuilder;
            this.resultFileParser = resultFileParser;
        }

        public void PrePackReceive(ParsedReceivePack receivePack)
        {
            File.WriteAllText(recoveryFilePathBuilder.GetPathToPackFile(receivePack), JsonConvert.SerializeObject(receivePack));
            next.PrePackReceive(receivePack);
        }

        public void PostPackReceive(ParsedReceivePack receivePack, GitExecutionResult result)
        {
            ProcessOnePack(receivePack, result);
            RecoverAll();
        }

        private void ProcessOnePack(ParsedReceivePack receivePack, GitExecutionResult result)
        {
            next.PostPackReceive(receivePack, result);
            
            var packFilePath = recoveryFilePathBuilder.GetPathToPackFile(receivePack);
            if (File.Exists(packFilePath))
            {
                File.Delete(packFilePath);
            }
        }

        /// <summary>
        /// Runs the "after" hooks of pushes that have waited long enough.  Each is tried once: its file is
        /// removed first, so a hook that fails, or even ends the process, can't make every later push
        /// (or every start of the application) fail the same way.
        /// </summary>
        public void RecoverAll()
        {
            var waitingReceivePacks = new List<KeyValuePair<string, ParsedReceivePack>>();

            foreach (var packDir in recoveryFilePathBuilder.GetPathToPackDirectory())
            {
                foreach (var packFilePath in Directory.GetFiles(packDir, "*.pack"))
                {
                    try
                    {
                        waitingReceivePacks.Add(new KeyValuePair<string, ParsedReceivePack>(packFilePath,
                            JsonConvert.DeserializeObject<ParsedReceivePack>(File.ReadAllText(packFilePath))));
                    }
                    catch (Exception e) when (e is IOException || e is JsonException)
                    {
                        Log.Warning(e, "Receive-pack recovery: can't read {PackFile}; renamed to *.unreadable", packFilePath);
                        try
                        {
                            File.Move(packFilePath, packFilePath + ".unreadable");
                        }
                        catch (IOException)
                        {
                            // in use: tried again next time
                        }
                    }
                }
            }

            foreach (var waiting in waitingReceivePacks.OrderBy(p => p.Value.Timestamp))
            {
                var pack = waiting.Value;
                if ((DateTime.Now - pack.Timestamp) < failedPackWaitTimeBeforeExecution)
                {
                    continue;
                }
                try
                {
                    if (!File.Exists(waiting.Key))
                    {
                        continue;   // done meanwhile, by the push itself or another request
                    }
                    File.Delete(waiting.Key);

                    // The result file is there while git runs, and stays if the request failed.  If it is
                    // gone, git finished but the "after" hooks didn't run; they check the repository
                    // themselves (the audit only counts references that point where the push said).
                    var failedPackResultFilePath = recoveryFilePathBuilder.GetPathToResultFile(pack.PackId, pack.RepositoryName, "receive-pack");
                    var failedPackResult = new GitExecutionResult(false);
                    if (File.Exists(failedPackResultFilePath))
                    {
                        using (var resultFileStream = File.OpenRead(failedPackResultFilePath))
                        {
                            failedPackResult = resultFileParser.ParseResult(resultFileStream);
                        }
                        File.Delete(failedPackResultFilePath);
                    }
                    Log.Information("Receive-pack recovery: running the hooks of the push {PackId} to {RepositoryName}", pack.PackId, pack.RepositoryName);
                    next.PostPackReceive(pack, failedPackResult);
                }
                catch (Exception e)
                {
                    Log.Error(e, "Receive-pack recovery: the push {PackId} to {RepositoryName} failed again; not retried", pack.PackId, pack.RepositoryName);
                }
            }
        }
    }
}