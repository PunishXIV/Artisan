using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Numerics;

namespace Artisan.UI;

/// <summary>
///     Design tokens: a flat neutral palette (dark, or light when <see cref="Configuration.LightMode"/> is on) with a single accent colour,
///     plus spacing and rounding scales. Values are unscaled; use <see cref="Px(float)"/>
///     when feeding them to ImGui.
/// </summary>
internal static class Theme {
    private static Vector4 Hex(uint rgb, float a = 1f) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        a);

    /// <summary>Whether the light palette is in use.</summary>
    public static bool IsLight => P?.Config?.LightMode ?? false;

    private sealed record Palette(
        Vector4 Bg, Vector4 Sidebar, Vector4 Surface, Vector4 SurfaceHover, Vector4 SurfaceActive,
        Vector4 Border, Vector4 BorderStrong,
        Vector4 Input, Vector4 InputHover, Vector4 InputActive,
        Vector4 ButtonBg, Vector4 ButtonHover, Vector4 ButtonActive,
        Vector4 Text, Vector4 TextMuted, Vector4 TextFaint, Vector4 TextStrong,
        Vector4 Success, Vector4 Warning, Vector4 Danger, Vector4 Info,
        Vector4 RowAlt);

    // Surfaces run darkest -> lightest. Inputs are inset (darker than their surroundings), buttons are raised grey.
    private static readonly Palette DarkPalette = new(
        Bg: Hex(0x151515), Sidebar: Hex(0x0F0F0F), Surface: Hex(0x1C1C1C), SurfaceHover: Hex(0x242424), SurfaceActive: Hex(0x2C2C2C),
        Border: Hex(0x2B2B2B), BorderStrong: Hex(0x404040),
        Input: Hex(0x0F0F0F), InputHover: Hex(0x171717), InputActive: Hex(0x1F1F1F),
        ButtonBg: Hex(0x2E2E2E), ButtonHover: Hex(0x383838), ButtonActive: Hex(0x424242),
        Text: Hex(0xEDEDED), TextMuted: Hex(0xA3A3A3), TextFaint: Hex(0x6B6B6B), TextStrong: Hex(0xFFFFFF),
        Success: Hex(0x3DD68C), Warning: Hex(0xF5C542), Danger: Hex(0xE5484D), Info: Hex(0x6EA2F7),
        RowAlt: new Vector4(1f, 1f, 1f, 0.03f));

    // The same structure inverted: surfaces lightest, inputs a touch darker than the page, status colours deepened
    // so they stay readable on white.
    private static readonly Palette LightPalette = new(
        Bg: Hex(0xFAFAFA), Sidebar: Hex(0xF0F0F0), Surface: Hex(0xFFFFFF), SurfaceHover: Hex(0xF0F0F0), SurfaceActive: Hex(0xE6E6E6),
        Border: Hex(0xE2E2E2), BorderStrong: Hex(0xCCCCCC),
        Input: Hex(0xF2F2F2), InputHover: Hex(0xEBEBEB), InputActive: Hex(0xE3E3E3),
        ButtonBg: Hex(0xE4E4E4), ButtonHover: Hex(0xD9D9D9), ButtonActive: Hex(0xCECECE),
        Text: Hex(0x1A1A1A), TextMuted: Hex(0x5E5E5E), TextFaint: Hex(0x949494), TextStrong: Hex(0x000000),
        Success: Hex(0x16884F), Warning: Hex(0xA86A0C), Danger: Hex(0xCC2F36), Info: Hex(0x2A64C9),
        RowAlt: new Vector4(0f, 0f, 0f, 0.03f));

    private static Palette Pal => IsLight ? LightPalette : DarkPalette;

    public static Vector4 Bg => Pal.Bg;
    public static Vector4 Sidebar => Pal.Sidebar;
    public static Vector4 Surface => Pal.Surface;
    public static Vector4 SurfaceHover => Pal.SurfaceHover;
    public static Vector4 SurfaceActive => Pal.SurfaceActive;

    public static Vector4 Border => Pal.Border;
    public static Vector4 BorderStrong => Pal.BorderStrong;

    public static Vector4 Input => Pal.Input;
    public static Vector4 InputHover => Pal.InputHover;
    public static Vector4 InputActive => Pal.InputActive;
    public static Vector4 ButtonBg => Pal.ButtonBg;
    public static Vector4 ButtonHover => Pal.ButtonHover;
    public static Vector4 ButtonActive => Pal.ButtonActive;

    public static Vector4 Text => Pal.Text;
    public static Vector4 TextMuted => Pal.TextMuted;
    public static Vector4 TextFaint => Pal.TextFaint;
    /// <summary>Text pushed furthest from the background, for emphasis on hover.</summary>
    public static Vector4 TextStrong => Pal.TextStrong;

    // Status (distinct from the warm accent)
    public static Vector4 Success => Pal.Success;
    public static Vector4 Warning => Pal.Warning;
    public static Vector4 Danger => Pal.Danger;
    public static Vector4 Info => Pal.Info;

    /// <summary>Fixed dark and light inks for content drawn on a colour of its own (an accent, an icon), whatever the theme.</summary>
    public static readonly Vector4 Ink = Hex(0x151515);
    public static readonly Vector4 Paper = Hex(0xEDEDED);

    /// <summary>Ink or paper, whichever reads better on <paramref name="background"/>.</summary>
    public static Vector4 OnColour(Vector4 background, float darkAbove = 0.3f) => Luminance(background) > darkAbove ? Ink : Paper;

    /// <summary>
    ///     A colour picked for a dark background, deepened in the light theme until it reads on white.
    ///     Unchanged in the dark theme.
    /// </summary>
    public static Vector4 Readable(Vector4 c) {
        if (!IsLight) return c;
        var black = new Vector4(0f, 0f, 0f, c.W);
        for (var i = 0; i < 12 && Luminance(c) > 0.18f; i++)
            c = Vector4.Lerp(c, black, 0.12f);
        return c;
    }

    // Accent
    public static readonly Vector4 DefaultAccent = Hex(0xFF7358);
    public static readonly Vector4[] AccentPresets = [
        DefaultAccent, Hex(0x4C9AFF), Hex(0x3DD68C), Hex(0xA78BFA), Hex(0xF5B83D), Hex(0xFF6FB5),
    ];

    public static Vector4 Accent => Set.Accent;
    public static Vector4 AccentHover => Set.Hover;
    public static Vector4 AccentSoft => Set.Soft;
    public static Vector4 AccentFrom => Set.From;
    public static Vector4 AccentTo => Set.To;

    private readonly record struct AccentColours(
        Vector4 Accent, Vector4 Hover, Vector4 Active, Vector4 Soft, Vector4 From, Vector4 To);

    private static Vector4 _source = new(-1f);
    private static AccentColours _set;
    private static bool _builtLight;

    private static AccentColours Set {
        get {
            var source = P?.Config?.AccentColor ?? DefaultAccent;
            var light = IsLight;
            if (source != _source || light != _builtLight) {
                _source = source;
                _builtLight = light;
                _set = Build(source, light);
            }
            return _set;
        }
    }

    private static AccentColours Build(Vector4 source, bool light) {
        var accent = new Vector4(source.X, source.Y, source.Z, 1f);
        var from = Hex(0xFF9543);
        var to = Hex(0xFF516E);
        if (accent != DefaultAccent) {
            ToHsv(accent, out var h, out var s, out var v);
            from = FromHsv(h + 17f, s, v);
            to = FromHsv(h - 20f, s, v);
        }
        return new AccentColours(
            accent,
            // Hover moves away from the background: lighter on dark, deeper on light
            (light ? Vector4.Lerp(accent, new Vector4(0f, 0f, 0f, 1f), 0.12f) : Vector4.Lerp(accent, Vector4.One, 0.17f)) with { W = 1f },
            Vector4.Lerp(accent, new Vector4(0f, 0f, 0f, 1f), 0.10f),
            accent with { W = light ? 0.20f : 0.16f },
            from, to);
    }

    private static void ToHsv(Vector4 c, out float h, out float s, out float v) {
        var max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        var min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        var d = max - min;
        v = max;
        s = max <= 0f ? 0f : d / max;
        if (d <= 0f) h = 0f;
        else if (max == c.X) h = 60f * (((c.Y - c.Z) / d) % 6f);
        else if (max == c.Y) h = 60f * (((c.Z - c.X) / d) + 2f);
        else h = 60f * (((c.X - c.Y) / d) + 4f);
        if (h < 0f) h += 360f;
    }

    private static Vector4 FromHsv(float h, float s, float v) {
        h = ((h % 360f) + 360f) % 360f;
        var c = v * s;
        var x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
        var m = v - c;
        var (r, g, b) = (int)(h / 60f) switch {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return new Vector4(r + m, g + m, b + m, 1f);
    }

    public static Vector4 Lerp(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, Math.Clamp(t, 0f, 1f));

    /// <summary>Relative luminance (WCAG): 0 for black to 1 for white.</summary>
    public static float Luminance(Vector4 c) {
        static float Channel(float v) => v <= 0.03928f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        return 0.2126f * Channel(c.X) + 0.7152f * Channel(c.Y) + 0.0722f * Channel(c.Z);
    }

    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);

    /// <summary>The UI spacing chosen in settings. Comfortable is the original spacing.</summary>
    public static UiSpacing Spacing => P?.Config?.UiSpacing ?? UiSpacing.Comfortable;

    /// <summary>How much <see cref="Space"/> (gaps and padding) shrinks at the current UI spacing.</summary>
    public static float SpaceScale => Spacing switch {
        UiSpacing.Compact => 0.7f,
        UiSpacing.Dense => 0.5f,
        _ => 1f,
    };

    /// <summary>How much hand-drawn rows, tiles and their icons shrink at the current UI spacing.</summary>
    public static float RowScale => Spacing switch {
        UiSpacing.Compact => 0.85f,
        UiSpacing.Dense => 0.72f,
        _ => 1f,
    };

    /// <summary>Gaps and padding, unscaled. They shrink with <see cref="Spacing"/>.</summary>
    public static class Space {
        public static float Xs => 4f * SpaceScale;
        public static float Sm => 8f * SpaceScale;
        public static float Md => 12f * SpaceScale;
        public static float Lg => 16f * SpaceScale;
        public static float Xl => 24f * SpaceScale;
    }

    public static class Radius {
        public const float Sm = 4f, Md = 8f, Lg = 12f, Pill = 999f;
    }

    public static float Px(float v) => v * ImGuiHelpers.GlobalScale;

    /// <summary>
    ///     The scaled height of a hand-drawn row, tile or icon, shrunk with <see cref="Spacing"/> but never
    ///     below <paramref name="min"/> (already scaled), so what is drawn inside still fits.
    /// </summary>
    public static float Row(float v, float min = 0f) => MathF.Max(Px(v) * RowScale, min);

    /// <summary>A one-line row: <see cref="Row"/> that always fits a line of text (or a badge) with a little room.</summary>
    public static float LineRow(float v) => Row(v, TextLines(1) + Px(6f));

    /// <summary>A two-line row: <see cref="Row"/> that always fits two lines <paramref name="gap"/> apart with a little room.</summary>
    public static float TwoLineRow(float v, float gap = 2f) => Row(v, TextLines(2, gap) + Px(8f));

    /// <summary>The height of <paramref name="lines"/> lines of text stacked <paramref name="gap"/> (scaled) apart.</summary>
    public static float TextLines(int lines, float gap = 2f) =>
        ImGui.GetTextLineHeight() * lines + Px(gap) * Math.Max(0, lines - 1);
    public static Vector2 Px(float x, float y) => new(x * ImGuiHelpers.GlobalScale, y * ImGuiHelpers.GlobalScale);

    /// <summary>The theme's frame padding, which follows the UI spacing setting.</summary>
    private static Vector2 FramePadding => Px(Space.Sm, Spacing switch { UiSpacing.Compact => 4f, UiSpacing.Dense => 2f, _ => 5f });

    /// <summary>
    ///     Pushes the theme's colours and style vars; dispose to restore. Without <paramref name="framePadding"/>,
    ///     frames keep the padding they had, for <see cref="PushForWindow"/> (see there).
    /// </summary>
    public static Scope Apply(bool framePadding = true) {
        var s = new Scope();

        s.Color(ImGuiCol.WindowBg, Bg);
        s.Color(ImGuiCol.ChildBg, Vector4.Zero);
        s.Color(ImGuiCol.PopupBg, Surface);
        s.Color(ImGuiCol.Border, BorderStrong);
        s.Color(ImGuiCol.BorderShadow, Vector4.Zero);
        s.Color(ImGuiCol.Text, Text);
        s.Color(ImGuiCol.TextDisabled, TextFaint);
        s.Color(ImGuiCol.TextSelectedBg, AccentSoft);
        s.Color(ImGuiCol.TitleBg, Sidebar);
        s.Color(ImGuiCol.TitleBgActive, Sidebar);
        s.Color(ImGuiCol.TitleBgCollapsed, Sidebar);
        s.Color(ImGuiCol.MenuBarBg, Sidebar);

        s.Color(ImGuiCol.FrameBg, Input);
        s.Color(ImGuiCol.FrameBgHovered, InputHover);
        s.Color(ImGuiCol.FrameBgActive, InputActive);
        s.Color(ImGuiCol.CheckMark, Accent);
        s.Color(ImGuiCol.SliderGrab, Accent);
        s.Color(ImGuiCol.SliderGrabActive, AccentHover);

        s.Color(ImGuiCol.Button, ButtonBg);
        s.Color(ImGuiCol.ButtonHovered, ButtonHover);
        s.Color(ImGuiCol.ButtonActive, ButtonActive);
        s.Color(ImGuiCol.Header, AccentSoft);
        s.Color(ImGuiCol.HeaderHovered, SurfaceHover);
        s.Color(ImGuiCol.HeaderActive, SurfaceActive);
        s.Color(ImGuiCol.Separator, Border);
        s.Color(ImGuiCol.SeparatorHovered, BorderStrong);
        s.Color(ImGuiCol.SeparatorActive, Accent);
        s.Color(ImGuiCol.ResizeGrip, Border);
        s.Color(ImGuiCol.ResizeGripHovered, BorderStrong);
        s.Color(ImGuiCol.ResizeGripActive, Accent);

        s.Color(ImGuiCol.Tab, Vector4.Zero);
        s.Color(ImGuiCol.TabHovered, SurfaceHover);
        s.Color(ImGuiCol.TabActive, AccentSoft);
        s.Color(ImGuiCol.TabUnfocused, Vector4.Zero);
        s.Color(ImGuiCol.TabUnfocusedActive, AccentSoft);

        s.Color(ImGuiCol.TableHeaderBg, Surface);
        s.Color(ImGuiCol.TableBorderStrong, BorderStrong);
        s.Color(ImGuiCol.TableBorderLight, Border);
        s.Color(ImGuiCol.TableRowBg, Vector4.Zero);
        s.Color(ImGuiCol.TableRowBgAlt, Pal.RowAlt);

        s.Color(ImGuiCol.ScrollbarBg, Vector4.Zero);
        s.Color(ImGuiCol.ScrollbarGrab, BorderStrong);
        s.Color(ImGuiCol.ScrollbarGrabHovered, TextFaint);
        s.Color(ImGuiCol.ScrollbarGrabActive, TextMuted);
        s.Color(ImGuiCol.NavHighlight, Accent);

        s.Var(ImGuiStyleVar.FrameRounding, Px(Radius.Sm));
        s.Var(ImGuiStyleVar.GrabRounding, Px(Radius.Sm));
        s.Var(ImGuiStyleVar.ChildRounding, Px(Radius.Md));
        s.Var(ImGuiStyleVar.PopupRounding, Px(Radius.Md));
        s.Var(ImGuiStyleVar.ScrollbarRounding, Px(Radius.Pill));
        s.Var(ImGuiStyleVar.TabRounding, Px(Radius.Sm));
        if (framePadding)
            s.Var(ImGuiStyleVar.FramePadding, FramePadding);
        s.Var(ImGuiStyleVar.ItemSpacing, Px(Space.Sm, Space.Sm));
        s.Var(ImGuiStyleVar.WindowPadding, Px(Space.Lg, Space.Lg));
        s.Var(ImGuiStyleVar.ScrollbarSize, Px(10f));
        s.Var(ImGuiStyleVar.FrameBorderSize, 1f);

        return s;
    }

    /// <summary>Draws a 1.5px accent-gradient divider across the available width.</summary>
    public static void GradientDivider() {
        var p = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = Px(1.5f);
        var dl = ImGui.GetWindowDrawList();
        var from = U32(AccentFrom);
        var to = U32(AccentTo with { W = 0f });
        dl.AddRectFilledMultiColor(p, p + new Vector2(w, h), from, to, to, from);
        ImGui.Dummy(new Vector2(w, h + Px(Space.Xs)));
    }

    private static Scope? _windowScope;

    /// <summary>The frame padding the title bar is laid out with: Dalamud's, from before <see cref="PushForWindow"/>.</summary>
    private static Vector2 _titleFramePadding;

    /// <summary>
    ///     Pushes the theme for a window; call from PreDraw and pair with <see cref="PopForWindow"/> in PostDraw,
    ///     and open <see cref="WindowContent"/> at the top of Draw.
    /// </summary>
    /// <remarks>
    ///     The title bar keeps Dalamud's frame padding, like every other plugin's window: the theme's is pushed by
    ///     <see cref="WindowContent"/> for the contents only. The ImGui Dalamud ships lays out the close and minimize
    ///     buttons by the frame padding alone (no gap between them), and Dalamud's own title bar buttons (the cog,
    ///     the pin menu) by its defaults, so with the theme's wider padding the buttons ran into each other.
    /// </remarks>
    public static void PushForWindow() {
        if (_windowScope != null)
            return;
        _titleFramePadding = ImGui.GetStyle().FramePadding;
        _windowScope = Apply(framePadding: false);
    }

    /// <summary>Gives a themed window's contents the theme's frame padding; dispose at the end of Draw.</summary>
    public static IDisposable WindowContent() => ImRaii.PushStyle(ImGuiStyleVar.FramePadding, FramePadding, _windowScope != null);

    /// <summary>Restores what <see cref="PushForWindow"/> pushed. Safe to call when nothing is pushed.</summary>
    public static void PopForWindow() {
        if (_windowScope == null)
            return;
        _windowScope.Dispose();
        _windowScope = null;
    }

    /// <summary>The accent gradient line along the bottom edge of the current window's title bar.</summary>
    public static void TitleBarAccent() {
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(winPos, winPos + winSize, false);
        // The title bar is laid out with Dalamud's frame padding, not the theme's the contents use
        var y = winPos.Y + ImGui.GetFontSize() + (_windowScope != null ? _titleFramePadding.Y : ImGui.GetStyle().FramePadding.Y) * 2f;
        var from = U32(AccentFrom);
        var to = U32(AccentTo);
        draw.AddRectFilledMultiColor(new Vector2(winPos.X, y), new Vector2(winPos.X + winSize.X, y + Px(2f)), from, to, to, from);
        draw.PopClipRect();
    }

    internal sealed class Scope : IDisposable {
        private int _colors, _vars;

        public void Color(ImGuiCol col, Vector4 value) { ImGui.PushStyleColor(col, value); _colors++; }
        public void Var(ImGuiStyleVar var, float value) { ImGui.PushStyleVar(var, value); _vars++; }
        public void Var(ImGuiStyleVar var, Vector2 value) { ImGui.PushStyleVar(var, value); _vars++; }

        public void Dispose() {
            if (_colors > 0) ImGui.PopStyleColor(_colors);
            if (_vars > 0) ImGui.PopStyleVar(_vars);
        }
    }
}

/// <summary>How tightly Artisan's windows are laid out.</summary>
public enum UiSpacing {
    /// <summary>The original, roomy spacing.</summary>
    Comfortable,
    /// <summary>Tighter gaps and padding, slightly shorter rows.</summary>
    Compact,
    /// <summary>As little space as possible while staying readable.</summary>
    Dense,
}
