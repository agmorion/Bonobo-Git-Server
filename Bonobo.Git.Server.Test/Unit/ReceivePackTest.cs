using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bonobo.Git.Server.Git.GitService.ReceivePackHook;
using LibGit2Sharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>
    /// Push auditing: reading the commands at the start of a push, and finding the commits it added.
    /// </summary>
    [TestClass]
    public class ReceivePackTest
    {
        private const string Zero = "0000000000000000000000000000000000000000";
        private const string A = "1111111111111111111111111111111111111111";
        private const string B = "2222222222222222222222222222222222222222";

        // ---- reading the commands ----

        private static byte[] PktLine(string text)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            return Encoding.ASCII.GetBytes((payload.Length + 4).ToString("x4")).Concat(payload).ToArray();
        }

        private static byte[] Request(params object[] parts)
        {
            return parts.SelectMany(p => p as byte[] ?? Encoding.ASCII.GetBytes((string)p)).ToArray();
        }

        /// <summary>Gives at most one byte per read, as a network stream may.</summary>
        private sealed class TrickleStream : MemoryStream
        {
            public TrickleStream(byte[] data) : base(data) { }
            public override int Read(byte[] buffer, int offset, int count) { return base.Read(buffer, offset, Math.Min(count, 1)); }
        }

        private static List<ReceivePackPktLine> Read(byte[] request, bool trickle = false)
        {
            var updates = new List<ReceivePackPktLine>();
            var stream = ReceivePackParser.ReadCommands(trickle ? new TrickleStream(request) : new MemoryStream(request), updates);
            var passedOn = new MemoryStream();
            stream.CopyTo(passedOn);
            CollectionAssert.AreEqual(request, passedOn.ToArray(), "git must get the request unchanged");
            return updates;
        }

        private static readonly byte[] Pack = { (byte)'P', (byte)'A', (byte)'C', (byte)'K', 0, 0, 0, 2, 0, 0, 0, 1, 0x78, 0x9c, 0xff, 0x00, 0x30, 0x30, 0x30, 0x30 };

        [TestMethod]
        public void CommandsAreReadAndTheRequestPassedOnUnchanged()
        {
            foreach (var trickle in new[] { false, true })
            {
                var updates = Read(Request(
                    PktLine(Zero + " " + A + " refs/heads/master\0 report-status side-band-64k agent=git/2.56\n"),
                    PktLine(A + " " + B + " refs/heads/feature/x\n"),
                    PktLine(B + " " + Zero + " refs/tags/old"),
                    "0000", Pack), trickle);

                Assert.AreEqual(3, updates.Count);
                Assert.AreEqual(Zero, updates[0].FromCommit);
                Assert.AreEqual(A, updates[0].ToCommit);
                Assert.AreEqual("refs/heads/master", updates[0].RefName);
                Assert.AreEqual("refs/heads/feature/x", updates[1].RefName);
                Assert.AreEqual(Zero, updates[2].ToCommit);
            }
        }

        [TestMethod]
        public void OtherLinesAreSkipped()
        {
            var updates = Read(Request(
                PktLine("shallow " + A + "\n"),
                PktLine("push-cert\0 report-status\n"),
                PktLine("certificate version 0.1\n"),
                PktLine(A + " " + B + " refs/heads/master\n"),
                PktLine("push-cert-end\n"),
                "0000", Pack));

            Assert.AreEqual(1, updates.Count);
            Assert.AreEqual("refs/heads/master", updates[0].RefName);
        }

        [TestMethod]
        public void Sha256IdsAreRead()
        {
            var old = new string('a', 64);
            var updates = Read(Request(PktLine(old + " " + new string('b', 64) + " refs/heads/main\0 object-format=sha256\n"), "0000"));
            Assert.AreEqual(old, updates.Single().FromCommit);
        }

        private static string Capabilities(byte[] request)
        {
            string capabilities;
            var stream = ReceivePackParser.ReadCommands(new MemoryStream(request), new List<ReceivePackPktLine>(), out capabilities);
            var passedOn = new MemoryStream();
            stream.CopyTo(passedOn);
            CollectionAssert.AreEqual(request, passedOn.ToArray(), "git must get the request unchanged");
            return capabilities;
        }

        [TestMethod]
        public void CapabilitiesAreReadFromTheFirstLine()
        {
            Assert.AreEqual("report-status side-band-64k agent=git/2.45.2", Capabilities(Request(
                PktLine(Zero + " " + A + " refs/heads/master\0report-status side-band-64k agent=git/2.45.2\n"),
                PktLine(A + " " + B + " refs/heads/other\0not-these\n"),
                "0000", Pack)));
            // A signed push has them on its push-cert line.
            Assert.AreEqual(" report-status side-band", Capabilities(Request(
                PktLine("push-cert\0 report-status side-band\n"), PktLine(A + " " + B + " refs/heads/master\n"), "0000")));
            Assert.AreEqual("", Capabilities(Request(PktLine(A + " " + B + " refs/heads/master\n"), "0000")));
            Assert.AreEqual("", Capabilities(Request("0000")));
        }

        // ---- messages for the person pushing ----

        [TestMethod]
        public void MessagesGoOnSidebandChannelTwoOneLineAPacket()
        {
            var packets = Git.GitService.SidebandMessage.For("report-status side-band-64k", "Moved to x\nUpdate: y");
            var expected = Request(PktLine("\u0002Moved to x\n"), PktLine("\u0002Update: y\n"));
            CollectionAssert.AreEqual(expected, packets);
            CollectionAssert.AreEqual(expected, Git.GitService.SidebandMessage.For("side-band report-status", "Moved to x\r\nUpdate: y"));
            // The length counts bytes, not characters.
            CollectionAssert.AreEqual(PktLine("\u0002\u4ed3\u5e93\n"), Git.GitService.SidebandMessage.For("side-band-64k", "\u4ed3\u5e93"));
        }

        [TestMethod]
        public void NoMessageWithoutSideband()
        {
            Assert.IsNull(Git.GitService.SidebandMessage.For("report-status", "Moved"));
            Assert.IsNull(Git.GitService.SidebandMessage.For("report-status side-band-64kx", "Moved"));
            Assert.IsNull(Git.GitService.SidebandMessage.For("", "Moved"));
            Assert.IsNull(Git.GitService.SidebandMessage.For(null, "Moved"));
            // A line that doesn't fit into one packet of plain side-band (1000 bytes) isn't sent.
            Assert.IsNull(Git.GitService.SidebandMessage.For("side-band", new string('x', 995)));
            Assert.IsNotNull(Git.GitService.SidebandMessage.For("side-band", new string('x', 994)));
        }

        [TestMethod]
        public void SomethingElseIsPassedOnForGitToJudge()
        {
            Assert.AreEqual(0, Read(new byte[0]).Count);
            Assert.AreEqual(0, Read(Pack).Count);
            Assert.AreEqual(0, Read(Request("00")).Count);
            Assert.AreEqual(0, Read(Request("0040", A)).Count);   // cut off
            Assert.AreEqual(0, Read(Request("0002", PktLine(A + " " + B + " refs/heads/master"))).Count);
        }

        // ---- the commits a push added ----

        private string _folder;
        private Repository _repository;
        private int _time;

        [TestInitialize]
        public void CreateRepository()
        {
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-push-" + Guid.NewGuid().ToString("N"));
            Repository.Init(_folder, isBare: true);
            _repository = new Repository(_folder);
        }

        [TestCleanup]
        public void DeleteRepository()
        {
            _repository.Dispose();
            foreach (var file in new DirectoryInfo(_folder).GetFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }
            Directory.Delete(_folder, true);
        }

        private Commit NewCommit(string message, params Commit[] parents)
        {
            var blob = _repository.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(message)));
            var tree = new TreeDefinition();
            tree.Add("file.txt", blob, Mode.NonExecutableFile);
            var signature = new Signature("Tester", "tester@example.com", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(++_time));
            return _repository.ObjectDatabase.CreateCommit(signature, signature, message, _repository.ObjectDatabase.CreateTree(tree), parents, false);
        }

        private void SetRef(string name, GitObject target)
        {
            _repository.Refs.Add(name, target.Id, allowOverwrite: true);
        }

        private static ReceivePackPktLine Update(GitObject from, GitObject to, string name)
        {
            return new ReceivePackPktLine(from == null ? Zero : from.Sha, to == null ? Zero : to.Sha, name);
        }

        private List<string> Find(params ReceivePackPktLine[] updates)
        {
            return PushedCommits.Find(_repository, updates).Select(c => c.MessageShort).ToList();
        }

        [TestMethod]
        public void FirstPushAddsEveryCommitOldestFirst()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            SetRef("refs/heads/master", two);
            _repository.Refs.UpdateTarget("HEAD", "refs/heads/master");

            CollectionAssert.AreEqual(new[] { "one", "two" }, Find(Update(null, two, "refs/heads/master")));
        }

        [TestMethod]
        public void UpdateAddsOnlyTheNewCommits()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            var three = NewCommit("three", two);
            SetRef("refs/heads/master", three);

            CollectionAssert.AreEqual(new[] { "two", "three" }, Find(Update(one, three, "refs/heads/master")));
        }

        [TestMethod]
        public void CommitsOnOtherBranchesAreNotNew()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            var three = NewCommit("three", two);
            SetRef("refs/heads/master", two);
            SetRef("refs/heads/topic", three);

            CollectionAssert.AreEqual(new[] { "three" }, Find(Update(null, three, "refs/heads/topic")));
            CollectionAssert.AreEqual(new string[0], Find(Update(null, two, "refs/heads/copy")), "a new branch at an existing commit");
        }

        [TestMethod]
        public void BranchesPushedTogetherShareTheirCommits()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            var three = NewCommit("three", two);
            SetRef("refs/heads/master", two);
            SetRef("refs/heads/topic", three);

            CollectionAssert.AreEqual(new[] { "one", "two", "three" },
                Find(Update(null, two, "refs/heads/master"), Update(null, three, "refs/heads/topic")));
        }

        [TestMethod]
        public void ForcedPushAddsTheReplacements()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            var replacement = NewCommit("replacement", one);
            SetRef("refs/heads/master", replacement);

            CollectionAssert.AreEqual(new[] { "replacement" }, Find(Update(two, replacement, "refs/heads/master")));
        }

        [TestMethod]
        public void RejectedOrDeletedReferencesAddNothing()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            SetRef("refs/heads/master", one);   // git refused to move it to two

            CollectionAssert.AreEqual(new string[0], Find(Update(one, two, "refs/heads/master")));
            CollectionAssert.AreEqual(new string[0], Find(Update(one, null, "refs/heads/gone")));
            CollectionAssert.AreEqual(new string[0], Find(Update(null, two, "refs/heads/never-created")));
        }

        [TestMethod]
        public void NotesOfEarlierPushesDoNotGetInTheWay()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            SetRef("refs/heads/master", two);
            var signature = new Signature("admin", "admin", DateTimeOffset.Now);
            _repository.Notes.Add(one.Id, "admin", signature, signature, "pusher");
            _repository.Notes.Add(two.Id, "admin", signature, signature, "pusher");
            SetRef("refs/heads/copy", two);

            CollectionAssert.AreEqual(new string[0], Find(Update(null, two, "refs/heads/copy")));
            var three = NewCommit("three", two);
            SetRef("refs/heads/master", three);
            CollectionAssert.AreEqual(new[] { "three" }, Find(Update(two, three, "refs/heads/master")));
        }

        [TestMethod]
        public void AnnotatedTagsAreFollowed()
        {
            var one = NewCommit("one");
            var two = NewCommit("two", one);
            SetRef("refs/heads/master", one);
            var signature = new Signature("Tester", "tester@example.com", DateTimeOffset.Now);
            var tag = _repository.ObjectDatabase.CreateTagAnnotation("v2", two, signature, "Version 2");
            SetRef("refs/tags/v2", tag);
            var oldTag = _repository.ObjectDatabase.CreateTagAnnotation("v1", one, signature, "Version 1");
            SetRef("refs/tags/v1", oldTag);

            CollectionAssert.AreEqual(new[] { "two" }, Find(Update(null, tag, "refs/tags/v2")));
        }
    }
}
