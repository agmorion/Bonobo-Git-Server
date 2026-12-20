using System;
using System.IO;
using System.Linq;
using System.Text;
using Bonobo.Git.Server.Ci;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>The job log size limit, reading only a log's end, and the raw log written in parts.</summary>
    [TestClass]
    public class CiLogLimitTest
    {
        private const string Esc = "\u001b";
        private string _folder;
        private string _previousDataPath;

        [TestInitialize]
        public void Initialize()
        {
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-ci-limit-" + Guid.NewGuid().ToString("N"));
            _previousDataPath = CiSettings.DataPath;
            CiSettings.DataPath = _folder;
        }

        [TestCleanup]
        public void Cleanup()
        {
            CiSettings.DataPath = _previousDataPath;
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

        private static string FileText(long jobId) => Encoding.UTF8.GetString(File.ReadAllBytes(CiFiles.LogPath(jobId)));

        /// <summary>Sends a part the way RunnerApiController.PatchTrace does: only what fits is handed over.</summary>
        private static long Send(long jobId, long offset, string part, long sent, long maximum)
        {
            var data = Bytes(part);
            var room = Math.Max(0, maximum - CiFiles.LogLength(jobId));
            var kept = data.Take((int)Math.Min(room, data.Length)).ToArray();
            return CiFiles.AppendRunnerLog(jobId, offset, kept, data.Length, sent, maximum);
        }

        [TestMethod]
        public void ALogUnderTheLimitIsKeptWhole()
        {
            Assert.AreEqual(6, Send(1, 0, "hello\n", 0, 100));
            Assert.AreEqual(12, Send(1, 6, "world\n", 6, 100));
            Assert.AreEqual("hello\nworld\n", FileText(1));
        }

        [TestMethod]
        public void ALogIsCutOffAtTheLimitWithANoteAndTheRunnerGoesOn()
        {
            const long maximum = 10;
            Assert.AreEqual(6, Send(2, 0, "12345\n", 0, maximum));
            // The runner sent 504 bytes; 4 fit.  Its count goes on to 510 all the same.
            Assert.AreEqual(510, Send(2, 6, "abcd" + new string('y', 500), 6, maximum));
            var note = CiFiles.CutOffNote(maximum);
            Assert.AreEqual("12345\nabcd" + note, FileText(2));
            // Later parts at the runner's count are accepted and discarded.
            Assert.AreEqual(540, Send(2, 510, new string('x', 30), 510, maximum));
            Assert.AreEqual("12345\nabcd" + note, FileText(2));
            Assert.AreEqual(540, CiFiles.ExpectedOffset(2, 540));
        }

        [TestMethod]
        public void APartAtTheWrongOffsetIsRefused()
        {
            Assert.AreEqual(6, Send(3, 0, "12345\n", 0, 100));
            Assert.AreEqual(-1, Send(3, 3, "again\n", 6, 100));
            Assert.AreEqual(-1, Send(3, 9, "ahead\n", 6, 100));
            Assert.AreEqual(6, CiFiles.ExpectedOffset(3, 6));
            Assert.AreEqual("12345\n", FileText(3));
        }

        [TestMethod]
        public void AfterTheCutTheRunnerGoesOnFromItsOwnCountEvenWhenTheNoteIsLonger()
        {
            const long maximum = 10;
            // 11 bytes for 10 of room: 1 discarded, and the note makes the file longer than the runner's count.
            Assert.AreEqual(11, Send(4, 0, "0123456789A", 0, maximum));
            var fileLength = CiFiles.LogLength(4);
            Assert.IsTrue(fileLength > 11);
            // The runner must never be sent past what it has written: its next part goes on from 11.
            Assert.AreEqual(11, CiFiles.ExpectedOffset(4, 11));
            Assert.AreEqual(15, Send(4, 11, "more", 11, maximum));
            Assert.AreEqual(-1, Send(4, fileLength, "more", 15, maximum), "the file's end means nothing once the log is cut off");
            Assert.AreEqual(15, CiFiles.ExpectedOffset(4, 15));
            Assert.AreEqual(fileLength, CiFiles.LogLength(4));
        }

        [TestMethod]
        public void ALogThatFillsTheLimitExactlyGetsTheNoteWithTheFirstOutputPastIt()
        {
            const long maximum = 10;
            Assert.AreEqual(10, Send(9, 0, "0123456789", 0, maximum));
            Assert.AreEqual("0123456789", FileText(9), "nothing discarded yet, so no note");
            Assert.AreEqual(14, Send(9, 10, "more", 10, maximum));
            Assert.AreEqual("0123456789" + CiFiles.CutOffNote(maximum), FileText(9));
            Assert.AreEqual(18, Send(9, 14, "more", 14, maximum));
            Assert.AreEqual("0123456789" + CiFiles.CutOffNote(maximum), FileText(9), "the note once");
        }

        [TestMethod]
        public void ALogLongerThanALoweredLimitGetsTheNote()
        {
            Assert.AreEqual(20, Send(10, 0, "01234567890123456789", 0, 100));
            Assert.AreEqual(24, Send(10, 20, "more", 20, 10));
            Assert.AreEqual("01234567890123456789" + CiFiles.CutOffNote(10), FileText(10));
        }

        [TestMethod]
        public void DeletingTheJobsFilesRemovesTheMarker()
        {
            Send(11, 0, "0123456789AB", 0, 10);
            Assert.IsTrue(File.Exists(CiFiles.CutMarkerPath(11)));
            CiFiles.DeleteJobFiles(new[] { 11L });
            Assert.IsFalse(File.Exists(CiFiles.LogPath(11)));
            Assert.IsFalse(File.Exists(CiFiles.CutMarkerPath(11)));
        }

        [TestMethod]
        public void BonobosOwnMessagesAreNotLimited()
        {
            Assert.AreEqual(5, CiFiles.AppendLog(5, 0, Bytes("abcde")));
            Assert.AreEqual(-1, CiFiles.AppendLog(5, 0, Bytes("abcde")));
        }

        [TestMethod]
        public void TheEndOfALongLogShowsAsTheWholeLogWould()
        {
            var lines = new StringBuilder();
            var i = 0;
            while (lines.Length < CiLog.MaximumShownBytes + 50000)
            {
                lines.Append(Esc + "[32;1mline " + i++ + " é漢" + Esc + "[0;m\n");
            }
            var whole = Bytes(lines.ToString());
            CiFiles.AppendLog(6, 0, whole);

            long length;
            var tail = CiFiles.ReadLogTail(6, CiLog.TailBytes, out length);
            Assert.AreEqual(whole.Length, length);
            Assert.AreEqual(CiLog.TailBytes, tail.Length);

            bool shortenedWhole, shortenedTail;
            var expected = CiLog.ToHtml(whole, out shortenedWhole);
            Assert.AreEqual(expected, CiLog.ToHtml(tail, out shortenedTail));
            Assert.IsTrue(shortenedWhole);
            Assert.IsTrue(shortenedTail);
        }

        [TestMethod]
        public void AShortLogIsReadWhole()
        {
            CiFiles.AppendLog(7, 0, Bytes("short\n"));
            long length;
            CollectionAssert.AreEqual(Bytes("short\n"), CiFiles.ReadLogTail(7, CiLog.TailBytes, out length));
            Assert.AreEqual(6, length);
            Assert.AreEqual(0, CiFiles.ReadLogTail(8, CiLog.TailBytes, out length).Length);
            Assert.AreEqual(0, length);
            Assert.IsNull(CiFiles.OpenLog(8));
        }

        private static string Written(byte[] log, int partBytes)
        {
            var output = new StringWriter();
            using (var stream = new MemoryStream(log))
            {
                CiLog.WriteText(stream, output, partBytes);
            }
            return output.ToString();
        }

        [TestMethod]
        public void TheRawLogWrittenInPartsIsTheSameAsWhole()
        {
            var pieces = new[]
            {
                "a", "bb", "ccc dd", "é漢字", "", "", Esc + "[31;1mred" + Esc + "[0;m",
                "section_start:1795837629:prepare\r" + Esc + "[0K", "section_end:1795837629:prepare\r" + Esc + "[0K",
                "progress 10%\rprogress 100%", "with cr\r",
            };
            var random = new Random(4711);
            for (var run = 0; run < 400; run++)
            {
                var count = random.Next(0, 30);
                var lines = Enumerable.Range(0, count).Select(_ => pieces[random.Next(pieces.Length)]);
                var text = string.Join(random.Next(3) == 0 ? "\r\n" : "\n", lines);
                if (random.Next(2) == 0) text += new string('\n', random.Next(0, 4));
                if (random.Next(4) == 0) text = new string('\n', random.Next(1, 3)) + text;
                var log = Bytes(text);
                var expected = CiLog.ToText(log);
                foreach (var part in new[] { 64, 65, 80, 128, 1024 * 1024 })
                {
                    Assert.AreEqual(expected, Written(log, part), "run " + run + ", parts of " + part + ": " + text.Replace("\n", "\\n").Replace("\r", "\\r"));
                }
            }
        }

        [TestMethod]
        public void ARealLogWrittenInPartsIsTheSameAsWhole()
        {
            var raw =
                "2026-11-28T03:47:09.382832Z 00O " + Esc + "[0KRunning with gitlab-runner 19.6.1 (9afb29f8)" + Esc + "[0;m\n" +
                "2026-11-28T03:47:09.382832Z 00O section_start:1795837629:prepare_executor\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:12.793897Z 00O $ Write-Output \"unit tests\"\n" +
                "2026-11-28T03:47:12.793897Z 00O unit tests\n" +
                "2026-11-28T03:47:13.900000Z 00O " + Esc + "[32;1mJob succeeded" + Esc + "[0;m\n";
            var log = Bytes(raw);
            Assert.AreEqual(CiLog.ToText(log), Written(log, 128));
        }

        [TestMethod]
        public void ALineLongerThanAPartIsSplitButNoCharacterIsBroken()
        {
            var line = string.Concat(Enumerable.Repeat("aé漢😀", 40));
            var written = Written(Bytes(line + "\nend\n"), 64);
            Assert.AreEqual(line + "end", written.Replace("\n", ""));
            Assert.IsFalse(written.Contains("\uFFFD"));
        }
    }
}
