using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Bonobo.Git.Server.Configuration
{
    /// <summary>
    /// The languages Bonobo has translations for: English and one Resources.&lt;name&gt;.resx each
    /// (App_GlobalResources).  A test checks that every translation has every English string.
    /// Afrikaans (af-ZA) was removed in 7.4.0: it was a pseudo-translation for testing, never real Afrikaans.
    /// </summary>
    public static class SupportedLanguages
    {
        public const string Default = "en-US";

        public static readonly IReadOnlyList<string> Names = new[]
        {
            "en-US", "cs-CZ", "da-DK", "de-DE", "es-ES", "fr-FR", "it-IT", "ja-JP",
            "pl-PL", "pt-BR", "ru-RU", "sv-SE", "tr-TR", "zh-CN", "zh-HK", "zh-TW",
        };

        /// <summary>
        /// For a language without a country (or with another one), the translation to use:
        /// Chinese means Simplified Chinese unless it names Taiwan, Hong Kong, Macau or the Traditional script.
        /// </summary>
        private static readonly Dictionary<string, string> ByLanguage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "en", "en-US" }, { "cs", "cs-CZ" }, { "da", "da-DK" }, { "de", "de-DE" },
            { "es", "es-ES" }, { "fr", "fr-FR" }, { "it", "it-IT" }, { "ja", "ja-JP" }, { "pl", "pl-PL" },
            { "pt", "pt-BR" }, { "ru", "ru-RU" }, { "sv", "sv-SE" }, { "tr", "tr-TR" }, { "zh", "zh-CN" },
            { "zh-Hant", "zh-TW" }, { "zh-Hans", "zh-CN" }, { "zh-MO", "zh-HK" }, { "zh-SG", "zh-CN" },
        };

        public static bool IsSupported(string name)
        {
            return name != null && Names.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The supported languages, for the Settings page: "Deutsch (Deutschland)" and so on, by name.</summary>
        public static IEnumerable<CultureInfo> All()
        {
            return Names.Select(n => new CultureInfo(n));
        }

        /// <summary>
        /// The supported language that best matches a browser's languages (Accept-Language, most
        /// preferred first, possibly with ";q=" weights): the first one that is supported as it is, or
        /// whose language is; null when none is (the caller uses the default).
        /// </summary>
        public static string Match(IEnumerable<string> browserLanguages)
        {
            foreach (var entry in browserLanguages ?? Enumerable.Empty<string>())
            {
                var name = (entry ?? "").Split(';')[0].Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                var exact = Names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
                string mapped;
                // zh-Hant-TW and zh-Hant-HK: the script decides before the country.
                var parts = name.Split('-');
                if (parts.Length >= 2 && ByLanguage.TryGetValue(parts[0] + "-" + parts[1], out mapped))
                {
                    if (parts.Length == 3)
                    {
                        var withCountry = Names.FirstOrDefault(n => string.Equals(n, parts[0] + "-" + parts[2], StringComparison.OrdinalIgnoreCase));
                        if (withCountry != null && (withCountry != "zh-CN" || mapped == "zh-CN"))
                        {
                            return withCountry;
                        }
                    }
                    return mapped;
                }
                if (ByLanguage.TryGetValue(parts[0], out mapped))
                {
                    return mapped;
                }
            }
            return null;
        }
    }
}
