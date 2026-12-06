using Artisan.Autocraft;
using Artisan.IPC;
using Artisan.RawInformation;
using Artisan.UI;
using Artisan.UI.Tables;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Artisan.CraftingLists
{
    // The Crafting Lists tab: toolbar, the list of lists, and the actions for the selected one.
    internal partial class CraftingListUI
    {
        private const string NewListPopup = "###artisanNewList";

        private static bool showPremade;
        private static bool reorderMode;
        private static string search = string.Empty;
        private static string newListName = string.Empty;
        private static bool openNewListPopup;
        private static bool focusNewListName;
        private static float footerHeight;

        internal static void Draw()
        {
            try
            {
                Widgets.PageHeader(Dalamud.Interface.FontAwesomeIcon.ClipboardList, CommonStrings.CraftingLists, ListsStrings.CraftingListsAreAFantasticWayTo);

                DrawToolbar();
                DrawNewListPopup();
                DrawFilters();

                // The lists scroll on their own; the selected list's actions stay pinned beneath them
                var reserve = footerHeight > 0f ? footerHeight : Theme.Px(120f);
                var listHeight = MathF.Max(Theme.Px(120f), ImGui.GetContentRegionAvail().Y - reserve - ImGui.GetStyle().ItemSpacing.Y);
                using (ImRaii.Child("###ArtisanLists", new Vector2(0, listHeight), false))
                    DrawLists();

                var footerTop = ImGui.GetCursorPosY();
                DrawSelectedList();
                footerHeight = ImGui.GetCursorPosY() - footerTop;

                Teamcraft.DrawImportWindow();
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        /// <summary>New list, and the two ways of importing one.</summary>
        private static void DrawToolbar()
        {
            var labels = new[] { ListsStrings.NewList, ListsStrings.ImportListFromClipboardArtisanExport, $"Teamcraft: {ListsStrings.Import}" };
            var icons = new[] { FontAwesomeIcon.Plus, FontAwesomeIcon.Clipboard, FontAwesomeIcon.Download };
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var avail = ImGui.GetContentRegionAvail().X;
            var widest = labels.Max(l => ImGui.CalcTextSize(l).X) + Theme.Px(22f) + Theme.Px(Theme.Space.Sm) + Theme.Px(Theme.Space.Lg) * 2f;
            var perRow = Math.Clamp((int)((avail + gap) / (widest + gap)), 1, 3);
            var width = (avail - gap * (perRow - 1)) / perRow;

            for (var i = 0; i < labels.Length; i++)
            {
                if (i % perRow != 0) ImGui.SameLine(0, gap);
                if (!MacroUI.ActionButton($"###listAction{i}", icons[i], labels[i], width, primary: i == 0))
                    continue;

                switch (i)
                {
                    case 0:
                        newListName = string.Empty;
                        openNewListPopup = true;
                        focusNewListName = true;
                        break;
                    case 1:
                        ImportFromClipboard();
                        break;
                    case 2:
                        Teamcraft.openImportWindow = true;
                        break;
                }
            }

            ImGui.Spacing();
        }

        private static void ImportFromClipboard()
        {
            try
            {
                var clipboard = ImGui.GetClipboardText();
                if (clipboard == string.Empty)
                {
                    Notify.Error(ListsStrings.ClipboardIsEmpty);
                    return;
                }

                if (clipboard.TryParseJson<NewCraftingList>(out var import))
                {
                    import.IsPremade = false;
                    import.SetID();
                    import.Save(true);
                }
                else
                {
                    Notify.Error(ListsStrings.InvalidImportString);
                }
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        private static void DrawNewListPopup()
        {
            if (openNewListPopup)
            {
                ImGui.OpenPopup(NewListPopup);
                openNewListPopup = false;
            }

            using var popup = ImRaii.Popup(NewListPopup);
            if (!popup)
                return;

            if (focusNewListName)
            {
                ImGui.SetKeyboardFocusHere();
                focusNewListName = false;
            }

            ImGui.SetNextItemWidth(Theme.Px(260f));
            var entered = ImGui.InputTextWithHint("###newListName", CommonStrings.ListName, ref newListName, 100, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            using (ImRaii.Disabled(string.IsNullOrWhiteSpace(newListName)))
                entered |= ImGui.Button(ListsStrings.NewList);

            if (entered && !string.IsNullOrWhiteSpace(newListName))
            {
                var list = new NewCraftingList { Name = newListName.Trim() };
                list.SetID();
                list.Save(true);
                showPremade = false;
                ImGui.CloseCurrentPopup();
            }
        }

        /// <summary>Which set of lists to show, a search box, and the reorder switch.</summary>
        private static void DrawFilters()
        {
            if (Widgets.Chip("###listsUser", ListsStrings.UserLists, !showPremade))
                showPremade = false;
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            if (Widgets.Chip("###listsPremade", ListsStrings.PremadeLists, showPremade))
                showPremade = true;

            // Search fills the rest of the line when there is room, or takes its own line
            ImGui.SameLine(0, Theme.Px(Theme.Space.Md));
            if (ImGui.GetContentRegionAvail().X < Theme.Px(140f))
                ImGui.NewLine();
            Widgets.SearchBox("###listSearch", CommonStrings.Search, ref search, ImGui.GetContentRegionAvail().X, 100);

            var canReorder = !showPremade && search.Length == 0 && P.Config.NewCraftingLists.Count > 1 && !Processing;
            if (canReorder)
                Widgets.ToggleSwitchLabeled(MacrosStrings.ReorderModeClickAndDragToReorder + "###listsReorder", ref reorderMode);
            else
                reorderMode = false;

            Theme.GradientDivider();
        }

        private static void DrawLists()
        {
            var lists = showPremade ? P.PremadeLists.PremadeCraftingLists : P.Config.NewCraftingLists;
            NewCraftingList? toDelete = null;
            NewCraftingList? toDuplicate = null;

            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(Theme.Space.Xs))))
            {
                for (var i = 0; i < lists.Count; i++)
                {
                    var list = lists[i];
                    if (search.Length > 0 && list.Name?.Contains(search, StringComparison.InvariantCultureIgnoreCase) != true)
                        continue;

                    var action = ListRow(list, !showPremade);

                    // Drag to reorder: once the pointer leaves the held row, swap with the neighbour it moved towards
                    if (reorderMode && ImGui.IsItemActive() && !ImGui.IsItemHovered())
                    {
                        var next = i + (ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Y < 0f ? -1 : 1);
                        if (next >= 0 && next < lists.Count)
                        {
                            lists[i] = lists[next];
                            lists[next] = list;
                            P.Config.Save();
                            ImGui.ResetMouseDragDelta();
                        }
                    }

                    switch (action)
                    {
                        case RowAction.Open when !reorderMode:
                            OpenEditor(list);
                            break;
                        case RowAction.ToggleSelect when !Processing:
                            selectedList = selectedList.ID == list.ID ? new NewCraftingList() : list;
                            break;
                        case RowAction.Duplicate:
                            toDuplicate = list;
                            break;
                        case RowAction.Delete:
                            toDelete = list;
                            break;
                    }
                }
            }

            // Applied after the loop: the collection can't change while it is being walked
            if (toDuplicate is not null)
            {
                var copy = toDuplicate.JSONClone();
                copy.Name = string.Format(ListsStrings.XCopy, toDuplicate.Name);
                copy.IsPremade = false;
                copy.SetID();
                copy.Save();
            }

            if (toDelete is not null)
                DeleteList(toDelete);
        }

        private static void OpenEditor(NewCraftingList list)
        {
            if (!P.ws.Windows.Any(x => x.WindowName.Contains(list.ID.ToString())))
            {
                Interface.SetupValues();
                _ = new ListEditor(list);
            }
            else if (P.ws.Windows.TryGetFirst(x => x.WindowName.Contains(list.ID.ToString()), out var window))
            {
                window.BringToFront();
            }

            if (!Processing)
                selectedList = list;
        }

        private static void DeleteList(NewCraftingList list)
        {
            if (P.ws.Windows.TryGetFirst(x => x.WindowName.Contains(list.ID.ToString()) && x.GetType() == typeof(ListEditor), out var window))
                P.ws.RemoveWindow(window);

            P.Config.NewCraftingLists.Remove(list);
            P.Config.Save();

            Feesh.ReleaseAll();

            if (!Processing && selectedList.ID == list.ID)
                selectedList = new NewCraftingList();
        }

        private enum RowAction { None, Open, ToggleSelect, Duplicate, Delete }

        /// <summary>
        ///     One list as a row: name and ID, how many recipes it holds, and (for the user's own lists)
        ///     duplicate and delete at the right. Left click opens it, right click selects it without opening.
        /// </summary>
        private static RowAction ListRow(NewCraftingList list, bool editable)
        {
            var isSelected = selectedList.ID == list.ID && list.ID != 0;
            var disabled = (Processing && isSelected) || list.Locked;
            var result = RowAction.None;

            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.LineRow(40f));
            var pos = ImGui.GetCursorScreenPos();
            var iconButton = Theme.LineRow(30f);
            var showActions = editable && !reorderMode && !disabled;
            var actionsWidth = showActions ? iconButton * 2f + Theme.Px(Theme.Space.Xs) : 0f;

            var hovered = !disabled && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(pos, pos + size);
            var hoverT = Anim.Ease(ImGui.GetID($"###listRowHover{list.ID}"), hovered ? 1f : 0f);
            var selT = Anim.Ease(ImGui.GetID($"###listRowSel{list.ID}"), isSelected ? 1f : 0f);

            // Background first, then the invisible buttons on top of it
            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT)), rounding);
            if (selT > 0.01f)
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.AccentSoft with { W = Theme.AccentSoft.W * selT }), rounding);
            draw.AddRect(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Border, Theme.BorderStrong, hoverT)), rounding, ImDrawFlags.None, 1f);
            if (selT > 0.01f)
                Widgets.GradientOutline(pos, pos + size, rounding, Theme.Px(1.5f), selT);

            using (ImRaii.Disabled(disabled))
            {
                if (ImGui.InvisibleButton($"###list{list.ID}", new Vector2(size.X - actionsWidth, size.Y)))
                    result = RowAction.Open;
                if (ImGui.IsItemHovered())
                    ImGui.SetMouseCursor(reorderMode ? ImGuiMouseCursor.ResizeNs : ImGuiMouseCursor.Hand);
                if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    result = RowAction.ToggleSelect;
            }
            var held = reorderMode && ImGui.IsItemActive();
            var mainMin = ImGui.GetItemRectMin();
            var mainMax = ImGui.GetItemRectMax();
            var focused = Widgets.HasNavFocus();

            var alpha = disabled ? 0.45f : 1f;
            var pad = Theme.Px(Theme.Space.Md);
            var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            var x = pos.X + pad;

            var lead = (reorderMode ? FontAwesomeIcon.GripVertical : FontAwesomeIcon.ClipboardList).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(lead);
                var colour = isSelected ? Theme.Accent : Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT);
                draw.AddText(new Vector2(x + (Theme.Px(18f) - g.X) / 2f, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(colour with { W = alpha }), lead);
            }
            x += Theme.Px(18f) + Theme.Px(Theme.Space.Sm);

            // Right side, from the edge inwards: the two actions, then the recipe count
            var right = pos.X + size.X - pad - actionsWidth;
            var count = $"{ListsStrings.Recipes}: {list.Recipes.Count}";
            {
                var padX = Theme.Px(Theme.Space.Sm);
                var padY = Theme.Px(2f);
                var ts = ImGui.CalcTextSize(count);
                var bs = new Vector2(ts.X + padX * 2f, ts.Y + padY * 2f);
                right -= bs.X;
                var bp = new Vector2(right, pos.Y + (size.Y - bs.Y) / 2f);
                var colour = list.Recipes.Count == 0 ? Theme.TextMuted : Theme.Info;
                draw.AddRectFilled(bp, bp + bs, Theme.U32(colour with { W = 0.16f * alpha }), bs.Y / 2f);
                draw.AddText(bp + new Vector2(padX, padY), Theme.U32(colour with { W = alpha }), count);
                right -= Theme.Px(Theme.Space.Sm);
            }

            draw.PushClipRect(new Vector2(x, pos.Y), new Vector2(right, pos.Y + size.Y), true);
            var name = list.Name ?? string.Empty;
            draw.AddText(new Vector2(x, textY), Theme.U32((isSelected ? Theme.Accent : Theme.Text) with { W = alpha }), name);
            draw.AddText(new Vector2(x + ImGui.CalcTextSize(name).X + Theme.Px(Theme.Space.Sm), textY), Theme.U32(Theme.TextFaint with { W = alpha }), $"ID: {list.ID}");
            draw.PopClipRect();

            if (held)
                Widgets.GradientOutline(pos, pos + size, rounding, Theme.Px(1.5f));
            if (focused)
                Widgets.FocusRing(mainMin, mainMax, rounding);

            if (showActions)
            {
                // Each icon is placed outright: SameLine would snap the second one back to the top of the
                // row's line, leaving it higher than the first.
                var actionPos = new Vector2(pos.X + size.X - actionsWidth - Theme.Px(Theme.Space.Xs), pos.Y + (size.Y - iconButton) / 2f);
                ImGui.SetCursorScreenPos(actionPos);
                if (RowIcon($"###dup{list.ID}", FontAwesomeIcon.Copy, ListsStrings.Duplicate, iconButton, Theme.Text, hoverT))
                    result = RowAction.Duplicate;
                ImGui.SetCursorScreenPos(actionPos + new Vector2(iconButton + Theme.Px(Theme.Space.Xs), 0f));
                if (RowIcon($"###del{list.ID}", FontAwesomeIcon.Trash, ListsStrings.DeleteListHoldCtrl, iconButton, Theme.Danger, hoverT) && ImGui.GetIO().KeyCtrl)
                    result = RowAction.Delete;

                // Put the cursor back under the row, whatever the icons did to it
                ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + size.Y + ImGui.GetStyle().ItemSpacing.Y));
                ImGui.Dummy(Vector2.Zero);
            }

            return result;
        }

        /// <summary>A small icon button on a row, visible while the row is hovered. True when clicked.</summary>
        private static bool RowIcon(string id, FontAwesomeIcon icon, string tooltip, float size, Vector4 colour, float rowHover)
        {
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton(id, new Vector2(size));
            var hovered = ImGui.IsItemHovered();
            var hoverT = Anim.ForItem(Anim.Hover, hovered);
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(tooltip);
            }

            var draw = ImGui.GetWindowDrawList();
            if (hoverT > 0.01f)
                draw.AddRectFilled(pos, pos + new Vector2(size), Theme.U32(colour with { W = 0.16f * hoverT }), Theme.Px(Theme.Radius.Sm));

            var glyph = icon.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(glyph);
                var visible = MathF.Max(rowHover * 0.7f, hoverT);
                draw.AddText(pos + (new Vector2(size) - g) / 2f, Theme.U32(Theme.Lerp(Theme.TextMuted, colour, hoverT) with { W = MathF.Max(0.25f, visible) }), glyph);
            }

            if (Widgets.HasNavFocus()) Widgets.FocusRing(pos, pos + new Vector2(size), Theme.Px(Theme.Radius.Sm));
            return clicked;
        }

        /// <summary>The selected list's name and what can be done with it: start, restock, export.</summary>
        private static void DrawSelectedList()
        {
            if (selectedList.ID == 0)
            {
                using (Widgets.Card("listsSelected", Theme.Space.Md, raised: false))
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                    ImGui.TextWrapped(ListsStrings.LeftClickAListToOpenThe);
                    ImGui.PopStyleColor();
                }
                return;
            }

            using var card = Widgets.Card("listsSelected");

            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(FontAwesomeIcon.ClipboardCheck.ToIconString());
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(selectedList.Name ?? string.Empty);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
            Widgets.Badge($"{ListsStrings.Recipes}: {selectedList.Recipes.Count}", Theme.Info);

            // Which buttons apply right now
            var buttons = new List<(FontAwesomeIcon Icon, string Label, bool Primary, bool Enabled, Action Click)>();
            var idle = !Endurance.Enable && !Processing;
            buttons.Add((FontAwesomeIcon.Play, ListsStrings.StartCraftingList, true, idle && ListPlan.HasCrafts(selectedList), () => ListPreflightWindow.Start(selectedList)));

            if (RetainerInfo.ATools)
            {
                if (RetainerInfo.TM.IsBusy)
                    buttons.Add((FontAwesomeIcon.Stop, ListsStrings.AbortCollectingFromRetainer, false, idle, () => RetainerInfo.TM.Abort()));
                else
                {
                    var bellInReach = BellPromptWindow.BellAvailable;
                    var list = selectedList;
                    buttons.Add((FontAwesomeIcon.ConciergeBell, ListsStrings.RestockInventoryFromRetainers, false, idle && bellInReach,
                        () => BellPromptWindow.Restock(() => Task.Run(() => RetainerInfo.RestockFromRetainers(list)))));
                }
            }

            buttons.Add((FontAwesomeIcon.Upload, $"Teamcraft: {ListsStrings.ExportList}", false, true, Teamcraft.ExportSelectedListToTC));

            var gap = ImGui.GetStyle().ItemSpacing.X;
            var avail = ImGui.GetContentRegionAvail().X;
            var widest = buttons.Max(b => ImGui.CalcTextSize(b.Label).X) + Theme.Px(22f) + Theme.Px(Theme.Space.Sm) + Theme.Px(Theme.Space.Lg) * 2f;
            var perRow = Math.Clamp((int)((avail + gap) / (widest + gap)), 1, buttons.Count);
            var width = (avail - gap * (perRow - 1)) / perRow;

            for (var i = 0; i < buttons.Count; i++)
            {
                if (i % perRow != 0) ImGui.SameLine(0, gap);
                var b = buttons[i];
                using (ImRaii.Disabled(!b.Enabled))
                {
                    if (MacroUI.ActionButton($"###selectedListAction{i}", b.Icon, b.Label, width, b.Primary))
                        b.Click();
                }
            }

            if (!RetainerInfo.ATools)
            {
                var warning = !RetainerInfo.AToolsInstalled ? ListsStrings.PleaseInstallAllaganToolsForRetainerFeatures
                    : !RetainerInfo.AToolsEnabled ? ListsStrings.PleaseEnableAllaganToolsForRetainerFeatures
                    : null;
                if (warning is not null)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                    ImGui.TextWrapped(warning);
                    ImGui.PopStyleColor();
                }
            }
        }
    }
}
