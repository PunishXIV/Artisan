using Artisan.Autocraft;
using Artisan.GameInterop;
using Artisan.IPC;
using Artisan.RawInformation;
using ECommons;
using ECommons.DalamudServices;
using ECommons.Logging;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using KamiToolKit.Nodes.Simplified;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Direction = FFXIVClientStructs.FFXIV.Component.GUI.AtkCursorNavigationDirection;

namespace Artisan.UI.KTK
{
    internal unsafe class NativeCraftAll
    {
        const string RegularAddonName = "RecipeNote";
        const string MoonAddonName = "WKSRecipeNotebook";

        // Node ids inside the game's addons.
        const uint RegularSynthButtonId = 104;
        const uint RegularQuickSynthButtonId = 103;
        const uint RegularTrialButtonId = 102;
        const uint RegularCraftableCountId = 78;
        const uint RegularSecondCrystalId = 83;
        const uint RegularFirstIngredientId = 89;
        const uint MoonSynthButtonId = 50;
        const uint MoonCraftableCountId = 34;

        const int MaxIngredients = 6;
        const uint MaxCrystalItemId = 19;

        const float HorizontalGrowth = 64f * 1.25f + 16;
        const float VerticalGrowth = 64f;

        const string SeparatorTexture = "ui/uld/img02/RecipeNoteBook_hr1.tex";

        AddonController? regularRecipeNoteController;
        AddonController? moonRecipeNoteController;

        TextButtonNodeSynth? SynthesizeAll;
        NativeCounterNode? SynthesizeXCounter;
        NativeCounterNode? RestockXCounter;
        LabelTextNode? RestockLabel;
        TextButtonNode? RestockButton;
        LabelTextNode? Crystal1Label;
        LabelTextNode? Crystal2Label;
        LabelTextNode? AToolsLabel;

        readonly LabelTextNode?[] IngredientRestock = new LabelTextNode?[MaxIngredients];
        readonly SimpleImageNode?[] IngredientRestockSeparator = new SimpleImageNode?[MaxIngredients];

        // The addon our nodes are currently attached to. Both controllers share the same nodes.
        AtkUnitBase* owner;

        // Controller navigation to and from our nodes.
        readonly NativeNav nav = new();

        int synthVal = 0;
        int restockVal = 0;
        int SynthesizeableCount = 0;
        bool resized = false;
        bool regularSetupFailed = false;

        string CraftLabel => synthVal == 0 ? string.Format(CraftingStrings.NativeCraftAllCount, SynthesizeableCount) : string.Format(CraftingStrings.NativeCraftCount, synthVal);

        public NativeCraftAll()
        {
            regularRecipeNoteController = new()
            {
                AddonName = RegularAddonName,
                OnSetup = RegularOnSetup,
                OnRefresh = OnRefresh,
                OnFinalize = OnFinalize,
                OnUpdate = OnUpdate,
            };
            regularRecipeNoteController.Enable();

            moonRecipeNoteController = new()
            {
                AddonName = MoonAddonName,
                OnSetup = MoonOnSetup,
                OnRefresh = OnRefresh,
                OnFinalize = OnFinalize,
                OnUpdate = MoonOnUpdate,
            };
            moonRecipeNoteController.Enable();
        }

        #region Helpers
        private static bool IsCrystal(uint itemId) => itemId is >= 2 and <= MaxCrystalItemId;

        private static bool TryGetSelectedRecipe(out Recipe recipe)
        {
            recipe = default;
            var entry = Operations.GetSelectedRecipeEntry();
            return entry is not null
                && LuminaSheets.RecipeSheet is { } sheet
                && sheet.TryGetValue(entry->RecipeId, out recipe);
        }

        private static List<uint> GetSelectedRecipeItemIds()
        {
            return TryGetSelectedRecipe(out var recipe)
                ? recipe.Ingredients().Select(i => i.Item.RowId).ToList()
                : new List<uint>();
        }

        private static int ReadCraftableCount(AtkTextNode* textNode)
        {
            return int.TryParse(textNode->NodeText.ToString().GetNumbers(), out var count) ? count : 0;
        }

        private static int RetainerCount(uint itemId) => itemId == 0 ? 0 : RetainerInfo.GetRetainerItemCount(itemId);

        private static string FormatNumber(int number) => number >= 1000 ? "999+" : number.ToString();

        private static string RestockSummary()
        {
            var (all, exclCrystals) = GetRestockableAmount();
            return string.Format(CraftingStrings.NativeRestockSummary, FormatNumber(all), FormatNumber(exclCrystals));
        }

