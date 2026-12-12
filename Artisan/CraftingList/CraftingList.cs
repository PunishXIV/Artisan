using Artisan.Autocraft;
using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.Automation.UIInput;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.Logging;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using static Artisan.UI.ListEditor;
using static ECommons.GenericHelpers;

namespace Artisan.CraftingLists
{
    public class CraftingList
    {
        public int ID { get; set; }

        public string? Name { get; set; }

        public List<uint> Items { get; set; } = new();

        public Dictionary<uint, ListItemOptions> ListItemOptions { get; set; } = new();

        public bool SkipIfEnough { get; set; }

        public bool SkipLiteral = false;

        public bool Materia { get; set; }

        public bool Repair { get; set; }

        public int RepairPercent = 50;

        public bool AddAsQuickSynth;
    }

    public class NewCraftingList
    {
        public int ID { get; set; }

        public string? Name { get; set; }

        public List<ListItem> Recipes { get; set; } = new();

        public List<uint> ExpandedList { get; set; } = new();

        public bool SkipIfEnough { get; set; }

        public bool SkipLiteral = false;

        public bool Materia { get; set; }

        public bool Repair { get; set; }

        public int RepairPercent = 50;

        public bool AddAsQuickSynth;

        public bool TidyAfter = true;

        public bool OnlyRestockNonCrafted = false;

        /// <summary>Crafted ingredients the player has said they will get themselves, so the list isn't expected to make them.</summary>
        public HashSet<uint> SuppliedItems { get; set; } = new();

        public bool IsPremade { get; set; } = false;

        [NonSerialized]
        public bool Locked = false;

        public NewCraftingList Copy()
        {
            var copy = (NewCraftingList)MemberwiseClone();
            copy.Recipes = new(Recipes);
            copy.ExpandedList = new(ExpandedList);
            copy.SuppliedItems = new(SuppliedItems);
            return copy;
        }
    }

    public class ListItem
    {
        public uint ID { get; set; }

        public int Quantity { get; set; }

        public ListItemOptions? ListItemOptions { get; set; } = new();

    }

    public class ListItemOptions
    {
        public bool NQOnly { get; set; }
        // TODO: custom RecipeConfig?

        public bool Skipping { get; set; }
    }

    public static class CraftingListFunctions
    {
        public static int CurrentIndex;

        public static bool Paused { get; set; } = false;

        public static Dictionary<uint, int>? Materials;

        public static TaskManager CLTM = new();

        /// <summary>Estimated time left on the list being processed. Worked out by the crafting window, from how the session is really going.</summary>
        public static TimeSpan ListEndTime => P.cw?.ListRemaining ?? TimeSpan.Zero;

        public static void SortList(this NewCraftingList list)
        {
            List<ListItem> newList = new();
            List<ListOrderCheck> order = new();
            var listRecipesByResult = new Dictionary<uint, Recipe>();
            foreach (var item in list.Recipes)
            {
                var listRecipe = LuminaSheets.RecipeSheet[item.ID];
                listRecipesByResult.TryAdd(listRecipe.ItemResult.RowId, listRecipe);
            }

            foreach (var item in list.Recipes.Distinct())
            {
                var orderCheck = new ListOrderCheck();
                var r = LuminaSheets.RecipeSheet[item.ID];
                orderCheck.RecID = r.RowId;
                int maxDepth = 0;
                foreach (var ing in r.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
                {
                    CheckIngredientRecipe(listRecipesByResult, ing, orderCheck);
                    if (orderCheck.RecipeDepth > maxDepth)
                    {
                        maxDepth = orderCheck.RecipeDepth;
                    }
                    orderCheck.RecipeDepth = 0;
                }
                orderCheck.RecipeDepth = maxDepth;
                orderCheck.ListQuantity = item.Quantity;
                orderCheck.ops = item.ListItemOptions ?? new ListItemOptions();
                Svc.Log.Debug($"Recipe {r.ItemResult.Localized().Name} has depth {orderCheck.RecipeDepth}");
                order.Add(orderCheck);
            }

            Svc.Log.Debug(JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));

            foreach (var ord in order.OrderBy(x => x.RecipeDepth).ThenBy(x => x.RecipeDiff).ThenBy(x => x.CraftType).ThenBy(x => x.RecID))
            {
                newList.Add(new ListItem() { ID = ord.RecID, Quantity = ord.ListQuantity, ListItemOptions = ord.ops });
            }

            list.Recipes = newList;
            P.Config.Save();
        }

