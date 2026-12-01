using System;
using System.IO;
using System.Linq;
using Bonobo.Git.Server.Ci;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Ci
{
    /// <summary>Encrypted CI variable values and the key's export and import (CiSecrets).</summary>
    [TestClass]
    public class CiSecretsTest
    {
        private string _folder;

        [TestInitialize]
        public void Initialize()
        {
            _folder = Path.Combine(Path.GetTempPath(), "bonobo-ci-secrets-" + Guid.NewGuid().ToString("N"));
            CiSecrets.KeyPath = Path.Combine(_folder, "ci-variables.key");
        }

        [TestCleanup]
        public void Cleanup()
        {
            CiSecrets.KeyPath = null;
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        [TestMethod]
        public void ValuesRoundTripAndTheKeyIsCreatedOnFirstUse()
        {
            Assert.IsFalse(CiSecrets.HasKey);
            var stored = CiSecrets.Encrypt("s3cret value é\n2nd line");
            Assert.IsTrue(CiSecrets.HasKey);
            Assert.IsTrue(File.Exists(CiSecrets.KeyPath));
            StringAssert.StartsWith(stored, "v1:");
            Assert.IsFalse(stored.Contains("s3cret"));
            Assert.AreEqual("s3cret value é\n2nd line", CiSecrets.Decrypt(stored));
            Assert.AreNotEqual(stored, CiSecrets.Encrypt("s3cret value é\n2nd line"), "a new IV each time");
            Assert.AreEqual("", CiSecrets.Decrypt(CiSecrets.Encrypt("")));
        }

        [TestMethod]
        public void TheKeyFileIsProtectedAndReadAgain()
        {
            var stored = CiSecrets.Encrypt("value");
            var raw = File.ReadAllBytes(CiSecrets.KeyPath);
            Assert.AreNotEqual(32, raw.Length, "not the raw key");
            CiSecrets.Reset();
            Assert.AreEqual("value", CiSecrets.Decrypt(stored), "read back from the file");
        }

        [TestMethod]
        public void ChangedValuesAreRefused()
        {
            var stored = CiSecrets.Encrypt("value");
            var bytes = Convert.FromBase64String(stored.Substring(3));
            bytes[20] ^= 1;
            AssertUnreadable("v1:" + Convert.ToBase64String(bytes));
            AssertUnreadable("v1:not base64!");
            AssertUnreadable("plain");
            AssertUnreadable(null);
        }

        [TestMethod]
        public void WithoutAKeyNothingCanBeRead()
        {
            var stored = CiSecrets.Encrypt("value");
            File.Delete(CiSecrets.KeyPath);
            CiSecrets.Reset();
            Assert.IsFalse(CiSecrets.HasKey);
            AssertUnreadable(stored);
            Assert.IsFalse(CiSecrets.CanDecrypt(stored));
        }

        [TestMethod]
        public void TheExportedKeyMovesTheValuesToAnotherServer()
        {
            var stored = new[] { CiSecrets.Encrypt("one"), CiSecrets.Encrypt("two") };
            var export = CiSecrets.ExportText();
            StringAssert.StartsWith(export, "Bonobo CI variable key v1");
            var key = CiSecrets.ParseExport(export);
            Assert.AreEqual(32, key.Length);

            // The new server: no key, then the import.
            CiSecrets.KeyPath = Path.Combine(_folder, "other", "ci-variables.key");
            Assert.IsFalse(CiSecrets.HasKey);
            Assert.AreEqual(0, CiSecrets.Import(key, stored));
            Assert.IsTrue(File.Exists(CiSecrets.KeyPath));
            CiSecrets.Reset();
            CollectionAssert.AreEqual(new[] { "one", "two" }, stored.Select(CiSecrets.Decrypt).ToArray());
        }

        [TestMethod]
        public void AKeyThatDoesntReadTheStoredValuesIsRefused()
        {
            var stored = CiSecrets.Encrypt("mine");
            var wrong = new byte[32];
            new Random(1).NextBytes(wrong);
            Assert.AreEqual(1, CiSecrets.Import(wrong, new[] { stored }));
            Assert.AreEqual("mine", CiSecrets.Decrypt(stored), "the old key stays");
        }

        [TestMethod]
        public void OnlyExportedKeysAreAccepted()
        {
            Assert.IsNull(CiSecrets.ParseExport(null));
            Assert.IsNull(CiSecrets.ParseExport("hello"));
            Assert.IsNull(CiSecrets.ParseExport("Bonobo CI variable key v1\r\nAAAA\r\n"), "too short");
            Assert.IsNotNull(CiSecrets.ParseExport("Bonobo CI variable key v1\nnotes\n" + Convert.ToBase64String(new byte[32]) + "\n"));
        }

        private static void AssertUnreadable(string stored)
        {
            try
            {
                CiSecrets.Decrypt(stored);
                Assert.Fail("decrypted " + stored);
            }
            catch (CiSecrets.UnreadableException)
            {
            }
        }
    }
}
