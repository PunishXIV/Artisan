using Artisan.CraftingLists;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Dalamud.Interface.Windowing;
using ECommons.ImGuiMethods;
using Dalamud.Bindings.ImGui;
using System;

namespace Artisan.UI
{
    internal class ProcessingWindow : Window
    {
        public ProcessingWindow() : base("Processing List###ProcessingList", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            SizeCondition = ImGuiCond.Appearing;
        }

        public override bool DrawConditions()
        {
            if (CraftingListUI.Processing)
                return true;

            return false;
        }

        public override void PreDraw()
        {
            if (!P.Config.DisableTheme)
            {
                P.Style.Push();
                P.StylePushed = true;
            }
        }

        public override void PostDraw()
        {
            if (P.StylePushed)
            {
                P.Style.Pop();
                P.StylePushed = false;
            }
        }

        public unsafe override void Draw()
        {
            try
            {
                if (CraftingListUI.Processing)
                {
                    CraftingListFunctions.ProcessList(CraftingListUI.selectedList);

                    //if (ImGuiEx.AddHeaderIcon("OpenConfig", FontAwesomeIcon.Cog, new ImGuiEx.HeaderIconOptions() { Tooltip = "Open Config" }))
                    //{
                    //    P.PluginUi.IsOpen = true;
                    //}

                    ImGui.Text(string.Format(ListsStrings.NowProcessingX, CraftingListUI.selectedList.Name));
                    ImGui.Separator();
                    ImGui.Spacing();
                    if (CraftingListUI.CurrentProcessedItem != 0)
                    {
                        ImGuiEx.TextV(string.Format(ListsStrings.CraftingX, LuminaSheets.RecipeSheet[CraftingListUI.CurrentProcessedItem].ItemResult.Value.Name.ToDalamudString().ToString()));
                        ImGuiEx.TextV(string.Format(ListsStrings.CurrentItemProgressXX, CraftingListUI.CurrentProcessedItemCount, CraftingListUI.CurrentProcessedItemListCount));
                        ImGuiEx.TextV(string.Format(ListsStrings.OverallListProgressXX, CraftingListFunctions.CurrentIndex + 1, CraftingListUI.selectedList.ExpandedList.Count));

                        string duration = CraftingListFunctions.ListEndTime == TimeSpan.Zero ? "Unknown" : string.Format("{0:D2}d {1:D2}h {2:D2}m {3:D2}s", CraftingListFunctions.ListEndTime.Days, CraftingListFunctions.ListEndTime.Hours, CraftingListFunctions.ListEndTime.Minutes, CraftingListFunctions.ListEndTime.Seconds);
                        ImGuiEx.TextV(string.Format(CommonStrings.ApproximateRemainingDurationX, duration));

                    }

                    if (!CraftingListFunctions.Paused)
                    {
                        if (ImGui.Button(ListsStrings.Pause))
                        {
                            CraftingListFunctions.Paused = true;
                            P.TM.Abort();
                            CraftingListFunctions.CLTM.Abort();
                            PreCrafting.Tasks.Clear();
                        }
                    }
                    else
                    {
                        if (ImGui.Button(ListsStrings.Resume))
                        {
                            if (Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
                            {
                                var recipe = LuminaSheets.RecipeSheet[CraftingListUI.CurrentProcessedItem];
                                PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), default));
                            }

                            CraftingListFunctions.Paused = false;
                        }
                    }

                    ImGui.SameLine();
                    if (ImGui.Button(ListsStrings.Cancel))
                    {
                        CraftingListUI.Processing = false;
                        CraftingListFunctions.Paused = false;
                        P.TM.Abort();
                        CraftingListFunctions.CLTM.Abort();
                        PreCrafting.Tasks.Clear();
                        Crafting.CraftFinished -= CraftingListUI.UpdateListTimer;
                    }
                }
            }
            catch { }
        }
    }
}