        private static void CheckIngredientRecipe(Dictionary<uint, Recipe> listRecipesByResult, uint ing, ListOrderCheck orderCheck)
        {
            if (listRecipesByResult.TryGetValue(ing, out var result))
            {
                orderCheck.RecipeDepth += 1;
                foreach (var subIng in result.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
                {
                    CheckIngredientRecipe(listRecipesByResult, subIng, orderCheck);
                }
            }
        }

        public static void SetID(this NewCraftingList list)
        {
            var rng = new Random();
            var proposedRNG = rng.Next(100, 50000);
            while (P.Config.NewCraftingLists.Any(x => x.ID == proposedRNG))
            {
                proposedRNG = rng.Next(100, 50000);
            }

            list.ID = proposedRNG;
        }

        public static Dictionary<uint, int> ListMaterials(this NewCraftingList list)
        {
            var output = new Dictionary<uint, int>();
            // Entries made before options existed get them here; saved once at the end rather than for each one
            var filledIn = false;
            foreach (var item in list.Recipes)
            {
                if (item.ListItemOptions == null)
                {
                    item.ListItemOptions = new ListItemOptions();
                    filledIn = true;
                }
                if (item.ListItemOptions.Skipping || item.Quantity == 0) continue;
                Recipe r = LuminaSheets.RecipeSheet[item.ID];
                CraftingListHelpers.AddRecipeIngredientsToList(r, ref output, false, list, item.Quantity);
            }

            if (filledIn)
                P.Config.Save();
            return output;
        }

        public static bool Save(this NewCraftingList list, bool isNew = false)
        {
            if (list.Recipes.Count == 0 && !isNew) return false;

            list.Recipes.RemoveAll(x => LuminaSheets.RecipeSheet?[x.ID].Number == 0);

            list.SkipIfEnough = P.Config.DefaultListSkip;
            list.Materia = P.Config.DefaultListMateria;
            list.Repair = P.Config.DefaultListRepair;
            list.RepairPercent = P.Config.DefaultListRepairPercent;
            list.AddAsQuickSynth = P.Config.DefaultListQuickSynth;
            list.TidyAfter = P.Config.DefaultAdjustQuantities;

            if (list.AddAsQuickSynth)
            {
                foreach (var item in list.Recipes)
                {
                    if (item.ListItemOptions == null)
                    {
                        item.ListItemOptions = new ListItemOptions();
                    }
                    item.ListItemOptions.NQOnly = true;
                }
            }

            if (!list.IsPremade)
            {
                P.Config.NewCraftingLists.Add(list);
                P.Config.Save();
            }
            return true;
        }

        public static unsafe bool RecipeWindowOpen()
        {
            return TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon) && addon->AtkUnitBase.IsVisible && Operations.GetSelectedRecipeEntry() != null;
        }

        public static unsafe bool CosmicLogOpen()
        {
            return TryGetAddonByName<AtkUnitBase>("WKSRecipeNotebook", out var cosmicaddon) && cosmicaddon->IsVisible;
        }

        public static unsafe void OpenRecipeByID(uint recipeID, bool skipThrottle = false)
        {
            PreCrafting.TaskSelectRecipe(LuminaSheets.RecipeSheet[recipeID]);
            //if (Crafting.CurState != Crafting.State.IdleNormal) return;

            //var re = Operations.GetSelectedRecipeEntry();

            //if (!TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon) || (re != null && re->RecipeId != recipeID))
            //{
            //    AgentRecipeNote.Instance()->OpenRecipeByRecipeId(recipeID);
            //}
        }

