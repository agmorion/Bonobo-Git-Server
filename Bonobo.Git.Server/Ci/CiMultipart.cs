using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// Reads the artifacts upload of gitlab-runner: a multipart/form-data body with one part, the field
    /// "file" (network/gitlab.go, UploadRawArtifacts), usually sent chunked.  The part is streamed to a
    /// file with its SHA-256, without holding it in memory, and reading stops as soon as it is larger
    /// than allowed.
    /// </summary>
    public static class CiMultipart
    {
        public enum Outcome { Saved, TooLarge, Malformed }

        public sealed class Result
        {
            public Outcome Outcome;
            public string FileName;
            public long Size;
            public string Sha256;
        }

        private static readonly Regex BoundaryParameter = new Regex("boundary=(\"([^\"]+)\"|([^;\\s]+))", RegexOptions.IgnoreCase);
        private static readonly Regex FileNameParameter = new Regex("filename=\"([^\"]*)\"", RegexOptions.IgnoreCase);
        // name="..." as a parameter of its own, not the end of filename="...".
        private static readonly Regex FieldName = new Regex("(?:^|;)\\s*name=\"([^\"]*)\"", RegexOptions.IgnoreCase);

        public static Result SaveFile(Stream body, string contentType, string field, string path, long maximumBytes)
        {
            var m = BoundaryParameter.Match(contentType ?? "");
            if (!m.Success) return new Result { Outcome = Outcome.Malformed };
            var boundary = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            var reader = new Buffered(body);

            // Find the part named <field>: skip the preamble and any other parts.
            var dashBoundary = Encoding.ASCII.GetBytes("--" + boundary);
            if (!reader.SkipPast(dashBoundary, null, long.MaxValue)) return new Result { Outcome = Outcome.Malformed };
            var delimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);
            while (true)
            {
                var after = reader.ReadLine();          // "" after a boundary, "--" after the closing one
                if (after == null || after.StartsWith("--")) return new Result { Outcome = Outcome.Malformed };
                string disposition = null;
                string line;
                while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                {
                    if (line.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase)) disposition = line;
                }
                if (line == null) return new Result { Outcome = Outcome.Malformed };
                var name = disposition == null ? null : FieldName.Match(disposition.Substring(disposition.IndexOf(':') + 1)).Groups[1].Value;
                if (name != field)
                {
                    if (!reader.SkipPast(delimiter, null, long.MaxValue)) return new Result { Outcome = Outcome.Malformed };
                    continue;
                }
                var fileName = FileNameParameter.Match(disposition).Groups[1].Value;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var temporary = path + ".upload";
                bool complete;
                long size;
                string sha;
                using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                using (var hash = SHA256.Create())
                using (var hashed = new CryptoStream(file, hash, CryptoStreamMode.Write))
                {
                    complete = reader.SkipPast(delimiter, hashed, maximumBytes);
                    hashed.FlushFinalBlock();
                    size = file.Length;
                    sha = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                }
                if (!complete)
                {
                    File.Delete(temporary);
                    return new Result { Outcome = size > maximumBytes || reader.Overflowed ? Outcome.TooLarge : Outcome.Malformed };
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
                return new Result { Outcome = Outcome.Saved, FileName = fileName, Size = size, Sha256 = sha };
            }
        }

        /// <summary>A forward-only reader that can copy up to a byte sequence.</summary>
        private sealed class Buffered
        {
            private readonly Stream _stream;
            private readonly byte[] _buffer = new byte[81920];
            private int _start, _end;
            private bool _eof;

            public bool Overflowed { get; private set; }

            public Buffered(Stream stream) { _stream = stream; }

            private bool Fill()
            {
                if (_eof) return false;
                if (_start > 0)
                {
                    Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }
                if (_end == _buffer.Length) return true;
                var read = _stream.Read(_buffer, _end, _buffer.Length - _end);
                if (read <= 0) { _eof = true; return false; }
                _end += read;
                return true;
            }

            /// <summary>A line ending in CRLF (or LF), without it; null at the end of the stream.</summary>
            public string ReadLine()
            {
                var line = new StringBuilder();
                while (true)
                {
                    for (var i = _start; i < _end; i++)
                    {
                        if (_buffer[i] == (byte)'\n')
                        {
                            line.Append(Encoding.UTF8.GetString(_buffer, _start, i - _start));
                            _start = i + 1;
                            return line.ToString().TrimEnd('\r');
                        }
                    }
                    line.Append(Encoding.UTF8.GetString(_buffer, _start, _end - _start));
                    _start = _end;
                    if (line.Length > 8192 || !Fill()) return null;
                }
            }

            /// <summary>
            /// Copies everything before <paramref name="marker"/> to <paramref name="output"/> (if any) and
            /// moves past the marker.  False if the stream ends first, or more than <paramref name="maximum"/>
            /// bytes come before it (then <see cref="Overflowed"/> is set).
            /// </summary>
            public bool SkipPast(byte[] marker, Stream output, long maximum)
            {
                long copied = 0;
                while (true)
                {
                    var index = IndexOf(marker);
                    if (index >= 0)
                    {
                        var count = index - _start;
                        if (copied + count > maximum) { Overflowed = true; return false; }
                        output?.Write(_buffer, _start, count);
                        _start = index + marker.Length;
                        return true;
                    }
                    // Keep the last marker.Length - 1 bytes: the marker may start there.
                    var safe = Math.Max(0, _end - _start - (marker.Length - 1));
                    if (copied + safe > maximum) { Overflowed = true; return false; }
                    output?.Write(_buffer, _start, safe);
                    copied += safe;
                    _start += safe;
                    if (!Fill()) return false;
                }
            }

            private int IndexOf(byte[] marker)
            {
                for (var i = _start; i <= _end - marker.Length; i++)
                {
                    var j = 0;
                    while (j < marker.Length && _buffer[i + j] == marker[j]) j++;
                    if (j == marker.Length) return i;
                }
                return -1;
            }
        }
    }
}
