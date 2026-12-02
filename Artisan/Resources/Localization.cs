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
        /// <summary>Language code and the name shown in the settings dropdown (always in its own language).</summary>
        internal static readonly (string Code, string Name)[] SupportedLanguages =
        [
            ("en", "English"),
            ("de", "Deutsch"),
            ("fr", "Français"),
            ("ja", "日本語"),
        ];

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
                    return CultureInfo.GetCultureInfo(supported);
            }

            return CultureInfo.GetCultureInfo("en");
        }
    }
}
