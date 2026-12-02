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

        /// <summary>
        ///     Walks the list in the order it will be crafted, using up what is in the inventory and adding
        ///     what each craft produces, and notes every ingredient that runs out along the way. Crafts the
        ///     list would skip for already having enough of the result are skipped here too.
        /// </summary>
        /// <param name="afterRestock">Count what a restock from retainers would bring into the inventory as already there.</param>
        public static List<Gap> FindGaps(NewCraftingList list, bool afterRestock = false)
        {
            var materials = list.ListMaterials();
            var onHand = new Dictionary<uint, int>();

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
                return onHand[itemId] = held + Restocked(itemId, held);
            }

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
                        if (!known.Item2.Contains(entry.ID)) known.Item2.Add(entry.ID);
                        shortages[itemId] = (known.Item1 + needed - have, known.Item2);
                    }
                    onHand[itemId] = Math.Max(0, have - needed);
                }

                // Assume the craft goes ahead, so one shortage isn't reported again for everything made from it
                onHand[result] = OnHand(result) + produced;
            }

            return shortages
                .Select(x => new Gap(LuminaSheets.ItemSheet![x.Key], x.Value.Short, CraftingListHelpers.GetIngredientRecipe(x.Key) is not null && !list.SuppliedItems.Contains(x.Key), AmountMadeByList(list, x.Key), x.Value.UsedBy))
                .OrderBy(x => x.Item.Name.ToString()).ToList();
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
