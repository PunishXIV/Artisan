using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface;
using Dalamud.Bindings.ImGui;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Artisan.UI
{
    internal static class MacroUI
    {
        private static string _newMacroName = string.Empty;
        private static bool _keyboardFocus;
        private const string MacroNamePopupLabel = "Macro Name";
        private static bool reorderMode = false;

        internal static void Draw()
        {
            try
            {
                Widgets.PageHeader(Dalamud.Interface.FontAwesomeIcon.ListOl, CommonStrings.Macros, MacrosStrings.ThisTabWillAllowYouToAdd);

                if (Svc.ClientState.IsLoggedIn && Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween)
                {
                    using (Widgets.Card("macrosBusy", Theme.Space.Md, Theme.Warning with { W = 0.08f }, Theme.Warning with { W = 0.35f }, raised: false))
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                            ImGui.TextUnformatted(FontAwesomeIcon.Hammer.ToIconString());
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                        ImGui.TextWrapped(CommonStrings.CraftingInProgressMacroSettingsWillBe);
                    }
                    return;
                }

                // Create / import. The name popups are opened and drawn inside the same card: a popup only
                // opens from the window that asked for it.
                using (Widgets.Card("macrosActions"))
                {
                    var labels = new[] { MacrosStrings.NewMacro, MacrosStrings.ImportMacroFromClipboard, MacrosStrings.ImportMacroFromClipboardArtisanExport };
                    var icons = new[] { FontAwesomeIcon.Plus, FontAwesomeIcon.Clipboard, FontAwesomeIcon.FileImport };
                    var gap = ImGui.GetStyle().ItemSpacing.X;
                    var avail = ImGui.GetContentRegionAvail().X;
                    var widest = labels.Max(l => ImGui.CalcTextSize(l).X) + Theme.Px(22f) + Theme.Px(Theme.Space.Sm) + Theme.Px(Theme.Space.Lg) * 2f;
                    var perRow = Math.Clamp((int)((avail + gap) / (widest + gap)), 1, 3);
                    var width = (avail - gap * (perRow - 1)) / perRow;

                    for (var i = 0; i < labels.Length; i++)
                    {
                        if (i % perRow != 0) ImGui.SameLine(0, gap);
                        if (!ActionButton($"###macroAction{i}", icons[i], labels[i], width, primary: i == 0))
                            continue;

                        switch (i)
                        {
                            case 0:
                                OpenMacroNamePopup(MacroNameUse.NewMacro);
                                break;
                            case 1:
                                OpenMacroNamePopup(MacroNameUse.FromClipboard);
                                break;
                            case 2:
                                try
                                {
                                    var import = JsonConvert.DeserializeObject<MacroSolverSettings.Macro>(ImGui.GetClipboardText());
                                    if (import != null)
                                    {
                                        P.Config.MacroSolverConfig.AddNewMacro(import);
                                        P.Config.Save();
                                    }
                                }
                                catch (Exception ex)
                                {
                                    ex.Log();
                                    Notify.Error(MacrosStrings.UnableToImport);
                                }
                                break;
                        }
                    }

                    DrawMacroNamePopup(MacroNameUse.FromClipboard);
                    DrawMacroNamePopup(MacroNameUse.NewMacro);
                }

                var macros = P.Config.MacroSolverConfig.Macros;
                if (macros.Count == 0)
                    return;

                if (macros.Count <= 1)
                    reorderMode = false;

                // List header: what clicking does, how many there are, and the reorder switch
                ImGui.Spacing();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(reorderMode ? MacrosStrings.ReorderMode : MacrosStrings.MacroEditorSelect);
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
                var term = search.Trim();
                var shown = term.Length == 0 ? macros.Count : macros.Count(m => Matches(m, term));
                Widgets.Badge(term.Length == 0 ? macros.Count.ToString() : $"{shown} / {macros.Count}", term.Length == 0 ? null : Theme.Info);

                // Search by name or ID. Reordering needs the whole list in view, so it is off while searching.
                Widgets.SearchBox("###macroSearch", CommonStrings.Search, ref search, ImGui.GetContentRegionAvail().X, 100);
                if (macros.Count > 1 && term.Length == 0)
                    Widgets.ToggleSwitchLabeled(MacrosStrings.ReorderModeClickAndDragToReorder, ref reorderMode);
                else
                    reorderMode = false;
                Theme.GradientDivider();

                MacroSolverSettings.Macro? toDuplicate = null;
                MacroSolverSettings.Macro? toDelete = null;
                using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(Theme.Space.Xs))))
                {
                    for (int i = 0; i < macros.Count; i++)
                    {
                        var m = macros[i];
                        if (term.Length > 0 && !Matches(m, term))
                            continue;

                        var action = MacroRow(m, reorderMode);
                        var selected = action == RowAction.Open;
                        if (action == RowAction.Duplicate)
                            toDuplicate = m;
                        else if (action == RowAction.Delete)
                            toDelete = m;

                        if (ImGui.IsItemActive() && !ImGui.IsItemHovered() && reorderMode)
                        {
                            int i_next = i + (ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Y < 0f ? -1 : 1);
                            if (i_next >= 0 && i_next < macros.Count)
                            {
                                macros[i] = macros[i_next];
                                macros[i_next] = m;
                                P.Config.Save();
                                ImGui.ResetMouseDragDelta();
                            }
                        }

                        if (selected && !reorderMode && !P.ws.Windows.Any(x => x.WindowName.Contains(m.ID.ToString())))
                        {
                            new MacroEditor(m);
                        }
                    }
                }

                // Applied after the loop: the collection can't change while it is being walked
                if (toDuplicate is not null)
                {
                    var copy = toDuplicate.JSONClone();
                    copy.Name = string.Format(ListsStrings.XCopy, toDuplicate.Name);
                    P.Config.MacroSolverConfig.AddNewMacro(copy);
                    P.Config.Save();
                }

                if (toDelete is not null)
                    DeleteMacro(toDelete);
            }
            catch { }
        }

        /// <summary>Removes a macro, closes its editor if open, and drops the recipe settings that used it.</summary>
        internal static void DeleteMacro(MacroSolverSettings.Macro macro)
        {
            if (P.ws.Windows.FirstOrDefault(x => x is MacroEditor && x.WindowName.EndsWith($"###{macro.ID}")) is { } window)
                window.IsOpen = false;

            P.Config.MacroSolverConfig.Macros.Remove(macro);
            foreach (var e in P.Config.RecipeConfigs)
                if (e.Value.SolverType == typeof(MacroSolverDefinition).FullName && e.Value.SolverFlavour == macro.ID)
                    P.Config.RecipeConfigs.Remove(e.Key);
            P.Config.Save();
        }

        private enum RowAction { None, Open, Duplicate, Delete }

        private static string search = string.Empty;

        private static bool Matches(MacroSolverSettings.Macro macro, string term)
            => (macro.Name ?? string.Empty).Contains(term, StringComparison.CurrentCultureIgnoreCase)
               || macro.ID.ToString().Contains(term, StringComparison.Ordinal);

        /// <summary>A button with an icon before its label. The primary one is tinted with the accent.</summary>
        internal static bool ActionButton(string id, FontAwesomeIcon icon, string label, float width, bool primary)
        {
            var size = new Vector2(width, Theme.LineRow(34f));
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton(id, size);
            var hovered = ImGui.IsItemHovered();
            var held = ImGui.IsItemActive();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            Vector4 fg;
            if (primary)
            {
                // A soft accent tint with an accent edge and text, rather than a solid block of colour
                var fill = Theme.Accent with { W = held ? 0.30f : 0.14f + 0.10f * hoverT };
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.ButtonBg), rounding);
                draw.AddRectFilled(pos, pos + size, Theme.U32(fill), rounding);
                draw.AddRect(pos, pos + size, Theme.U32(Theme.Accent with { W = 0.45f + 0.35f * hoverT }), rounding, ImDrawFlags.None, 1f);
                fg = Theme.Lerp(Theme.Accent, Theme.AccentHover, hoverT);
            }
            else
            {
                draw.AddRectFilled(pos, pos + size, Theme.U32(held ? Theme.ButtonActive : Theme.Lerp(Theme.ButtonBg, Theme.ButtonHover, hoverT)), rounding);
                draw.AddRect(pos, pos + size, Theme.U32(Theme.BorderStrong), rounding, ImDrawFlags.None, 1f);
                fg = Theme.Text;
            }

            var glyph = icon.ToIconString();
            Vector2 glyphSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                glyphSize = ImGui.CalcTextSize(glyph);
            var textSize = ImGui.CalcTextSize(label);
            var gap = Theme.Px(Theme.Space.Sm);
            var x = pos.X + MathF.Max(Theme.Px(Theme.Space.Sm), (size.X - glyphSize.X - gap - textSize.X) / 2f);

            draw.PushClipRect(pos, pos + size, true);
            using (ImRaii.PushFont(UiBuilder.IconFont))
                draw.AddText(new Vector2(x, pos.Y + (size.Y - glyphSize.Y) / 2f), Theme.U32(fg), glyph);
            draw.AddText(new Vector2(x + glyphSize.X + gap, pos.Y + (size.Y - textSize.Y) / 2f), Theme.U32(fg), label);
            draw.PopClipRect();

            if (Widgets.HasNavFocus()) Widgets.FocusRing(pos, pos + size, rounding);
            return clicked;
        }

        /// <summary>
        ///     One macro as a full-width row: name and ID on the left, step count and CP cost as badges on
        ///     the right, then duplicate and delete (the same as on crafting lists). Shows a grip while reordering.
        /// </summary>
        private static RowAction MacroRow(MacroSolverSettings.Macro m, bool reordering)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.LineRow(40f));
            var pos = ImGui.GetCursorScreenPos();
            var iconButton = Theme.LineRow(30f);
            var showActions = !reordering;
            var actionsWidth = showActions ? iconButton * 2f + Theme.Px(Theme.Space.Xs) : 0f;
            var result = RowAction.None;

            if (ImGui.InvisibleButton($"###{m.ID}", new Vector2(size.X - actionsWidth, size.Y)))
                result = RowAction.Open;
            var held = ImGui.IsItemActive();
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(reordering ? ImGuiMouseCursor.ResizeNs : ImGuiMouseCursor.Hand);
            var mainMin = ImGui.GetItemRectMin();
            var mainMax = ImGui.GetItemRectMax();
            var focused = Widgets.HasNavFocus();
            // The whole row, icons included, counts as hovered
            var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(pos, pos + size);
            var hoverT = Anim.Ease(ImGui.GetID($"###macroRowHover{m.ID}"), hovered || (held && reordering) ? 1f : 0f);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT)), rounding);
            draw.AddRect(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Border, Theme.BorderStrong, hoverT)), rounding, ImDrawFlags.None, 1f);
            if (held && reordering)
                Widgets.GradientOutline(pos, pos + size, rounding, Theme.Px(1.5f));

            var pad = Theme.Px(Theme.Space.Md);
            var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            var x = pos.X + pad;

            // Leading icon: a grip while reordering, otherwise the macro glyph
            var lead = (reordering ? FontAwesomeIcon.GripVertical : FontAwesomeIcon.ListOl).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(lead);
                draw.AddText(new Vector2(x + (Theme.Px(18f) - g.X) / 2f, pos.Y + (size.Y - g.Y) / 2f),
                    Theme.U32(reordering ? Theme.Lerp(Theme.TextFaint, Theme.Text, hoverT) : Theme.Lerp(Theme.TextMuted, Theme.Accent, hoverT)), lead);
            }
            x += Theme.Px(18f) + Theme.Px(Theme.Space.Sm);

            // Right side, laid out from the edge inwards: the two actions, then the badges
            var right = pos.X + size.X - pad - actionsWidth;

            void BadgeAt(string text, Vector4 colour)
            {
                var padX = Theme.Px(Theme.Space.Sm);
                var padY = Theme.Px(2f);
                var ts = ImGui.CalcTextSize(text);
                var bs = new Vector2(ts.X + padX * 2f, ts.Y + padY * 2f);
                right -= bs.X;
                var bp = new Vector2(right, pos.Y + (size.Y - bs.Y) / 2f);
                draw.AddRectFilled(bp, bp + bs, Theme.U32(colour with { W = 0.16f }), bs.Y / 2f);
                draw.AddText(bp + new Vector2(padX, padY), Theme.U32(colour), text);
                right -= Theme.Px(Theme.Space.Xs);
            }

            BadgeAt($"{GetCPCost(m)} {CommonStrings.CP}", Theme.Accent);
            BadgeAt(string.Format(m.Steps.Count == 1 ? MacrosStrings.XStep : MacrosStrings.XSteps, m.Steps.Count), Theme.Info);

            // Name, then a faint ID, clipped so a long name can't run under the badges
            draw.PushClipRect(new Vector2(x, pos.Y), new Vector2(right - Theme.Px(Theme.Space.Xs), pos.Y + size.Y), true);
            draw.AddText(new Vector2(x, textY), Theme.U32(Theme.Text), m.Name);
            draw.AddText(new Vector2(x + ImGui.CalcTextSize(m.Name).X + Theme.Px(Theme.Space.Sm), textY), Theme.U32(Theme.TextFaint), $"ID: {m.ID}");
            draw.PopClipRect();

            if (focused) Widgets.FocusRing(mainMin, mainMax, rounding);

            if (showActions)
            {
                // Each icon is placed outright: SameLine would snap the second one back to the top of the row's line
                var actionPos = new Vector2(pos.X + size.X - actionsWidth - Theme.Px(Theme.Space.Xs), pos.Y + (size.Y - iconButton) / 2f);
                ImGui.SetCursorScreenPos(actionPos);
                if (Widgets.RowIcon($"###dup{m.ID}", FontAwesomeIcon.Copy, ListsStrings.Duplicate, iconButton, Theme.Text, hoverT))
                    result = RowAction.Duplicate;
                ImGui.SetCursorScreenPos(actionPos + new Vector2(iconButton + Theme.Px(Theme.Space.Xs), 0f));
                if (Widgets.RowIcon($"###del{m.ID}", FontAwesomeIcon.Trash, MacrosStrings.DeleteMacroHoldCtrl, iconButton, Theme.Danger, hoverT) && ImGui.GetIO().KeyCtrl)
                    result = RowAction.Delete;

                // Put the cursor back under the row, whatever the icons did to it
                ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + size.Y + ImGui.GetStyle().ItemSpacing.Y));
                ImGui.Dummy(Vector2.Zero);
            }

            return result;
        }

        public static int GetCPCost(MacroSolverSettings.Macro m)
        {
            Skills previousAction = Skills.None;
            int output = 0;
            int tcr = 0;
            foreach (var step in m.Steps)
            {
                if (step.Action == Skills.TouchCombo)
                {
                    output += 18;
                }
                if (step.Action == Skills.TouchComboRefined)
                {
                    if (tcr % 2 == 1)
                        output += 18;
                    else
                        output += 24;

                    tcr++;

                }
                output += Simulator.GetBaseCPCost(step.Action, previousAction);
                previousAction = step.Action;
            }
            return output;
        }

        public static double GetMacroLength(MacroSolverSettings.Macro m)
        {
            double output = 0;
            var delay = (double)P.Config.AutoDelay + (P.Config.DelayRecommendation ? P.Config.RecommendationDelay : 0);
            var delaySeconds = delay / 1000;

            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 2.5 + delaySeconds;
                }
                else
                {
                    output += 1.25 + delaySeconds;
                }
            }

            return Math.Round(output, 2);

        }

        public static float GetTeamcraftMacroLength(MacroSolverSettings.Macro m)
        {
            float output = 0;
            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 3f;
                }
                else
                {
                    output += 2f;
                }
            }

            return output;

        }

        private static void DrawMacroNamePopup(MacroNameUse use)
        {
            if (ImGui.BeginPopup($"{MacroNamePopupLabel}{use}"))
            {
                if (_keyboardFocus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _keyboardFocus = false;
                }

                if (ImGui.InputText(CommonStrings.MacroName + "##macroName", ref _newMacroName, 64, ImGuiInputTextFlags.EnterReturnsTrue) && _newMacroName.Any())
                {
                    switch (use)
                    {
                        case MacroNameUse.NewMacro:
                            MacroSolverSettings.Macro newMacro = new();
                            newMacro.Name = _newMacroName;
                            P.Config.MacroSolverConfig.AddNewMacro(newMacro);
                            P.Config.Save();
                            new MacroEditor(newMacro);
                            break;
                        case MacroNameUse.FromClipboard:
                            try
                            {
                                var steps = ParseMacro(ImGui.GetClipboardText(), false);
                                if (steps.Count > 0)
                                {
                                    var macro = new MacroSolverSettings.Macro();
                                    macro.Name = _newMacroName;
                                    macro.Steps = steps;
                                    P.Config.MacroSolverConfig.AddNewMacro(macro);
                                    P.Config.Save();
                                    DuoLog.Information(string.Format(MacrosStrings.XHasBeenSaved, macro.Name));
                                }
                                else
                                {
                                    DuoLog.Error(MacrosStrings.UnableToParseClipboardPleaseCheckYour);
                                }
                            }
                            catch (Exception e)
                            {
                                Svc.Log.Information($"Could not save new Macro from Clipboard:\n{e}");
                            }

                            break;
                    }

                    _newMacroName = string.Empty;
                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }
        }

        public static List<MacroSolverSettings.MacroStep> ParseMacro(string text, bool raphParseEN = false)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return res;
            }

            using (System.IO.StringReader reader = new System.IO.StringReader(text))
            {
                string line = "";
                while ((line = reader.ReadLine()!) != null)
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 1) continue;

                    var iStart = 0;
                    if (parts[0].Equals("/ac", StringComparison.CurrentCultureIgnoreCase) || parts[0].Equals("/action", StringComparison.CurrentCultureIgnoreCase))
                        ++iStart;
                    else if (parts[0].Contains("/", StringComparison.CurrentCultureIgnoreCase))
                        continue;

                    var builder = new StringBuilder();
                    for (int i = iStart; i < parts.Length; i++)
                    {
                        if (parts[i].Contains("<")) continue;
                        builder.Append(parts[i]);
                        builder.Append(" ");
                    }
                    var action = builder.ToString().Trim();
                    action = action.Replace("\"", "");
                    if (string.IsNullOrEmpty(action)) continue;

                    if (action.Equals("Artisan Recommendation", StringComparison.CurrentCultureIgnoreCase) || action.Equals("*"))
                    {
                        res.Add(new() { Action = Skills.None });
                        continue;
                    }

                    // Accept names in Artisan's language as well as the game client's, since in-game macros are always written in the latter.
                    var clientLanguage = Svc.ClientState.ClientLanguage;
                    var alsoClient = !raphParseEN && clientLanguage != LuminaSheets.Language;
                    bool Matches(Skills s, Func<string, string> normalise)
                        => normalise(s.NameOfAction(raphParseEN)).Equals(action, StringComparison.CurrentCultureIgnoreCase)
                        || (alsoClient && normalise(s.NameOfAction(clientLanguage)).Equals(action, StringComparison.CurrentCultureIgnoreCase));

                    var act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => Matches(s, n => n));
                    if (act == default)
                    {
                        act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => Matches(s, n => n.Replace(" ", "").Replace("'", "")));
                        if (act == default)
                        {
                            DuoLog.Error(string.Format(MacrosStrings.UnableToParseActionX, action));
                            continue;
                        }
                    }
                    res.Add(new() { Action = act });
                }
            }
            return res;
        }

        private static void OpenMacroNamePopup(MacroNameUse use)
        {
            _newMacroName = string.Empty;
            _keyboardFocus = true;
            ImGui.OpenPopup($"{MacroNamePopupLabel}{use}");
        }

        internal static List<MacroSolverSettings.MacroStep> ParseMacro(IEnumerable<int> skillIds, CraftState craft)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (skillIds.Count() == 0)
            {
                return res;
            }

            var step = Simulator.CreateInitial(craft, 0);
            for (int i = 0; i < skillIds.Count(); i++)
            {
                var act = (Skills)skillIds.ElementAt(i);
                var nextAct = (Skills)skillIds.ElementAtOrDefault(i + 1);

                var nextStep = Simulator.Execute(craft, step, act, 0, 1);

                res.Add(new() { Action = act });

                if (act == Skills.GreatStrides && nextAct == Skills.ByregotsBlessing && step.Durability > 10)
                {
                    res[i].ExcludeExcellent = true;
                    res[i].ReplacementAction = Skills.ByregotsBlessing;
                    res[i].ReplaceOnExclude = true;
                }

                if (i > 0 && res[i - 1].ExcludeExcellent && act == Skills.ByregotsBlessing)
                {
                    res[i].ExcludePoor = true;
                    res[i].ReplacementAction = Skills.Observe;
                    res[i].ReplaceOnExclude = true;
                }

                step = nextStep.Item2;
            }

            return res;
        }

        internal enum MacroNameUse
        {
            SaveCurrent,
            NewMacro,
            DuplicateMacro,
            FromClipboard,
        }
    }
}
