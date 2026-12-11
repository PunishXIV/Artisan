using Artisan.Autocraft;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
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
        /// <summary>Whether each recipe (by ID, as its row isn't the same in another language) can be crafted from what's held.</summary>
        public static ConcurrentDictionary<uint, bool> CraftableItems = new();
        internal static NewCraftingList selectedList = new();
        public static bool Processing;
        public static uint CurrentProcessedItem;
        public static int CurrentProcessedItemIndex;
        public static int CurrentProcessedItemCount;
        public static int CurrentProcessedItemListCount;
        public static void StartList()
        {
            Knightshopper.Cancel();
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
            QuickSynthTiming.RunStarted();
            Processing = true;
            Endurance.ToggleEndurance(false);
        }

        /// <summary>
        ///     Whether a recipe set to quick synth will be: it has to have been crafted once. One that hasn't is
        ///     crafted normally the first time (with the Progress Only Solver, if that's set) and quick
        ///     synthesised after that.
        /// </summary>
        internal static (bool Quick, bool FirstIsNormal) QuickSynthPlan(Recipe recipe, bool wantsQuickSynth)
        {
            if (!wantsQuickSynth || !recipe.CanQuickSynth)
                return (false, false);
            return (true, !P.ri.HasRecipeCrafted(recipe.RowId));
        }

        // What is still to come from each position in the list onwards, as predicted when the list started.
        // Entry i covers the crafts at i and after it; the last entry is the end of the list, with nothing left.
        // Batches counts the quick synthesis batches starting at or after each position, each costing time to
        // get going and to close on top of its syntheses.
        private static (TimeSpan[] Solved, int[] SolvedCount, int[] QuickCount, int[] Batches) schedule = ([TimeSpan.Zero], [0], [0], [0]);

        private static int scheduleGeneration;

        /// <summary>
        ///     Predicts every craft in the list once, so the time left can be read off as the list goes. How many of
        ///     each kind of craft there are is known straight away; the times follow once they're worked out.
        /// </summary>
        internal static void BuildSchedule()
        {
            var items = selectedList.ExpandedList.ToArray();

            // Each craft's timer, null for one that will be quick synthesised. A recipe's first craft can differ
            // from the rest: one set to quick synth but never crafted is crafted normally the first time.
            var timers = new Dictionary<(uint, bool), Func<TimeSpan>?>();
            var keys = new (uint, bool)[items.Length];
            var seen = new HashSet<uint>();
            for (var i = 0; i < items.Length; i++)
            {
                keys[i] = (items[i], seen.Add(items[i]));
                if (!timers.ContainsKey(keys[i]))
                    timers[keys[i]] = PredictedDuration(keys[i].Item1, keys[i].Item2);
            }

            var generation = ++scheduleGeneration;
            schedule = LayOutSchedule(items, Array.ConvertAll(keys, k => timers[k] is null ? null : (TimeSpan?)TimeSpan.Zero));

            SolverThreads.Run(() =>
            {
                var times = new Dictionary<(uint, bool), TimeSpan?>();
                foreach (var (key, timer) in timers)
                {
                    if (generation != scheduleGeneration)
                        return schedule;
                    try
                    {
                        times[key] = timer?.Invoke();
                    }
                    catch
                    {
                        times[key] = TimeSpan.Zero;
                    }
                }
                return LayOutSchedule(items, Array.ConvertAll(keys, k => times[k]));
            }).ContinueWith(t => Svc.Framework.RunOnFrameworkThread(() =>
            {
                if (generation == scheduleGeneration)
                    schedule = t.Result;
            }), System.Threading.Tasks.TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        /// <param name="each">How long each craft takes, null for a quick synthesis.</param>
        private static (TimeSpan[] Solved, int[] SolvedCount, int[] QuickCount, int[] Batches) LayOutSchedule(uint[] items, TimeSpan?[] each)
        {
            var solved = new TimeSpan[items.Length + 1];
            var solvedCount = new int[items.Length + 1];
            var quick = new int[items.Length + 1];
            var batches = new int[items.Length + 1];

            // A batch is a run of the same recipe quick synthesised one after another, up to the most one can be
            var startsBatch = new bool[items.Length];
            var run = 0;
            for (var i = 0; i < items.Length; i++)
            {
                if (each[i] is not null)
                {
                    run = 0;
                    continue;
                }
                var continues = run > 0 && items[i - 1] == items[i] && run < QuickSynthTiming.MaxPerBatch;
                run = continues ? run + 1 : 1;
                startsBatch[i] = !continues;
            }

            for (var i = items.Length - 1; i >= 0; i--)
            {
                (solved[i], solvedCount[i], quick[i], batches[i]) = (solved[i + 1], solvedCount[i + 1], quick[i + 1], batches[i + 1]);
                if (each[i] is { } time)
                {
                    solved[i] += time;
                    solvedCount[i]++;
                }
                else
                    quick[i]++;
                if (startsBatch[i])
                    batches[i]++;
            }

            return (solved, solvedCount, quick, batches);
        }

        /// <param name="first">Whether this is the recipe's first craft in the list.</param>
        private static Func<TimeSpan>? PredictedDuration(uint recipeId, bool first)
        {
            try
            {
                var recipe = LuminaSheets.RecipeSheet[recipeId];
                var options = selectedList.Recipes.FirstOrDefault(x => x.ID == recipeId)?.ListItemOptions;
                var (quick, firstIsNormal) = QuickSynthPlan(recipe, options?.NQOnly ?? false);
                if (quick && !(first && firstIsNormal))
                    return null;

                return PrepareCraftDuration(recipeId, progressOnly: quick && P.Config.ProgressOnlyToUnlockQuickSynth);
            }
            catch
            {
                return () => TimeSpan.Zero;
            }
        }

        /// <summary>
        ///     What is left of the list from <paramref name="index"/> onwards: the predicted time of the crafts a
        ///     solver will run and how many of those there are, how many quick syntheses there are, and in how
        ///     many batches.
        /// </summary>
        internal static (TimeSpan Solved, int SolvedCount, int QuickCount, int Batches) ScheduleFrom(int index)
        {
            if (schedule.Solved.Length != selectedList.ExpandedList.Count + 1)
                BuildSchedule();

            index = Math.Clamp(index, 0, schedule.Solved.Length - 1);
            return (schedule.Solved[index], schedule.SolvedCount[index], schedule.QuickCount[index], schedule.Batches[index]);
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
                    if (count <= 0)
                        continue;

                    // Quick synthesised, but only once the recipe's been crafted: the first can be a normal craft
                    var (quick, firstIsNormal) = QuickSynthPlan(LuminaSheets.RecipeSheet[item.ID], item.ListItemOptions.NQOnly);
                    var normal = !quick ? count : firstIsNormal ? 1 : 0;
                    var quickCount = count - normal;
                    output += QuickSynthTiming.Item * quickCount + QuickSynthTiming.Batch * QuickSynthTiming.BatchesFor(quickCount);
                    if (normal == 0)
                        continue;

                    var duration = GetCraftDuration(item.ID, false, progressOnly: quick && P.Config.ProgressOnlyToUnlockQuickSynth);
                    if (duration == TimeSpan.Zero)
                        output = TimeSpan.Zero;
                    else
                        output += (duration * CraftTiming.Pace + CraftTiming.Gap) * normal;
                }

                return output;
            }
            catch
            {
                return output;
            }
        }

        /// <param name="progressOnly">Time it as crafted with the Progress Only Solver, whatever solver it's set to.</param>
        public static TimeSpan GetCraftDuration(uint recipeId, bool qs, bool progressOnly = false)
        {
            if (qs)
                return QuickSynthTiming.Item;

            return PrepareCraftDuration(recipeId, progressOnly)();
        }

        /// <summary>Reads what it needs from the game now; the returned timer can then be run on any thread.</summary>
        private static Func<TimeSpan> PrepareCraftDuration(uint recipeId, bool progressOnly)
        {
            var recipe = LuminaSheets.RecipeSheet[recipeId];
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId) ?? new();
            var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
            stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
            var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);
            var desc = progressOnly && CraftingProcessor.FindSolver(craft, typeof(ProgressOnlySolverDefinition).FullName!, 0) is { } unlock
                ? unlock
                : CraftingProcessor.GetSolverForRecipe(config, craft);
            var solver = desc.CreateSolver(craft);
            return () => solver is null ? TimeSpan.Zero : SolverUtils.EstimateCraftTime(solver, craft, 0);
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
            if (fetchFromCache && CraftableItems.TryGetValue(recipe.RowId, out bool canCraft)) return canCraft;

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
                        CraftableItems[recipe.RowId] = false;
                        return false;
                    }
                }
                catch
                {

                }

            }

            CraftableItems[recipe.RowId] = true;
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
