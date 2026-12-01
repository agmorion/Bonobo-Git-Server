using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>
    /// A rules:if (or only:variables) expression, GitLab style:
    /// <code>$VAR</code> (set and not empty), <code>$VAR == "text"</code>, <code>!=</code>,
    /// <code>$VAR == null</code>, <code>$VAR =~ /pattern/i</code>, <code>!~</code>, a variable holding
    /// "/pattern/" on the right of =~, <code>&amp;&amp;</code> (binds tighter than <code>||</code>) and parentheses.
    /// Regular expressions use .NET's engine with a one second limit (GitLab uses RE2).
    /// </summary>
    public sealed class CiExpression
    {
        private readonly Node _root;

        private CiExpression(string text, Node root)
        {
            Text = text;
            _root = root;
        }

        public string Text { get; }

        /// <summary>Throws <see cref="FormatException"/> with a readable message for an invalid expression.</summary>
        public static CiExpression Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new FormatException("the expression is empty");
            }
            var parser = new ExpressionParser(Tokenize(text));
            var root = parser.ParseOr();
            if (!parser.AtEnd)
            {
                throw new FormatException("unexpected " + parser.Peek.Describe());
            }
            return new CiExpression(text, root);
        }

        /// <summary>Evaluates with the given variables (a missing variable is null).</summary>
        public bool Evaluate(IReadOnlyDictionary<string, string> variables)
        {
            return Truthy(_root.Evaluate(variables));
        }

        public override string ToString()
        {
            return Text;
        }

        // ---- values: string, null, Pattern, or bool (from comparisons) ----

        private sealed class Pattern
        {
            public Regex Regex;
            public string Source;
        }

        private static bool Truthy(object value)
        {
            if (value is bool) return (bool)value;
            if (value is string) return ((string)value).Length > 0;
            return value is Pattern;
        }

        private static Pattern ParsePattern(string text)
        {
            // "/body/flags"
            if (text == null || text.Length < 2 || text[0] != '/') return null;
            var end = text.LastIndexOf('/');
            if (end <= 0) return null;
            var flags = text.Substring(end + 1);
            var options = RegexOptions.CultureInvariant;
            foreach (var f in flags)
            {
                switch (f)
                {
                    case 'i': options |= RegexOptions.IgnoreCase; break;
                    case 'm': options |= RegexOptions.Multiline; break;
                    case 's': options |= RegexOptions.Singleline; break;
                    case 'x': options |= RegexOptions.IgnorePatternWhitespace; break;
                    default: return null;
                }
            }
            try
            {
                return new Pattern { Source = text, Regex = new Regex(text.Substring(1, end - 1).Replace(@"\/", "/"), options, TimeSpan.FromSeconds(1)) };
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        // ---- syntax tree ----

        private abstract class Node
        {
            public abstract object Evaluate(IReadOnlyDictionary<string, string> variables);
        }

        private sealed class Constant : Node
        {
            public object Value;
            public override object Evaluate(IReadOnlyDictionary<string, string> variables) { return Value; }
        }

        private sealed class Variable : Node
        {
            public string Name;
            public override object Evaluate(IReadOnlyDictionary<string, string> variables)
            {
                string value;
                return variables != null && variables.TryGetValue(Name, out value) ? value : null;
            }
        }

        private sealed class Binary : Node
        {
            public string Op;
            public Node Left, Right;

            public override object Evaluate(IReadOnlyDictionary<string, string> variables)
            {
                switch (Op)
                {
                    case "&&": return Truthy(Left.Evaluate(variables)) && Truthy(Right.Evaluate(variables));
                    case "||": return Truthy(Left.Evaluate(variables)) || Truthy(Right.Evaluate(variables));
                    case "==": return Equal(Left.Evaluate(variables), Right.Evaluate(variables));
                    case "!=": return !Equal(Left.Evaluate(variables), Right.Evaluate(variables));
                    case "=~": return Matches(Left.Evaluate(variables), Right.Evaluate(variables));
                    default: return !Matches(Left.Evaluate(variables), Right.Evaluate(variables));
                }
            }

            private static bool Equal(object a, object b)
            {
                var pa = a as Pattern;
                var pb = b as Pattern;
                if (pa != null) a = pa.Source;
                if (pb != null) b = pb.Source;
                return Equals(a, b);
            }

            private static bool Matches(object value, object pattern)
            {
                var p = pattern as Pattern ?? ParsePattern(pattern as string);
                var s = value as string;
                if (p == null || s == null) return false;
                try
                {
                    return p.Regex.IsMatch(s);
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }
            }
        }

        // ---- tokens ----

        private enum Kind { Variable, String, Pattern, Null, Operator, Open, Close, End }

        private sealed class Token
        {
            public Kind Kind;
            public string Text;
            public object Value;
            public int Position;

            public string Describe()
            {
                return Kind == Kind.End ? "end of the expression" : "\"" + Text + "\" at position " + (Position + 1);
            }
        }

        private static List<Token> Tokenize(string text)
        {
            var tokens = new List<Token>();
            var i = 0;
            while (true)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) break;
                var start = i;
                var c = text[i];
                if (c == '$')
                {
                    i++;
                    string name;
                    if (i < text.Length && text[i] == '{')
                    {
                        var close = text.IndexOf('}', i);
                        if (close < 0) throw new FormatException("missing } after ${ at position " + (start + 1));
                        name = text.Substring(i + 1, close - i - 1);
                        i = close + 1;
                    }
                    else
                    {
                        var nameStart = i;
                        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                        name = text.Substring(nameStart, i - nameStart);
                    }
                    if (!Regex.IsMatch(name, "^[A-Za-z0-9_]+$")) throw new FormatException("invalid variable name at position " + (start + 1));
                    tokens.Add(new Token { Kind = Kind.Variable, Text = text.Substring(start, i - start), Value = name, Position = start });
                }
                else if (c == '"' || c == '\'')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (i < text.Length && text[i] != c)
                    {
                        if (text[i] == '\\' && i + 1 < text.Length && (text[i + 1] == c || text[i + 1] == '\\'))
                        {
                            i++;
                        }
                        sb.Append(text[i]);
                        i++;
                    }
                    if (i >= text.Length) throw new FormatException("unterminated string starting at position " + (start + 1));
                    i++;
                    tokens.Add(new Token { Kind = Kind.String, Text = text.Substring(start, i - start), Value = sb.ToString(), Position = start });
                }
                else if (c == '/')
                {
                    i++;
                    while (i < text.Length && text[i] != '/')
                    {
                        if (text[i] == '\\') i++;
                        i++;
                    }
                    if (i >= text.Length) throw new FormatException("unterminated /pattern/ starting at position " + (start + 1));
                    i++;
                    while (i < text.Length && char.IsLetter(text[i])) i++;
                    var source = text.Substring(start, i - start);
                    var pattern = ParsePattern(source);
                    if (pattern == null) throw new FormatException("invalid regular expression " + source);
                    tokens.Add(new Token { Kind = Kind.Pattern, Text = source, Value = pattern, Position = start });
                }
                else if (i + 1 < text.Length && Array.IndexOf(new[] { "==", "!=", "=~", "!~", "&&", "||" }, text.Substring(i, 2)) >= 0)
                {
                    tokens.Add(new Token { Kind = Kind.Operator, Text = text.Substring(i, 2), Position = start });
                    i += 2;
                }
                else if (c == '(' || c == ')')
                {
                    tokens.Add(new Token { Kind = c == '(' ? Kind.Open : Kind.Close, Text = c.ToString(), Position = start });
                    i++;
                }
                else if (string.CompareOrdinal(text, i, "null", 0, 4) == 0 && (i + 4 == text.Length || !char.IsLetterOrDigit(text[i + 4])))
                {
                    tokens.Add(new Token { Kind = Kind.Null, Text = "null", Position = start });
                    i += 4;
                }
                else
                {
                    var end = i;
                    while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                    throw new FormatException("unexpected \"" + text.Substring(i, end - i) + "\" at position " + (start + 1) + " (values are $VARIABLES, \"strings\", /patterns/ or null)");
                }
            }
            tokens.Add(new Token { Kind = Kind.End, Text = "", Position = text.Length });
            return tokens;
        }

        private sealed class ExpressionParser
        {
            private readonly List<Token> _tokens;
            private int _next;

            public ExpressionParser(List<Token> tokens)
            {
                _tokens = tokens;
            }

            public Token Peek => _tokens[_next];
            public bool AtEnd => Peek.Kind == Kind.End;

            private bool TakeOperator(string op)
            {
                if (Peek.Kind == Kind.Operator && Peek.Text == op)
                {
                    _next++;
                    return true;
                }
                return false;
            }

            public Node ParseOr()
            {
                var left = ParseAnd();
                while (TakeOperator("||"))
                {
                    left = new Binary { Op = "||", Left = left, Right = ParseAnd() };
                }
                return left;
            }

            private Node ParseAnd()
            {
                var left = ParseComparison();
                while (TakeOperator("&&"))
                {
                    left = new Binary { Op = "&&", Left = left, Right = ParseComparison() };
                }
                return left;
            }

            private Node ParseComparison()
            {
                var left = ParsePrimary();
                foreach (var op in new[] { "==", "!=", "=~", "!~" })
                {
                    if (TakeOperator(op))
                    {
                        var at = Peek;
                        var right = ParsePrimary();
                        if ((op == "=~" || op == "!~") && at.Kind == Kind.String && ParsePattern((string)at.Value) == null)
                        {
                            throw new FormatException(op + " needs a /pattern/ on its right, not " + at.Text);
                        }
                        return new Binary { Op = op, Left = left, Right = right };
                    }
                }
                return left;
            }

            private Node ParsePrimary()
            {
                var t = Peek;
                switch (t.Kind)
                {
                    case Kind.Open:
                        _next++;
                        var inner = ParseOr();
                        if (Peek.Kind != Kind.Close) throw new FormatException("missing ) for the ( at position " + (t.Position + 1));
                        _next++;
                        return inner;
                    case Kind.Variable:
                        _next++;
                        return new Variable { Name = (string)t.Value };
                    case Kind.String:
                    case Kind.Pattern:
                        _next++;
                        return new Constant { Value = t.Value };
                    case Kind.Null:
                        _next++;
                        return new Constant { Value = null };
                    default:
                        throw new FormatException("expected a value but found " + t.Describe());
                }
            }
        }
    }
}
