using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using Bonobo.Git.Server.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    /// <summary>
    /// The translations (App_GlobalResources/Resources.&lt;language&gt;.resx) keep up with English: every
    /// string, nothing English no longer has, the same {0} placeholders and HTML tags, and every
    /// language in the project and in the list Settings offers.
    /// </summary>
    [TestClass]
    public class TranslationTest
    {
        private static readonly Regex Placeholder = new Regex(@"\{\d+(:[^}]*)?\}");
        private static readonly Regex Tag = new Regex(@"</?[a-z]+\b[^>]*>", RegexOptions.IgnoreCase);

        private static string ProjectFolder()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Bonobo.Git.Server", "App_GlobalResources")))
            {
                dir = dir.Parent;
            }
            Assert.IsNotNull(dir, "the source tree wasn't found above " + AppDomain.CurrentDomain.BaseDirectory);
            return Path.Combine(dir.FullName, "Bonobo.Git.Server");
        }

        private static Dictionary<string, string> Strings(string file)
        {
            var doc = new XmlDocument();
            doc.Load(file);
            return doc.SelectNodes("/root/data").Cast<XmlElement>()
                .ToDictionary(d => d.GetAttribute("name"), d => d.SelectSingleNode("value")?.InnerText ?? "");
        }

        private static Dictionary<string, string> English()
        {
            return Strings(Path.Combine(ProjectFolder(), "App_GlobalResources", "Resources.resx"));
        }

        private static IEnumerable<KeyValuePair<string, Dictionary<string, string>>> Translations()
        {
            foreach (var file in Directory.GetFiles(Path.Combine(ProjectFolder(), "App_GlobalResources"), "Resources.*.resx").OrderBy(f => f))
            {
                var language = Path.GetFileNameWithoutExtension(file).Substring("Resources.".Length);
                yield return new KeyValuePair<string, Dictionary<string, string>>(language, Strings(file));
            }
        }

        private static string Report(Dictionary<string, List<string>> problems)
        {
            return string.Join(Environment.NewLine, problems.Where(p => p.Value.Count > 0)
                .Select(p => p.Key + ": " + p.Value.Count + " (" + string.Join(", ", p.Value.Take(5)) + (p.Value.Count > 5 ? ", ..." : "") + ")"));
        }

        [TestMethod]
        public void EveryLanguageHasEveryEnglishString()
        {
            var english = English();
            var problems = Translations().ToDictionary(t => t.Key, t => english.Keys.Where(k => !t.Value.ContainsKey(k) || string.IsNullOrWhiteSpace(t.Value[k])).ToList());
            Assert.AreEqual("", Report(problems), "missing translations");
        }

        [TestMethod]
        public void NoLanguageHasStringsEnglishDoesntHave()
        {
            var english = English();
            var problems = Translations().ToDictionary(t => t.Key, t => t.Value.Keys.Where(k => !english.ContainsKey(k)).ToList());
            Assert.AreEqual("", Report(problems), "strings English no longer has");
        }

        [TestMethod]
        public void TranslationsKeepThePlaceholdersAndTags()
        {
            var english = English();
            Func<Regex, string, string> parts = (r, s) => string.Join(" ", r.Matches(s).Cast<Match>().Select(m => m.Value.ToLowerInvariant()).OrderBy(v => v, StringComparer.Ordinal));
            var problems = Translations().ToDictionary(t => t.Key, t => t.Value
                .Where(kv => english.ContainsKey(kv.Key))
                .Where(kv => parts(Placeholder, kv.Value) != parts(Placeholder, english[kv.Key]) || parts(Tag, kv.Value) != parts(Tag, english[kv.Key]))
                .Select(kv => kv.Key).ToList());
            Assert.AreEqual("", Report(problems), "placeholders or HTML tags that differ from English");
        }

        [TestMethod]
        public void EveryLanguageIsInTheProjectAndOffered()
        {
            var files = Translations().Select(t => t.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
            var offered = SupportedLanguages.Names.Where(n => n != SupportedLanguages.Default).OrderBy(n => n, StringComparer.Ordinal).ToList();
            CollectionAssert.AreEqual(files, offered, "Configuration/SupportedLanguages.cs");
            var project = File.ReadAllText(Path.Combine(ProjectFolder(), "Bonobo.Git.Server.csproj"));
            var built = Regex.Matches(project, @"<EmbeddedResource Include=""App_GlobalResources\\Resources\.([a-zA-Z-]+)\.resx""").Cast<Match>()
                .Select(m => m.Groups[1].Value).OrderBy(n => n, StringComparer.Ordinal).ToList();
            CollectionAssert.AreEqual(files, built, "Bonobo.Git.Server.csproj builds every translation");
        }

        [TestMethod]
        public void BrowserLanguagesFindTheirTranslation()
        {
            Assert.AreEqual("de-DE", SupportedLanguages.Match(new[] { "de-DE" }));
            Assert.AreEqual("de-DE", SupportedLanguages.Match(new[] { "de" }), "a language without a country");
            Assert.AreEqual("de-DE", SupportedLanguages.Match(new[] { "de-AT", "en;q=0.5" }), "another country");
            Assert.AreEqual("fr-FR", SupportedLanguages.Match(new[] { "xx-YY", "fr-CA;q=0.8" }), "the first one that matches");
            Assert.AreEqual("pt-BR", SupportedLanguages.Match(new[] { "pt-PT" }));
            Assert.AreEqual("zh-CN", SupportedLanguages.Match(new[] { "zh" }));
            Assert.AreEqual("zh-TW", SupportedLanguages.Match(new[] { "zh-TW" }));
            Assert.AreEqual("zh-TW", SupportedLanguages.Match(new[] { "zh-Hant" }));
            Assert.AreEqual("zh-TW", SupportedLanguages.Match(new[] { "zh-Hant-TW" }));
            Assert.AreEqual("zh-HK", SupportedLanguages.Match(new[] { "zh-Hant-HK" }));
            Assert.AreEqual("zh-HK", SupportedLanguages.Match(new[] { "zh-MO" }));
            Assert.AreEqual("zh-CN", SupportedLanguages.Match(new[] { "zh-Hans-CN" }));
            Assert.AreEqual("en-US", SupportedLanguages.Match(new[] { "en-GB" }));
            Assert.IsNull(SupportedLanguages.Match(new[] { "xx" }));
            Assert.IsNull(SupportedLanguages.Match(new[] { "af-ZA" }), "Afrikaans was a pseudo-translation and was removed: English");
            Assert.IsNull(SupportedLanguages.Match(null));
        }
    }
}