        private static (int AllIngredients, int ExcludingCrystals) GetRestockableAmount()
        {
            if (!TryGetSelectedRecipe(out var recipe)) return (0, 0);

            int? maxRestockable = null;
            int? maxRestockableWithoutCrystals = null;
            foreach (var ingredient in recipe.Ingredients())
            {
                if (ingredient.Item.RowId == 0 || ingredient.Amount <= 0) continue;

                int amountForCraft = RetainerInfo.GetRetainerItemCount(ingredient.Item.RowId) / ingredient.Amount;
                maxRestockable = Math.Min(maxRestockable ?? amountForCraft, amountForCraft);
                if (ingredient.Item.RowId > MaxCrystalItemId)
                    maxRestockableWithoutCrystals = Math.Min(maxRestockableWithoutCrystals ?? amountForCraft, amountForCraft);
            }

            return (maxRestockable ?? 0, maxRestockableWithoutCrystals ?? 0);
        }

        private static void DisposeNode<T>(ref T? node) where T : class, IDisposable
        {
            node?.Dispose();
            node = null;
        }
        #endregion

        #region Addon events
        private void OnUpdate(AtkUnitBase* addon)
        {
            // This OnUpdate is only registered for the regular recipe note.
            if (!regularSetupFailed && (SynthesizeAll is null || SynthesizeXCounter is null))
                RegularOnSetup(addon);

            if (owner == addon)
            {
                UpdateRestockNodes();
                UpdateRegularNav(addon);
            }
        }

        private void MoonOnUpdate(AtkUnitBase* addon)
        {
            if (owner == addon)
                UpdateMoonNav(addon);
        }

        private void OnRefresh(AtkUnitBase* addon)
        {
            if (addon != owner) return;
            if (SynthesizeAll is null || SynthesizeXCounter is null) return;

            var textNode = addon->GetTextNodeById(addon->NameString == MoonAddonName ? MoonCraftableCountId : RegularCraftableCountId);
            if (textNode is null) return;

            SynthesizeableCount = ReadCraftableCount(textNode);

            SynthesizeXCounter.Max = SynthesizeableCount;
            SynthesizeXCounter.IsEnabled = SynthesizeableCount > 0;
            SynthesizeAll.IsEnabled = SynthesizeableCount > 0;

            synthVal = Math.Min(SynthesizeableCount, synthVal);
            SynthesizeXCounter.Value = synthVal;
            SynthesizeAll.String = CraftLabel;

            if (RestockLabel is not null)
                RestockLabel.String = RestockSummary();
        }

        private void OnFinalize(AtkUnitBase* addon)
        {
            if (addon->NameString == RegularAddonName)
            {
                resized = false;
                regularSetupFailed = false;
            }

            // Don't tear down nodes that belong to the other addon.
            if (owner is null || owner == addon)
                DisposeNodes();
        }
        #endregion

        #region Setup
        private void MoonOnSetup(AtkUnitBase* addon)
        {
            if (addon is null || addon->RootNode is null) return;

            try
            {
                var synthButton = addon->GetNodeById(MoonSynthButtonId);
                var textNode = addon->GetTextNodeById(MoonCraftableCountId);
                if (synthButton is null || textNode is null) return;

                DisposeNodes();
                owner = addon;

                var buttonY = synthButton->Y;
                var buttonX = synthButton->X - synthButton->Width;

                SynthesizeableCount = ReadCraftableCount(textNode);
                synthVal = Math.Min(SynthesizeableCount, synthVal);

                SynthesizeAll = CreateSynthesizeAllButton(new Vector2(buttonX, buttonY), new Vector2(synthButton->Width, 36));
                SynthesizeAll.AttachNode(synthButton, NodePosition.AfterTarget);

                SynthesizeXCounter = new()
                {
                    Position = new Vector2(SynthesizeAll.X - 90, buttonY + 3),
                    Size = new Vector2(90, 28),
                    OnValueUpdate = OnSynthCounterChanged,
                    NodeFlags = synthButton->NodeFlags,
                    Max = SynthesizeableCount,
                    IsEnabled = SynthesizeableCount > 0,
                    NodeId = 100001
                };
                SynthesizeXCounter.AttachNode(SynthesizeAll, NodePosition.AfterTarget);

                NativeNav.AssignIndices(addon, SynthesizeAll, SynthesizeXCounter);
            }
            catch (Exception ex)
            {
                ex.Log($"Failed to set up native buttons for {MoonAddonName}");
                DisposeNodes();
            }
        }

