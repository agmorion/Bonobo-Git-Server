using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bonobo.Git.Server.Ci;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>The artifacts upload as gitlab-runner sends it (multipart/form-data, field "file").</summary>
    [TestClass]
    public class CiMultipartTest
    {
        private const string Boundary = "6a1fd0c2e4b8b1d7f0a9";
        private string _path;

        [TestInitialize]
        public void Initialize()
        {
            _path = Path.Combine(Path.GetTempPath(), "bonobo-ci-multipart-" + Guid.NewGuid().ToString("N"), "artifacts.zip");
        }

        [TestCleanup]
        public void Cleanup()
        {
            var folder = Path.GetDirectoryName(_path);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        private static byte[] Body(byte[] file, bool otherFieldFirst = false, string fileName = "artifacts.zip")
        {
            var head = new StringBuilder();
            head.Append("preamble\r\n");
            if (otherFieldFirst)
            {
                head.Append("--" + Boundary + "\r\nContent-Disposition: form-data; name=\"note\"\r\n\r\nnot the file\r\n");
            }
            head.Append("--" + Boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"" + fileName + "\"\r\nContent-Type: application/octet-stream\r\n\r\n");
            var tail = "\r\n--" + Boundary + "--\r\n";
            return Encoding.ASCII.GetBytes(head.ToString()).Concat(file).Concat(Encoding.ASCII.GetBytes(tail)).ToArray();
        }

        private CiMultipart.Result Save(byte[] body, long maximum = long.MaxValue, string contentType = "multipart/form-data; boundary=" + Boundary)
        {
            // A stream that hands out small, uneven pieces, as a chunked upload does.
            using (var stream = new Trickle(body))
            {
                return CiMultipart.SaveFile(stream, contentType, "file", _path, maximum);
            }
        }

        [TestMethod]
        public void TheFileIsSavedWithItsHash()
        {
            var data = new byte[300000];
            new Random(7).NextBytes(data);
            // Bytes that look like the start of the delimiter must not end the file.
            var almost = Encoding.ASCII.GetBytes("\r\n--" + Boundary.Substring(0, 10));
            Array.Copy(almost, 0, data, 1000, almost.Length);
            var result = Save(Body(data, otherFieldFirst: true));
            Assert.AreEqual(CiMultipart.Outcome.Saved, result.Outcome);
            Assert.AreEqual("artifacts.zip", result.FileName);
            Assert.AreEqual(data.Length, result.Size);
            CollectionAssert.AreEqual(data, File.ReadAllBytes(_path));
            using (var sha = SHA256.Create())
            {
                Assert.AreEqual(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(), result.Sha256);
            }
        }

        [TestMethod]
        public void AnEmptyFile()
        {
            var result = Save(Body(new byte[0]));
            Assert.AreEqual(CiMultipart.Outcome.Saved, result.Outcome);
            Assert.AreEqual(0, result.Size);
        }

        [TestMethod]
        public void TooLargeIsRefusedAndNothingIsKept()
        {
            var result = Save(Body(new byte[200000]), maximum: 100000);
            Assert.AreEqual(CiMultipart.Outcome.TooLarge, result.Outcome);
            Assert.IsFalse(File.Exists(_path));
            Assert.IsFalse(File.Exists(_path + ".upload"));
            Assert.AreEqual(CiMultipart.Outcome.Saved, Save(Body(new byte[100000]), maximum: 100000).Outcome, "exactly the limit");
        }

        [TestMethod]
        public void MalformedUploads()
        {
            Assert.AreEqual(CiMultipart.Outcome.Malformed, Save(Body(new byte[10]), contentType: "application/zip").Outcome, "no boundary");
            var cut = Body(new byte[5000]);
            Assert.AreEqual(CiMultipart.Outcome.Malformed, Save(cut.Take(cut.Length - 30).ToArray()).Outcome, "the stream ends early");
            var noFile = Encoding.ASCII.GetBytes("--" + Boundary + "\r\nContent-Disposition: form-data; name=\"other\"\r\n\r\nx\r\n--" + Boundary + "--\r\n");
            Assert.AreEqual(CiMultipart.Outcome.Malformed, Save(noFile).Outcome, "no file field");
            Assert.IsFalse(File.Exists(_path));
        }

        [TestMethod]
        public void AQuotedBoundary()
        {
            Assert.AreEqual(CiMultipart.Outcome.Saved, Save(Body(new byte[10]), contentType: "multipart/form-data; boundary=\"" + Boundary + "\"").Outcome);
        }

        private sealed class Trickle : MemoryStream
        {
            private int _turn;

            public Trickle(byte[] data) : base(data) { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                _turn++;
                return base.Read(buffer, offset, Math.Min(count, 1 + (_turn * 7919) % 5000));
            }
        }
    }
}
