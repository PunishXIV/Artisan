using Dalamud.Game.ClientState.Keys;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Nodes;
using System;
using System.Numerics;
using Direction = FFXIVClientStructs.FFXIV.Component.GUI.AtkCursorNavigationDirection;

namespace Artisan.UI.KTK
{
    internal unsafe class NativeListButtons
    {
        const float TimersButtonHeight = 28f;
        const float TimersGrowBy = TimersButtonHeight * 2 + 6;

        // Node ids inside the game's addons, for the components our buttons sit next to.
        const uint WorkshopMaterialListId = 38;
        const uint SupplyListId = 23;
        const uint SupplyExpertListId = 24;
        const uint TimersFirstLowerRowId = 17;

        AddonController? workshopController;
        AddonController? supplyController;
        AddonController? timersController;

        TextButtonNode? workshopPhase;
        TextButtonNode? workshopPhasePrecrafts;
        TextButtonNode? supplyList;
        TextButtonNode? supplyListSubcrafts;
        TextButtonNode? timersList;
        TextButtonNode? timersListSubcrafts;

        // Controller navigation to and from our buttons, one per addon.
        readonly NativeNav workshopNav = new();
        readonly NativeNav supplyNav = new();
        readonly NativeNav timersNav = new();

        bool timersResized;
        bool? timersShiftShown;

        static bool Shift => Svc.KeyState[VirtualKey.SHIFT];

        public NativeListButtons()
        {
            workshopController = new()
            {
                AddonName = "SubmarinePartsMenu",
                OnUpdate = WorkshopUpdate,
                OnFinalize = _ => DisposeWorkshop(),
            };
            workshopController.Enable();

            supplyController = new()
            {
                AddonName = "GrandCompanySupplyList",
                OnUpdate = SupplyUpdate,
                OnFinalize = _ => DisposeSupply(),
            };
            supplyController.Enable();

            timersController = new()
            {
                AddonName = "ContentsInfoDetail",
                OnUpdate = TimersUpdate,
                OnFinalize = _ => DisposeTimers(),
            };
            timersController.Enable();
        }

        static Vector2 LocalPosition(AtkUnitBase* addon, AtkResNode* node)
        {
            var pos = Vector2.Zero;
            for (var n = node; n != null && n != addon->RootNode; n = n->ParentNode)
                pos += new Vector2(n->X, n->Y);
            return pos;
        }

        static TextButtonNode MakeButton(AtkUnitBase* addon, Vector2 position, Vector2 size, uint nodeId, Action onClick)
        {
            var button = new TextButtonNode
            {
                Position = position,
                Size = size,
                OnClick = onClick,
                TextTooltip = CraftingStrings.ButtonAddedByArtisan,
                NodeId = nodeId,
            };
            button.AttachNode(addon);
            return button;
        }

        static string GCLabel(bool subcrafts) => CraftingStrings.NativeCreateCraftingList + (subcrafts ? " " + CraftingStrings.NativeWithSubcraftsSuffix : "") + (Shift ? " " + CraftingStrings.NativeStarOnlySuffix : "");

        static void OpenLists()
        {
            P.PluginUi.IsOpen = true;
            P.PluginUi.OpenWindow = OpenWindow.Lists;
        }

        private void WorkshopUpdate(AtkUnitBase* addon)
        {
            if (addon->UldManager.NodeListCount < 38)
                return;

            var node = addon->UldManager.NodeList[2];
            if (workshopPhase is null)
            {
                var pos = LocalPosition(addon, node);
                var bottom = pos.Y + node->Height;
                var size = new Vector2(380, 28);
                workshopPhase = MakeButton(addon, new Vector2(pos.X + 4, bottom - 48), size, 100100, () => RecipeWindowUI.CreateWorkshopPhaseList(addon, false));
                workshopPhase.String = CraftingStrings.NativeCreateListForPhase;
                workshopPhasePrecrafts = MakeButton(addon, new Vector2(pos.X + 4, bottom - 18), size, 100101, () => RecipeWindowUI.CreateWorkshopPhaseList(addon, true));
                workshopPhasePrecrafts.String = CraftingStrings.NativeCreateListForPhaseWithPrecrafts;
                NativeNav.AssignIndices(addon, workshopPhase, workshopPhasePrecrafts);
            }

            var visible = node->IsVisible();
            workshopPhase.IsVisible = visible;
            workshopPhasePrecrafts!.IsVisible = visible;

            // The cursor lives in the list of materials, and the buttons come after it: down from its last
            // item goes through them, then carries on to the project's item icon as it did before.
            var list = visible ? NativeNav.Component(addon, WorkshopMaterialListId) : null;
            if (list is not null && workshopPhase.NavIndex != 0 && workshopPhasePrecrafts.NavIndex != 0)
            {
                workshopNav.LeaveAtEnds(list);

                var listIndex = list->CursorNavigationInfo.Index;
                var onwards = workshopNav.Insert(addon, list, Direction.Down, workshopPhase, workshopPhasePrecrafts);

                // Nothing else for the cursor to carry on to: go back round to the list
                if (onwards == listIndex || NativeNav.Find(addon, onwards) is null)
                    NativeNav.Set(workshopPhasePrecrafts, Direction.Down, listIndex);
            }
            else
            {
                workshopNav.Restore();
            }
        }

