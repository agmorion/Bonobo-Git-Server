using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Bonobo.Git.Server.Git.GitService
{
    /// <summary>
    /// A message for the person pushing, sent on git's side-band channel 2 ahead of git's own answer,
    /// which git prints as "remote: ..." lines.
    /// </summary>
    public static class SidebandMessage
    {
        /// <summary>Side-band channel 2: progress and messages for the user.</summary>
        private const byte MessageChannel = 2;

        /// <summary>
        /// The message as pkt-lines on channel 2, one per line, or null when the client didn't ask for
        /// side-band (then there is no place for it in the answer) or a line is too long for it.
        /// </summary>
        /// <param name="capabilities">The capabilities the client asked for, separated by spaces.</param>
        public static byte[] For(string capabilities, string message)
        {
            var asked = (capabilities ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int largest;   // the longest packet, length header included
            if (asked.Contains("side-band-64k"))
            {
                largest = 65520;
            }
            else if (asked.Contains("side-band"))
            {
                largest = 1000;
            }
            else
            {
                return null;
            }

            using (var packets = new MemoryStream())
            {
                foreach (var line in (message ?? "").Replace("\r", "").Split('\n'))
                {
                    var text = Encoding.UTF8.GetBytes(line + "\n");
                    var length = 4 + 1 + text.Length;
                    if (length > largest)
                    {
                        return null;
                    }
                    var header = Encoding.ASCII.GetBytes(length.ToString("x4"));
                    packets.Write(header, 0, header.Length);
                    packets.WriteByte(MessageChannel);
                    packets.Write(text, 0, text.Length);
                }
                return packets.ToArray();
            }
        }
    }
}
