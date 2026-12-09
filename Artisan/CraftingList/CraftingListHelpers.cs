using Artisan.CraftingLists;
using Artisan.RawInformation;
using ECommons;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

internal static class CraftingListHelpers
{
    internal static ConcurrentDictionary<uint, bool> SelectedRecipesCraftable = new();

    /// <param name="quantity">
    ///     How many times the recipe is made. When not given, it's looked up on <paramref name="selectedList"/>
    ///     (or 1 without a list); callers walking a list's own entries should pass it, as the lookup searches the list.
    /// </param>
    public static void AddRecipeIngredientsToList(Recipe? recipe, ref Dictionary<uint, int> ingredientList, bool addSublist = true, NewCraftingList? selectedList = null, int? quantity = null)
    {
        try
        {
            if (recipe == null) return;

            quantity ??= selectedList is null
                ? 1
                : selectedList.Recipes.First(x => x.ID == recipe.Value.RowId).Quantity;

            foreach (var ing in recipe.Value.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0))
            {
                var amount = ing.Amount * quantity.Value;
                if (!ingredientList.TryAdd(ing.Item.RowId, amount))
                    ingredientList[ing.Item.RowId] += amount;

                var name = LuminaSheets.ItemSheet[ing.Item.RowId].Name.ToString();
                SelectedRecipesCraftable[ing.Item.RowId] = LuminaSheets.recipeLookup!.Contains(name);

                if (addSublist && GetIngredientRecipe(ing.Item.RowId) is { } subRecipe)
                    AddRecipeIngredientsToList(subRecipe, ref ingredientList);
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "ERROR");
        }
    }

    public static Recipe? GetIngredientRecipe(uint ingredient, int craftType = -1)
    {
        var recipes = LuminaSheets.RecipesByResultItem![ingredient];
        return craftType != -1 && recipes.TryGetFirst(x => x.CraftType.RowId == craftType, out var byType)
            ? byType
            : recipes.FirstOrNull(x => true);
    }

    public static void TidyUpList(NewCraftingList list)
    {
        var tempMaterialList = new Dictionary<uint, int>();
        foreach (var recipe in list.Recipes)
        {
            Recipe r = LuminaSheets.RecipeSheet[recipe.ID];
            AddRecipeIngredientsToList(r, ref tempMaterialList, false, list, recipe.Quantity);
        }

        foreach (var requiredItem in tempMaterialList)
        {
            if (SelectedRecipesCraftable[requiredItem.Key])
            {
                var recipe = GetIngredientRecipe(requiredItem.Key);
                if (list.Recipes.TryGetFirst(x => x.ID == recipe?.RowId, out var listItem))
                {
                    double? amountRes = recipe?.AmountResult;
                    var crafting = listItem.Quantity * amountRes;

                    if (crafting > requiredItem.Value)
                    {
                        double quant = Math.Ceiling(requiredItem.Value / amountRes ?? 0);
                        listItem.Quantity = (int)quant;
                    }
                }
            }
        }

    }
}