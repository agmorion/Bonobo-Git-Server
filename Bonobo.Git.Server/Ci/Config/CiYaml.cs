using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Bonobo.Git.Server.Ci.Config
{
    /// <summary>A problem in a CI file, with where it is.</summary>
    public sealed class CiMessage
    {
        public CiMessage(string file, int line, string text)
        {
            File = file;
            Line = line;
            Text = text;
        }

        public string File { get; }
        /// <summary>1 for the first line; 0 if the message isn't about one place.</summary>
        public int Line { get; }
        public string Text { get; }

        public override string ToString()
        {
            return Line > 0 ? File + ", line " + Line + ": " + Text : (File != null ? File + ": " + Text : Text);
        }
    }

    /// <summary>Stops reading at a problem that leaves nothing sensible to continue with.</summary>
    public sealed class CiConfigException : Exception
    {
        public CiConfigException(CiMessage problem) : base(problem.ToString())
        {
            Problem = problem;
        }

        public CiConfigException(CiNode at, string text) : this(new CiMessage(at?.File, at?.Line ?? 0, text))
        {
        }

        public CiMessage Problem { get; }
    }

    /// <summary>
    /// A YAML value with the file and line it came from.  Nodes are never changed after loading:
    /// merging makes new maps, so a node shared through an alias stays the same everywhere.
    /// </summary>
    public abstract class CiNode
    {
        public string File { get; internal set; }
        public int Line { get; internal set; }
        public int Column { get; internal set; }
        /// <summary>A local tag such as "!reference", or null.</summary>
        public string Tag { get; internal set; }

        /// <summary>Number of nodes when every alias is written out; limits "billion laughs" files.</summary>
        internal long ExpandedSize { get; set; }

        public abstract string KindName { get; }

        internal T Place<T>(CiNode from) where T : CiNode
        {
            File = from.File;
            Line = from.Line;
            Column = from.Column;
            return (T)this;
        }
    }

    public sealed class CiScalar : CiNode
    {
        private static readonly HashSet<string> TrueWords = new HashSet<string> { "true", "True", "TRUE", "yes", "Yes", "YES", "on", "On", "ON" };
        private static readonly HashSet<string> FalseWords = new HashSet<string> { "false", "False", "FALSE", "no", "No", "NO", "off", "Off", "OFF" };
        private static readonly HashSet<string> NullWords = new HashSet<string> { "", "~", "null", "Null", "NULL" };

        public CiScalar(string value, bool plain)
        {
            Value = value;
            Plain = plain;
            ExpandedSize = 1;
        }

        /// <summary>The text as written.</summary>
        public string Value { get; }
        /// <summary>Written without quotes, so true/false/null/numbers have their YAML meaning (YAML 1.1, as GitLab reads it).</summary>
        public bool Plain { get; }

        public override string KindName => IsNull ? "nothing" : "a value";

        public bool IsNull => Plain && NullWords.Contains(Value) && Tag == null;

        /// <summary>True or false for a plain boolean word, else null.</summary>
        public bool? Boolean
        {
            get
            {
                if (!Plain) return null;
                if (TrueWords.Contains(Value)) return true;
                if (FalseWords.Contains(Value)) return false;
                return null;
            }
        }

        public long? Integer
        {
            get
            {
                long n;
                return Plain && long.TryParse(Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) ? n : (long?)null;
            }
        }

        /// <summary>The value as a string the way GitLab turns YAML values into text (booleans become true/false, null nothing).</summary>
        public string Text
        {
            get
            {
                if (IsNull) return null;
                var b = Boolean;
                if (b.HasValue) return b.Value ? "true" : "false";
                return Value;
            }
        }
    }

    public sealed class CiMap : CiNode
    {
        private readonly List<KeyValuePair<string, CiNode>> _entries = new List<KeyValuePair<string, CiNode>>();
        private readonly Dictionary<string, CiScalar> _keyNodes = new Dictionary<string, CiScalar>();

        public CiMap()
        {
            ExpandedSize = 1;
        }

        public override string KindName => "a mapping";

        public IEnumerable<string> Keys => _entries.Select(e => e.Key);
        public IEnumerable<KeyValuePair<string, CiNode>> Entries => _entries;
        public int Count => _entries.Count;

        public bool Has(string key)
        {
            return _entries.Any(e => e.Key == key);
        }

        public CiNode this[string key]
        {
            get { return _entries.FirstOrDefault(e => e.Key == key).Value; }
        }

        /// <summary>Where a key was written (for messages about the key itself).</summary>
        public CiNode KeyNode(string key)
        {
            CiScalar node;
            return _keyNodes.TryGetValue(key, out node) ? node : (CiNode)this[key] ?? this;
        }

        /// <summary>Adds or replaces (keeping the original position in the order, as Ruby hashes do).</summary>
        internal void Set(string key, CiNode value, CiScalar keyNode = null)
        {
            var i = _entries.FindIndex(e => e.Key == key);
            if (i >= 0)
            {
                ExpandedSize -= _entries[i].Value.ExpandedSize;
                _entries[i] = new KeyValuePair<string, CiNode>(key, value);
            }
            else
            {
                _entries.Add(new KeyValuePair<string, CiNode>(key, value));
            }
            ExpandedSize += value.ExpandedSize;
            if (keyNode != null)
            {
                _keyNodes[key] = keyNode;
            }
        }

        internal void Remove(string key)
        {
            var i = _entries.FindIndex(e => e.Key == key);
            if (i >= 0)
            {
                ExpandedSize -= _entries[i].Value.ExpandedSize;
                _entries.RemoveAt(i);
            }
        }

        /// <summary>A shallow copy at the same place.</summary>
        internal CiMap Copy()
        {
            var copy = new CiMap { Tag = Tag }.Place<CiMap>(this);
            foreach (var e in _entries)
            {
                CiScalar k;
                _keyNodes.TryGetValue(e.Key, out k);
                copy.Set(e.Key, e.Value, k);
            }
            return copy;
        }

        internal CiMap Without(params string[] keys)
        {
            var copy = Copy();
            foreach (var k in keys)
            {
                copy.Remove(k);
            }
            return copy;
        }

        /// <summary>
        /// GitLab's deep merge (used by include and extends): mappings are merged key by key,
        /// everything else from <paramref name="over"/> replaces what is in <paramref name="under"/>.
        /// </summary>
        public static CiMap DeepMerge(CiMap under, CiMap over)
        {
            var result = under.Copy().Place<CiMap>(over);
            foreach (var e in over._entries)
            {
                var existing = result[e.Key] as CiMap;
                var incoming = e.Value as CiMap;
                CiScalar k;
                over._keyNodes.TryGetValue(e.Key, out k);
                result.Set(e.Key, existing != null && incoming != null && incoming.Tag == null ? DeepMerge(existing, incoming) : e.Value, k);
            }
            return result;
        }
    }

    public sealed class CiSeq : CiNode
    {
        private readonly List<CiNode> _items = new List<CiNode>();

        public CiSeq()
        {
            ExpandedSize = 1;
        }

        public override string KindName => "a list";

        public IReadOnlyList<CiNode> Items => _items;

        internal void Add(CiNode node)
        {
            _items.Add(node);
            ExpandedSize += node.ExpandedSize;
        }
    }

    /// <summary>Reads YAML into <see cref="CiNode"/>s with YamlDotNet's parser.</summary>
    public static class CiYaml
    {
        /// <summary>Most nodes a file may have with every alias written out.</summary>
        public const long MaximumExpandedSize = 200000;

        public static IList<CiNode> Load(string text, string file, IList<CiMessage> warnings)
        {
            try
            {
                return new Loader(file, warnings).LoadAll(text);
            }
            catch (CiConfigException)
            {
                throw;
            }
            catch (YamlException ex)
            {
                var message = ex.InnerException != null && ex.Message.StartsWith("(") ? ex.InnerException.Message : ex.Message;
                // YamlDotNet puts the position in front: "(Line: 3, Col: 5, Idx: 20) - (...): text"
                var colon = message.IndexOf("): ", StringComparison.Ordinal);
                if (message.StartsWith("(") && colon > 0)
                {
                    message = message.Substring(colon + 3);
                }
                throw new CiConfigException(new CiMessage(file, (int)ex.Start.Line, "not valid YAML: " + message));
            }
        }

        private sealed class Loader
        {
            private readonly string _file;
            private readonly IList<CiMessage> _warnings;
            private readonly Dictionary<string, CiNode> _anchors = new Dictionary<string, CiNode>();
            private readonly HashSet<CiNode> _open = new HashSet<CiNode>();
            private IParser _parser;

            public Loader(string file, IList<CiMessage> warnings)
            {
                _file = file;
                _warnings = warnings;
            }

            public IList<CiNode> LoadAll(string text)
            {
                _parser = new Parser(new StringReader(text ?? ""));
                var documents = new List<CiNode>();
                _parser.Consume<StreamStart>();
                while (_parser.Accept<DocumentStart>(out _))
                {
                    _parser.Consume<DocumentStart>();
                    _anchors.Clear();
                    documents.Add(ReadNode(0));
                    _parser.Consume<DocumentEnd>();
                }
                _parser.Consume<StreamEnd>();
                return documents;
            }

            private T At<T>(T node, ParsingEvent e) where T : CiNode
            {
                node.File = _file;
                node.Line = (int)e.Start.Line;
                node.Column = (int)e.Start.Column;
                return node;
            }

            private void CheckTag(NodeEvent e, CiNode node, bool sequence)
            {
                if (e.Tag.IsEmpty) return;
                var tag = e.Tag.Value;
                if (tag.StartsWith("tag:yaml.org,2002:", StringComparison.Ordinal))
                {
                    return;   // !!str, !!int, ...: standard tags
                }
                if (tag == "!reference" && sequence)
                {
                    node.Tag = tag;
                    return;
                }
                throw new CiConfigException(node, tag == "!reference"
                    ? "!reference must be followed by a list, for example !reference [.setup, script]"
                    : "unknown YAML tag " + tag + " (only !reference is supported)");
            }

            private void Remember(NodeEvent e, CiNode node)
            {
                if (!e.Anchor.IsEmpty)
                {
                    _anchors[e.Anchor.Value] = node;
                }
            }

            private CiNode ReadNode(int depth)
            {
                if (depth > 100)
                {
                    throw new CiConfigException(new CiMessage(_file, (int)_parser.Current.Start.Line, "nested too deeply"));
                }
                AnchorAlias alias;
                if (_parser.TryConsume(out alias))
                {
                    CiNode target;
                    if (!_anchors.TryGetValue(alias.Value.Value, out target))
                    {
                        throw new CiConfigException(new CiMessage(_file, (int)alias.Start.Line, "unknown alias *" + alias.Value.Value));
                    }
                    if (_open.Contains(target))
                    {
                        throw new CiConfigException(new CiMessage(_file, (int)alias.Start.Line, "alias *" + alias.Value.Value + " refers to a value that contains it"));
                    }
                    return target;
                }

                Scalar scalar;
                if (_parser.TryConsume(out scalar))
                {
                    var node = At(new CiScalar(scalar.Value, scalar.Style == ScalarStyle.Plain && scalar.Tag.IsEmpty), scalar);
                    CheckTag(scalar, node, false);
                    Remember(scalar, node);
                    return node;
                }

                SequenceStart seqStart;
                if (_parser.TryConsume(out seqStart))
                {
                    var seq = At(new CiSeq(), seqStart);
                    CheckTag(seqStart, seq, true);
                    Remember(seqStart, seq);
                    _open.Add(seq);
                    while (!_parser.TryConsume<SequenceEnd>(out _))
                    {
                        seq.Add(ReadNode(depth + 1));
                        CheckSize(seq);
                    }
                    _open.Remove(seq);
                    return seq;
                }

                var mapStart = _parser.Consume<MappingStart>();
                var map = At(new CiMap(), mapStart);
                CheckTag(mapStart, map, false);
                Remember(mapStart, map);
                _open.Add(map);
                var merges = new List<CiMap>();
                while (!_parser.TryConsume<MappingEnd>(out _))
                {
                    var keyEvent = _parser.Current;
                    var key = ReadNode(depth + 1) as CiScalar;
                    if (key == null)
                    {
                        throw new CiConfigException(new CiMessage(_file, (int)keyEvent.Start.Line, "a key must be a plain value, not a list or mapping"));
                    }
                    var value = ReadNode(depth + 1);
                    if (key.Plain && key.Value == "<<")
                    {
                        merges.AddRange(MergeSources(value));
                        continue;
                    }
                    var name = key.Text ?? "";
                    if (map.Has(name))
                    {
                        _warnings.Add(new CiMessage(_file, key.Line, "\"" + name + "\" appears twice in the same mapping; the last one is used"));
                    }
                    map.Set(name, value, key);
                    CheckSize(map);
                }
                // YAML merge keys: keys written in the mapping win; among merged mappings, earlier ones win.
                foreach (var source in merges)
                {
                    foreach (var e in source.Entries)
                    {
                        if (!map.Has(e.Key))
                        {
                            map.Set(e.Key, e.Value);
                        }
                    }
                }
                CheckSize(map);
                _open.Remove(map);
                return map;
            }

            private IEnumerable<CiMap> MergeSources(CiNode value)
            {
                var single = value as CiMap;
                if (single != null)
                {
                    return new[] { single };
                }
                var list = value as CiSeq;
                if (list != null && list.Items.All(i => i is CiMap))
                {
                    return list.Items.Cast<CiMap>();
                }
                throw new CiConfigException(value, "<< must be followed by a mapping or a list of mappings");
            }

            private void CheckSize(CiNode node)
            {
                if (node.ExpandedSize > MaximumExpandedSize)
                {
                    throw new CiConfigException(node, "the file is too large once its aliases are expanded (more than " + MaximumExpandedSize + " values)");
                }
            }
        }

        /// <summary>A node as JSON, for values passed to the runner unchanged (image, services, cache).</summary>
        public static JToken ToJson(CiNode node)
        {
            var scalar = node as CiScalar;
            if (scalar != null)
            {
                if (scalar.IsNull) return JValue.CreateNull();
                var b = scalar.Boolean;
                if (b.HasValue) return new JValue(b.Value);
                var n = scalar.Integer;
                if (n.HasValue) return new JValue(n.Value);
                return new JValue(scalar.Value);
            }
            var seq = node as CiSeq;
            if (seq != null)
            {
                return new JArray(seq.Items.Select(ToJson));
            }
            var map = (CiMap)node;
            var obj = new JObject();
            foreach (var e in map.Entries)
            {
                obj[e.Key] = ToJson(e.Value);
            }
            return obj;
        }
    }
}