        private void SupplyUpdate(AtkUnitBase* addon)
        {
            var gcAddon = (AddonGrandCompanySupplyList*)addon;
            if (gcAddon->SupplyRadioButton is null)
                return;

            var node = addon->GetNodeById(27);
            if (node is null)
                return;

            if (supplyList is null)
            {
                var pos = LocalPosition(addon, node) - new Vector2(0, 10);
                var size = new Vector2(node->Width / 2f, 28);
                supplyList = MakeButton(addon, pos, size, 100110, () => { RecipeWindowUI.CreateGCListAgent(addon, false, Shift); OpenLists(); });
                supplyListSubcrafts = MakeButton(addon, pos + new Vector2(size.X, 0), size, 100111, () => { RecipeWindowUI.CreateGCListAgent(addon, true, Shift); OpenLists(); });
                NativeNav.AssignIndices(addon, supplyList, supplyListSubcrafts);
            }

            var radioNode = gcAddon->SupplyRadioButton->UldManager.NodeList[1];
            var onSupplyTab = radioNode is null || !radioNode->IsVisible();

            if (onSupplyTab && node->IsVisible())
                node->ToggleVisibility(false);

            supplyList.IsVisible = onSupplyTab;
            supplyListSubcrafts!.IsVisible = onSupplyTab;
            supplyList.String = GCLabel(false);
            supplyListSubcrafts.String = GCLabel(true);

            // The buttons are side by side under the list of items. That list is the only thing in the window
            // the cursor can be on, and the game keeps the cursor inside it, so it has to be opened up first.
            // Down from its last item then comes to ours, and so does up from its first.
            var list = onSupplyTab ? NativeNav.Component(addon, SupplyListId, SupplyExpertListId) : null;
            if (list is not null && supplyList.NavIndex != 0 && supplyListSubcrafts.NavIndex != 0)
            {
                supplyNav.LeaveAtEnds(list);

                var onwards = supplyNav.Insert(addon, list, Direction.Down, supplyList);
                if (onwards == 0)
                {
                    // Nothing else to go on to: wrap around to the list
                    supplyNav.Point(list, Direction.Up, supplyList.NavIndex);
                    onwards = list->CursorNavigationInfo.Index;
                    NativeNav.Set(supplyList, Direction.Down, onwards);
                }

                NativeNav.Set(supplyListSubcrafts, Direction.Up, list->CursorNavigationInfo.Index);
                NativeNav.Set(supplyListSubcrafts, Direction.Down, onwards);
                NativeNav.Pair(supplyList, supplyListSubcrafts);
            }
            else
            {
                supplyNav.Restore();
            }
        }

        private void TimersUpdate(AtkUnitBase* addon)
        {
            var node = addon->GetNodeById(15);
            if (node is null)
                return;

            var isSupply = addon->AtkValuesCount > 233 && addon->AtkValues[233].Type == AtkValueType.Int;

            if (isSupply && !timersResized)
            {
                var splitY = LocalPosition(addon, node).Y;
                var pos = new Vector2(LocalPosition(addon, node).X, splitY + 2);

                addon->SetSize((ushort)addon->RootNode->Width, (ushort)(addon->RootNode->Height + TimersGrowBy));
                var movedNode = false;
                for (var child = addon->RootNode->ChildNode; child != null; child = child->PrevSiblingNode)
                {
                    if (child->Y < splitY)
                        continue;
                    child->SetYFloat(child->Y + TimersGrowBy);
                    movedNode |= child == node;
                }
                if (!movedNode)
                    node->SetYFloat(node->Y + TimersGrowBy);
                timersResized = true;

                var size = new Vector2(node->Width, TimersButtonHeight);
                timersList = MakeButton(addon, pos, size, 100120, () => { RecipeWindowUI.CreateGCList(addon, false, Shift); OpenLists(); });
                timersListSubcrafts = MakeButton(addon, pos + new Vector2(0, TimersButtonHeight + 2), size, 100121, () => { RecipeWindowUI.CreateGCList(addon, true, Shift); OpenLists(); });
                NativeNav.AssignIndices(addon, timersList, timersListSubcrafts);
            }

            if (timersList is null)
                return;

            var visible = isSupply && node->IsVisible();
            timersList.IsVisible = visible;
            timersListSubcrafts!.IsVisible = visible;

            // The buttons sit just above the lower block of rows, so going up from its first row passes through them
            if (visible)
                timersNav.Insert(addon, NativeNav.Component(addon, TimersFirstLowerRowId), Direction.Up, timersListSubcrafts, timersList);
            else
                timersNav.Restore();
            if (timersShiftShown != Shift)
            {
                timersShiftShown = Shift;
                timersList.String = GCLabel(false);
                timersListSubcrafts.String = GCLabel(true);
            }
        }

        private void DisposeWorkshop()
        {
            workshopNav.Restore();
            workshopPhase?.Dispose();
            workshopPhase = null;
            workshopPhasePrecrafts?.Dispose();
            workshopPhasePrecrafts = null;
        }

        private void DisposeSupply()
        {
            supplyNav.Restore();
            supplyList?.Dispose();
            supplyList = null;
            supplyListSubcrafts?.Dispose();
            supplyListSubcrafts = null;
        }

        private void DisposeTimers()
        {
            timersNav.Restore();
            timersResized = false;
            timersShiftShown = null;
            timersList?.Dispose();
            timersList = null;
            timersListSubcrafts?.Dispose();
            timersListSubcrafts = null;
        }

        public void Dispose()
        {
            workshopController?.Dispose();
            workshopController = null;
            supplyController?.Dispose();
            supplyController = null;
            timersController?.Dispose();
            timersController = null;

            DisposeWorkshop();
            DisposeSupply();
            DisposeTimers();
        }
    }
}
