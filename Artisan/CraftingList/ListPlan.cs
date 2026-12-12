using Artisan.RawInformation;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLists
{
    /// <summary>
    ///     Works out where a list's plan has holes: crafted ingredients that the list's recipes need, that
    ///     the player doesn't hold enough of, and that the list itself won't make (or won't make enough of).
    ///     A list reaching one of those stops, so they are worth pointing out before it starts.
    /// </summary>
    internal static class ListPlan
    {
        /// <summary>An ingredient the list will run out of before it finishes.</summary>
        /// <param name="Short">How many more are needed than will be on hand.</param>
        /// <param name="CanBeCrafted">Whether it is a crafted item (that the player hasn't said they will supply themselves), so the crafts could be added to the list.</param>
        /// <param name="ListMakes">How many the list's own recipes produce.</param>
        /// <param name="UsedBy">The recipes on the list that run short of it.</param>
        public readonly record struct Gap(Item Item, int Short, bool CanBeCrafted, int ListMakes, List<uint> UsedBy)
        {
            public bool OnList => ListMakes > 0;
        }

        /// <summary>Whether the list has anything to craft: at least one recipe with a quantity that isn't being skipped.</summary>
        public static bool HasCrafts(NewCraftingList list) => list.Recipes.Any(x => x.Quantity > 0 && x.ListItemOptions is not { Skipping: true });

        /// <summary>
        ///     How many of the list's recipes would be skipped right now for already holding enough of what
        ///     they make, out of how many it has. Uses the same rule as the list itself when it runs.
        /// </summary>
        public static (int Skipped, int Total) CountSkipped(NewCraftingList list)
        {
            var materials = list.ListMaterials();
            int skipped = 0, total = 0;
            foreach (var entry in list.Recipes)
            {
                if (entry.Quantity <= 0 || entry.ListItemOptions is { Skipping: true })
                    continue;
                if (!LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                    continue;

                total++;
                if (!list.SkipIfEnough)
                    continue;

                var result = recipe.ItemResult.RowId;
                var wanted = !list.SkipLiteral && materials.TryGetValue(result, out var used) ? used : entry.Quantity * recipe.AmountResult;
                if (wanted <= RelicToolPremadeLists.HeldForSkip(list, result, materials))
                    skipped++;
            }

            return (skipped, total);
        }

        /// <summary>The recipes the list would skip right now for already holding enough of what they make.</summary>
        /// <param name="materials">The list's materials, when the caller already has them.</param>
        public static HashSet<uint> SkippedRecipes(NewCraftingList list, Dictionary<uint, int>? materials = null)
        {
            var skipped = new HashSet<uint>();
            if (!list.SkipIfEnough)
                return skipped;

            materials ??= list.ListMaterials();
            foreach (var entry in list.Recipes)
            {
                if (entry.Quantity <= 0 || entry.ListItemOptions is { Skipping: true })
                    continue;
                if (!LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                    continue;

                var result = recipe.ItemResult.RowId;
                var wanted = !list.SkipLiteral && materials.TryGetValue(result, out var used) ? used : entry.Quantity * recipe.AmountResult;
                if (wanted <= RelicToolPremadeLists.HeldForSkip(list, result, materials))
                    skipped.Add(entry.ID);
            }

            return skipped;
        }

        /// <summary>
        ///     How many of each item the list's own (unskipped) recipes produce, in one pass. For looking up
        ///     many items at once, where <see cref="AmountMadeByList"/> would walk the whole list for each.
        /// </summary>
        public static Dictionary<uint, int> MadeByList(NewCraftingList list)
        {
            var made = new Dictionary<uint, int>();
            foreach (var entry in list.Recipes)
            {
                if (entry.Quantity <= 0 || entry.ListItemOptions is { Skipping: true })
                    continue;
                if (LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                {
                    var result = recipe.ItemResult.RowId;
                    made[result] = made.GetValueOrDefault(result) + entry.Quantity * recipe.AmountResult;
                }
            }
            return made;
        }

        /// <summary>How many of an item the list's own (unskipped) recipes produce.</summary>
        public static int AmountMadeByList(NewCraftingList list, uint itemId)
        {
            var made = 0;
            foreach (var entry in list.Recipes)
            {
                if (entry.Quantity <= 0 || entry.ListItemOptions is { Skipping: true })
                    continue;
                if (LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe) && recipe.ItemResult.RowId == itemId)
                    made += entry.Quantity * recipe.AmountResult;
            }
            return made;
        }

        /// <summary>What walking through a list turned up.</summary>
        /// <param name="Gaps">Ingredients that run out.</param>
        /// <param name="SlotsNeeded">The most extra inventory slots in use at any point, compared with now.</param>
        /// <param name="RestockSlots">The extra slots a restock from retainers takes up before the list starts.</param>
        public readonly record struct Result(List<Gap> Gaps, int SlotsNeeded, int RestockSlots);

        /// <summary>Empty slots in the player's main inventory.</summary>
        public static unsafe int FreeInventorySlots()
        {
            var manager = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
            return manager is null ? 0 : (int)manager->GetEmptySlotsInBag();
        }

        /// <summary>How many inventory slots a number of an item fills, stacked as tightly as it can be. Crystals live elsewhere.</summary>
        private static int SlotsFor(uint itemId, int count)
        {
            if (count <= 0 || !LuminaSheets.ItemSheet!.TryGetValue(itemId, out var item) || item.ItemUICategory.RowId == 59)
                return 0;

            var stack = Math.Max(1, (int)item.StackSize);
            return (count + stack - 1) / stack;
        }

        /// <param name="afterRestock">Count what a restock from retainers would bring into the inventory as already there.</param>
        /// <param name="materials">The list's materials, when the caller already has them.</param>
        public static Result Examine(NewCraftingList list, bool afterRestock = false, Dictionary<uint, int>? materials = null)
        {
            materials ??= list.ListMaterials();
            var onHand = new Dictionary<uint, int>();
            // What was actually held before anything happened, to measure inventory space against
            var held0 = new Dictionary<uint, int>();
            // The extra slots in use compared with the start, kept up to date as amounts change rather than
            // added up again after every recipe (which, on a list of thousands, is millions of lookups)
            var extraSlots = 0;
            int ExtraSlots() => extraSlots;
            void SetOnHand(uint itemId, int amount)
            {
                var before = onHand.TryGetValue(itemId, out var n) ? n : held0.GetValueOrDefault(itemId);
                extraSlots += SlotsFor(itemId, amount) - SlotsFor(itemId, before);
                onHand[itemId] = amount;
            }

            // A restock tops each of the list's ingredients up to what the list uses, as far as the retainers can
            int Restocked(uint itemId, int held)
            {
                if (!afterRestock || !materials.TryGetValue(itemId, out var used) || used <= held)
                    return 0;
                if (list.OnlyRestockNonCrafted && CraftingListHelpers.GetIngredientRecipe(itemId) is not null)
                    return 0;
                return Math.Min(used - held, IPC.RetainerInfo.GetRetainerItemCount(itemId));
            }

            int OnHand(uint itemId)
            {
                if (onHand.TryGetValue(itemId, out var n))
                    return n;
                var held = CraftingListUI.NumberOfIngredient(itemId);
                held0[itemId] = held;
                SetOnHand(itemId, held + Restocked(itemId, held));
                return onHand[itemId];
            }

            // The restock happens before the first craft, so its items are all in the inventory at once
            if (afterRestock)
            {
                foreach (var itemId in materials.Keys)
                    OnHand(itemId);
            }
            var restockSlots = ExtraSlots();
            var peakSlots = Math.Max(0, restockSlots);

            var shortages = new Dictionary<uint, (int Short, List<uint> UsedBy)>();

            foreach (var entry in list.Recipes)
            {
                if (entry.Quantity <= 0 || entry.ListItemOptions is { Skipping: true })
                    continue;
                if (!LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                    continue;

                var result = recipe.ItemResult.RowId;
                var produced = entry.Quantity * recipe.AmountResult;
                if (list.SkipIfEnough)
                {
                    var wanted = !list.SkipLiteral && materials.TryGetValue(result, out var used) ? used : produced;
                    if (wanted <= OnHand(result))
                        continue;
                }

                foreach (var ingredient in recipe.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0))
                {
                    var itemId = ingredient.Item.RowId;
                    var needed = ingredient.Amount * entry.Quantity;
                    var have = OnHand(itemId);
                    if (have < needed)
                    {
                        var known = shortages.TryGetValue(itemId, out var s) ? s : (0, new List<uint>());
                        // Each recipe is walked once, so only the last one added can be this one (and a crystal can be short for thousands)
                        if (known.Item2.Count == 0 || known.Item2[^1] != entry.ID) known.Item2.Add(entry.ID);
                        shortages[itemId] = (known.Item1 + needed - have, known.Item2);
                    }
                    SetOnHand(itemId, Math.Max(0, have - needed));
                }

                // Assume the craft goes ahead, so one shortage isn't reported again for everything made from it
                SetOnHand(result, OnHand(result) + produced);

                // Fullest at the end of each recipe: its ingredients are at their lowest but its products are all made
                peakSlots = Math.Max(peakSlots, ExtraSlots());
            }

            var made = MadeByList(list);
            var gaps = shortages
                .Select(x => new Gap(LuminaSheets.ItemSheet![x.Key], x.Value.Short, CraftingListHelpers.GetIngredientRecipe(x.Key) is not null && !list.SuppliedItems.Contains(x.Key), made.GetValueOrDefault(x.Key), x.Value.UsedBy))
                .OrderBy(x => x.Item.Name.ToString()).ToList();

            return new Result(gaps, peakSlots, Math.Max(0, restockSlots));
        }

        /// <summary>The recipe that would be used to make an item for this list: the one already on it, if any.</summary>
        public static Recipe? RecipeFor(NewCraftingList list, uint itemId)
        {
            foreach (var entry in list.Recipes)
            {
                if (LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe) && recipe.ItemResult.RowId == itemId)
                    return recipe;
            }
            return CraftingListHelpers.GetIngredientRecipe(itemId);
        }

        /// <summary>What making this many of an item would use, as "3 Maple Log, 1 Wind Shard". Empty if it can't be crafted.</summary>
        public static string MaterialsFor(NewCraftingList list, uint itemId, int amount)
        {
            if (RecipeFor(list, itemId) is not { } recipe)
                return string.Empty;

            var crafts = (int)Math.Ceiling(amount / (double)recipe.AmountResult);
            return string.Join(", ", recipe.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0)
                .Select(x => $"{x.Amount * crafts} {LuminaSheets.ItemSheet![x.Item.RowId].Name}"));
        }

        /// <summary>
        ///     Adds only the crafts the list has no other way of getting: crafted items it runs short of
        ///     that aren't on the list at all and that a restock from retainers wouldn't cover. Nothing is
        ///     added for intermediates the player already holds. Adding a craft can leave the list short of
        ///     that craft's own crafted ingredients, so the list is re-examined until nothing more qualifies.
        ///     Returns how many items had crafts added.
        /// </summary>
        public static int AddMissingCrafts(NewCraftingList list)
        {
            // Each item is added once, so a list that can't be put in a craftable order can't grow without end
            var added = new HashSet<uint>();
            for (var pass = 0; pass < 12; pass++)
            {
                var missing = Examine(list, afterRestock: IPC.RetainerInfo.ATools).Gaps
                    .Where(x => x.CanBeCrafted && !x.OnList && x.Short > 0 && !added.Contains(x.Item.RowId)).ToList();
                if (missing.Count == 0)
                    break;

                foreach (var gap in missing)
                {
                    if (RecipeFor(list, gap.Item.RowId) is not { } recipe)
                        continue;

                    var crafts = (int)Math.Ceiling(gap.Short / (double)recipe.AmountResult);
                    var entry = list.Recipes.FirstOrDefault(x => x.ID == recipe.RowId);
                    if (entry is null)
                    {
                        entry = new ListItem { ID = recipe.RowId, Quantity = 0 };
                        entry.ListItemOptions ??= new ListItemOptions();
                        entry.ListItemOptions.NQOnly = list.AddAsQuickSynth;
                        list.Recipes.Add(entry);
                    }
                    entry.Quantity += crafts;
                    added.Add(gap.Item.RowId);
                }

                // The next look depends on the order: a sub-craft has to come before what it feeds
                list.SortList();
            }

            if (added.Count == 0)
                return 0;

            P.Config.Save();
            foreach (var editor in P.ws.Windows.OfType<UI.ListEditor>().Where(x => x.SelectedList == list).ToList())
                editor.ListChanged();

            return added.Count;
        }

        /// <summary>
        ///     Adds enough crafts of each item (and of everything those crafts need in turn) to cover the
        ///     given amounts, then puts the list back in a craftable order. Returns how many items were added.
        /// </summary>
        public static int AddCrafts(NewCraftingList list, IEnumerable<(uint ItemId, int Amount)> wanted)
        {
            var added = 0;
            foreach (var (itemId, amount) in wanted)
            {
                if (amount <= 0 || RecipeFor(list, itemId) is not { } recipe)
                    continue;

                var crafts = (int)Math.Ceiling(amount / (double)recipe.AmountResult);
                CraftingListUI.AddAllSubcrafts(recipe, list, 1, crafts);

                var entry = list.Recipes.FirstOrDefault(x => x.ID == recipe.RowId);
                if (entry is null)
                {
                    entry = new ListItem { ID = recipe.RowId, Quantity = 0 };
                    entry.ListItemOptions ??= new ListItemOptions();
                    entry.ListItemOptions.NQOnly = list.AddAsQuickSynth;
                    list.Recipes.Add(entry);
                }
                entry.Quantity += crafts;
                added++;
            }

            if (added == 0)
                return 0;

            if (list.TidyAfter)
                CraftingListHelpers.TidyUpList(list);
            list.SortList();
            P.Config.Save();

            // An editor open on this list has its own copy of the recipe order and the ingredients
            foreach (var editor in P.ws.Windows.OfType<UI.ListEditor>().Where(x => x.SelectedList == list).ToList())
                editor.ListChanged();

            return added;
        }
    }
}
