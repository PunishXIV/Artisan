using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Artisan.UI;

/// <summary>
///     Filters the settings page down to what matches the search box. Sections with nothing in them are
///     left out, the rest are held open, and inside them only the matching settings are shown.
/// </summary>
/// <remarks>
///     <para>
///         Nothing is indexed ahead of time. The page is drawn by the same code as ever, which says where
///         each setting starts (<see cref="Row"/>). Everything from there to the next row is that setting:
///         its control, its help marker, whatever sits under it. A row that doesn't match is still run, but
///         clipped away to nothing and with the cursor put back where it began, so it is neither seen, nor
///         clickable, nor takes up room. So a setting is searchable in whatever language it is shown in.
///     </para>
///     <para>
///         A row that matches brings along the rows indented beneath it: a heading its settings, a toggle its
///         sub-options. A heading with a matching setting under it is shown too, going by what matched on
///         the frame before. A closed section draws nothing, so when the search text changes every section
///         is drawn once to count its matches (out of sight, if it wasn't already showing), and the count is
///         kept for as long as the text stays the same.
///     </para>
/// </remarks>
internal static class SettingsSearch {
    private static string _query = string.Empty;
    /// <summary>The search text the counts below belong to, and its words.</summary>
    private static string _applied = string.Empty;
    private static string[] _terms = [];

    /// <summary>Whether the settings page is being drawn right now. Rows drawn anywhere else are ignored.</summary>
    private static bool _drawing;
    /// <summary>This frame draws every section, to count matches in the ones that would otherwise be hidden.</summary>
    private static bool _measuring;
    private static bool _anySectionShown;
    private static bool _refocus;

    private static string _section = string.Empty;
    /// <summary>The section's own title matched: everything in it is shown.</summary>
    private static bool _sectionAll;
    /// <summary>The section being drawn is only being counted: it is invisible, and the cursor goes back to where it started.</summary>
    private static bool _ghost;
    private static Vector2 _ghostCursor;

    /// <summary>Matches per section and per heading: counted this frame, and as last counted.</summary>
    private static readonly Dictionary<string, int> Tally = [];
    private static readonly Dictionary<string, int> Counts = [];
    private static readonly Dictionary<string, int> HeadingTally = [];
    private static readonly Dictionary<string, int> HeadingCounts = [];
    private static string? _heading;

    /// <summary>Matches drawn so far this frame, and in the whole of the last one.</summary>
    private static int _seen;
    private static int _total;

    /// <summary>How far in each matching row above the current one starts. Rows further in than the last are shown with it.</summary>
    private static readonly Stack<float> MatchedAt = new();
    /// <summary>The current row is clipped away, and where the cursor goes back to when it ends.</summary>
    private static bool _rowHidden;
    private static float _rowHiddenY;
    /// <summary>The current row matched the search itself, and where it started on screen.</summary>
    private static bool _rowMatched;
    private static Vector2 _rowStart;

    /// <summary>Whether a search is in progress on the page being drawn.</summary>
    public static bool Active => _drawing && _terms.Length > 0;

    /// <summary>For <see cref="Widgets.CollapsibleCard"/>: sections are held open while searching.</summary>
    public static bool? ForceOpen => Active ? true : null;