        public static bool HasItemsForRecipe(uint currentProcessedItem)
        {
            if (currentProcessedItem == 0) return false;
            var recipe = LuminaSheets.RecipeSheet[currentProcessedItem];
            if (recipe.RowId == 0) return false;

            return CraftingListUI.CheckForIngredients(recipe, false);
        }

        internal static unsafe void ProcessList(NewCraftingList selectedList)
        {
            var isCrafting = Svc.Condition[ConditionFlag.Crafting];
            var preparing = Svc.Condition[ConditionFlag.PreparingToCraft];
            Materials ??= selectedList.ListMaterials();

            if (Paused)
            {
                return;
            }

            if (CurrentIndex < selectedList.ExpandedList.Count)
            {
                if (CraftingListUI.CurrentProcessedItem != selectedList.ExpandedList[CurrentIndex])
                {
                    CraftingListUI.CurrentProcessedItem = selectedList.ExpandedList[CurrentIndex];
                    CraftingListUI.CurrentProcessedItemCount = 1;
                    CraftingListUI.CurrentProcessedItemIndex = CurrentIndex;
                    CraftingListUI.CurrentProcessedItemListCount = selectedList.ExpandedList.Count(v => v == CraftingListUI.CurrentProcessedItem);

                }
                else if (CraftingListUI.CurrentProcessedItemIndex != CurrentIndex)
                {
                    CraftingListUI.CurrentProcessedItemIndex = CurrentIndex;
                    CraftingListUI.CurrentProcessedItemCount++;
                }
            }
            else
            {
                Svc.Log.Verbose("End of Index");
                CurrentIndex = 0;
                CraftingListUI.Processing = false;
                IPC.Feesh.ReleaseAll();
                Operations.CloseQuickSynthWindow();
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromSeconds(5)));

                if (P.Config.PlaySoundFinishList)
                    Sounds.SoundPlayer.PlaySound();
                return;
            }

            var recipe = LuminaSheets.RecipeSheet[CraftingListUI.CurrentProcessedItem];
            var options = selectedList.Recipes.First(x => x.ID == CraftingListUI.CurrentProcessedItem).ListItemOptions;
            var config = /* options?.CustomConfig ?? */ P.Config.RecipeConfigs.GetValueOrDefault(CraftingListUI.CurrentProcessedItem) ?? new();
            var needToRepair = selectedList.Repair && RepairManager.GetMinEquippedPercent() < selectedList.RepairPercent && (RepairManager.CanRepairAny() || RepairManager.RepairNPCNearby(out _));
            PreCrafting.CraftType type = (options?.NQOnly ?? false) && recipe.CanQuickSynth && P.ri.HasRecipeCrafted(recipe.RowId) ? PreCrafting.CraftType.Quick : PreCrafting.CraftType.Normal;

            if (Crafting.QuickSynthState.Max > 0 && (needToRepair || Crafting.QuickSynthCompleted || selectedList.Materia && Spiritbond.IsSpiritbondReadyAny() && CharacterInfo.MateriaExtractionUnlocked() && CharacterOther.GetInventoryFreeSlotCount() > 0))
            {
                Operations.CloseQuickSynthWindow();
            }

            if (PreCrafting.Tasks.Count > 0 || Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween and not Crafting.State.InvalidState)
            {
                return;
            }

            if (recipe.SecretRecipeBook.RowId != 0)
            {
                if (!PlayerState.Instance()->IsSecretRecipeBookUnlocked(recipe.SecretRecipeBook.RowId))
                {
                    SeString error = new SeString(
                        new TextPayload("You haven't unlocked the recipe book "),
                        new ItemPayload(recipe.SecretRecipeBook.Value.Item.RowId),
                        new UIForegroundPayload(1),
                        new TextPayload(recipe.SecretRecipeBook.Localized().Name.ToString()),
                        RawPayload.LinkTerminator,
                        UIForegroundPayload.UIForegroundOff,
                        new TextPayload(" for this recipe. Moving on."));

                    Svc.Chat.Print(new Dalamud.Game.Text.XivChatEntry()
                    {
                        Message = error,
                        Type = Dalamud.Game.Text.XivChatType.ErrorMessage,
                    });

                    var currentRecipe = selectedList.ExpandedList[CurrentIndex];
                    while (currentRecipe == selectedList.ExpandedList[CurrentIndex])
                    {
                        CurrentIndex++;
                        if (CurrentIndex == selectedList.ExpandedList.Count)
                            return;
                    }
                    return; // the next recipe is picked up next tick, like the other skips
                }
            }

