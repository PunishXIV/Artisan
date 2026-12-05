using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI;

internal static class Widgets {
    private static readonly Dictionary<uint, float> CardHeights = [];

    /// <summary>
    ///     Begins a filled, rounded, bordered card spanning the available width and
    ///     sizing itself to its content. Dispose the returned scope to close it.
    /// </summary>
    public static CardScope Card(
        string id, float padding = Theme.Space.Md, Vector4? background = null, Vector4? border = null, bool raised = true) =>
        new(id, Theme.Px(padding), background ?? Theme.Surface, border ?? Theme.Border, raised);

    /// <remarks>
    ///     The child window can't size itself to its content, so it opens at the height
    ///     measured last frame. The card (shadow, fill, border) is drawn behind it on
    ///     close at the height just measured, and what follows is shifted by the
    ///     difference, so nothing visibly jumps.
    /// </remarks>
    internal sealed class CardScope : IDisposable {
        private readonly uint _key;
        private readonly float _pad;
        private readonly bool _drawn;
        private readonly bool _raised;
        private readonly Vector4 _bg;
        private readonly Vector4 _border;
        private readonly Vector2 _min;
        private readonly float _width;
        private readonly float _height;

        public CardScope(string id, float pad, Vector4 bg, Vector4 border, bool raised) {
            _pad = pad;
            _raised = raised;
            _bg = bg;
            _border = border;
            var label = $"###card{id}";

            _key = ImGui.GetID(label);
            if (!CardHeights.TryGetValue(_key, out _height))
                _height = CardHeights.Count > 0 ? CardHeights.Values.Average() : Theme.Px(96f);

            _min = ImGui.GetCursorScreenPos();
            _width = ImGui.GetContentRegionAvail().X;

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.Px(Theme.Radius.Md));
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad));

            _drawn = ImGui.BeginChild(label, new Vector2(0, _height), true,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                ImGuiWindowFlags.AlwaysUseWindowPadding);

            // Controls inside the card keep a visible edge against the card fill
            ImGui.PushStyleColor(ImGuiCol.Border, Theme.BorderStrong);
        }

        public void Dispose() {
            var height = _height;
            if (_drawn) {
                height = ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + _pad;
                CardHeights[_key] = height;
            }

            ImGui.PopStyleColor();
            ImGui.EndChild();
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(2);

            var max = _min + new Vector2(_width, height);
            var rounding = Theme.Px(Theme.Radius.Md);
            var draw = ImGui.GetWindowDrawList();
            if (_raised) Shadow(draw, _min, max, rounding);
            draw.AddRectFilled(_min, max, Theme.U32(_bg), rounding);
            draw.AddRect(_min, max, Theme.U32(_border), rounding, ImDrawFlags.None, 1f);
            if (_raised) TopHighlight(draw, _min, max, rounding);

            var delta = height - _height;
            if (Math.Abs(delta) > 0.5f) {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + delta - ImGui.GetStyle().ItemSpacing.Y);
                ImGui.Dummy(Vector2.Zero);
            }
        }
    }

    // Track luminance above which a light knob drops under 2:1 contrast
    private const float KnobDarkAbove = 0.475f;

    /// <summary>A pill on/off switch with an accent-gradient track. True on the frame it changes.</summary>
    public static bool ToggleSwitch(string id, ref bool value) {
        var height = ImGui.GetFrameHeight() * 0.8f;
        var width = height * 1.8f;
        var size = new Vector2(width, height);

        var pos = ImGui.GetCursorScreenPos();
        pos.Y += (ImGui.GetFrameHeight() - height) / 2f;
        ImGui.SetCursorScreenPos(pos);

        var changed = false;
        if (ImGui.InvisibleButton(id, size)) {
            value = !value;
            changed = true;
        }

        var hovered = ImGui.IsItemHovered();
        var focused = HasNavFocus();
        var t = Anim.ForItem(Anim.Selected, value);

        var off = hovered ? Theme.ButtonActive : Theme.ButtonHover;
        var from = Theme.Lerp(off, Theme.AccentFrom, t);
        var to = Theme.Lerp(off, Theme.AccentTo, t);
        if (hovered && t > 0f) {
            from = Theme.Lerp(from, Vector4.One, 0.12f);
            to = Theme.Lerp(to, Vector4.One, 0.12f);
        }

        // A rounded rect can't take a gradient: two end-cap circles plus a gradient rect between them
        var draw = ImGui.GetWindowDrawList();
        var radius = height / 2f;
        var cy = pos.Y + radius;
        draw.AddCircleFilled(new Vector2(pos.X + radius, cy), radius, Theme.U32(from));
        draw.AddCircleFilled(new Vector2(pos.X + width - radius, cy), radius, Theme.U32(to));
        draw.AddRectFilledMultiColor(
            new Vector2(pos.X + radius, pos.Y),
            new Vector2(pos.X + width - radius, pos.Y + height),
            Theme.U32(from), Theme.U32(to), Theme.U32(to), Theme.U32(from));

        var knobR = height / 2f - Theme.Px(2f);
        var knobX = pos.X + height / 2f + (width - height) * t;
        var track = Theme.Lerp(from, to, Math.Clamp((knobX - pos.X) / width, 0f, 1f));
        var lightTrack = Theme.Luminance(track) > KnobDarkAbove ? 1f : 0f;
        draw.AddCircleFilled(new Vector2(knobX, pos.Y + height / 2f), knobR,
            Theme.U32(Theme.Lerp(Theme.Text, Theme.Bg, t * lightTrack)));

        if (focused)
            FocusRing(pos, pos + size, height / 2f);

        return changed;
    }

    /// <summary>
    ///     Drop-in replacement for <c>ImGui.Checkbox(label, ref value)</c>: a <see cref="ToggleSwitch"/>
    ///     followed by the label text. Honours the <c>text###id</c> label convention (only the part
    ///     before <c>##</c> is shown) and toggles when the label text is clicked too.
    /// </summary>
    /// <param name="wrap">
    ///     Wrap the label to the available width. Off by default, like a checkbox: a wrapping label has
    ///     no natural width, which collapses auto-sized windows and table columns.
    /// </param>
    public static bool ToggleSwitchLabeled(string label, ref bool value, bool wrap = false) {
        var split = label.IndexOf("##", StringComparison.Ordinal);
        var text = split >= 0 ? label[..split] : label;
        var id = "##toggle" + (split >= 0 ? label[split..] : label);

        if (text.Length > 0)
            SettingsSearch.Row(text);
        var changed = ToggleSwitch(id, ref value);

        if (text.Length > 0) {
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.AlignTextToFramePadding();
            if (wrap)
                ImGui.TextWrapped(text);
            else
                ImGui.TextUnformatted(text);
            if (ImGui.IsItemClicked()) {
                value = !value;
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        return changed;
    }

    private static Vector2 _navTarget;
    private static bool _navHasTarget;
    private static Vector2 _navPos;
    private static bool _navPlaced;

    /// <summary>
    ///     A sidebar navigation row with a hover tint and a soft accent fill when selected.
    ///     Call <see cref="DrawNavIndicator"/> once after the rows. True on the frame it is clicked.
    /// </summary>
    public static bool NavItem(string id, FontAwesomeIcon icon, string label, bool selected, float width) {
        var height = Theme.Px(34f);
        var size = new Vector2(width, height);
        var pos = ImGui.GetCursorScreenPos();

        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var focused = HasNavFocus();
        var hoverT = Anim.ForItem(Anim.Hover, hovered);
        var selT = Anim.ForItem(Anim.Selected, selected);

        var draw = ImGui.GetWindowDrawList();
        var rounding = Theme.Px(Theme.Radius.Md);
        if (hoverT * (1f - selT) > 0.01f)
            draw.AddRectFilled(pos, pos + size,
                Theme.U32(Theme.SurfaceHover with { W = hoverT * (1f - selT) }), rounding);
        if (selT > 0.01f)
            draw.AddRectFilled(pos, pos + size,
                Theme.U32(Theme.AccentSoft with { W = Theme.AccentSoft.W * selT }), rounding);

        if (selected) {
            _navTarget = pos - ImGui.GetWindowPos();
            _navHasTarget = true;
        }

        var labelColor = Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Accent, selT);
        // Icon (tinted by state), centred in a fixed-width slot so labels line up
        var slot = Theme.Px(22f);
        var glyph = icon.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            var g = ImGui.CalcTextSize(glyph);
            draw.AddText(pos + new Vector2(Theme.Px(Theme.Space.Md) + (slot - g.X) / 2f, (height - g.Y) / 2f),
                Theme.U32(labelColor), glyph);
        }
        draw.AddText(pos + new Vector2(Theme.Px(Theme.Space.Md) + slot + Theme.Px(Theme.Space.Sm), (height - ImGui.GetTextLineHeight()) / 2f),
            Theme.U32(labelColor), label);

        if (focused)
            FocusRing(pos, pos + size, rounding);

        return clicked;
    }

    /// <summary>Draws the gradient bar beside the selected nav row, easing between rows.</summary>
    public static void DrawNavIndicator() {
        if (!_navHasTarget) return;
        _navHasTarget = false;

        if (!_navPlaced) {
            _navPos = _navTarget;
            _navPlaced = true;
        }
        else {
            _navPos += (_navTarget - _navPos) * Anim.Step(22f);
            if (Vector2.Distance(_navPos, _navTarget) < 0.3f) _navPos = _navTarget;
        }

        var rowHeight = Theme.Px(34f);
        var barHeight = rowHeight * 0.5f;
        var p = ImGui.GetWindowPos() + _navPos;
        var top = p.Y + (rowHeight - barHeight) / 2f;
        ImGui.GetWindowDrawList().AddRectFilledMultiColor(
            new Vector2(p.X, top), new Vector2(p.X + Theme.Px(3f), top + barHeight),
            Theme.U32(Theme.AccentFrom), Theme.U32(Theme.AccentFrom),
            Theme.U32(Theme.AccentTo), Theme.U32(Theme.AccentTo));
    }

    private static readonly Dictionary<string, double> ToggleFlashes = [];
    private const float FlashSweep = 0.35f, FlashFade = 0.55f;

    /// <summary>A feature was turned on: its card flashes the accent outline.</summary>
    public static void FlashCard(string key) => ToggleFlashes[key] = ImGui.GetTime();

    /// <summary>
    ///     The accent outline sweeping across the current card (a child window) from left to
    ///     right, then fading out. Call inside the card's scope.
    /// </summary>
    public static void DrawToggleFlash(string key) {
        if (!ToggleFlashes.TryGetValue(key, out var start)) return;
        var t = (float)(ImGui.GetTime() - start);
        if (t >= FlashSweep + FlashFade) {
            ToggleFlashes.Remove(key);
            return;
        }

        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var sweep = 1f - MathF.Pow(1f - Math.Clamp(t / FlashSweep, 0f, 1f), 3f); // ease out
        var alpha = t <= FlashSweep ? 1f : 1f - (t - FlashSweep) / FlashFade;

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(min, new Vector2(min.X + (max.X - min.X) * sweep, max.Y), true);
        GradientOutline(min, max, Theme.Px(Theme.Radius.Md), Theme.Px(2f), alpha);
        draw.PopClipRect();
    }

    /// <summary>A selectable pill used for filters. True when clicked.</summary>
    public static bool Chip(string id, string label, bool selected) {
        var padX = Theme.Px(Theme.Space.Md);
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(textSize.X + padX * 2f, ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();

        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var focused = HasNavFocus();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var hoverT = Anim.ForItem(Anim.Hover, hovered);
        var selT = Anim.ForItem(Anim.Selected, selected);
        var bg = Theme.Lerp(Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT), Theme.AccentSoft, selT);
        var fg = Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Accent, selT);
        var edge = Theme.Lerp(Theme.Border, Theme.Accent with { W = 0.5f }, selT);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, Theme.U32(bg), size.Y / 2f);
        draw.AddRect(pos, pos + size, Theme.U32(edge), size.Y / 2f, ImDrawFlags.None, 1f);
        draw.AddText(pos + new Vector2(padX, (size.Y - textSize.Y) / 2f), Theme.U32(fg), label);

        if (focused) FocusRing(pos, pos + size, size.Y / 2f);
        return clicked;
    }

    /// <summary>The width <see cref="Badge"/> will occupy for this text.</summary>
    public static float BadgeWidth(string text) => ImGui.CalcTextSize(text).X + Theme.Px(Theme.Space.Sm) * 2f;

    /// <summary>A header row with a chevron that flips <paramref name="open"/> when clicked; returns true on click.</summary>
    public static bool ChevronButton(string id, ref bool open) {
        var size = new Vector2(ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        if (clicked) open = !open;
        var hovered = ImGui.IsItemHovered();
        var focused = HasNavFocus();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var hoverT = Anim.ForItem(Anim.Hover, hovered);

        var glyph = (open ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight).ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            var g = ImGui.CalcTextSize(glyph);
            ImGui.GetWindowDrawList().AddText(pos + (size - g) / 2f,
                Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT)), glyph);
        }
        if (focused) FocusRing(pos, pos + size, Theme.Px(Theme.Radius.Sm));
        return clicked;
    }

    private static readonly HashSet<string> OpenSections = [];

    /// <summary>
    ///     A card whose header (accent icon, title, chevron) folds its contents away. Pass an image to
    ///     use it as the icon in place of the glyph. Closed until
    ///     clicked, like a collapsing header. Draw the contents only while <see cref="CollapsibleScope.Open"/>.
    /// </summary>
    /// <param name="forceOpen">Holds the card open or closed for now, whatever the player last chose, without forgetting that choice.</param>
    public static CollapsibleScope CollapsibleCard(string id, FontAwesomeIcon icon, string title, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? image = null, bool? forceOpen = null) =>
        new(id, icon, title, image, forceOpen);

    internal sealed class CollapsibleScope : IDisposable {
        private readonly CardScope _card;
        public bool Open { get; }

        public CollapsibleScope(string id, FontAwesomeIcon icon, string title, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? image, bool? forceOpen = null) {
            _card = new CardScope(id, Theme.Px(Theme.Space.Md), Theme.Surface, Theme.Border, true);

            var open = forceOpen ?? OpenSections.Contains(id);
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
            // While held open or closed the header does nothing, and the player's own choice is left alone
            if (ImGui.InvisibleButton($"###header{id}", size) && forceOpen is null) {
                open = !open;
                if (open) OpenSections.Add(id); else OpenSections.Remove(id);
            }
            var hovered = ImGui.IsItemHovered();
            var focused = HasNavFocus();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);
            var openT = Anim.ForItem(Anim.Selected, open);

            var draw = ImGui.GetWindowDrawList();
            var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            var slot = Theme.Px(22f);
            var x = pos.X;

            var iconColour = Theme.U32(Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Accent, openT));
            if (image is not null && image.Height > 0) {
                // An image in place of the glyph, fitted to the icon slot and tinted like one
                var h = MathF.Min(ImGui.GetTextLineHeight() * 1.15f, size.Y);
                var w = image.Width * (h / image.Height);
                if (w > slot) { h *= slot / w; w = slot; }
                var min = new Vector2(x + (slot - w) / 2f, pos.Y + (size.Y - h) / 2f);
                draw.AddImage(image.Handle, min, min + new Vector2(w, h), Vector2.Zero, Vector2.One, iconColour);
            }
            else {
                var glyph = icon.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                    var g = ImGui.CalcTextSize(glyph);
                    draw.AddText(new Vector2(x + (slot - g.X) / 2f, pos.Y + (size.Y - g.Y) / 2f), iconColour, glyph);
                }
            }
            x += slot + Theme.Px(Theme.Space.Sm);

            draw.AddText(new Vector2(x, textY), Theme.U32(Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Text, openT)), title);

            var chevron = (open ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont)) {
                var g = ImGui.CalcTextSize(chevron);
                draw.AddText(new Vector2(pos.X + size.X - slot + (slot - g.X) / 2f, pos.Y + (size.Y - g.Y) / 2f),
                    Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT)), chevron);
            }

            if (focused) FocusRing(pos, pos + size, Theme.Px(Theme.Radius.Sm));

            if (open) {
                // The accent gradient under the header, fading out to the right
                var p = ImGui.GetCursorScreenPos();
                var w = ImGui.GetContentRegionAvail().X;
                var from = Theme.U32(Theme.AccentFrom);
                var to = Theme.U32(Theme.AccentTo with { W = 0f });
                draw.AddRectFilledMultiColor(p, p + new Vector2(w, Theme.Px(1.5f)), from, to, to, from);
                ImGui.Dummy(new Vector2(w, Theme.Px(1.5f) + Theme.Px(Theme.Space.Xs)));
            }

            Open = open;
            if (open)
                SettingsSearch.BeginBody();
        }

        public void Dispose() {
            // A search row left open ends in this card, where it started
            SettingsSearch.EndRow();
            _card.Dispose();
        }
    }

    /// <summary>A small muted heading for a group of settings, with a hairline running off to the right.</summary>
    public static void GroupLabel(string text) {
        SettingsSearch.Row(text, heading: true);
        ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.Accent);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        var y = pos.Y + size.Y / 2f;
        var start = pos.X + size.X + Theme.Px(Theme.Space.Sm);
        var end = pos.X + ImGui.GetContentRegionAvail().X;
        if (end > start) {
            var line = Theme.U32(Theme.BorderStrong);
            var clear = Theme.U32(Theme.BorderStrong with { W = 0f });
            ImGui.GetWindowDrawList().AddRectFilledMultiColor(new Vector2(start, y), new Vector2(end, y + 1f), line, clear, clear, line);
        }
        ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
    }

    /// <summary>A section title inside a card: an accent icon, the title, and a hairline beneath.</summary>
    public static void SectionHeader(FontAwesomeIcon icon, string title) {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent)) {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(icon.ToIconString());
        }
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        ImGui.Separator();
        ImGui.Spacing();
    }

    /// <summary>
    ///     The banner at the top of a page: the page's icon on an accent tile with a soft glow, its name in
    ///     larger type, what the page is for in muted text beside it, and an accent rule underneath.
    /// </summary>
    public static void PageHeader(FontAwesomeIcon icon, string title, string? intro = null) {
        var draw = ImGui.GetWindowDrawList();
        var tile = Theme.Px(44f);
        var rounding = Theme.Px(Theme.Radius.Md);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(tile);
        var centre = (min + max) / 2f;

        // A glow behind the tile in the two ends of the accent gradient, as behind the logo. The tile sits
        // in the top left corner of the page, where the page's own edge would cut the glow off in a hard
        // line, so the glow is let out past that edge: always to the left, into the gap beside the
        // sidebar, and upwards only until the page is scrolled, so it never trails over what is above.
        {
            const int layers = 6;
            var offset = tile * 0.08f;
            var reach = tile * 0.4f;
            var clipMin = draw.GetClipRectMin();
            var clipMax = draw.GetClipRectMax();
            var spill = reach + offset + 1f;
            var spillUp = MathF.Max(0f, spill - ImGui.GetScrollY());
            draw.PushClipRect(clipMin - new Vector2(spill, spillUp), clipMax, false);
            for (var i = layers; i >= 1; i--) {
                var radius = tile * 0.5f + reach * i / layers;
                var alpha = 0.02f * (1f - (i - 1f) / layers * 0.5f);
                draw.AddCircleFilled(centre + new Vector2(-offset), radius, Theme.U32(Theme.AccentFrom with { W = alpha }), 32);
                draw.AddCircleFilled(centre + new Vector2(offset), radius, Theme.U32(Theme.AccentTo with { W = alpha }), 32);
            }
            draw.PopClipRect();
        }

        draw.AddRectFilled(min, max, Theme.U32(Theme.Sidebar), rounding);
        draw.AddRectFilled(min, max, Theme.U32(Theme.AccentSoft), rounding);
        GradientOutline(min, max, rounding, Theme.Px(1.5f));
        TopHighlight(draw, min, max, rounding);

        var glyph = icon.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            var glyphSize = ImGui.CalcTextSize(glyph) * 1.25f;
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 1.25f, centre - glyphSize / 2f, Theme.U32(Theme.Accent), glyph);
        }

        ImGui.Dummy(new Vector2(tile));
        ImGui.SameLine(0, Theme.Px(Theme.Space.Md));

        ImGui.BeginGroup();
        {
            // The name, larger than body text; drawn by hand since there is only the one font size to hand
            const float titleScale = 1.35f;
            var titleSize = ImGui.CalcTextSize(title) * titleScale;
            var titlePos = ImGui.GetCursorScreenPos();
            // Alone, the name sits level with the middle of the tile
            if (string.IsNullOrEmpty(intro))
                titlePos.Y += MathF.Max(0f, (tile - titleSize.Y) / 2f);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * titleScale, titlePos, Theme.U32(Theme.Text), title);
            ImGui.Dummy(new Vector2(titleSize.X, titlePos.Y - ImGui.GetCursorScreenPos().Y + titleSize.Y));

            if (!string.IsNullOrEmpty(intro)) {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(intro);
                ImGui.PopStyleColor();
            }
        }
        ImGui.EndGroup();

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
        Theme.GradientDivider();
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
    }

    /// <summary>A small rounded label. Draws inline and advances the cursor.</summary>
    public static void Badge(string text, Vector4? color = null) {
        var c = color ?? Theme.Accent;
        var padX = Theme.Px(Theme.Space.Sm);
        var padY = Theme.Px(2f);
        var textSize = ImGui.CalcTextSize(text);
        var size = new Vector2(textSize.X + padX * 2f, textSize.Y + padY * 2f);

        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, Theme.U32(c with { W = 0.16f }), size.Y / 2f);
        draw.AddText(pos + new Vector2(padX, padY), Theme.U32(c), text);

        ImGui.Dummy(size);
    }

    /// <summary>
    ///     True when the item just submitted has keyboard or gamepad focus and navigation
    ///     highlighting is showing. Call it straight after the widget's InvisibleButton.
    /// </summary>
    public static bool HasNavFocus() => ImGui.IsItemFocused() && ImGui.GetIO().NavVisible;

    /// <summary>The ring drawn around a hand-drawn widget that has keyboard focus.</summary>
    public static void FocusRing(Vector2 min, Vector2 max, float rounding) {
        var grow = new Vector2(Theme.Px(1f));
        GradientOutline(min - grow, max + grow, rounding + Theme.Px(1f), Theme.Px(2f));
    }

    private static readonly List<Vector2> OutlinePoints = [];

    /// <summary>
    ///     The points of a rounded rectangle, clockwise from the top-left corner, with the straight
    ///     edges cut into pieces about <paramref name="spacing"/> long so each can be coloured on its own.
    ///     The list is reused: read it before asking for another.
    /// </summary>
    private static List<Vector2> RoundedPath(Vector2 min, Vector2 max, float r, float spacing) {
        var points = OutlinePoints;
        points.Clear();

        void Arc(Vector2 centre, float fromDeg) {
            const int steps = 6;
            for (var i = 0; i <= steps; i++) {
                var a = (fromDeg + 90f * i / steps) * MathF.PI / 180f;
                points.Add(centre + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r);
            }
        }

        void Edge(Vector2 from, Vector2 to) {
            var count = Math.Max(1, (int)(Vector2.Distance(from, to) / spacing));
            for (var i = 1; i < count; i++)
                points.Add(Vector2.Lerp(from, to, i / (float)count));
        }

        var tl = new Vector2(min.X + r, min.Y + r);
        var tr = new Vector2(max.X - r, min.Y + r);
        var br = new Vector2(max.X - r, max.Y - r);
        var bl = new Vector2(min.X + r, max.Y - r);

        Arc(tl, 180f);
        Edge(new Vector2(tl.X, min.Y), new Vector2(tr.X, min.Y));
        Arc(tr, 270f);
        Edge(new Vector2(max.X, tr.Y), new Vector2(max.X, br.Y));
        Arc(br, 0f);
        Edge(new Vector2(br.X, max.Y), new Vector2(bl.X, max.Y));
        Arc(bl, 90f);
        Edge(new Vector2(min.X, bl.Y), new Vector2(min.X, tl.Y));

        return points;
    }

    /// <summary>
    ///     A rounded outline in the accent gradient (left to right), built from short
    ///     segments coloured by position. Draws nothing when alpha is near zero.
    /// </summary>
    public static void GradientOutline(Vector2 min, Vector2 max, float rounding, float thickness, float alpha = 1f) {
        if (alpha < 0.01f) return;

        var half = thickness / 2f;
        min += new Vector2(half);
        max -= new Vector2(half);
        var width = Math.Max(1f, max.X - min.X);
        var r = Math.Clamp(rounding - half, 0f, Math.Max(0f, Math.Min(max.X - min.X, max.Y - min.Y) / 2f));

        var points = RoundedPath(min, max, r, Theme.Px(10f));

        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i < points.Count; i++) {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            var colour = Theme.U32(Vector4.Lerp(Theme.AccentFrom, Theme.AccentTo,
                Math.Clamp(((a.X + b.X) / 2f - min.X) / width, 0f, 1f)) with { W = alpha });
            draw.PathLineTo(a);
            draw.PathLineTo(b);
            draw.PathStroke(colour, ImDrawFlags.None, thickness);
        }
    }

    private static int _helpMarkerFrame = -1;
    private static int _helpMarkerCounter;

    /// <summary>
    ///     A "(?)" marker after the previous item with a tooltip that also shows on keyboard
    ///     focus, so it can be read without a mouse.
    /// </summary>
    public static void HelpMarker(string text) {
        ImGui.SameLine();

        var glyph = FontAwesomeIcon.QuestionCircle.ToIconString();
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            glyphSize = ImGui.CalcTextSize(glyph);

        // Identical help text can appear twice in one window; number the markers
        var frame = ImGui.GetFrameCount();
        if (frame != _helpMarkerFrame) {
            _helpMarkerFrame = frame;
            _helpMarkerCounter = 0;
        }
        ImGui.PushID(_helpMarkerCounter++);

        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##helpMarker", new Vector2(glyphSize.X, ImGui.GetTextLineHeight()));
        var hovered = ImGui.IsItemHovered();
        var focused = HasNavFocus();
        ImGui.PopID();

        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.GetWindowDrawList().AddText(pos,
                Theme.U32(hovered || focused ? Theme.Lerp(Theme.TextMuted, Theme.Text, 0.5f) : Theme.TextMuted), glyph);

        if (focused)
            FocusRing(pos, pos + new Vector2(glyphSize.X, ImGui.GetTextLineHeight()), Theme.Px(Theme.Radius.Sm));

        if (hovered || focused) {
            using (ImRaii.Tooltip())
            using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 35f))
                ImGui.TextUnformatted(text);
        }
    }

    private static bool _searchFocusRequested;

    /// <summary>Ask the next search box drawn to take keyboard focus (e.g. on Ctrl+F).</summary>
    public static void RequestSearchFocus() => _searchFocusRequested = true;

    /// <summary>Drop an unanswered request so it can't fire on a later page.</summary>
    public static void ClearSearchFocusRequest() => _searchFocusRequested = false;

    /// <summary>A text input with a hint that shows a gradient ring while focused. True when the text changed.</summary>
    public static bool SearchBox(string id, string hint, ref string value, float width, int maxLength = 60, bool focus = false) {
        if (focus || _searchFocusRequested) {
            ImGui.SetKeyboardFocusHere();
            if (!focus) _searchFocusRequested = false;
        }

        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputTextWithHint(id, hint, ref value, maxLength, ImGuiInputTextFlags.AutoSelectAll);

        var focusT = Anim.ForItem(Anim.Focus, ImGui.IsItemActive());
        GradientOutline(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
            ImGui.GetStyle().FrameRounding, Theme.Px(1.5f), focusT);

        return changed;
    }

    /// <summary>Faint layered drop shadow beneath a raised surface.</summary>
    public static void Shadow(ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding, float strength = 1f) {
        var reach = new Vector2(Theme.Px(12f));
        if (!ImGui.IsRectVisible(min - reach, max + reach)) return;

        const int layers = 5;
        var offsetY = Theme.Px(1.5f + 1.5f * strength);
        var colour = Theme.U32(new Vector4(0f, 0f, 0f, 0.04f * strength));
        for (var i = layers; i >= 1; i--) {
            var spread = Theme.Px(1.5f) * i;
            draw.AddRectFilled(
                min + new Vector2(-spread, offsetY - spread),
                max + new Vector2(spread, offsetY + spread),
                colour, rounding + spread);
        }
    }

    /// <summary>A 1px light line just inside the top edge of a raised surface.</summary>
    public static void TopHighlight(ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding, float alpha = 0.06f) {
        var inset = MathF.Max(rounding, Theme.Px(4f));
        draw.AddRectFilled(
            new Vector2(min.X + inset, min.Y + 1f),
            new Vector2(max.X - inset, min.Y + 2f),
            Theme.U32(new Vector4(1f, 1f, 1f, alpha)));
    }
}
