using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>
    /// Durations as GitLab writes them for timeout, expire_in and start_in: "3600", "90 minutes",
    /// "1h 30m", "1 hour and 30 minutes", "2.5 hours", "1 week".  A number without a unit is seconds.
    /// </summary>
    public static class CiDuration
    {
        private static readonly Dictionary<string, long> Units = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            { "s", 1 }, { "sec", 1 }, { "secs", 1 }, { "second", 1 }, { "seconds", 1 },
            { "m", 60 }, { "min", 60 }, { "mins", 60 }, { "minute", 60 }, { "minutes", 60 },
            { "h", 3600 }, { "hr", 3600 }, { "hrs", 3600 }, { "hour", 3600 }, { "hours", 3600 },
            { "d", 86400 }, { "day", 86400 }, { "days", 86400 },
            { "w", 604800 }, { "wk", 604800 }, { "wks", 604800 }, { "week", 604800 }, { "weeks", 604800 },
            { "mo", 2592000 }, { "mos", 2592000 }, { "month", 2592000 }, { "months", 2592000 },
            { "y", 31536000 }, { "yr", 31536000 }, { "yrs", 31536000 }, { "year", 31536000 }, { "years", 31536000 },
        };

        private static readonly Regex Part = new Regex(@"\G\s*(?:and\s+|,\s*)?(\d+(?:\.\d+)?)\s*([a-zA-Z]*)", RegexOptions.CultureInvariant);

        /// <summary>Seconds, or null if the text isn't a duration.</summary>
        public static long? ParseSeconds(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            double total = 0;
            var position = 0;
            var any = false;
            while (position < text.Length)
            {
                var m = Part.Match(text, position);
                if (!m.Success || m.Length == 0) return null;
                var number = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                long unit = 1;
                if (m.Groups[2].Length > 0 && !Units.TryGetValue(m.Groups[2].Value, out unit)) return null;
                total += number * unit;
                position = m.Index + m.Length;
                any = true;
                while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
            }
            return any && total < long.MaxValue ? (long)Math.Round(total) : (long?)null;
        }
    }

    /// <summary>
    /// File patterns as GitLab matches them in rules:changes, rules:exists and include:local:
    /// "*" within one folder, "**" across folders, "?", "[abc]", "{a,b}".  Case-sensitive; a
    /// leading "/" means the repository root, as does no slash.
    /// </summary>
    public static class CiGlob
    {
        public static bool HasWildcards(string pattern)
        {
            return pattern.IndexOfAny(new[] { '*', '?', '[', '{' }) >= 0;
        }

        public static Regex ToRegex(string pattern)
        {
            pattern = pattern.TrimStart('/');
            var sb = new StringBuilder("^");
            var braces = 0;
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                switch (c)
                {
                    case '*':
                        if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                        {
                            i++;
                            if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                            {
                                i++;
                                sb.Append("(?:.*/)?");     // "**/": any folders, or none
                            }
                            else
                            {
                                sb.Append(".*");
                            }
                        }
                        else
                        {
                            sb.Append("[^/]*");
                        }
                        break;
                    case '?':
                        sb.Append("[^/]");
                        break;
                    case '[':
                        var end = pattern.IndexOf(']', i + 2);
                        if (end < 0)
                        {
                            sb.Append(@"\[");
                            break;
                        }
                        var set = pattern.Substring(i + 1, end - i - 1);
                        if (set.StartsWith("!")) set = "^" + set.Substring(1);
                        sb.Append('[').Append(set.Replace(@"\", @"\\")).Append(']');
                        i = end;
                        break;
                    case '{':
                        braces++;
                        sb.Append("(?:");
                        break;
                    case '}':
                        if (braces > 0)
                        {
                            braces--;
                            sb.Append(')');
                        }
                        else
                        {
                            sb.Append(@"\}");
                        }
                        break;
                    case ',':
                        sb.Append(braces > 0 ? "|" : ",");
                        break;
                    case '\\':
                        if (i + 1 < pattern.Length)
                        {
                            sb.Append(Regex.Escape(pattern[++i].ToString()));
                        }
                        break;
                    default:
                        sb.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }
            for (; braces > 0; braces--) sb.Append(')');
            sb.Append('$');
            try
            {
                return new Regex(sb.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException)
            {
                return Nothing;   // e.g. a character class such as [z-a]: matches no file
            }
        }

        private static readonly Regex Nothing = new Regex("(?!)");

        public static bool IsMatch(string pattern, string path)
        {
            return Matches(ToRegex(pattern), path);
        }

        public static IEnumerable<string> Filter(string pattern, IEnumerable<string> paths)
        {
            var regex = ToRegex(pattern);
            return paths.Where(p => Matches(regex, p));
        }

        private static bool Matches(Regex regex, string path)
        {
            try
            {
                return regex.IsMatch(path.TrimStart('/'));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
