using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Bonobo.Git.Server.Ci
{
    /// <summary>
    /// Job logs as the runner sends them.  Each line starts with a timestamp and a stream (runner 17+:
    /// "2026-11-28T09:00:00.123456Z 00O ", and "00O+" for a line that continues the previous one);
    /// colours are ANSI escape codes; collapsible sections are marked with
    /// "section_start:&lt;unix time&gt;:&lt;name&gt;[options]" + CR + ESC[0K and "section_end:..." (runner 19
    /// writes them without the ESC[0K in front); a carriage return inside a line means the text after it
    /// replaced what came before (progress output).  <see cref="Parse"/> reads all that once;
    /// <see cref="ToText"/> and <see cref="ToHtml"/> are two views of the result.
    /// </summary>
    public static class CiLog
    {
        private static readonly Regex Prefix = new Regex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z \d\d[OE](\+?) ?", RegexOptions.Compiled);
        private static readonly Regex Section = new Regex(@"(\x1b\[0K)?(section_start|section_end):(\d+):([A-Za-z0-9_\-.]*)(\[([^\]\r\n]*)\])?\r?(\x1b\[0K)?", RegexOptions.Compiled);
        private static readonly Regex Escape = new Regex("\u001b\\[([0-9;?]*)([A-Za-z])", RegexOptions.Compiled);

        /// <summary>Logs longer than this are shown from this many bytes before their end (the raw log has everything).</summary>
        public const int MaximumShownBytes = 1024 * 1024;

        /// <summary>
        /// How much of a log's end the job page reads: one byte more than is shown, so <see cref="ToHtml"/>
        /// finds the same line start as it would in the whole log.
        /// </summary>
        public const int TailBytes = MaximumShownBytes + 1;

        // ---- the parsed log ----

        public sealed class Style : IEquatable<Style>
        {
            public bool Bold, Italic, Underline;
            /// <summary>0-15 for the standard colours, otherwise null and Rgb is used.</summary>
            public int? Foreground, Background;
            public string ForegroundRgb, BackgroundRgb;

            public static readonly Style Plain = new Style();

            public bool IsPlain => Equals(Plain);

            public Style Copy() => (Style)MemberwiseClone();

            public bool Equals(Style o) => o != null && Bold == o.Bold && Italic == o.Italic && Underline == o.Underline
                && Foreground == o.Foreground && Background == o.Background && ForegroundRgb == o.ForegroundRgb && BackgroundRgb == o.BackgroundRgb;

            public override bool Equals(object obj) => Equals(obj as Style);

            public override int GetHashCode() => (Foreground ?? -1) * 31 + (Background ?? -1) + (Bold ? 1000 : 0);
        }

        public sealed class Segment
        {
            public string Text;
            public Style Style;
        }

        public enum ItemKind { Line, SectionStart, SectionEnd }

        public sealed class Item
        {
            public ItemKind Kind;
            /// <summary>For lines.</summary>
            public List<Segment> Segments;
            /// <summary>For section markers.</summary>
            public string Name;
            public long Time;
            public bool Collapsed;

            public string Text => Segments == null ? "" : string.Concat(Segments.Select(s => s.Text));
        }

        /// <summary>Reads the log into lines and section markers, in order.</summary>
        public static List<Item> Parse(byte[] log)
        {
            var items = ParseText(Encoding.UTF8.GetString(log ?? new byte[0]));
            while (items.Count > 0 && items[items.Count - 1].Kind == ItemKind.Line && items[items.Count - 1].Text.Length == 0)
            {
                items.RemoveAt(items.Count - 1);
            }
            return items;
        }

        /// <summary>Like <see cref="Parse"/>, but keeps empty lines at the end.</summary>
        private static List<Item> ParseText(string text)
        {
            text = text.Replace("\r\n", "\n");
            // Join continued lines first: a section marker and the header that follows it are often split.
            var logical = new List<string>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw;
                var m = Prefix.Match(line);
                var continued = false;
                if (m.Success)
                {
                    continued = m.Groups[2].Value == "+";
                    line = line.Substring(m.Length);
                }
                if (continued && logical.Count > 0) logical[logical.Count - 1] += line;
                else logical.Add(line);
            }

            var items = new List<Item>();
            var style = new Style();
            foreach (var line in logical)
            {
                var markers = Section.Matches(line);
                var current = new List<Segment>();
                var position = 0;
                foreach (Match marker in markers)
                {
                    AddText(current, line.Substring(position, marker.Index - position), ref style);
                    position = marker.Index + marker.Length;
                    if (current.Any(s => s.Text.Length > 0))
                    {
                        items.Add(new Item { Kind = ItemKind.Line, Segments = current });
                    }
                    current = new List<Segment>();
                    var options = marker.Groups[6].Value;
                    items.Add(new Item
                    {
                        Kind = marker.Groups[2].Value == "section_start" ? ItemKind.SectionStart : ItemKind.SectionEnd,
                        Time = long.TryParse(marker.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var time) ? time : 0,
                        Name = marker.Groups[4].Value,
                        Collapsed = options.Split(',').Any(o => o.Trim() == "collapsed=true"),
                    });
                }
                AddText(current, line.Substring(position), ref style);
                if (markers.Count == 0 || current.Any(s => s.Text.Length > 0))
                {
                    items.Add(new Item { Kind = ItemKind.Line, Segments = current });
                }
            }
            return items;
        }

        private static void AddText(List<Segment> segments, string text, ref Style style)
        {
            text = text.TrimEnd('\r');
            var parts = text.Split('\r');
            // Text before the last carriage return was overwritten, but its colour codes still count.
            for (var i = 0; i < parts.Length - 1; i++)
            {
                foreach (Match m in Escape.Matches(parts[i])) Apply(ref style, m);
            }
            if (parts.Length > 1) segments.Clear();   // a carriage return also overwrote what came earlier on the line
            var last = parts[parts.Length - 1];
            var position = 0;
            foreach (Match m in Escape.Matches(last))
            {
                Add(segments, last.Substring(position, m.Index - position), style);
                Apply(ref style, m);
                position = m.Index + m.Length;
            }
            Add(segments, last.Substring(position), style);
        }

        private static void Add(List<Segment> segments, string text, Style style)
        {
            if (text.Length == 0) return;
            var previous = segments.LastOrDefault();
            if (previous != null && previous.Style.Equals(style)) previous.Text += text;
            else segments.Add(new Segment { Text = text, Style = style.Copy() });
        }

        /// <summary>Applies an SGR code (ESC[...m); other escape codes (erase line and so on) are ignored.</summary>
        private static void Apply(ref Style style, Match escape)
        {
            if (escape.Groups[2].Value != "m") return;
            var codes = escape.Groups[1].Value.Length == 0
                ? new List<int> { 0 }
                : escape.Groups[1].Value.Split(';').Select(c => int.TryParse(c, out var n) ? n : 0).ToList();
            style = style.Copy();
            for (var i = 0; i < codes.Count; i++)
            {
                var c = codes[i];
                if (c == 0) style = new Style();
                else if (c == 1) style.Bold = true;
                else if (c == 3) style.Italic = true;
                else if (c == 4) style.Underline = true;
                else if (c == 22) style.Bold = false;
                else if (c == 23) style.Italic = false;
                else if (c == 24) style.Underline = false;
                else if (c >= 30 && c <= 37) { style.Foreground = c - 30; style.ForegroundRgb = null; }
                else if (c >= 90 && c <= 97) { style.Foreground = c - 90 + 8; style.ForegroundRgb = null; }
                else if (c == 39) { style.Foreground = null; style.ForegroundRgb = null; }
                else if (c >= 40 && c <= 47) { style.Background = c - 40; style.BackgroundRgb = null; }
                else if (c >= 100 && c <= 107) { style.Background = c - 100 + 8; style.BackgroundRgb = null; }
                else if (c == 49) { style.Background = null; style.BackgroundRgb = null; }
                else if (c == 38 || c == 48)
                {
                    int? index;
                    var rgb = ExtendedColour(codes, ref i, out index);
                    if (c == 38) { style.Foreground = index; style.ForegroundRgb = rgb; }
                    else { style.Background = index; style.BackgroundRgb = rgb; }
                }
            }
        }

        /// <summary>38;5;n (256 colours) or 38;2;r;g;b.  Returns an rgb colour, or sets index for 0-15.</summary>
        private static string ExtendedColour(List<int> codes, ref int i, out int? index)
        {
            index = null;
            if (i + 2 < codes.Count && codes[i + 1] == 5)
            {
                var n = codes[i + 2];
                i += 2;
                if (n < 16) { index = n; return null; }
                if (n < 232)
                {
                    n -= 16;
                    int[] level = { 0, 95, 135, 175, 215, 255 };
                    return Rgb(level[n / 36 % 6], level[n / 6 % 6], level[n % 6]);
                }
                var grey = 8 + (Math.Min(n, 255) - 232) * 10;
                return Rgb(grey, grey, grey);
            }
            if (i + 4 < codes.Count && codes[i + 1] == 2)
            {
                var rgb = Rgb(codes[i + 2], codes[i + 3], codes[i + 4]);
                i += 4;
                return rgb;
            }
            return null;
        }

        private static string Rgb(int r, int g, int b)
        {
            Func<int, int> clamp = v => Math.Max(0, Math.Min(255, v));
            return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", clamp(r), clamp(g), clamp(b));
        }

        // ---- views ----

        /// <summary>The log as plain text: no prefixes, markers or colours.</summary>
        public static string ToText(byte[] log)
        {
            return string.Join("\n", Parse(log).Where(i => i.Kind == ItemKind.Line).Select(i => i.Text));
        }

        /// <summary>
        /// Writes <see cref="ToText"/> of the whole log a part at a time, so a long log is never all in memory.
        /// Parts end after a line end; a line longer than a part is split (at a character boundary), and a
        /// line that a newer runner continued on its next line ("+" after the time) isn't joined across parts.
        /// </summary>
        public static void WriteText(Stream log, TextWriter output, int partBytes = 1024 * 1024)
        {
            var buffer = new byte[partBytes];
            var filled = 0;
            var wroteLine = false;
            var pendingEmpty = 0;   // empty lines are written only when something follows them, as ToText drops trailing ones
            Action flushEmpty = () =>
            {
                for (; pendingEmpty > 0; pendingEmpty--)
                {
                    if (wroteLine) output.Write("\n");
                    wroteLine = true;
                }
            };
            while (true)
            {
                var n = log.Read(buffer, filled, buffer.Length - filled);
                filled += n;
                var atEnd = n == 0;
                if (!atEnd && filled < buffer.Length) continue;
                if (filled == 0) break;

                var cut = filled;
                var endsLine = false;
                if (!atEnd)
                {
                    var lineEnd = Array.LastIndexOf(buffer, (byte)'\n', filled - 1);
                    if (lineEnd >= 0)
                    {
                        cut = lineEnd + 1;
                        endsLine = true;
                    }
                    else
                    {
                        while (cut > 1 && (buffer[cut - 1] & 0xC0) == 0x80) cut--;   // back to the first byte of a character...
                        if (cut > 1 && (buffer[cut - 1] & 0x80) != 0) cut--;          // ...which goes into the next part
                    }
                }

                // A part's final line end only closes its last line: leave it out, so Split doesn't add an empty line.
                var text = Encoding.UTF8.GetString(buffer, 0, endsLine ? cut - 1 : cut);
                foreach (var item in ParseText(text))
                {
                    if (item.Kind != ItemKind.Line)
                    {
                        flushEmpty();
                        continue;
                    }
                    var line = item.Text;
                    if (line.Length == 0)
                    {
                        pendingEmpty++;
                        continue;
                    }
                    flushEmpty();
                    if (wroteLine) output.Write("\n");
                    output.Write(line);
                    wroteLine = true;
                }
                Array.Copy(buffer, cut, buffer, 0, filled - cut);
                filled -= cut;
                if (atEnd) break;
            }
        }

        /// <summary>
        /// The log as HTML for the job page: one div.ci-log-line per line, spans for colours (classes
        /// ci-fg-N, ci-bg-N for the 16 standard colours, inline colours otherwise), and each section a
        /// details.ci-section whose summary is the section's first line and its duration.  Sections
        /// still open (a running job) are closed at the end.  A log longer than
        /// <see cref="MaximumShownBytes"/> is shown from a line start near that far before its end.
        /// </summary>
        public static string ToHtml(byte[] log, out bool shortened)
        {
            shortened = false;
            if (log != null && log.Length > MaximumShownBytes)
            {
                var start = log.Length - MaximumShownBytes;
                while (start < log.Length && log[start - 1] != (byte)'\n') start++;
                var tail = new byte[log.Length - start];
                Array.Copy(log, start, tail, 0, tail.Length);
                log = tail;
                shortened = true;
            }

            var items = Parse(log);
            var html = new StringBuilder();
            var open = new Stack<Item>();
            var count = new Dictionary<string, int>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Kind == ItemKind.SectionStart)
                {
                    // The section's own header is the line right after its start marker.
                    Item header = null;
                    if (i + 1 < items.Count && items[i + 1].Kind == ItemKind.Line) header = items[++i];
                    var end = FindEnd(items, i + 1, item.Name);
                    count[item.Name] = count.TryGetValue(item.Name, out var n) ? n + 1 : 1;
                    var key = item.Name + (count[item.Name] > 1 ? "-" + count[item.Name] : "");
                    html.Append("<details class=\"ci-section\" data-section=\"").Append(WebUtility.HtmlEncode(key)).Append('"')
                        .Append(item.Collapsed ? "" : " open").Append("><summary class=\"ci-log-line\">");
                    if (header != null) AppendSegments(html, header.Segments);
                    else html.Append(WebUtility.HtmlEncode(item.Name));
                    if (end != null) html.Append("<span class=\"ci-section-time\">").Append(Duration(end.Time - item.Time)).Append("</span>");
                    html.Append("</summary>");
                    open.Push(item);
                }
                else if (item.Kind == ItemKind.SectionEnd)
                {
                    if (open.All(o => o.Name != item.Name)) continue;   // its start was cut off, or never sent
                    while (open.Count > 0)
                    {
                        html.Append("</details>");
                        if (open.Pop().Name == item.Name) break;
                    }
                }
                else
                {
                    html.Append("<div class=\"ci-log-line\">");
                    AppendSegments(html, item.Segments);
                    html.Append("</div>");
                }
            }
            while (open.Count > 0)
            {
                open.Pop();
                html.Append("</details>");
            }
            return html.ToString();
        }

        private static Item FindEnd(List<Item> items, int from, string name)
        {
            for (var i = from; i < items.Count; i++)
            {
                if (items[i].Kind == ItemKind.SectionEnd && items[i].Name == name) return items[i];
            }
            return null;
        }

        private static string Duration(long seconds)
        {
            if (seconds < 0) seconds = 0;
            return seconds >= 3600
                ? string.Format(CultureInfo.InvariantCulture, "{0}h {1:00}m", seconds / 3600, seconds / 60 % 60)
                : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", seconds / 60, seconds % 60);
        }

        private static void AppendSegments(StringBuilder html, List<Segment> segments)
        {
            foreach (var segment in segments)
            {
                var text = WebUtility.HtmlEncode(segment.Text);
                if (segment.Style.IsPlain)
                {
                    html.Append(text);
                    continue;
                }
                var classes = new List<string>();
                var css = new List<string>();
                var s = segment.Style;
                if (s.Bold) classes.Add("ci-bold");
                if (s.Italic) classes.Add("ci-italic");
                if (s.Underline) classes.Add("ci-underline");
                if (s.Foreground.HasValue) classes.Add("ci-fg-" + s.Foreground.Value);
                if (s.Background.HasValue) classes.Add("ci-bg-" + s.Background.Value);
                if (s.ForegroundRgb != null) css.Add("color:" + s.ForegroundRgb);
                if (s.BackgroundRgb != null) css.Add("background-color:" + s.BackgroundRgb);
                html.Append("<span");
                if (classes.Count > 0) html.Append(" class=\"").Append(string.Join(" ", classes)).Append('"');
                if (css.Count > 0) html.Append(" style=\"").Append(string.Join(";", css)).Append('"');
                html.Append('>').Append(text).Append("</span>");
            }
        }
    }
}
