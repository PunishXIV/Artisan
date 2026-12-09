using Dalamud.Interface.ManagedFontAtlas;
using ECommons.DalamudServices;

namespace Artisan.UI;

/// <summary>
///     Larger fonts for headings, built at their own sizes. Drawing the normal font bigger stretches its
///     glyphs and blurs them; these have glyphs made for the size, so they stay sharp. Each follows the
///     font size the player has chosen in Dalamud, and the global UI scale on top of it.
///     Pushed like any other font: <c>using (Fonts.Title.Push())</c>.
///
///     All of them are made together by <see cref="Init"/> when the plugin loads. Each new font rebuilds the
///     plugin's whole font atlas, and swapping a rebuilt atlas in costs a long frame; made one at a time as
///     windows first opened, that meant a stutter for each. Made together, it's one build, before anything shows.
/// </summary>
internal static class Fonts {
    private static IFontHandle? title;
    private static IFontHandle? large;
    private static IFontHandle? largeIcon;

    /// <summary>The default font at 1.35x: a page's name in its header.</summary>
    public static IFontHandle Title => title ??= Default(1.35f);

    /// <summary>The default font at 1.25x: a smaller heading, such as the version in the patch notes.</summary>
    public static IFontHandle Large => large ??= Default(1.25f);

    /// <summary>The icon font at 1.25x: the icon beside a page's name in its header.</summary>
    public static IFontHandle LargeIcon => largeIcon ??= Svc.PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        tk.AddFontAwesomeIconFont(new SafeFontConfig { SizePx = Svc.PluginInterface.UiBuilder.DefaultFontSpec.SizePx * 1.25f })));

    // A negative size is a multiple of the player's chosen font size
    private static IFontHandle Default(float scale) =>
        Svc.PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(-scale)));

    /// <summary>Makes every heading font at once, so the atlas is built a single time.</summary>
    public static void Init() {
        _ = Title;
        _ = Large;
        _ = LargeIcon;
    }

    public static void Dispose() {
        title?.Dispose();
        large?.Dispose();
        largeIcon?.Dispose();
        title = large = largeIcon = null;
    }
}
