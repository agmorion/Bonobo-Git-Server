using System.Text;
using Bonobo.Git.Server.Ci;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>Job logs as gitlab-runner 19.6.1 sends them, turned into plain text (CiLog).</summary>
    [TestClass]
    public class CiLogTest
    {
        private const string Esc = "\u001b";

        private static string Text(string raw)
        {
            return CiLog.ToText(Encoding.UTF8.GetBytes(raw));
        }

        [TestMethod]
        public void ARealLog()
        {
            // Lines copied from a job log that gitlab-runner 19.6.1 (pwsh) sent to BonoboE2E.
            var raw =
                "2026-11-28T03:47:09.382832Z 00O " + Esc + "[0KRunning with gitlab-runner 19.6.1 (9afb29f8)" + Esc + "[0;m\n" +
                "2026-11-28T03:47:09.382832Z 00O section_start:1795837629:prepare_executor\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:09.382832Z 00O+" + Esc + "[0K" + Esc + "[36;1mPreparing the \"shell\" executor" + Esc + "[0;m" + Esc + "[0;m\n" +
                "2026-11-28T03:47:12.793897Z 00O $ Write-Output \"unit tests\"\n" +
                "2026-11-28T03:47:12.793897Z 00O unit tests\n" +
                "2026-11-28T03:47:12.793897Z 00O section_end:1795837632:step_script\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:12.793897Z 00O+section_start:1795837632:after_script\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:12.793897Z 00O+" + Esc + "[0K" + Esc + "[36;1mRunning after_script" + Esc + "[0;m" + Esc + "[0;m\n" +
                "2026-11-28T03:47:13.187245Z 01O " + Esc + "[32;1mRunning after script..." + Esc + "[0;m\r\n" +
                "2026-11-28T03:47:13.900000Z 00O " + Esc + "[32;1mJob succeeded" + Esc + "[0;m\n";
            Assert.AreEqual(
                "Running with gitlab-runner 19.6.1 (9afb29f8)\n" +
                "Preparing the \"shell\" executor\n" +
                "$ Write-Output \"unit tests\"\n" +
                "unit tests\n" +
                "Running after_script\n" +
                "Running after script...\n" +
                "Job succeeded",
                Text(raw));
        }

        [TestMethod]
        public void LogsWithoutTimestamps()
        {
            Assert.AreEqual("Header\nline", Text(Esc + "[0Ksection_start:1:build[collapsed=true]\r" + Esc + "[0KHeader\nline\n"));
        }

        [TestMethod]
        public void ProgressOverwrittenByCarriageReturns()
        {
            Assert.AreEqual("100% done", Text("10%\r50%\r100% done\n"));
        }

        [TestMethod]
        public void EmptyLog()
        {
            Assert.AreEqual("", Text(""));
            Assert.AreEqual("", CiLog.ToText(null));
            Assert.AreEqual("", Html(""));
        }

        private static string Html(string raw)
        {
            bool shortened;
            var html = CiLog.ToHtml(Encoding.UTF8.GetBytes(raw), out shortened);
            Assert.IsFalse(shortened);
            return html;
        }

        private static string Line(string inner) => "<div class=\"ci-log-line\">" + inner + "</div>";

        [TestMethod]
        public void Colours()
        {
            Assert.AreEqual(Line("<span class=\"ci-bold ci-fg-2\">Job succeeded</span> done"),
                Html(Esc + "[32;1mJob succeeded" + Esc + "[0;m done\n"));
            Assert.AreEqual(Line("<span class=\"ci-fg-9 ci-bg-4\">x</span>"), Html(Esc + "[91;44mx\n"));
            Assert.AreEqual(Line("<span style=\"color:#ff8700\">orange</span><span class=\"ci-fg-3\">yellow</span>"),
                Html(Esc + "[38;5;208morange" + Esc + "[38;5;3myellow\n"), "256 colours, the first 16 as classes");
            Assert.AreEqual(Line("<span style=\"background-color:#0a141e\">rgb</span>"), Html(Esc + "[48;2;10;20;30mrgb\n"));
        }

        [TestMethod]
        public void ColoursLastAcrossLinesUntilReset()
        {
            Assert.AreEqual(Line("<span class=\"ci-fg-1\">a</span>") + Line("<span class=\"ci-fg-1\">b</span>") + Line("c"),
                Html(Esc + "[31ma\nb" + Esc + "[0m\nc\n"));
        }

        [TestMethod]
        public void TextIsEncoded()
        {
            Assert.AreEqual(Line("&lt;script&gt;alert(&quot;x&quot;) &amp;"), Html("<script>alert(\"x\") &\n"));
        }

        [TestMethod]
        public void SectionsBecomeCollapsibleWithTheirDuration()
        {
            var raw =
                "2026-11-28T03:47:09.382832Z 00O section_start:1795837629:prepare_executor\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:09.382832Z 00O+" + Esc + "[0K" + Esc + "[36;1mPreparing" + Esc + "[0;m\n" +
                "2026-11-28T03:47:09.382832Z 00O Using Shell\n" +
                "2026-11-28T03:47:12.793897Z 00O section_end:1795837632:prepare_executor\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:12.793897Z 00O+section_start:1795837632:build[collapsed=true]\r" + Esc + "[0K\n" +
                "2026-11-28T03:47:12.793897Z 00O+Building\n" +
                "2026-11-28T03:47:12.793897Z 00O compiled\n" +
                "2026-11-28T03:50:00.000000Z 00O section_end:1795837800:build\r" + Esc + "[0K\n" +
                "2026-11-28T03:50:00.000000Z 00O Job succeeded\n";
            Assert.AreEqual(
                "<details class=\"ci-section\" data-section=\"prepare_executor\" open><summary class=\"ci-log-line\"><span class=\"ci-bold ci-fg-6\">Preparing</span><span class=\"ci-section-time\">00:03</span></summary>" +
                Line("Using Shell") + "</details>" +
                "<details class=\"ci-section\" data-section=\"build\"><summary class=\"ci-log-line\">Building<span class=\"ci-section-time\">02:48</span></summary>" +
                Line("compiled") + "</details>" +
                Line("Job succeeded"),
                Html(raw));
        }

        [TestMethod]
        public void SectionsOfARunningJobAreClosedAtTheEnd()
        {
            Assert.AreEqual(
                "<details class=\"ci-section\" data-section=\"step_script\" open><summary class=\"ci-log-line\">$ sleep 300</summary></details>",
                Html("section_start:1:step_script\r" + Esc + "[0K$ sleep 300\n"));
        }

        [TestMethod]
        public void UnmatchedEndsAndRepeatedNamesAreHandled()
        {
            var html = Html("section_end:1:gone\r" + Esc + "[0Ka\nsection_start:1:s\r" + Esc + "[0Kone\nsection_end:2:s\r" + Esc + "[0K\nsection_start:3:s\r" + Esc + "[0Ktwo\nsection_end:4:s\r" + Esc + "[0K\n");
            StringAssert.StartsWith(html, Line("a"));
            StringAssert.Contains(html, "data-section=\"s\"");
            StringAssert.Contains(html, "data-section=\"s-2\"");
        }

        [TestMethod]
        public void ASectionTimeTooLargeForANumberDoesntBreakTheLog()
        {
            var log = "section_start:99999999999999999999:x\r" + Esc + "[0Kinside\nsection_end:99999999999999999999:x\r" + Esc + "[0K\n";
            StringAssert.Contains(Html(log), "data-section=\"x\"");
            StringAssert.Contains(CiLog.ToText(Encoding.UTF8.GetBytes(log)), "inside");
        }

        [TestMethod]
        public void LongLogsAreShownFromNearTheirEnd()
        {
            var sb = new StringBuilder();
            var line = new string('x', 99) + "\n";
            while (sb.Length < CiLog.MaximumShownBytes + 5000) sb.Append(line);
            sb.Append("last\n");
            bool shortened;
            var html = CiLog.ToHtml(Encoding.UTF8.GetBytes(sb.ToString()), out shortened);
            Assert.IsTrue(shortened);
            StringAssert.StartsWith(html, Line(new string('x', 99)), "starts at a line start");
            StringAssert.EndsWith(html, Line("last"));
        }
    }
}