            if (selectedList.SkipIfEnough && (preparing || !isCrafting))
            {
                var ItemId = recipe.ItemResult.RowId;
                int numMats = !selectedList.SkipLiteral && Materials.TryGetValue(recipe.ItemResult.RowId, out var listMats) ? listMats : selectedList.ExpandedList.Count(x => LuminaSheets.RecipeSheet[x].ItemResult.RowId == ItemId) * recipe.AmountResult;
                if (numMats <= RelicToolPremadeLists.HeldForSkip(selectedList, recipe.ItemResult.RowId, Materials))
                {
                    DuoLog.Information(string.Format(ListsStrings.SkippingXDueToHavingEnoughIn, recipe.ItemResult.Localized().Name.ToDalamudString()));

                    var currentRecipe = selectedList.ExpandedList[CurrentIndex];
                    while (currentRecipe == selectedList.ExpandedList[CurrentIndex])
                    {
                        CurrentIndex++;
                        if (CurrentIndex == selectedList.ExpandedList.Count)
                            return;
                    }

                    return;
                }
            }

            if (!HasItemsForRecipe(CraftingListUI.CurrentProcessedItem) && (preparing || !isCrafting))
            {
                DuoLog.Error(string.Format(ListsStrings.InsufficientMaterialsForXMovingOn, recipe.ItemResult.Localized().Name));
                var currentRecipe = selectedList.ExpandedList[CurrentIndex];

                while (currentRecipe == selectedList.ExpandedList[CurrentIndex])
                {
                    CurrentIndex++;
                    if (CurrentIndex == selectedList.ExpandedList.Count)
                        return;
                }

                return;
            }

            if (Svc.Objects.LocalPlayer.ClassJob.RowId != recipe.CraftType.Value.RowId + 8)
            {
                PreCrafting.equipGearsetLoops = 0;
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                PreCrafting.Tasks.Add((() => PreCrafting.TaskClassChange((Job)recipe.CraftType.Value.RowId + 8), TimeSpan.FromMilliseconds(200)));

                return;
            }

            bool needEquipItem = recipe.ItemRequired.RowId > 0 && !PreCrafting.IsItemEquipped(recipe.ItemRequired.RowId);
            if (needEquipItem)
            {
                PreCrafting.equipAttemptLoops = 0;
                PreCrafting.Tasks.Add((() => PreCrafting.TaskEquipItem(recipe.ItemRequired.RowId), TimeSpan.FromMilliseconds(200)));
                return;
            }

            if (Svc.Objects.LocalPlayer.Level < recipe.RecipeLevelTable.Value.ClassJobLevel - 5 && Svc.Objects.LocalPlayer.ClassJob.RowId == recipe.CraftType.Value.RowId + 8 && !isCrafting && !preparing)
            {
                DuoLog.Error(string.Format(ListsStrings.InsufficientLevelForXMovingOn, recipe.ItemResult.Localized().Name));
                var currentRecipe = selectedList.ExpandedList[CurrentIndex];

                while (currentRecipe == selectedList.ExpandedList[CurrentIndex])
                {
                    CurrentIndex++;
                    if (CurrentIndex == selectedList.ExpandedList.Count)
                        return;
                }

                return;
            }

            if (!Spiritbond.ExtractMateriaTask(selectedList.Materia))
            {
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                return;
            }

            if (selectedList.Repair && !RepairManager.ProcessRepair(selectedList))
            {
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                return;
            }