        private void RegularOnSetup(AtkUnitBase* addon)
        {
            if (addon is null || addon->RootNode is null) return;

            try
            {
                IncreaseAddonSize(addon);

                var synthButton = addon->GetNodeById(RegularSynthButtonId);
                var textNode = addon->GetTextNodeById(RegularCraftableCountId);
                if (synthButton is null || textNode is null) return;

                var synthComponent = synthButton->GetAsAtkComponentButton();
                if (synthComponent is null || synthComponent->ButtonBGNode is null) return;

                var synthBg = synthComponent->ButtonBGNode->GetAsAtkNineGridNode();
                if (synthBg is null) return;

                DisposeNodes();
                owner = addon;

                synthBg->SetWidth(synthButton->Width);

                var buttonY = synthButton->Y + synthButton->Height;
                var buttonX = synthButton->X;

                SynthesizeableCount = ReadCraftableCount(textNode);
                synthVal = Math.Min(SynthesizeableCount, synthVal);

                SynthesizeAll = CreateSynthesizeAllButton(new Vector2(buttonX, buttonY), new Vector2(synthBg->Width, synthBg->Height));
                SynthesizeAll.AttachNode(synthButton, NodePosition.AfterTarget);

                SynthesizeXCounter = new()
                {
                    Position = new Vector2(SynthesizeAll.X - SynthesizeAll.Width, buttonY + 5),
                    Size = new Vector2(140, 28),
                    Step = 1,
                    OnValueUpdate = OnSynthCounterChanged,
                    Max = SynthesizeableCount,
                    IsEnabled = SynthesizeableCount > 0,
                    NodeId = 100001
                };
                SynthesizeXCounter.AttachNode(SynthesizeAll, NodePosition.AfterTarget);

                if (RetainerInfo.AToolsEnabled)
                {
                    CreateRestockNodes(addon, SynthesizeAll, SynthesizeXCounter);
                }
                else
                {
                    AToolsLabel = new()
                    {
                        Position = new Vector2(12, SynthesizeXCounter.Y + SynthesizeXCounter.Height),
                        Size = new Vector2(140, 36),
                        String = CraftingStrings.NativeInstallAllaganTools,
                        FontSize = 12,
                        NodeId = 100013
                    };
                    AToolsLabel.AttachNode(SynthesizeXCounter, NodePosition.AfterTarget);
                }

                NativeNav.AssignIndices(addon, SynthesizeAll, SynthesizeXCounter, RestockButton, RestockXCounter);
            }
            catch (Exception ex)
            {
                // Stop OnUpdate from retrying (and failing) every frame until the addon is reopened.
                ex.Log($"Failed to set up native buttons for {RegularAddonName}");
                regularSetupFailed = true;
                DisposeNodes();
            }
        }

        private TextButtonNodeSynth CreateSynthesizeAllButton(Vector2 position, Vector2 size)
        {
            return new()
            {
                Position = position,
                Size = size,
                String = CraftLabel,
                OnClick = SynthesizeX,
                IsEnabled = SynthesizeableCount > 0,
                TextTooltip = CraftingStrings.ButtonAddedByArtisan,
                NodeId = 100000
            };
        }

        private void OnSynthCounterChanged(int value)
        {
            synthVal = value;
            if (SynthesizeAll is not null)
                SynthesizeAll.String = CraftLabel;
        }

