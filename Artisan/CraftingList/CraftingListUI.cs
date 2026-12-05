using Artisan.Autocraft;
using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.IPC;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLists
{
    internal partial class CraftingListUI
    {
        public static unsafe InventoryManager* invManager = InventoryManager.Instance();
        public static ConcurrentDictionary<Recipe, bool> CraftableItems = new();
        internal static NewCraftingList selectedList = new();
        public static bool Processing;
        public static uint CurrentProcessedItem;
        public static int CurrentProcessedItemIndex;
        public static int CurrentProcessedItemCount;
        public static int CurrentProcessedItemListCount;
        public static void StartList()
        {
            CraftingListFunctions.Materials = null;
            CraftingListFunctions.CurrentIndex = 0;
            // Forget the last run's item, so a list that starts with the same one counts from 1 again
            CurrentProcessedItem = 0;
            CurrentProcessedItemIndex = 0;
            CurrentProcessedItemCount = 0;
            CurrentProcessedItemListCount = 0;
            selectedList.ExpandedList.Clear();
            foreach (var r in selectedList.Recipes)
            {
                if (r.ListItemOptions == null)
                {
                    r.ListItemOptions = new();
                    P.Config.Save();
                }
                if (r.ListItemOptions.Skipping) continue;
                selectedList.ExpandedList.AddRange(Enumerable.Repeat(r.ID, r.Quantity));
            }

            if (P.ws.Windows.TryGetFirst(x => x.WindowName.Contains(selectedList.ID.ToString(), StringComparison.CurrentCultureIgnoreCase), out var window))
                window.IsOpen = false;


            BuildSchedule();
            Processing = true;
            Endurance.ToggleEndurance(false);
        }

        /// <summary>How long one quick synthesis takes, with the pause before the next.</summary>
        internal static readonly TimeSpan QuickSynthDuration = TimeSpan.FromSeconds(3);

        // What is still to come from each position in the list onwards, as predicted when the list started.
        // Entry i covers the crafts at i and after it; the last entry is the end of the list, with nothing left.
        private static (TimeSpan[] Solved, int[] SolvedCount, TimeSpan[] Quick) schedule = ([TimeSpan.Zero], [0], [TimeSpan.Zero]);

        /// <summary>Predicts every craft in the list once, so the time left can be read off as the list goes.</summary>
        internal static void BuildSchedule()
        {
            var items = selectedList.ExpandedList;
            var solved = new TimeSpan[items.Count + 1];
            var solvedCount = new int[items.Count + 1];
            var quick = new TimeSpan[items.Count + 1];

            // Null for a recipe that will be quick synthesised
            var durations = new Dictionary<uint, TimeSpan?>();
            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (!durations.TryGetValue(items[i], out var duration))
                    durations[items[i]] = duration = PredictedDuration(items[i]);

                (solved[i], solvedCount[i], quick[i]) = (solved[i + 1], solvedCount[i + 1], quick[i + 1]);
                if (duration is { } time)
                {
                    solved[i] += time;
                    solvedCount[i]++;
                }
                else
                    quick[i] += QuickSynthDuration;
            }

            schedule = (solved, solvedCount, quick);
        }

        private static TimeSpan? PredictedDuration(uint recipeId)
        {
            try
            {
                var recipe = LuminaSheets.RecipeSheet[recipeId];
                var options = selectedList.Recipes.FirstOrDefault(x => x.ID == recipeId)?.ListItemOptions;
                if ((options?.NQOnly ?? false) && recipe.CanQuickSynth && P.ri.HasRecipeCrafted(recipeId))
                    return null;

                return GetCraftDuration(recipeId, false);
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }

        /// <summary>
        ///     What is left of the list from <paramref name="index"/> onwards: the predicted time of the crafts a
        ///     solver will run and how many of those there are, and the time the quick syntheses will take.
        /// </summary>
        internal static (TimeSpan Solved, int SolvedCount, TimeSpan Quick) ScheduleFrom(int index)
        {
            if (schedule.Solved.Length != selectedList.ExpandedList.Count + 1)
                BuildSchedule();

            index = Math.Clamp(index, 0, schedule.Solved.Length - 1);
            return (schedule.Solved[index], schedule.SolvedCount[index], schedule.Quick[index]);
        }

        public static TimeSpan GetListTimer(NewCraftingList selectedList)
        {
            TimeSpan output = new();
            try
            {
                if (selectedList is null) return output;
                foreach (var item in selectedList.Recipes.Distinct())
                {
                    if (item.ListItemOptions is null)
                    {
                        item.ListItemOptions = new();
                        P.Config.Save();
                    }
                    if (item.ListItemOptions.Skipping) continue;

                    var count = item.Quantity;
                    var duration = GetCraftDuration(item.ID, item.ListItemOptions.NQOnly);
                    if (duration == TimeSpan.Zero)
                        output = TimeSpan.Zero;
                    else
                        output = output.Add(duration * count).Add(TimeSpan.FromSeconds(count));
                }

                return output;
            }
            catch
            {
                return output;
            }
        }

        public static TimeSpan GetCraftDuration(uint recipeId, bool qs)
        {
            if (qs)
                return TimeSpan.FromSeconds(2);

            var recipe = LuminaSheets.RecipeSheet[recipeId];
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId) ?? new();
            var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
            stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
            var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);
            var solver = CraftingProcessor.GetSolverForRecipe(config, craft).CreateSolver(craft);
            return solver is null ? TimeSpan.Zero : SolverUtils.EstimateCraftTime(solver, craft, 0);
        }

        public static void AddAllSubcrafts(Recipe SelectedRecipe, NewCraftingList selectedList, int amounts = 1, int loops = 1)
        {
            if (LuminaSheets.RecipeSheet is { } recSheet)
            {
                foreach (var subItem in SelectedRecipe!.Ingredients().Where(x => x.Amount > 0))
                {
                    int craftType = (int)SelectedRecipe.CraftType.RowId;
                    if (selectedList.Recipes.TryGetFirst(x => recSheet.TryGetValue(x.ID, out var rec) && rec.ItemResult.RowId == subItem.Item.RowId, out var dupe))
                    {
                        craftType = (int)LuminaSheets.RecipeSheet[dupe.ID].CraftType.RowId;
                        Svc.Log.Debug($"Found dupe {dupe.ID.NameOfRecipe()} with craft type {craftType}");
                    }

                    var subRecipe = CraftingListHelpers.GetIngredientRecipe(subItem.Item.RowId, craftType);
                    if (subRecipe != null)
                    {
                        AddAllSubcrafts(subRecipe.Value, selectedList, subItem.Amount * amounts, loops);

                        var quant = Math.Ceiling(subItem.Amount / (double)subRecipe.Value.AmountResult * loops * amounts);
                        if (selectedList.Recipes.TryGetFirst(x => x.ID == subRecipe.Value.RowId, out var existingRecipe))
                        {
                            existingRecipe.Quantity += (int)quant;
                        }
                        else
                        {
                            Svc.Log.Debug($"Adding as new {subRecipe.Value.RowId.NameOfRecipe()}");
                            selectedList.Recipes.Add(new() { ID = subRecipe.Value.RowId, Quantity = (int)quant });
                        }
                    }
                }
            }
            else
            {
                Svc.Log.Error("Recipe sheet is null, cannot add subcrafts.");
            }
        }


        public static unsafe bool CheckForIngredients(Recipe recipe, bool fetchFromCache = true, bool checkRetainer = false)
        {
            if (fetchFromCache && CraftableItems.TryGetValue(recipe, out bool canCraft)) return canCraft;

            foreach (var value in recipe.Ingredients().Where(x => x.Item.RowId != 0 && x.Amount > 0))
            {
                try
                {
                    int? inventoryCount = invManager->GetInventoryItemCount(value.Item.RowId)
                        + invManager->GetInventoryItemCount(value.Item.RowId, true);
                    if (checkRetainer)
                        inventoryCount += RetainerInfo.GetRetainerItemCount(value.Item.RowId);

                    if (value.Amount > inventoryCount)
                    {
                        CraftableItems[recipe] = false;
                        return false;
                    }
                }
                catch
                {

                }

            }

            CraftableItems[recipe] = true;
            return true;
        }

        public static unsafe int NumberOfIngredient(uint ingredient)
        {
            try
            {
                var invNumberNQ = invManager->GetInventoryItemCount(ingredient, false, false, false);
                var invNumberHQ = invManager->GetInventoryItemCount(ingredient, true, false, false);

                if (LuminaSheets.ItemSheet[ingredient].AlwaysCollectable)
                {
                    var inventories = new List<InventoryType>
                                          {
                                              InventoryType.Inventory1,
                                              InventoryType.Inventory2,
                                              InventoryType.Inventory3,
                                              InventoryType.Inventory4,
                                          };

                    foreach (var inv in inventories)
                    {
                        var container = invManager->GetInventoryContainer(inv);
                        for (int i = 0; i < container->Size; i++)
                        {
                            var item = container->GetInventorySlot(i);

                            if (item->ItemId == ingredient)
                                invNumberNQ++;
                        }
                    }
                }

                return invNumberHQ + invNumberNQ;
            }
            catch
            {
                return 0;
            }
        }
    }
}
