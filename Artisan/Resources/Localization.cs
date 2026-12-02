using Artisan.Autocraft;
using Artisan.RawInformation;
using Dalamud.Game;
using ECommons.DalamudServices;
using System;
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

        /// <summary>The .NET culture whose resx files hold a language, where it differs from Dalamud's code.</summary>
        private static string CultureNameFor(string code) => code switch
        {
            "zh" => "zh-Hans",
            "tw" => "zh-Hant",
            _ => code,
        };

        internal static void Init()
        {
            Svc.PluginInterface.LanguageChanged += OnDalamudLanguageChanged;
            Apply();
        }

        internal static void Dispose()
        {
            Svc.PluginInterface.LanguageChanged -= OnDalamudLanguageChanged;
        }

        /// <summary>Applies the configured language, or Dalamud's UI language when none is configured.</summary>
        internal static void Apply()
        {
            var code = string.IsNullOrEmpty(P.Config?.Language) ? Svc.PluginInterface.UiLanguage : P.Config.Language;
            var culture = ResolveCulture(code);

            foreach (var property in CultureProperties.Value)
                property.SetValue(null, culture);

            // Reload the cached game sheets so item, action and recipe names match the language just applied.
            var sheetLanguage = ResolveSheetLanguage(culture);
            if (LuminaSheets.RecipeSheet is not null && LuminaSheets.Language != sheetLanguage)
            {
                LuminaSheets.Init(sheetLanguage);

                // Name lists built from the sheets at startup need rebuilding in the new language.
                if (ConsumableChecker.Food is not null)
                    ConsumableChecker.Init();
            }
        }

        /// <summary>
        /// The game language matching <paramref name="culture"/>. Regional clients (Chinese, Korean, Traditional Chinese)
        /// only ship their own language, so those always keep the client's language, and the global client keeps its
        /// own language when Artisan is set to a language it does not ship.
        /// </summary>
        private static ClientLanguage ResolveSheetLanguage(CultureInfo culture)
        {
            var client = Svc.ClientState.ClientLanguage;
            if (client is not (ClientLanguage.Japanese or ClientLanguage.English or ClientLanguage.German or ClientLanguage.French))
                return client;

            return culture.TwoLetterISOLanguageName switch
            {
                "ja" => ClientLanguage.Japanese,
                "de" => ClientLanguage.German,
                "fr" => ClientLanguage.French,
                "en" => ClientLanguage.English,
                // Chinese and Korean are not in the global client, so game data stays in the client's own language.
                _ => client,
            };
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