        private void CreateRestockNodes(AtkUnitBase* addon, TextButtonNodeSynth synthAll, NumericInputNode synthCounter)
        {
            // Resolve every game node we anchor to up front, so we never end up with half the widgets.
            var secondCrystal = addon->GetNodeById(RegularSecondCrystalId);
            if (secondCrystal is null) return;

            var ingredientBases = stackalloc AtkResNode*[MaxIngredients];
            for (var i = 0; i < MaxIngredients; i++)
            {
                ingredientBases[i] = addon->GetNodeById(RegularFirstIngredientId + (uint)i);
                if (ingredientBases[i] is null) return;
            }

            var itemIds = GetSelectedRecipeItemIds();
            var crystalCount = itemIds.Count(IsCrystal);
            var ingredientCount = itemIds.Count(id => id > MaxCrystalItemId);

            // The new counter starts at zero, so make sure the stored value agrees with it.
            restockVal = 0;

            RestockButton = new()
            {
                Position = new Vector2(synthAll.X, synthAll.Y + synthAll.Height),
                Size = new Vector2(140, 36),
                String = CraftingStrings.NativeRestock,
                OnClick = RestockX,
                IsEnabled = true,
                TextTooltip = CraftingStrings.ButtonAddedByArtisan,
                NodeId = 100002
            };
            RestockButton.AttachNode(synthCounter, NodePosition.AfterTarget);

            RestockXCounter = new()
            {
                Position = new Vector2(RestockButton.X - RestockButton.Width + 40, RestockButton.Y),
                Size = new Vector2(100, 28),
                Step = 1,
                OnValueUpdate = (t) =>
                {
                    restockVal = t;
                    if (RestockButton is not null)
                        RestockButton.String = restockVal == 0 ? CraftingStrings.NativeRestock : string.Format(CraftingStrings.NativeRestockCount, t);
                },
                Max = 999,
                IsEnabled = true,
                NodeId = 100003
            };
            RestockXCounter.AttachNode(RestockButton, NodePosition.AfterTarget);

            RestockLabel = new()
            {
                Position = new Vector2(0, RestockXCounter.Y),
                Size = new Vector2(RestockXCounter.X - 16, 28),
                FontSize = 12,
                String = RestockSummary(),
                NodeId = 100004
            };
            RestockLabel.AttachNode(RestockXCounter, NodePosition.AfterTarget);

            Crystal1Label = new()
            {
                Position = new Vector2(secondCrystal->X + 120, 138),
                Size = new Vector2(140, 28),
                FontSize = 12,
                String = string.Format(CraftingStrings.NativeCrystal1Restock, 0),
                NodeId = 100005
            };
            Crystal1Label.AttachNode(RestockLabel, NodePosition.AfterTarget);

            Crystal2Label = new()
            {
                Position = new Vector2(Crystal1Label.X, 152),
                Size = new Vector2(140, 28),
                FontSize = 12,
                String = string.Format(CraftingStrings.NativeCrystal2Restock, 0),
                NodeId = 100006,
                IsVisible = crystalCount == 2
            };
            Crystal2Label.AttachNode(Crystal1Label, NodePosition.AfterTarget);

            var labelSize = new Vector2(162, ingredientBases[0]->Height);
            for (var i = 0; i < MaxIngredients; i++)
            {
                var ingBase = ingredientBases[i];
                var visible = ingredientCount > i;

                var label = new LabelTextNode
                {
                    Position = new Vector2(ingBase->X + ingBase->Width + 8, ingBase->Y),
                    Size = labelSize,
                    FontSize = 12,
                    String = string.Format(CraftingStrings.NativeIngredientRestock, 0),
                    NodeId = 100007 + (uint)i,
                    IsVisible = visible
                };
                IngredientRestock[i] = label;
                label.AttachNode(ingBase, NodePosition.AfterTarget);

                var separator = new SimpleImageNode
                {
                    Position = new Vector2(label.X - 8, label.Y + 12),
                    Size = new Vector2(6, 36),
                    NodeId = 100014 + (uint)i,
                    IsVisible = visible,
                    TexturePath = SeparatorTexture,
                    TextureSize = new Vector2(16, 72) / 2,
                    TextureCoordinates = new Vector2(104, 0) / 2
                };
                IngredientRestockSeparator[i] = separator;
                separator.AttachNode(ingBase, NodePosition.AfterTarget);
            }
        }

        private void UpdateRestockNodes()
        {
            if (RestockButton is null) return;

            RestockButton.IsEnabled = UI.BellPromptWindow.BellAvailable && RetainerInfo.AToolsEnabled;

            var itemIds = GetSelectedRecipeItemIds();
            var crystals = itemIds.Where(IsCrystal).ToList();
            var ingredients = itemIds.Where(id => id > MaxCrystalItemId).ToList();

            if (Crystal1Label is not null)
                Crystal1Label.String = string.Format(CraftingStrings.NativeCrystal1Restock, RetainerCount(crystals.ElementAtOrDefault(0)));

            if (Crystal2Label is not null)
            {
                Crystal2Label.IsVisible = crystals.Count == 2;
                Crystal2Label.String = string.Format(CraftingStrings.NativeCrystal2Restock, RetainerCount(crystals.ElementAtOrDefault(1)));
            }

            for (var i = 0; i < MaxIngredients; i++)
            {
                var visible = ingredients.Count > i;

                if (IngredientRestock[i] is { } label)
                {
                    label.IsVisible = visible;
                    label.String = string.Format(CraftingStrings.NativeIngredientRestock, FormatNumber(RetainerCount(ingredients.ElementAtOrDefault(i))));
                }

                if (IngredientRestockSeparator[i] is { } separator)
                    separator.IsVisible = visible;
            }
        }

