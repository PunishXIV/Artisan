using Artisan.Autocraft;
using Artisan.RawInformation;
using Dalamud.Game;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace Artisan.Resources
{
    /// <summary>
    /// Selects which language of the *Strings.resx files is used. The files without a language suffix
    /// (English) are the fallback for anything untranslated.
    /// </summary>
    internal static class Localization
    {
        /// <summary>
        /// Language code and the name shown in the settings dropdown (always in its own language).
        /// The codes are Dalamud's UI language codes, so "Automatic" can match them directly.
        /// </summary>
        internal static readonly (string Code, string Name)[] SupportedLanguages =
        [
            ("en", "English"),
            ("de", "Deutsch"),
            ("fr", "Français"),
            ("ja", "日本語"),
            ("zh", "简体中文"),
            ("tw", "繁體中文"),
            ("ko", "한국어"),
        ];

        /// <summary>The languages whose game data the global client ships, so can be picked for it. The codes are from <see cref="SupportedLanguages"/>.</summary>
        private static readonly (string Code, ClientLanguage Language)[] GlobalGameLanguages =
        [
            ("en", ClientLanguage.English),
            ("de", ClientLanguage.German),
            ("fr", ClientLanguage.French),
            ("ja", ClientLanguage.Japanese),
        ];

        /// <summary>
        /// The entries of <see cref="SupportedLanguages"/> that game data can be shown in. Empty on the regional
        /// clients (Chinese, Korean, Traditional Chinese), which only ship their own language.
        /// </summary>
        internal static IEnumerable<(string Code, string Name)> SupportedGameLanguages
            => IsGlobalClient ? SupportedLanguages.Where(l => GlobalGameLanguages.Any(g => g.Code == l.Code)) : [];

        private static bool IsGlobalClient => GlobalGameLanguages.Any(g => g.Language == Svc.ClientState.ClientLanguage);

        /// <summary>The .NET culture whose resx files hold a language, where it differs from Dalamud's code.</summary>
        private static string CultureNameFor(string code) => code switch
        {
            "zh" => "zh-Hans",
            "tw" => "zh-Hant",
            _ => code,
        };

        /// <summary>
        /// Goes up each time a language is applied. Anything that keeps text or sheet rows, rather than looking them up
        /// as it draws, compares this with the value it last saw to know when to fetch them again.
        /// </summary>
        internal static int Revision { get; private set; }

        /// <summary>True, once, when a language has been applied since <paramref name="seen"/> was last updated here.</summary>
        internal static bool Changed(ref int seen)
        {
            if (seen == Revision)
                return false;
            seen = Revision;
            return true;
        }

        internal static void Init()
        {
            Svc.PluginInterface.LanguageChanged += OnDalamudLanguageChanged;
            Apply();
        }

        internal static void Dispose()
        {
            Svc.PluginInterface.LanguageChanged -= OnDalamudLanguageChanged;
        }

        /// <summary>
        /// Applies the configured languages. Artisan's own text falls back to Dalamud's UI language when none is
        /// configured, and game data falls back to the language of Artisan's own text.
        /// </summary>
        internal static void Apply()
        {
            var code = string.IsNullOrEmpty(P.Config?.Language) ? Svc.PluginInterface.UiLanguage : P.Config.Language;
            var culture = ResolveCulture(code);

            foreach (var property in CultureProperties.Value)
                property.SetValue(null, culture);

            // Reload the cached game sheets so item, action and recipe names match the game data language.
            var sheetLanguage = ResolveSheetLanguage(string.IsNullOrEmpty(P.Config?.GameLanguage) ? code : P.Config.GameLanguage);
            if (LuminaSheets.RecipeSheet is not null && LuminaSheets.Language != sheetLanguage)
            {
                LuminaSheets.Init(sheetLanguage);

                // Name lists built from the sheets at startup need rebuilding in the new language.
                if (ConsumableChecker.Food is not null)
                    ConsumableChecker.Init();
            }

            Revision++;
        }

        /// <summary>
        /// The game language matching <paramref name="code"/>. Regional clients (Chinese, Korean, Traditional Chinese)
        /// only ship their own language, so those always keep the client's language, and the global client keeps its
        /// own language when asked for one it does not ship (Chinese or Korean).
        /// </summary>
        private static ClientLanguage ResolveSheetLanguage(string? code)
        {
            if (IsGlobalClient)
            {
                foreach (var (supported, language) in GlobalGameLanguages)
                {
                    if (string.Equals(supported, code, StringComparison.OrdinalIgnoreCase))
                        return language;
                }
            }

            return Svc.ClientState.ClientLanguage;
        }

        /// <summary>
        /// The Culture property of every generated *Strings class under this namespace, so a newly added
        /// resx file is picked up without having to be listed here.
        /// </summary>
        private static readonly Lazy<PropertyInfo[]> CultureProperties = new(() =>
            typeof(Localization).Assembly.GetTypes()
                .Where(t => t.Namespace is { } ns && ns.StartsWith(typeof(Localization).Namespace!) && t.Name.EndsWith("Strings"))
                .Select(t => t.GetProperty("Culture", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(p => p is not null && p.PropertyType == typeof(CultureInfo) && p.CanWrite)
                .ToArray()!);

        private static void OnDalamudLanguageChanged(string langCode) => Apply();

        private static CultureInfo ResolveCulture(string? code)
        {
            foreach (var (supported, _) in SupportedLanguages)
            {
                if (string.Equals(supported, code, StringComparison.OrdinalIgnoreCase))
                    return CultureInfo.GetCultureInfo(CultureNameFor(supported));
            }

            return CultureInfo.GetCultureInfo("en");
        }
    }
}
