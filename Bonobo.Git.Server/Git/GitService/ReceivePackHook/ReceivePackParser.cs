using Bonobo.Git.Server.Security;
using Serilog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;

namespace Bonobo.Git.Server.Git.GitService.ReceivePackHook
{
    /// <summary>
    /// Reads which references a push updates and runs the receive-pack hooks before and after git.
    /// </summary>
    /// <remarks>
    /// The push arrives as a stream that can't be rewound, so only the commands at its start are read
    /// (and kept, to pass on to git with the rest).  Which commits the push added is worked out
    /// afterwards, from the repository (see <see cref="PushedCommits"/>), not from the pack data.
    /// </remarks>
    public class ReceivePackParser : IGitService
    {
        // "<old id> <new id> <reference>", ids of SHA-1 or SHA-256 repositories
        private static readonly Regex Command = new Regex("^(?<old>[0-9a-f]{40}|[0-9a-f]{64}) (?<new>[0-9a-f]{40}|[0-9a-f]{64}) (?<ref>\\S+)$");

        private readonly IGitService gitService;
        private readonly IHookReceivePack receivePackHandler;
        private readonly GitServiceResultParser resultParser;

        public ReceivePackParser(IGitService gitService, IHookReceivePack receivePackHandler, GitServiceResultParser resultParser)
        {
            this.gitService = gitService;
            this.receivePackHandler = receivePackHandler;
            this.resultParser = resultParser;
        }

        public void ExecuteServiceByName(string correlationId, string repositoryName, string serviceName, ExecutionOptions options, Stream inStream, Stream outStream)
        {
            if (serviceName != "receive-pack")
            {
                gitService.ExecuteServiceByName(correlationId, repositoryName, serviceName, options, inStream, outStream);
                return;
            }

            var updates = new List<ReceivePackPktLine>();
            var request = ReadCommands(inStream, updates);

            ParsedReceivePack receivedPack = null;
            if (updates.Count > 0)
            {
                var user = HttpContext.Current == null ? null : HttpContext.Current.User.Username();
                receivedPack = new ParsedReceivePack(correlationId, repositoryName, updates, user, DateTime.Now);
                RunHook("before", repositoryName, () => receivePackHandler.PrePackReceive(receivedPack));
            }

            GitExecutionResult execResult;
            using (var capturedOutputStream = new MemoryStream())
            {
                gitService.ExecuteServiceByName(correlationId, repositoryName, serviceName, options, request, new ReplicatingStream(outStream, capturedOutputStream));

                capturedOutputStream.Seek(0, SeekOrigin.Begin);
                execResult = resultParser.ParseResult(capturedOutputStream);
            }

            if (receivedPack != null)
            {
                RunHook("after", repositoryName, () => receivePackHandler.PostPackReceive(receivedPack, execResult));
            }
        }

        /// <summary>A hook that fails (e.g. the audit notes) is logged; it doesn't fail the push.</summary>
        private static void RunHook(string when, string repositoryName, Action hook)
        {
            try
            {
                hook();
            }
            catch (Exception e)
            {
                Log.Error(e, "Receive-pack hook {When} the push to {RepositoryName} failed", when, repositoryName);
            }
        }

        /// <summary>
        /// Reads the commands (pkt-lines up to the first flush) at the start of a receive-pack request
        /// and adds the reference updates among them to <paramref name="updates"/>.  Other lines
        /// (capabilities, shallow lines, a push certificate's text) are skipped.
        /// </summary>
        /// <returns>A stream with the whole request again: the bytes read, then the rest.</returns>
        public static Stream ReadCommands(Stream input, IList<ReceivePackPktLine> updates)
        {
            string capabilities;
            return ReadCommands(input, updates, out capabilities);
        }

        /// <summary>
        /// As <see cref="ReadCommands(Stream, IList{ReceivePackPktLine})"/>, and gives the capabilities
        /// the client asked for (the text after the NUL in the first line, e.g. "report-status
        /// side-band-64k agent=git/2.45.2"), or "" if there were none.
        /// </summary>
        public static Stream ReadCommands(Stream input, IList<ReceivePackPktLine> updates, out string capabilities)
        {
            capabilities = null;
            var read = new MemoryStream();
            var lengthBytes = new byte[4];
            while (ReadFully(input, lengthBytes, read))
            {
                int length;
                if (!int.TryParse(Encoding.ASCII.GetString(lengthBytes), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out length) || length < 4)
                {
                    break;   // the flush (0000) after the commands, or not a pkt-line: git will judge it
                }
                var payload = new byte[length - 4];
                if (!ReadFully(input, payload, read))
                {
                    break;
                }
                var line = Encoding.UTF8.GetString(payload);
                var end = line.IndexOf('\0');   // the first line carries the capabilities after a NUL
                if (end >= 0 && capabilities == null)
                {
                    capabilities = line.Substring(end + 1).TrimEnd('\n');
                }
                line = (end >= 0 ? line.Substring(0, end) : line).TrimEnd('\n');
                var match = Command.Match(line);
                if (match.Success)
                {
                    updates.Add(new ReceivePackPktLine(match.Groups["old"].Value, match.Groups["new"].Value, match.Groups["ref"].Value));
                }
            }
            capabilities = capabilities ?? "";
            read.Position = 0;
            return new ConcatenatedStream(read, input);
        }

        /// <summary>Fills the buffer unless the input ends first; everything read is also copied to <paramref name="copy"/>.</summary>
        private static bool ReadFully(Stream input, byte[] buffer, Stream copy)
        {
            var total = 0;
            while (total < buffer.Length)
            {
                var count = input.Read(buffer, total, buffer.Length - total);
                if (count == 0)
                {
                    break;
                }
                copy.Write(buffer, total, count);
                total += count;
            }
            return total == buffer.Length;
        }

        /// <summary>A read-only stream that reads one stream to its end and then the other.</summary>
        private sealed class ConcatenatedStream : Stream
        {
            private readonly Stream first;
            private readonly Stream second;
            private bool firstDone;

            public ConcatenatedStream(Stream first, Stream second)
            {
                this.first = first;
                this.second = second;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (!firstDone)
                {
                    var n = first.Read(buffer, offset, count);
                    if (n > 0 || count == 0)
                    {
                        return n;
                    }
                    firstDone = true;
                }
                return second.Read(buffer, offset, count);
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
