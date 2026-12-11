using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.UI
{
    /// <summary>
    ///     Shown instead of starting a list when the list is going to run out of a crafted ingredient part
    ///     way through. Says what is missing and offers to add the crafts, start regardless, or back out.
    /// </summary>
    internal class ListPreflightWindow : Window
    {
        private static ListPreflightWindow? instance;

        private NewCraftingList? list;
        private List<ListPlan.Gap> gaps = new();

        /// <summary>How many of each missing item the retainers hold, and whether fetching them would be enough.</summary>
        private Dictionary<uint, int> onRetainers = new();
        private bool restockHelps, restockFixes;

        /// <summary>How many of each item would still be missing once a restock had been done.</summary>
        private Dictionary<uint, int> shortAfterRestock = new();

        /// <summary>Inventory slots the list (and a restock) will want, against how many are free.</summary>
        private int slotsNeeded, restockSlots, freeSlots;

        public ListPreflightWindow() : base("###ArtisanListPreflight", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
        }

        /// <summary>Starts the list, unless it has gaps, in which case the player is asked first. True if it started.</summary>
        public static bool Start(NewCraftingList list) => Start(list, false);

        /// <summary>Runs the check and shows the warning whatever it finds, without ever starting the list. For debugging.</summary>
        public static void Preview(NewCraftingList list) => Start(list, true);

        /// <summary>Set while the window was opened by <see cref="Preview"/>: nothing in it may start the list.</summary>
        private bool previewOnly;

        private static bool Start(NewCraftingList list, bool preview)
        {
            StopWatchingRestock();

            // A list with nothing to craft would start and finish in the same breath
            if (!preview && !ListPlan.HasCrafts(list))
            {
                Notify.Error(ListsStrings.ListHasNothingToCraft);
                return false;
            }

            var plan = instance is null ? default : ListPlan.Examine(list);
            var gaps = plan.Gaps ?? new();
            var free = ListPlan.FreeInventorySlots();
            if (!preview && gaps.Count == 0 && plan.SlotsNeeded <= free)
            {
                Begin(list);
                return true;
            }

            instance!.list = list;
            instance.gaps = gaps;
            instance.previewOnly = preview;
            instance.freeSlots = free;
            instance.slotsNeeded = plan.SlotsNeeded;
            instance.restockSlots = 0;
            instance.onRetainers.Clear();
            instance.shortAfterRestock.Clear();
            instance.restockHelps = instance.restockFixes = false;
            if (RetainerInfo.ATools)
            {
                foreach (var gap in gaps)
                {
                    var held = RetainerInfo.GetRetainerItemCount(gap.Item.RowId);
                    if (held > 0) instance.onRetainers[gap.Item.RowId] = held;
                }

                if (instance.onRetainers.Count > 0)
                {
                    var afterPlan = ListPlan.Examine(list, afterRestock: true);
                    var after = afterPlan.Gaps;
                    foreach (var left in after)
                        instance.shortAfterRestock[left.Item.RowId] = left.Short;
                    instance.restockFixes = after.Count == 0;
                    instance.restockHelps = after.Sum(x => x.Short) < gaps.Sum(x => x.Short);
                    if (instance.restockHelps)
                    {
                        // Restocking is the suggested way forward, so size the inventory for it
                        instance.slotsNeeded = afterPlan.SlotsNeeded;
                        instance.restockSlots = afterPlan.RestockSlots;
                    }
                }
            }
            instance.WindowName = $"{ListsStrings.PreflightTitle}###ArtisanListPreflight";
            instance.Position = BellPromptWindow.NearMouse(new System.Numerics.Vector2(Theme.Px(520f), Theme.Px(420f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
            return false;
        }

        // ---------------------------------------------------------------- restock, then start

        private static NewCraftingList? awaitingRestock;
        private static long restockRequestedAt;
        private static long restockFinishedAt;
        private static bool restockSeenRunning;

        /// <summary>
        ///     Watches a restock that was asked for from this window. Once it has finished, the list is put
        ///     through the same check again: it starts if nothing is missing any more, and otherwise the
        ///     warning comes back with whatever is still short.
        /// </summary>
        private static void StartAfterRestock(NewCraftingList list)
        {
            awaitingRestock = list;
            restockRequestedAt = System.Environment.TickCount64;
            restockFinishedAt = 0;
            restockSeenRunning = false;
            Svc.Framework.Update -= WatchRestock;
            Svc.Framework.Update += WatchRestock;
        }

        /// <summary>Stops waiting on a restock without starting anything.</summary>
        public static void StopWatchingRestock()
        {
            awaitingRestock = null;
            Svc.Framework.Update -= WatchRestock;
        }

        private static void WatchRestock(Dalamud.Plugin.Services.IFramework framework)
        {
            if (awaitingRestock is not { } list)
            {
                StopWatchingRestock();
                return;
            }

            var now = System.Environment.TickCount64;
            if (RetainerInfo.TM.IsBusy)
            {
                restockSeenRunning = true;
                restockFinishedAt = 0;
                return;
            }

            if (!restockSeenRunning)
            {
                // Still walking to a bell, or the restock is about to be queued. If neither, it never happened
                // (the walk was cancelled, or the retainers had nothing to give).
                if (!BellPromptWindow.Active && now - restockRequestedAt > 5000)
                    StopWatchingRestock();
                return;
            }

            // Finished: wait until the bell has let go of the player and things have settled
            if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell])
            {
                restockFinishedAt = 0;
                return;
            }
            if (restockFinishedAt == 0)
            {
                restockFinishedAt = now;
                return;
            }
            if (now - restockFinishedAt < 750)
                return;

            StopWatchingRestock();
            if (!Endurance.Enable && !CraftingListUI.Processing)
                Start(list);
        }

        private static void Begin(NewCraftingList list)
        {
            CraftingListUI.selectedList = list;
            CraftingListUI.StartList();
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            if (list is null)
            {
                IsOpen = false;
                return;
            }

            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Theme.Px(460f));
            if (gaps.Count > 0)
            {
                ImGui.TextUnformatted(ListsStrings.PreflightIntro);
                ImGui.Spacing();
            }

            var crafted = gaps.Where(x => x.CanBeCrafted).ToList();
            var materials = gaps.Where(x => !x.CanBeCrafted).ToList();

            // Long lists scroll rather than growing the window off the screen
            var lineHeight = ImGui.GetTextLineHeightWithSpacing();
            var lines = gaps.Count * 2 + gaps.Count(x => onRetainers.ContainsKey(x.Item.RowId)) + crafted.Count(x => x.OnList) + (crafted.Count > 0 ? 1.5f : 0f) + (materials.Count > 0 ? 1.5f : 0f);
            if (gaps.Count > 0)
            using (ImRaii.Child("###preflightGaps", new System.Numerics.Vector2(Theme.Px(480f), System.MathF.Min(lines * lineHeight, Theme.Px(380f))), false))
            {
                ImGui.PushTextWrapPos(Theme.Px(460f));
                DrawGroup(ListsStrings.PreflightCraftedHeading, crafted);
                DrawGroup(ListsStrings.PreflightMaterialsHeading, materials);
                ImGui.PopTextWrapPos();
            }
            if (previewOnly)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextUnformatted($"[Debug preview] {gaps.Count} item(s) short · needs {slotsNeeded} slot(s), restock {restockSlots}, {freeSlots} free"
                    + (gaps.Count == 0 && slotsNeeded <= freeSlots ? " · the list would start without a warning" : string.Empty));
                ImGui.PopStyleColor();
            }
            if (slotsNeeded > freeSlots)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                ImGui.TextUnformatted(string.Format(ListsStrings.PreflightSpace, slotsNeeded, freeSlots));
                ImGui.PopStyleColor();
            }
            ImGui.PopTextWrapPos();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var busy = Endurance.Enable || CraftingListUI.Processing;

            // Only crafted items that aren't on the list and that a restock wouldn't cover get added
            var addable = crafted.Any(x => !x.OnList && (onRetainers.Count == 0 || shortAfterRestock.GetValueOrDefault(x.Item.RowId) > 0));

            if (restockHelps)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Theme.Px(460f));
                ImGui.PushStyleColor(ImGuiCol.Text, restockFixes ? Theme.Success : Theme.Info);
                ImGui.TextUnformatted(restockFixes ? ListsStrings.PreflightRestockFixes : ListsStrings.PreflightRestockHelps);
                ImGui.PopStyleColor();
                if (restockSlots > freeSlots)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                    ImGui.TextUnformatted(string.Format(ListsStrings.PreflightRestockSpace, restockSlots, freeSlots));
                    ImGui.PopStyleColor();
                }

                var bellInReach = BellPromptWindow.BellAvailable;
                if (!bellInReach)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                    ImGui.TextUnformatted(ListsStrings.PreflightNeedBell);
                    ImGui.PopStyleColor();
                }
                ImGui.PopTextWrapPos();

                using (ImRaii.Disabled(busy || !bellInReach || RetainerInfo.TM.IsBusy))
                {
                    if (MacroUI.ActionButton("###preflightRestock", Dalamud.Interface.FontAwesomeIcon.ConciergeBell, ListsStrings.RestockInventoryFromRetainers, ImGui.CalcTextSize(ListsStrings.RestockInventoryFromRetainers).X + Theme.Px(64f), true))
                    {
                        var target = list;
                        BellPromptWindow.Restock(() => System.Threading.Tasks.Task.Run(() => RetainerInfo.RestockFromRetainers(target)));
                        if (!previewOnly)
                            StartAfterRestock(target);
                        IsOpen = false;
                    }
                }
                ImGui.Spacing();
            }

            if (addable)
            using (ImRaii.Disabled(list.IsPremade))
            {
                if (ImGui.Button(ListsStrings.AddAllAsSubcrafts))
                {
                    ListPlan.AddMissingCrafts(list);
                    Notify.Success(ListsStrings.SubcraftsAddedToList);
                    IsOpen = false;
                }
            }

            if (addable)
                ImGui.SameLine();
            using (ImRaii.Disabled(busy || previewOnly))
            {
                if (ImGui.Button(ListsStrings.StartAnyway))
                {
                    Begin(list);
                    IsOpen = false;
                }
            }

            ImGui.SameLine();
            if (ImGui.Button(ListsStrings.Cancel))
                IsOpen = false;
        }

        private void DrawGroup(string heading, List<ListPlan.Gap> group)
        {
            if (group.Count == 0)
                return;

            ImGui.TextUnformatted(heading);
            ImGui.Indent();
            foreach (var gap in group)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                ImGui.TextUnformatted($"{gap.Item.RowId.NameOfItem()} ×{gap.Short}");
                ImGui.PopStyleColor();

                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.Indent();
                if (gap.OnList)
                    ImGui.TextUnformatted(string.Format(ListsStrings.ListCraftsX, gap.ListMakes));
                if (onRetainers.TryGetValue(gap.Item.RowId, out var held))
                {
                    // Whether fetching what the retainers hold is enough for this item
                    var stillShort = shortAfterRestock.TryGetValue(gap.Item.RowId, out var left) ? left : 0;
                    var verdict = stillShort <= 0 ? ListsStrings.RestockCoversThis : string.Format(ListsStrings.RestockLeavesXShort, stillShort);
                    ImGui.PushStyleColor(ImGuiCol.Text, stillShort <= 0 ? Theme.Success : Theme.Info);
                    ImGui.TextUnformatted($"{string.Format(ListsStrings.RetainersHoldX, held)} · {verdict}");
                    ImGui.PopStyleColor();
                }
                ImGui.TextUnformatted($"{ListsStrings.UsedToCraft}: {string.Join(", ", gap.UsedBy.Select(x => x.NameOfRecipe()))}");
                ImGui.Unindent();
                ImGui.PopStyleColor();
            }
            ImGui.Unindent();
            ImGui.Spacing();
        }
    }
}
