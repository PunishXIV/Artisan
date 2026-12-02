using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using System;
using System.Numerics;

namespace Artisan.UI;

/// <summary>
///     Design tokens: a dark, flat neutral palette with a single accent colour,
///     plus spacing and rounding scales. Values are unscaled; use <see cref="Px(float)"/>
///     when feeding them to ImGui.
/// </summary>
internal static class Theme {
    private static Vector4 Hex(uint rgb, float a = 1f) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        a);

    // Surfaces (darkest -> lightest)
    public static readonly Vector4 Bg = Hex(0x151515);
    public static readonly Vector4 Sidebar = Hex(0x0F0F0F);
    public static readonly Vector4 Surface = Hex(0x1C1C1C);
    public static readonly Vector4 SurfaceHover = Hex(0x242424);
    public static readonly Vector4 SurfaceActive = Hex(0x2C2C2C);

    public static readonly Vector4 Border = Hex(0x2B2B2B);
    public static readonly Vector4 BorderStrong = Hex(0x404040);

    // Inputs are inset (darker than their surroundings), buttons are raised grey.
    public static readonly Vector4 Input = Hex(0x0F0F0F);
    public static readonly Vector4 InputHover = Hex(0x171717);
    public static readonly Vector4 InputActive = Hex(0x1F1F1F);
    public static readonly Vector4 ButtonBg = Hex(0x2E2E2E);
    public static readonly Vector4 ButtonHover = Hex(0x383838);
    public static readonly Vector4 ButtonActive = Hex(0x424242);

    public static readonly Vector4 Text = Hex(0xEDEDED);
    public static readonly Vector4 TextMuted = Hex(0xA3A3A3);
    public static readonly Vector4 TextFaint = Hex(0x6B6B6B);

    // Status (distinct from the warm accent)
    public static readonly Vector4 Success = Hex(0x3DD68C);
    public static readonly Vector4 Warning = Hex(0xF5C542);
    public static readonly Vector4 Danger = Hex(0xE5484D);
    public static readonly Vector4 Info = Hex(0x6EA2F7);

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

    private static AccentColours Set {
        get {
            var source = P?.Config?.AccentColor ?? DefaultAccent;
            if (source != _source) {
                _source = source;
                _set = Build(source);
            }
            return _set;
        }
    }

    private static AccentColours Build(Vector4 source) {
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
            Vector4.Lerp(accent, Vector4.One, 0.17f) with { W = 1f },
            Vector4.Lerp(accent, new Vector4(0f, 0f, 0f, 1f), 0.10f),
            accent with { W = 0.16f },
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

    public static class Space {
        public const float Xs = 4f, Sm = 8f, Md = 12f, Lg = 16f, Xl = 24f;
    }

    public static class Radius {
        public const float Sm = 4f, Md = 8f, Lg = 12f, Pill = 999f;
    }

    public static float Px(float v) => v * ImGuiHelpers.GlobalScale;
    public static Vector2 Px(float x, float y) => new(x * ImGuiHelpers.GlobalScale, y * ImGuiHelpers.GlobalScale);

    /// <summary>Pushes the theme's colours and style vars; dispose to restore.</summary>
    public static Scope Apply() {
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
        s.Color(ImGuiCol.TableRowBgAlt, new Vector4(1f, 1f, 1f, 0.03f));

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
        s.Var(ImGuiStyleVar.FramePadding, Px(Space.Sm, 5f));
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

    /// <summary>Pushes the theme for a window; call from PreDraw and pair with <see cref="PopForWindow"/> in PostDraw.</summary>
    public static void PushForWindow() => _windowScope ??= Apply();

    /// <summary>Restores what <see cref="PushForWindow"/> pushed. Safe to call when nothing is pushed.</summary>
    public static void PopForWindow() {
        _windowScope?.Dispose();
        _windowScope = null;
    }

    /// <summary>The accent gradient line along the bottom edge of the current window's title bar.</summary>
    public static void TitleBarAccent() {
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(winPos, winPos + winSize, false);
        var y = winPos.Y + ImGui.GetFrameHeight();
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