        /// <summary>
        ///     Controller navigation in the regular recipe note. Our rows sit under the game's row of
        ///     buttons, counters on the left and buttons on the right:
        ///     <code>
        ///     [Trial] [Quick Synthesis] [Synthesize]
        ///             [craft counter]   [Craft all]
        ///             [restock counter] [Restock]
        ///     </code>
        ///     Down from the game's buttons now comes to ours, and down from our last row carries on to
        ///     wherever the game's buttons used to lead.
        /// </summary>
        private void UpdateRegularNav(AtkUnitBase* addon)
        {
            if (SynthesizeAll is null || SynthesizeXCounter is null) return;
            if (SynthesizeAll.NavIndex == 0 || SynthesizeXCounter.NavIndex == 0) return;

            var synth = NativeNav.Component(addon, RegularSynthButtonId);
            if (synth is null) return;

            var hasRestock = RestockButton is not null && RestockXCounter is not null
                && RestockButton.NavIndex != 0 && RestockXCounter.NavIndex != 0;

            // The right-hand column, which also leads back up from whatever is below
            var onwards = hasRestock
                ? nav.Insert(addon, synth, Direction.Down, SynthesizeAll, RestockButton)
                : nav.Insert(addon, synth, Direction.Down, SynthesizeAll);

            // The left-hand column hangs off Quick Synthesis; Trial Synthesis has nothing under it, so it joins there
            var quick = NativeNav.Component(addon, RegularQuickSynthButtonId);
            var above = quick is not null ? quick : synth;
            nav.Point(quick, Direction.Down, SynthesizeXCounter.NavIndex);
            nav.Point(NativeNav.Component(addon, RegularTrialButtonId), Direction.Down, SynthesizeXCounter.NavIndex);

            NativeNav.Set(SynthesizeXCounter, Direction.Up, above->CursorNavigationInfo.Index);
            NativeNav.Pair(SynthesizeXCounter, SynthesizeAll);

            if (hasRestock)
            {
                NativeNav.Set(SynthesizeXCounter, Direction.Down, RestockXCounter!.NavIndex);
                NativeNav.Set(RestockXCounter, Direction.Up, SynthesizeXCounter.NavIndex);
                NativeNav.Set(RestockXCounter, Direction.Down, onwards);
                NativeNav.Pair(RestockXCounter, RestockButton!);
            }
            else
            {
                NativeNav.Set(SynthesizeXCounter, Direction.Down, onwards);
            }
        }

        /// <summary>
        ///     Controller navigation in the cosmic exploration recipe note, where ours sit to the left of
        ///     the game's button: <c>[craft counter] [Craft all] [Synthesize]</c>. The row wraps around.
        /// </summary>
        private void UpdateMoonNav(AtkUnitBase* addon)
        {
            if (SynthesizeAll is null || SynthesizeXCounter is null) return;
            if (SynthesizeAll.NavIndex == 0 || SynthesizeXCounter.NavIndex == 0) return;

            var synth = NativeNav.Component(addon, MoonSynthButtonId);
            if (synth is null) return;

            nav.Point(synth, Direction.Left, SynthesizeAll.NavIndex);
            nav.Point(synth, Direction.Right, SynthesizeXCounter.NavIndex);

            ref var game = ref synth->CursorNavigationInfo;
            NativeNav.Set(SynthesizeAll, Direction.Right, game.Index);
            NativeNav.Set(SynthesizeAll, Direction.Left, SynthesizeXCounter.NavIndex);
            NativeNav.Set(SynthesizeXCounter, Direction.Right, SynthesizeAll.NavIndex);
            NativeNav.Set(SynthesizeXCounter, Direction.Left, game.Index);

            // Up and down from ours go wherever they go from the game's button
            NativeNav.Set(SynthesizeAll, Direction.Up, game.UpIndex);
            NativeNav.Set(SynthesizeAll, Direction.Down, game.DownIndex);
            NativeNav.Set(SynthesizeXCounter, Direction.Up, game.UpIndex);
            NativeNav.Set(SynthesizeXCounter, Direction.Down, game.DownIndex);
        }