    /// <summary>Draws the search box. Call first on the settings page, and pair with <see cref="End"/>.</summary>
    public static void Begin() {
        _drawing = true;

        foreach (var (id, count) in Tally)
            Counts[id] = count;
        Tally.Clear();
        HeadingCounts.Clear();
        foreach (var (key, count) in HeadingTally)
            HeadingCounts[key] = count;
        HeadingTally.Clear();
        _total = _seen;
        _seen = 0;
        _measuring = false;
        _anySectionShown = false;

        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false))
            _refocus = true;

        DrawBox();

        var text = _query.Trim();
        if (text != _applied) {
            _applied = text;
            _terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // The sections showing for the old text stay as they are for this one frame, while the rest
            // are counted out of sight
            if (_terms.Length == 0)
                Counts.Clear();
            _measuring = _terms.Length > 0;
        }
    }

    private static void DrawBox() {
        var searching = _terms.Length > 0;
        var gap = Theme.Px(Theme.Space.Xs);
        var button = ImGui.GetFrameHeight();
        var found = _total.ToString();
        // Room for the count and the clear button, kept the same width whatever the count reads
        var countWidth = MathF.Max(ImGui.CalcTextSize(found).X, ImGui.CalcTextSize("000").X);
        var extras = searching ? countWidth + button + gap * 3f : 0f;

        var focus = _refocus;
        _refocus = false;
        Widgets.SearchBox("###settingsSearch", CommonStrings.Search, ref _query, ImGui.GetContentRegionAvail().X - extras, 60, focus);

        if (searching) {
            ImGui.SameLine(0, gap * 2f);
            var pos = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddText(
                new Vector2(pos.X + countWidth - ImGui.CalcTextSize(found).X, pos.Y + (button - ImGui.GetTextLineHeight()) / 2f),
                Theme.U32(_total > 0 ? Theme.TextMuted : Theme.Danger), found);
            ImGui.Dummy(new Vector2(countWidth, button));

            ImGui.SameLine(0, gap);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, Vector2.Zero)) {
                if (ImGui.Button(FontAwesomeIcon.Times.ToIconString() + "###settingsSearchClear", new Vector2(button)))
                    _query = string.Empty;
            }
        }

        ImGui.Spacing();
    }

    /// <summary>
    ///     Starts a section of the settings: the rows drawn from here on belong to it. False when it should
    ///     be left out, because a search is on and neither its title nor anything in it matches.
    /// </summary>
    public static bool Section(string id, string title) {
        EndGhost();
        _section = id;
        if (!Active)
            return true;

        Tally[id] = 0;
        _sectionAll = Matches(title);
        var shown = _sectionAll || Counts.GetValueOrDefault(id) > 0;
        if (_measuring && !shown) {
            // Drawn to be counted, but not to be seen: invisible, and taking up no room
            _ghost = true;
            _ghostCursor = ImGui.GetCursorPos();
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0f);
            return true;
        }

        _anySectionShown |= shown;
        return shown;
    }

    private static void EndGhost() {
        if (!_ghost)
            return;

        _ghost = false;
        ImGui.PopStyleVar();
        ImGui.SetCursorPos(_ghostCursor);
    }

    /// <summary>
    ///     The inside of a section's card is about to be drawn. Whatever comes before its first row (an
    ///     introduction, a warning) is left out of the results.
    /// </summary>
    public static void BeginBody() {
        if (!Active)
            return;

        MatchedAt.Clear();
        _heading = null;
        if (!_sectionAll)
            HideRow();
    }

    /// <summary>
    ///     A setting starts here: call it before drawing anything of the setting, at the start of a line.
    ///     Everything up to the next row belongs to it, and is shown or left out with it.
    /// </summary>
    /// <param name="label">The text the setting is found by.</param>
    /// <param name="heading">A heading over the rows that follow: shown whenever one of them matches.</param>
    public static void Row(string label, bool heading = false) {
        if (!Active)
            return;

        EndRow();

        // Rows further in than a row that matched come along with it
        var x = ImGui.GetCursorPosX();
        while (MatchedAt.Count > 0 && MatchedAt.Peek() >= x - 0.5f)
            MatchedAt.Pop();
        var broughtAlong = MatchedAt.Count > 0;

        var matches = Matches(label);
        if (matches) {
            MatchedAt.Push(x);
            Tally[_section] = Tally.GetValueOrDefault(_section) + 1;
            _seen++;
            if (_heading is not null)
                HeadingTally[_heading] = HeadingTally.GetValueOrDefault(_heading) + 1;
        }

        var hasMatchBeneath = false;
        if (heading) {
            _heading = $"{_section}\n{label}";
            HeadingTally.TryAdd(_heading, 0);
            hasMatchBeneath = HeadingCounts.GetValueOrDefault(_heading) > 0;
        }

        if (!matches && !broughtAlong && !_sectionAll && !hasMatchBeneath) {
            HideRow();
            return;
        }

        _rowMatched = matches;
        _rowStart = ImGui.GetCursorScreenPos();
    }

    /// <summary>A collapsing header that is searchable itself, and is held open during a search so what is under it can be found.</summary>
    public static bool Header(string label, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None) {
        Row(label, heading: true);
        if (Active)
            ImGui.SetNextItemOpen(true);
        return ImGui.CollapsingHeader(label, flags);
    }

    /// <summary>Everything drawn from here to the end of the row is clipped away, and the cursor is put back afterwards.</summary>
    private static void HideRow() {
        _rowHidden = true;
        _rowHiddenY = ImGui.GetCursorPosY();
        ImGui.PushClipRect(Vector2.Zero, Vector2.Zero, false);
    }

    /// <summary>
    ///     Ends the row in progress, if there is one. A row must end in the window it started in, so the
    ///     card it is inside calls this before it closes.
    /// </summary>
    public static void EndRow() {
        if (_rowHidden) {
            _rowHidden = false;
            ImGui.PopClipRect();
            ImGui.SetCursorPosY(_rowHiddenY);
        }
        else if (_rowMatched) {
            // A mark in the margin: this row is here for itself, not brought along by another
            var bottom = ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y;
            if (bottom > _rowStart.Y) {
                ImGui.GetWindowDrawList().AddRectFilled(
                    new Vector2(_rowStart.X - Theme.Px(7f), _rowStart.Y),
                    new Vector2(_rowStart.X - Theme.Px(4.5f), bottom),
                    Theme.U32(Theme.Accent), Theme.Px(1.25f));
            }
        }

        _rowMatched = false;
    }

    /// <summary>Ends the settings page, and says so if nothing matched.</summary>
    public static void End() {
        if (!_drawing)
            return;

        EndRow();
        EndGhost();
        if (Active && !_measuring && !_anySectionShown) {
            using var colour = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextWrapped(SettingsStrings.NoSettingsMatchSearch);
        }

        _drawing = false;
    }

    /// <summary>Every word of the search appears somewhere in the label, in any order and any case.</summary>
    private static bool Matches(string label) {
        var hidden = label.IndexOf("##", StringComparison.Ordinal);
        var text = hidden >= 0 ? label.AsSpan(0, hidden) : label.AsSpan();
        foreach (var term in _terms) {
            if (!text.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}
