using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// Encrypts CI variable values (user decision, 2026-11-28: values are stored encrypted; the key can be
    /// exported by system administrators to move Bonobo to another server).
    ///
    /// The key is 32 random bytes, created the first time a value is encrypted, and kept in
    /// <c>App_Data\CI\ci-variables.key</c> protected with Windows DPAPI for the machine, so a copy of the
    /// file is useless on another computer.  Two keys are derived from it with HMAC-SHA256: one for
    /// AES-256-CBC and one for an HMAC-SHA256 over version, IV and ciphertext (encrypt then authenticate;
    /// .NET Framework 4.8 has no AES-GCM).  Stored form: "v1:" + base64(IV | ciphertext | MAC).
    ///
    /// The exported key is the raw key in a small text file (<see cref="ExportText"/>); importing it on
    /// the new server protects it there again.  Tests and tools can set <see cref="KeyPath"/>.
    /// </summary>
    public static class CiSecrets
    {
        private const string Prefix = "v1:";
        private const string ExportHeader = "Bonobo CI variable key v1";
        private static readonly object Sync = new object();
        private static byte[] _key;
        private static string _keyPath;

        /// <summary>Where the protected key is kept (default: ci-variables.key in the CI data folder).</summary>
        public static string KeyPath
        {
            get { return _keyPath ?? Path.Combine(CiSettings.DataPath, "ci-variables.key"); }
            set { lock (Sync) { _keyPath = value; _key = null; } }
        }

        /// <summary>Whether a key exists (it is created when the first value is encrypted).</summary>
        public static bool HasKey
        {
            get { return _key != null || File.Exists(KeyPath); }
        }

        /// <summary>Thrown when a stored value can't be decrypted: no key, the wrong key, or a changed value.</summary>
        public class UnreadableException : Exception
        {
            public UnreadableException(string message, Exception inner = null) : base(message, inner) { }
        }

        // ---- encrypting ----

        public static string Encrypt(string plain)
        {
            var keys = Derive(Key(create: true));
            using (var aes = Aes.Create())
            {
                aes.Key = keys.Item1;
                aes.GenerateIV();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                byte[] cipher;
                using (var encryptor = aes.CreateEncryptor())
                {
                    var data = Encoding.UTF8.GetBytes(plain ?? "");
                    cipher = encryptor.TransformFinalBlock(data, 0, data.Length);
                }
                var body = aes.IV.Concat(cipher).ToArray();
                var mac = Mac(keys.Item2, body);
                return Prefix + Convert.ToBase64String(body.Concat(mac).ToArray());
            }
        }

        public static string Decrypt(string stored)
        {
            return Decrypt(stored, Key(create: false));
        }

        /// <summary>Whether a value can be decrypted with the current key.</summary>
        public static bool CanDecrypt(string stored)
        {
            try
            {
                Decrypt(stored);
                return true;
            }
            catch (UnreadableException)
            {
                return false;
            }
        }

        private static string Decrypt(string stored, byte[] key)
        {
            if (key == null) throw new UnreadableException("There is no CI variable key on this server.  Import the key exported from the server the variables came from.");
            if (stored == null || !stored.StartsWith(Prefix, StringComparison.Ordinal)) throw new UnreadableException("The stored value isn't in a known format.");
            byte[] all;
            try
            {
                all = Convert.FromBase64String(stored.Substring(Prefix.Length));
            }
            catch (FormatException ex)
            {
                throw new UnreadableException("The stored value is damaged.", ex);
            }
            if (all.Length < 16 + 16 + 32) throw new UnreadableException("The stored value is damaged.");
            var keys = Derive(key);
            var body = all.Take(all.Length - 32).ToArray();
            var mac = all.Skip(all.Length - 32).ToArray();
            if (!FixedTimeEquals(mac, Mac(keys.Item2, body)))
            {
                throw new UnreadableException("The value doesn't match this server's CI variable key (the key is a different one, or the value was changed).");
            }
            using (var aes = Aes.Create())
            {
                aes.Key = keys.Item1;
                aes.IV = body.Take(16).ToArray();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (var decryptor = aes.CreateDecryptor())
                {
                    var plain = decryptor.TransformFinalBlock(body, 16, body.Length - 16);
                    return Encoding.UTF8.GetString(plain);
                }
            }
        }

        private static Tuple<byte[], byte[]> Derive(byte[] key)
        {
            using (var hmac = new HMACSHA256(key))
            {
                return Tuple.Create(hmac.ComputeHash(Encoding.ASCII.GetBytes("bonobo-ci-encryption")),
                                    hmac.ComputeHash(Encoding.ASCII.GetBytes("bonobo-ci-authentication")));
            }
        }

        private static byte[] Mac(byte[] key, byte[] body)
        {
            using (var hmac = new HMACSHA256(key))
            {
                return hmac.ComputeHash(Encoding.ASCII.GetBytes(Prefix).Concat(body).ToArray());
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            var difference = 0;
            for (var i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        // ---- the key ----

        private static byte[] Key(bool create)
        {
            lock (Sync)
            {
                if (_key != null) return _key;
                var path = KeyPath;
                if (File.Exists(path))
                {
                    try
                    {
                        _key = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.LocalMachine);
                    }
                    catch (CryptographicException ex)
                    {
                        // A key file copied from another computer: DPAPI can't open it here.
                        throw new UnreadableException("The CI variable key file can't be opened on this computer.  Import the key exported from the server it came from.", ex);
                    }
                    return _key;
                }
                if (!create) return null;
                var key = new byte[32];
                using (var random = RandomNumberGenerator.Create()) random.GetBytes(key);
                Save(key);
                Log.Information("CI: created the CI variable key {Path}", path);
                return _key;
            }
        }

        private static void Save(byte[] key)
        {
            var path = KeyPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".new";
            File.WriteAllBytes(temporary, ProtectedData.Protect(key, null, DataProtectionScope.LocalMachine));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            _key = key;
        }

        /// <summary>The key as a small text file for moving Bonobo to another server (creates the key if there is none).</summary>
        public static string ExportText()
        {
            var key = Key(create: true);
            return ExportHeader + "\r\n" +
                   "Keep this file secret: with it, anyone holding a copy of the database can read the CI variables.\r\n" +
                   "Exported " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC\r\n" +
                   Convert.ToBase64String(key) + "\r\n";
        }

        /// <summary>Reads an exported key file; null if it isn't one.</summary>
        public static byte[] ParseExport(string text)
        {
            if (text == null) return null;
            var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count < 2 || lines[0] != ExportHeader) return null;
            try
            {
                var key = Convert.FromBase64String(lines[lines.Count - 1]);
                return key.Length == 32 ? key : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// Installs an exported key if it decrypts every stored value given (the variables already in the
        /// database); returns the number of values that it couldn't decrypt (0 = installed).
        /// </summary>
        public static int Import(byte[] key, System.Collections.Generic.IEnumerable<string> storedValues)
        {
            if (key == null || key.Length != 32) throw new ArgumentException("Not a CI variable key");
            var unreadable = 0;
            foreach (var value in storedValues)
            {
                try
                {
                    Decrypt(value, key);
                }
                catch (UnreadableException)
                {
                    unreadable++;
                }
            }
            if (unreadable > 0) return unreadable;
            lock (Sync)
            {
                Save(key);
            }
            Log.Information("CI: imported a CI variable key into {Path}", KeyPath);
            return 0;
        }

        /// <summary>For tests: forget the key held in memory.</summary>
        public static void Reset()
        {
            lock (Sync) { _key = null; }
        }
    }
}