            if (selectedList.Recipes.First(x => x.ID == CraftingListUI.CurrentProcessedItem).ListItemOptions is null)
            {
                selectedList.Recipes.First(x => x.ID == CraftingListUI.CurrentProcessedItem).ListItemOptions = new ListItemOptions();
            }
            bool needConsumables = PreCrafting.NeedsConsumablesCheck(type, config, recipe);
            bool hasConsumables = PreCrafting.HasConsumablesCheck(config);

            if (P.Config.AbortIfNoFoodPot && needConsumables && !hasConsumables)
            {
                PreCrafting.MissingConsumablesMessage(recipe, config);
                Paused = true;
                return;
            }

            var skippingConsumables = ConsumableChecker.SkippingConsumablesByConfig(recipe);

            if (!skippingConsumables)
            {
                bool needFood = type is PreCrafting.CraftType.Quick && !P.Config.UseConsumablesQuickSynth ? false : config != default && ConsumableChecker.HasItem(config.RequiredFood, config.RequiredFoodHQ) && !ConsumableChecker.IsFooded(config);
                bool needPot = type is PreCrafting.CraftType.Quick && !P.Config.UseConsumablesQuickSynth ? false : config != default && ConsumableChecker.HasItem(config.RequiredPotion, config.RequiredPotionHQ) && !ConsumableChecker.IsPotted(config);
                bool needManual = type is PreCrafting.CraftType.Quick && !P.Config.UseConsumablesQuickSynth ? false : config != default && ConsumableChecker.HasItem(config.RequiredManual, false) && !ConsumableChecker.IsManualled(config);
                bool needSquadronManual = type is PreCrafting.CraftType.Quick && !P.Config.UseConsumablesQuickSynth ? false : config != default && ConsumableChecker.HasItem(config.RequiredSquadronManual, false) && !ConsumableChecker.IsSquadronManualled(config);

                if (needFood || needPot || needManual || needSquadronManual)
                {
                    if (!CLTM.IsBusy && !PreCrafting.Occupied())
                    {
                        if (needManual || needSquadronManual)
                            CLTM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200))));
                        CLTM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskUseConsumables(config, type), TimeSpan.FromMilliseconds(200))));
                        CLTM.DelayNext(100);
                    }
                    return;
                }
            }

            if (Crafting.CurState is Crafting.State.IdleBetween or Crafting.State.IdleNormal && !PreCrafting.Occupied())
            {
                if (!CLTM.IsBusy)
                {
                    CLTM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), TimeSpan.FromMilliseconds(500))));

                    if (!RecipeWindowOpen()) return;

                    if (type == PreCrafting.CraftType.Quick)
                    {
                        var lastIndex = selectedList.ExpandedList.LastIndexOf(CraftingListUI.CurrentProcessedItem);
                        var count = lastIndex - CurrentIndex + 1;
                        count = CheckWhatExpected(selectedList, recipe, count);
                        if (count >= 99)
                        {
                            CLTM.Enqueue(() => Operations.QuickSynthItem(99));
                            CLTM.Enqueue(() => Crafting.CurState is Crafting.State.InProgress or Crafting.State.QuickCraft, 2000, "ListQS99WaitStart");
                            return;
                        }
                        else if (count > 0)
                        {
                            CLTM.Enqueue(() => Operations.QuickSynthItem(count));
                            CLTM.Enqueue(() => Crafting.CurState is Crafting.State.InProgress or Crafting.State.QuickCraft, 2000, "ListQSCountWaitStart");
                            return;
                        }
                        else
                        {
                            DuoLog.Error(string.Format(ListsStrings.ForSomeReasonTriedToQuickSynth, recipe.ItemResult.Localized().Name));
                            var currentRecipe = selectedList.ExpandedList[CurrentIndex];
                            while (currentRecipe == selectedList.ExpandedList[CurrentIndex])
                            {
                                CurrentIndex++;
                                if (CurrentIndex == selectedList.ExpandedList.Count)
                                    return;
                            }
                        }
                    }
                    else if (type == PreCrafting.CraftType.Normal)
                    {
                        // Set to quick synth but never crafted: this craft unlocks quick synthesis, so it only needs to finish
                        var unlocking = CraftingProcessor.UnlocksQuickSynth(recipe, options?.NQOnly ?? false);
                        CLTM.DelayNext((int)(Math.Min(P.Config.ListCraftThrottle2, 2) * 1000));
                        CLTM.Enqueue(() => SetIngredients(), "SettingIngredients");
                        if (unlocking)
                            CLTM.Enqueue(() => StartUnlockingQuickSynth(recipe), "ListUnlockQuickSynth");
                        CLTM.Enqueue(() => Operations.RepeatActualCraft(), "ListCraft");
                        CLTM.Enqueue(() => Crafting.CurState is Crafting.State.InProgress or Crafting.State.QuickCraft, 2000, "ListNormalWaitStart");
                        return;

                    }
                }

            }
        }

        /// <summary>Says why this craft isn't a quick synth, and has it made with the Progress Only solver.</summary>
        internal static void StartUnlockingQuickSynth(Recipe recipe)
        {
            DuoLog.Information(string.Format(CraftingStrings.CraftingXOnceToUnlockQuickSynth, recipe.ItemResult.Localized().Name.ToDalamudString()));
            CraftingProcessor.UseProgressOnlyForNextCraft(recipe.RowId);
        }

        private static int CheckWhatExpected(NewCraftingList selectedList, Recipe recipe, int count)
        {
            if (selectedList.SkipIfEnough)
            {
                var inventoryitems = RelicToolPremadeLists.HeldForSkip(selectedList, recipe.ItemResult.Value.RowId, Materials);
                var expectedNumber = 0;
                var stillToCraft = 0;

                // Count each distinct recipe once and remember where it first appears, instead of rescanning ExpandedList per entry.
                var recipeCounts = new Dictionary<uint, int>();
                var firstIndex = new Dictionary<uint, int>();
                for (int i = 0; i < selectedList.ExpandedList.Count; i++)
                {
                    var id = selectedList.ExpandedList[i];
                    recipeCounts[id] = recipeCounts.GetValueOrDefault(id) + 1;
                    firstIndex.TryAdd(id, i);
                }

                var resultName = recipe.ItemResult.Localized().Name.ToDalamudString().ToString();
                var totalToCraft = recipeCounts.Where(x => LuminaSheets.RecipeSheet[x.Key].ItemResult.Localized().Name.ToDalamudString().ToString() == resultName).Sum(x => x.Value) * recipe.AmountResult;
                var currentCount = recipeCounts.GetValueOrDefault(CraftingListUI.CurrentProcessedItem);
                if (!Materials!.ContainsKey(recipe.ItemResult.RowId) || selectedList.SkipLiteral)
                {
                    // var previousCrafted = selectedList.Items.Count(x => LuminaSheets.RecipeSheet[x].ItemResult.Localized().Name.ToDalamudString().ToString() == recipe.ItemResult.Localized().Name.ToDalamudString().ToString() && selectedList.Items.IndexOf(x) < CurrentIndex) * recipe.AmountResult;
                    stillToCraft = recipeCounts.Where(x => LuminaSheets.RecipeSheet[x.Key].ItemResult.RowId == recipe.ItemResult.RowId && firstIndex[x.Key] >= CurrentIndex).Sum(x => x.Value) * recipe.AmountResult - inventoryitems;
                    expectedNumber = stillToCraft > 0 ? Math.Min(currentCount * recipe.AmountResult, stillToCraft) : currentCount;
                }
                else
                {
                    expectedNumber = Materials![recipe.ItemResult.RowId];
                }

                var difference = Math.Min(totalToCraft - inventoryitems, expectedNumber);
                Svc.Log.Debug($"{recipe.ItemResult.Localized().Name.ToDalamudString()} {expectedNumber} {difference}");
                double numberToCraft = Math.Ceiling((double)difference / recipe.AmountResult);

                count = (int)numberToCraft;
            }

            return count;
        }

        /// <summary>Prefers an NQ stack so HQ items are kept; otherwise takes the first stack offered.</summary>
        private static int ChooseIngredientCandidate(IReadOnlyList<IngredientCandidate> candidates)
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                if (!candidates[i].IsHq)
                    return i;
            }

            return candidates.Count > 0 ? 0 : -1;
        }

        public static unsafe bool SetIngredients(EnduranceIngredients[]? setIngredients = null)
        {
            var recipe = Operations.GetSelectedRecipeEntry();
            if (recipe == null)
                return false;

            if (TryGetAddonByName<AtkUnitBase>("WKSRecipeNotebook", out var cosmicAddon) &&
                cosmicAddon->IsVisible)
            {
                var hqBtn = cosmicAddon->GetNodeById(40)->GetAsAtkComponentButton();
                var nqBtn = cosmicAddon->GetNodeById(39)->GetAsAtkComponentButton();

                nqBtn->ClickAddonButton(cosmicAddon);
                hqBtn->ClickAddonButton(cosmicAddon);

                return true;
            }

            if (TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon) &&
                addon->AtkUnitBase.IsVisible &&
                AgentRecipeNote.Instance() != null &&
                RaptureAtkModule.Instance()->AtkModule.IsAddonReady(AgentRecipeNote.Instance()->AgentInterface.AddonId))
            {
                if (setIngredients == null || Endurance.IPCOverride)
                {
                    //TODO: this needs rewrite
                    for (uint i = 0; i <= 5; i++)
                    {
                        try
                        {
                            var node = addon->GetComponentNodeById(89 + i);// AtkUnitBase.UldManager.NodeList[23 - i]->GetAsAtkComponentNode();

                            if (node is null || !node->AtkResNode.IsVisible())
                            {
                                continue;
                            }

                            if (node->Component->GetNodeById(7)->IsVisible()) //11
                            {
                                // This ingredient needs a specific inventory stack chosen.
                                var selector = P.IngredientSelector;
                                if (selector == null)
                                {
                                    PluginLog.Warning($"Ingredient selector is unavailable, cannot choose an item for ingredient slot {i}");
                                    continue;
                                }

                                // One-shot, so the picker still opens normally when the player clicks an ingredient themselves.
                                selector.Chooser = candidates =>
                                {
                                    selector.Chooser = null;
                                    return ChooseIngredientCandidate(candidates);
                                };

                                if (!selector.RequestSelection((int)i))
                                {
                                    selector.Chooser = null;
                                    PluginLog.Debug($"Could not request item selection for ingredient slot {i}");
                                }
                            }
                            else
                            {
                                for (int m = 0; m <= 100; m++)
                                {
                                    new AddonMaster.RecipeNote((IntPtr)addon).Material((uint)i, false);
                                }

                                for (int m = 0; m <= 100; m++)
                                {
                                    new AddonMaster.RecipeNote((IntPtr)addon).Material((uint)i, true);
                                }
                            }

                        }
                        catch (Exception e)
                        {
                            e.LogDebug();
                            return false;
                        }
                    }
                }
                else
                {
                    if (setIngredients != null)
                    {
                        var curRec = Operations.GetSelectedRecipeEntry();
                        int i = 0;
                        foreach (ref var ingredient in curRec->IngredientsSpan)
                        {
                            try
                            {
                                if (ingredient.ItemId == 0)
                                    break;
                                var nq = setIngredients[i].NQSet;
                                var hq = setIngredients[i].HQSet;

                                ingredient.SetSpecific(nq, hq, false);
                                Svc.Log.Debug($"{nq} {hq} {ingredient.ItemId.NameOfItem()} {ingredient.NumAssignedNQ} {ingredient.NumAssignedHQ}");
                                i++;
                            }
                            catch (Exception e)
                            {
                                e.Log();
                                return false;
                            }
                        }
                    }
                }
            }
            else
            {
                return false;
            }

            return true;
        }
    }
}