        private void IncreaseAddonSize(AtkUnitBase* addon)
        {
            try
            {
                if (addon->RootNode is null || resized) return;

                var height = addon->RootNode->Height;
                var width = addon->RootNode->Width;

                if (height > 650 && width > 900) return;

                var treeList = addon->GetNodeById(39);
                var lineLeft = addon->GetNodeById(105);
                var lineRight = addon->GetNodeById(108);
                var lineBottom = addon->GetNodeById(107);
                var ingGrayBox = addon->GetNodeById(81);
                var synthButton = addon->GetNodeById(RegularSynthButtonId);
                var quickSynthButton = addon->GetNodeById(RegularQuickSynthButtonId);
                var trialButton = addon->GetNodeById(RegularTrialButtonId);

                // Bail before touching anything if the addon isn't fully built yet, so a retry starts clean.
                if (synthButton is null || quickSynthButton is null || trialButton is null) return;

                if (treeList is not null)
                    treeList->SetHeight((ushort)(treeList->Height + VerticalGrowth));

                addon->SetSize((ushort)(width + HorizontalGrowth), (ushort)(height + VerticalGrowth));

                if (lineLeft is not null)
                {
                    lineLeft->SetWidth((ushort)(addon->RootNode->Height - 96));
                    lineLeft->SetYFloat(addon->RootNode->Height - 19);
                }

                if (lineRight is not null)
                {
                    lineRight->SetWidth((ushort)(addon->RootNode->Height - 96));
                    lineRight->SetYFloat(addon->RootNode->Height - 19);
                }

                if (lineBottom is not null)
                    lineBottom->SetWidth(335);

                for (uint i = 3; i <= 10; i++)
                {
                    var line = addon->GetNodeById(i);
                    if (line is not null)
                        line->SetXFloat(line->X + HorizontalGrowth);
                }

                if (ingGrayBox is not null)
                    ingGrayBox->SetWidth((ushort)(ingGrayBox->Width + HorizontalGrowth));

                quickSynthButton->SetXFloat(quickSynthButton->X + HorizontalGrowth);
                synthButton->SetXFloat(synthButton->X + HorizontalGrowth);
                trialButton->SetXFloat(quickSynthButton->X - trialButton->Width);

                resized = true;
            }
            catch (Exception ex)
            {
                ex.Log($"Failed to increase addon size");
            }
        }
        #endregion

        #region Actions
        private void RestockX()
        {
            if (!TryGetSelectedRecipe(out var recipe)) return;

            List<(uint itemId, int amount)> ingredients = new();
            foreach (var ingredient in recipe.Ingredients())
            {
                if (ingredient.Item.RowId == 0) continue;

                var amountToWithdraw = ingredient.Amount * restockVal;
                var available = RetainerInfo.GetRetainerItemCount(ingredient.Item.RowId);
                if (available < amountToWithdraw)
                    DuoLog.Warning(string.Format(CraftingStrings.NotEnoughStockForXInRetainers, ingredient.Item.Name, amountToWithdraw, available));

                ingredients.Add((ingredient.Item.RowId, amountToWithdraw));
            }

            UI.BellPromptWindow.Restock(() => RetainerInfo.RestockFromRetainers(ingredients));
        }

        private void SynthesizeX()
        {
            P.Config.CraftX = synthVal == 0 ? SynthesizeableCount : synthVal;
            P.Config.CraftingX = true;
            Endurance.ToggleEndurance(true);
        }
        #endregion

        private void DisposeNodes()
        {
            // The game's components go back to how they were while they are still there to put back
            nav.Restore();
            owner = null;

            DisposeNode(ref SynthesizeAll);
            DisposeNode(ref SynthesizeXCounter);
            DisposeNode(ref RestockXCounter);
            DisposeNode(ref RestockButton);
            DisposeNode(ref RestockLabel);
            DisposeNode(ref Crystal1Label);
            DisposeNode(ref Crystal2Label);
            DisposeNode(ref AToolsLabel);

            for (var i = 0; i < MaxIngredients; i++)
            {
                DisposeNode(ref IngredientRestock[i]);
                DisposeNode(ref IngredientRestockSeparator[i]);
            }
        }

        public void Dispose(bool onPluginShutdown)
        {
            if (onPluginShutdown)
            {
                regularRecipeNoteController?.Dispose();
                regularRecipeNoteController = null;
                moonRecipeNoteController?.Dispose();
                moonRecipeNoteController = null;
            }

            DisposeNodes();
        }
    }
}
