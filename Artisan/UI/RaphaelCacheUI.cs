using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     The Raphael Cache tab: every macro Raphael has generated for this character, one per row, with
    ///     search, sorting and deletion. Clicking a row opens the macro in the editor.
    /// </summary>
    internal class RaphaelCacheUI
    {
        private enum SortKey { CraftLevel, Progress, Quality, Durability, Craftsmanship, Control, CP, Steps }

        private string search = string.Empty;
        private SortKey sortKey = SortKey.CraftLevel;
        private bool descending = true;

        // The filtered, sorted rows, rebuilt only when something they depend on changes
        private List<(RaphaelOptions Key, MacroSolverSettings.Macro Macro)> view = new();
        private string viewFor = string.Empty;
        private int viewAge;

        private static string SortLabel(SortKey key) => key switch
        {
            SortKey.CraftLevel => RaphaelCacheStrings.CraftLevel,
            SortKey.Progress => CommonStrings.Progress,
            SortKey.Quality => RaphaelCacheStrings.Quality,
            SortKey.Durability => CommonStrings.Durability2,
            SortKey.Craftsmanship => RaphaelCacheStrings.Craftsmanship,
            SortKey.Control => RaphaelCacheStrings.Control,
            SortKey.CP => CommonStrings.CP,
            _ => RaphaelCacheStrings.MacroStepCount,
        };

        private static int SortValue(SortKey key, RaphaelOptions o, MacroSolverSettings.Macro m) => key switch
        {
            SortKey.CraftLevel => o.Level,
            SortKey.Progress => o.Progress,
            SortKey.Quality => o.QualityMax,
            SortKey.Durability => o.Durability,
            SortKey.Craftsmanship => o.MinCraftsmanship,
            SortKey.Control => o.MinControl,
            SortKey.CP => o.MinCP,
            _ => m.Steps.Count,
        };

        /// <summary>The solver options that were switched on for an entry, as short labels.</summary>
        private static IEnumerable<(string Label, Vector4 Colour)> OptionBadges(RaphaelOptions o)
        {
            if (o.IsSpecialist) yield return (RaphaelCacheStrings.Specialist, Theme.Info);
            if (o.SolutionConfig.UseHeartAndSoul) yield return (RaphaelCacheStrings.HeartSoul, Theme.Info);
            if (o.SolutionConfig.UseQuickInno) yield return (RaphaelCacheStrings.QuickInnovation, Theme.Info);
            if (o.SteadyHandUses > 0) yield return ($"{RaphaelCacheStrings.SteadyHand} x{o.SteadyHandUses}", Theme.Info);
            if (o.SolutionConfig.EnsureReliability) yield return (RaphaelCacheStrings.EnsureReliability, Theme.Success);
            if (o.SolutionConfig.BackloadProgress) yield return (RaphaelCacheStrings.BackloadProgress2, Theme.TextMuted);
            if (!o.SolutionConfig.HasManipulation) yield return ($"{RaphaelCacheStrings.Manipulation}: {ListBuilderStrings.No}", Theme.Warning);
        }

        /// <summary>Everything about an entry that the search box should be able to find.</summary>
        private static string SearchText(RaphaelOptions o, MacroSolverSettings.Macro m)
            => $"{m.Name} {o.Level} {o.Progress} {o.QualityMax} {o.Durability} {o.MinCraftsmanship} {o.MinControl} {o.MinCP} "
               + (o.IsExpert ? RaphaelCacheStrings.Expert + " " : string.Empty)
               + string.Join(' ', OptionBadges(o).Select(b => b.Label));

        private void RefreshView()
        {
            var cache = RaphaelCache.CurrentCache;
            var signature = $"{cache.Count}|{search}|{sortKey}|{descending}|{RaphaelCacheStrings.Expert}";

            // Also refresh now and then: an entry can be replaced without the count changing
            if (signature == viewFor && ++viewAge < 120)
                return;

            viewFor = signature;
            viewAge = 0;

            IEnumerable<KeyValuePair<RaphaelOptions, MacroSolverSettings.Macro>> rows = cache.ToArray();
            var term = search.Trim();
            if (term.Length > 0)
                rows = rows.Where(kv => SearchText(kv.Key, kv.Value).Contains(term, StringComparison.CurrentCultureIgnoreCase));

            rows = descending
                ? rows.OrderByDescending(kv => SortValue(sortKey, kv.Key, kv.Value)).ThenByDescending(kv => kv.Key.Progress)
                : rows.OrderBy(kv => SortValue(sortKey, kv.Key, kv.Value)).ThenBy(kv => kv.Key.Progress);

            view = rows.Select(kv => (kv.Key, kv.Value)).ToList();
        }

        internal void Draw()
        {
            try
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(RaphaelCacheStrings.ThisTabShowsAllOfTheCurrently);
                ImGui.PopStyleColor();
                ImGui.Spacing();

                if (Svc.ClientState.IsLoggedIn && Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween)
                {
                    using (Widgets.Card("raphaelCacheBusy", Theme.Space.Md, Theme.Warning with { W = 0.08f }, Theme.Warning with { W = 0.35f }, raised: false))
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                            ImGui.TextUnformatted(FontAwesomeIcon.Hammer.ToIconString());
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                        ImGui.TextWrapped(CommonStrings.CraftingInProgressMacroSettingsWillBe);
                    }
                    return;
                }

                RefreshView();
                var total = RaphaelCache.CurrentCache.Count;
                var filtered = search.Trim().Length > 0;

                DrawHeader(total, filtered);
                DrawToolbar();

                // Rows fill what is left above the delete buttons
                var buttonHeight = Theme.Px(34f);
                var listHeight = MathF.Max(Theme.Px(120f), ImGui.GetContentRegionAvail().Y - buttonHeight - ImGui.GetStyle().ItemSpacing.Y);
                RaphaelOptions? toDelete = null;
                using (ImRaii.Child("###raphaelCacheRows", new Vector2(0, listHeight), false))
                {
                    var rowHeight = Theme.Px(58f);
                    var gap = Theme.Px(Theme.Space.Xs);
                    using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, gap)))
                    {
                        // Only the rows in view are drawn; a cache can hold hundreds
                        ImGuiClip.ClippedDraw(view, row =>
                        {
                            if (Row(row.Key, row.Macro, rowHeight))
                                toDelete = row.Key;
                        }, rowHeight + gap);
                    }
                }

                if (toDelete is not null)
                {
                    RaphaelCache.CurrentCache.TryRemove(toDelete, out _);
                    P.Config.Save();
                    viewFor = string.Empty;
                }

                DrawDeleteButtons(total, filtered, buttonHeight);
            }
            catch (Exception ex) { ex.Log(); }
        }

        private void DrawHeader(int total, bool filtered)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(FontAwesomeIcon.Database.ToIconString());
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(string.Format(RaphaelCacheStrings.CurrentlySavedMacrosX, total));
            if (filtered)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
                Widgets.Badge($"{view.Count} / {total}", Theme.Info);
            }
            Theme.GradientDivider();
        }

        /// <summary>Search on the left; what to sort by and which way on the right.</summary>
        private void DrawToolbar()
        {
            var arrowWidth = ImGui.GetFrameHeight();
            var sortWidth = Theme.Px(190f);
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var avail = ImGui.GetContentRegionAvail().X;
            var stacked = avail < sortWidth + arrowWidth + gap * 2f + Theme.Px(160f);
            var searchWidth = stacked ? avail : avail - sortWidth - arrowWidth - gap * 2f;

            Widgets.SearchBox("###raphaelCacheSearch", CommonStrings.Search, ref search, searchWidth, 100);
            if (!stacked)
                ImGui.SameLine(0, gap);

            ImGui.SetNextItemWidth(stacked ? avail - arrowWidth - gap : sortWidth);
            if (ImGui.BeginCombo("###raphaelCacheSort", $"{ListsStrings.Sort}: {SortLabel(sortKey)}"))
            {
                foreach (var key in Enum.GetValues<SortKey>())
                {
                    if (ImGui.Selectable(SortLabel(key), key == sortKey))
                        sortKey = key;
                }
                ImGui.EndCombo();
            }

            ImGui.SameLine(0, gap);
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var arrow = descending ? FontAwesomeIcon.SortAmountDown : FontAwesomeIcon.SortAmountUp;
                if (ImGui.Button($"{arrow.ToIconString()}###raphaelCacheDirection", new Vector2(arrowWidth, 0)))
                    descending = !descending;
            }

            ImGui.Spacing();
        }

        /// <summary>
        ///     One cached macro. Top line: craft level, expert marker and the recipe's figures. Bottom line:
        ///     the stats it was solved for. Step count and the options used sit on the right, with delete at
        ///     the far edge. Returns true when delete was confirmed.
        /// </summary>
        private static bool Row(RaphaelOptions o, MacroSolverSettings.Macro macro, float height)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, height);
            var pos = ImGui.GetCursorScreenPos();
            var iconButton = Theme.Px(30f);
            var actionsWidth = iconButton + Theme.Px(Theme.Space.Sm);

            var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(pos, pos + size);
            var hoverT = Anim.Ease(ImGui.GetID($"###raphRow{macro.ID}"), hovered ? 1f : 0f);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT)), rounding);
            draw.AddRect(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Border, Theme.BorderStrong, hoverT)), rounding, ImDrawFlags.None, 1f);

            if (ImGui.InvisibleButton($"###raphCache{macro.ID}", new Vector2(size.X - actionsWidth, size.Y)))
            {
                if (!P.ws.Windows.Any(x => x.WindowName.Contains(macro.ID.ToString())))
                    _ = new MacroEditor(macro, true);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (Widgets.HasNavFocus())
                Widgets.FocusRing(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), rounding);

            var pad = Theme.Px(Theme.Space.Md);
            var lineHeight = ImGui.GetTextLineHeight();
            var lineGap = Theme.Px(6f);
            var top = pos.Y + (size.Y - lineHeight * 2f - lineGap) / 2f;
            var bottom = top + lineHeight + lineGap;
            var rightEdge = pos.X + size.X - actionsWidth - pad;

            // A pill drawn at an explicit position, growing leftwards from x; returns its left edge
            float BadgeLeftOf(float x, float y, string text, Vector4 colour)
            {
                var padX = Theme.Px(Theme.Space.Sm);
                var padY = Theme.Px(2f);
                var ts = ImGui.CalcTextSize(text);
                var bs = new Vector2(ts.X + padX * 2f, ts.Y + padY * 2f);
                var bp = new Vector2(x - bs.X, y - padY);
                draw.AddRectFilled(bp, bp + bs, Theme.U32(colour with { W = 0.16f }), bs.Y / 2f);
                draw.AddText(bp + new Vector2(padX, padY), Theme.U32(colour), text);
                return bp.X - Theme.Px(Theme.Space.Xs);
            }

            // Right side first, so the text on the left knows where to stop
            var steps = macro.Steps.Count;
            var topRight = BadgeLeftOf(rightEdge, top, string.Format(steps == 1 ? MacrosStrings.XStep : MacrosStrings.XSteps, steps), Theme.Accent);
            var bottomRight = rightEdge;
            foreach (var (label, colour) in OptionBadges(o))
                bottomRight = BadgeLeftOf(bottomRight, bottom, label, colour);

            // "Label value" pairs, the label muted and the value in full
            void Pairs(float x, float y, float clipRight, params (string Label, string Value)[] pairs)
            {
                draw.PushClipRect(new Vector2(x, y - Theme.Px(2f)), new Vector2(clipRight, y + lineHeight + Theme.Px(2f)), true);
                foreach (var (label, value) in pairs)
                {
                    draw.AddText(new Vector2(x, y), Theme.U32(Theme.TextMuted), label);
                    x += ImGui.CalcTextSize(label).X + Theme.Px(Theme.Space.Xs);
                    draw.AddText(new Vector2(x, y), Theme.U32(Theme.Text), value);
                    x += ImGui.CalcTextSize(value).X + Theme.Px(Theme.Space.Md);
                }
                draw.PopClipRect();
            }

            // Top line: level and expert pills, then the recipe's figures
            var left = pos.X + pad;
            var level = $"{RaphaelCacheStrings.CraftLevel} {o.Level}";
            var levelWidth = ImGui.CalcTextSize(level).X + Theme.Px(Theme.Space.Sm) * 2f;
            BadgeLeftOf(left + levelWidth, top, level, Theme.Accent);
            left += levelWidth + Theme.Px(Theme.Space.Sm);
            if (o.IsExpert)
            {
                var expertWidth = ImGui.CalcTextSize(RaphaelCacheStrings.Expert).X + Theme.Px(Theme.Space.Sm) * 2f;
                BadgeLeftOf(left + expertWidth, top, RaphaelCacheStrings.Expert, Theme.Warning);
                left += expertWidth + Theme.Px(Theme.Space.Sm);
            }

            Pairs(left, top, topRight,
                (CommonStrings.Progress, o.Progress.ToString()),
                (RaphaelCacheStrings.Quality, o.QualityMax.ToString()),
                (CommonStrings.Durability2, o.Durability.ToString()));

            // Bottom line: what it was solved for
            var solvedFor = new List<(string, string)>
            {
                (RaphaelCacheStrings.Craftsmanship, o.MinCraftsmanship.ToString()),
                (RaphaelCacheStrings.Control, o.MinControl.ToString()),
                (CommonStrings.CP, o.MinCP.ToString()),
                (RaphaelCacheStrings.StatLevel, o.StatLevel.ToString()),
            };
            if (o.InitialQuality > 0)
                solvedFor.Add((RaphaelCacheStrings.InitialQuality, o.InitialQuality.ToString()));
            Pairs(pos.X + pad, bottom, bottomRight, [.. solvedFor]);

            // Delete, at the far right
            ImGui.SameLine(0, 0);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - actionsWidth, pos.Y + (size.Y - iconButton) / 2f));
            var deletePos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"###raphDelete{macro.ID}", new Vector2(iconButton));
            var deleteHovered = ImGui.IsItemHovered();
            var deleteT = Anim.ForItem(Anim.Hover, deleteHovered);
            if (deleteHovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(MacrosStrings.DeleteMacroHoldCtrl);
            }
            if (deleteT > 0.01f)
                draw.AddRectFilled(deletePos, deletePos + new Vector2(iconButton), Theme.U32(Theme.Danger with { W = 0.16f * deleteT }), Theme.Px(Theme.Radius.Sm));
            var bin = FontAwesomeIcon.Trash.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(bin);
                var visible = MathF.Max(0.25f, MathF.Max(hoverT * 0.7f, deleteT));
                draw.AddText(deletePos + (new Vector2(iconButton) - g) / 2f, Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Danger, deleteT) with { W = visible }), bin);
            }

            // Leave the cursor under the row, whatever the icon did to it
            ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + size.Y + ImGui.GetStyle().ItemSpacing.Y));
            ImGui.Dummy(Vector2.Zero);

            return clicked && ImGui.GetIO().KeyCtrl;
        }

        private void DrawDeleteButtons(int total, bool filtered, float height)
        {
            var canDeleteFiltered = filtered && view.Count > 0 && view.Count != total;
            var filterCount = canDeleteFiltered ? $"{view.Count} " : "";
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var width = (ImGui.GetContentRegionAvail().X - gap) / 2f;

            // Both are destructive, so both are red; each still needs Ctrl held
            using var c1 = ImRaii.PushColor(ImGuiCol.Button, Theme.Danger with { W = 0.16f });
            using var c2 = ImRaii.PushColor(ImGuiCol.ButtonHovered, Theme.Danger with { W = 0.30f });
            using var c3 = ImRaii.PushColor(ImGuiCol.ButtonActive, Theme.Danger with { W = 0.42f });
            using var c4 = ImRaii.PushColor(ImGuiCol.Border, Theme.Danger with { W = 0.45f });
            using var c5 = ImRaii.PushColor(ImGuiCol.Text, Theme.Danger);

            using (ImRaii.Disabled(!canDeleteFiltered))
            {
                if (ImGuiEx.ButtonCtrl(string.Format(RaphaelCacheStrings.DeleteXFilteredMacroX, filterCount, view.Count == 1 ? "" : "s"), new Vector2(width, height)))
                {
                    foreach (var (key, _) in view)
                        RaphaelCache.CurrentCache.TryRemove(key, out _);
                    P.Config.Save();
                    viewFor = string.Empty;
                }
            }

            ImGui.SameLine(0, gap);

            if (ImGuiEx.ButtonCtrl(RaphaelCacheStrings.DeleteEntireCache, new Vector2(width, height)))
            {
                RaphaelCache.CurrentCache.Clear();
                P.Config.Save();
                viewFor = string.Empty;
            }
        }
    }
}
