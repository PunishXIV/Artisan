using Artisan.CraftingLists;
using Artisan.IPC;
using Artisan.Universalis;
using Dalamud.Interface.Textures.TextureWraps;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.RawInformation
{
    public class Ingredient
    {
        // When each cached count is next due a re-read, in Environment.TickCount64 milliseconds. A tick count
        // rather than DateTime.Now, which converts to local time on every call and is read thousands of times a refresh
        private long RetainerCheck;
        private long RetainerHQCheck;
        private long RemainingCheck;

        public int AmountUsedForSubcrafts;
        public bool CanBeCrafted = false;
        public uint Category;
        public Recipe CraftedRecipe;
        public Item Data;
        public TerritoryType GatherZone;
        /// <summary>The item's icon once it has loaded; null until then. Loading isn't waited for, so building a big table doesn't stop for each one.</summary>
        public IDalamudTextureWrap? Icon => iconTask is { IsCompletedSuccessfully: true } ? iconTask.Result : null;
        private readonly System.Threading.Tasks.Task<IDalamudTextureWrap>? iconTask;
        public NewCraftingList OriginList;
        public Dictionary<uint, int> OriginListMaterials;
        public int Required;
        public List<int> Sources = new();
        public bool TimedNode;
        public List<uint> UsedInCrafts = new();
        private int remaining = -1;
        private Dictionary<uint, Recipe?> subRecipes = new();
        public Dictionary<uint, int> UsedInMaterialsList;
        public Dictionary<uint, int> UsedInMaterialsListCount = new();
        public Dictionary<uint, List<Tuple<uint, int, int>>> SubSubMaterials = new();
        public MarketboardData? MarketboardData;
        public bool RecipeOnList;
        public IngredientHelpers IngredientHelper;

        public Ingredient(uint ItemId, int required, NewCraftingList originList, Dictionary<uint, int> materials, IngredientHelpers ingredientHelpers)
        {
            Data = LuminaSheets.ItemSheet[ItemId];
            iconTask = P.Icons.TryLoadIconAsync(Data.Icon);
            Required = required;
            if (LuminaSheets.RecipesByResultItem![ItemId].TryGetFirst(x => true, out CraftedRecipe)) { Sources.Add(1); CanBeCrafted = true; }
            if (LuminaSheets.GatheringItemByItemId!.ContainsKey(ItemId)) Sources.Add(2);
            if (LuminaSheets.FishingSpotItemIds!.Contains(ItemId)) Sources.Add(3);
            if (Vendors.Sells(ItemId)) Sources.Add(4);
            if (LuminaSheets.RetainerVentureItemIds!.Contains(ItemId) || MonsterDrops.HasDrop(ItemId)) Sources.Add(5);
            if (Desynthesis.Gives(ItemId)) Sources.Add(6);
            if (OtherSources.IsGrown(ItemId)) Sources.Add(7);
            if (OtherSources.IsOther(ItemId)) Sources.Add(8);
            if (OtherSources.IsSpecialContent(ItemId)) Sources.Add(9);

            if (Sources.Count == 0) Sources.Add(-1);
            GatherZone = LuminaSheets.Sheet<TerritoryType>()!.GetRow(1);
            TimedNode = false;
            if (LuminaSheets.GatheringItemByItemId.TryGetValue(Data.RowId, out var gatheringItemId))
            {
                if (HiddenItems.Items.TryGetFirst(x => x.ItemId == Data.RowId, out var hiddenItems))
                {
                    if (LuminaSheets.GatheringPointByBase!.TryGetValue(hiddenItems.NodeId, out var gatherpoint))
                    {
                        var transient = LuminaSheets.Sheet<GatheringPointTransient>().GetRow(gatherpoint.RowId);
                        if (transient.GatheringRarePopTimeTable.RowId > 0)
                            TimedNode = true;

                        if (gatherpoint.TerritoryType.IsValid)
                            GatherZone = gatherpoint.TerritoryType.Value!;
                    }
                }
                else
                {
                    foreach (var pointBase in LuminaSheets.GatheringPointBasesByGatheringItem![gatheringItemId])
                    {
                        if (GatherZone.RowId != 1) break;
                        if (LuminaSheets.GatheringPointByBase!.TryGetValue(pointBase.RowId, out var gatherpoint))
                        {
                            var transient = LuminaSheets.Sheet<GatheringPointTransient>().GetRow(gatherpoint.RowId);
                            if (transient.GatheringRarePopTimeTable.RowId > 0)
                                TimedNode = true;

                            if (gatherpoint.TerritoryType.IsValid)
                                GatherZone = gatherpoint.TerritoryType.Value!;
                        }
                    }
                }
            }

            // Fish aren't on gathering nodes; their zone comes from the fishing spots instead
            if (GatherZone.RowId == 1 && LuminaSheets.FishingZoneByItem!.TryGetValue(Data.RowId, out var fishingZone))
                GatherZone = fishingZone;

            Category = Data.ItemSearchCategory.RowId;
            OriginList = originList;
            OriginListMaterials = materials;
            // Looked up in the helper's index of the list, rather than walking the list for every ingredient
            if (ingredientHelpers.RecipesUsing.TryGetValue(ItemId, out var users))
                UsedInCrafts.AddRange(users);
            UsedInMaterialsList = new();
            foreach (var craft in LuminaSheets.RecipesByIngredient![Data.RowId])
            {
                var result = craft.ItemResult.RowId;
                if (materials.TryGetValue(result, out var amount))
                    UsedInMaterialsList.TryAdd(result, amount);
            }
            RecipeOnList = ingredientHelpers.ResultsOnList.Contains(ItemId);
            // Market data is fetched in one batch for the whole table by IngredientHelpers.GenerateList.
            IngredientHelper = ingredientHelpers;
        }

        /// <summary>Gets the sheet rows its names are read from again, after the language has changed.</summary>
        public void RefreshLanguage()
        {
            if (LuminaSheets.ItemSheet!.TryGetValue(Data.RowId, out var item))
                Data = item;
            if (LuminaSheets.Sheet<TerritoryType>().TryGetRow(GatherZone.RowId, out var zone))
                GatherZone = zone;
        }

        public virtual event EventHandler<bool>? OnRemainingChange;

        public int Inventory => CraftingListUI.NumberOfIngredient(Data.RowId);
        public unsafe int InventoryHQ => InventoryManager.Instance()->GetInventoryItemCount(Data.RowId, true, false, false);

        public int Remaining
        {
            get
            {
                if (Environment.TickCount64 > RemainingCheck)
                {
                    var current = Math.Max(0, Required - Inventory - RetainerCount - (CanBeCrafted ? TotalCraftable : 0) - (OriginList.SkipIfEnough && OriginList.SkipLiteral ? 0 : AmountUsedForSubcrafts));
                    if (remaining != current)
                    {
                        remaining = current;
                        OnRemainingChange?.Invoke(this, true);
                    }
                    RemainingCheck = Environment.TickCount64 + 500;
                }
                return remaining;
            }
        }

        public int RetainerCount
        {
            get
            {
                if (Environment.TickCount64 > RetainerCheck)
                {
                    retainerCount = RetainerInfo.GetRetainerItemCount(Data.RowId);
                    RetainerCheck = Environment.TickCount64 + 500;
                }
                return retainerCount;
            }
        }

        public int ReainterCountHQ
        {
            get
            {
                // Its own timer: sharing the plain count's meant whichever was read second got a stale (often 0) value
                if (Environment.TickCount64 > RetainerHQCheck)
                {
                    retainerCountHQ = RetainerInfo.GetRetainerItemCount(Data.RowId, true, true);
                    RetainerHQCheck = Environment.TickCount64 + 500;
                }
                return retainerCountHQ;
            }
        }

        public int TotalCraftable
        {
            get
            {
                if (Environment.TickCount64 > CraftableCheck)
                {
                    totalCraftable = NumberCraftable(Data.RowId);
                    CraftableCheck = Environment.TickCount64 + 500;
                }
                return totalCraftable;
            }
        }

        private long CraftableCheck;
        private int totalCraftable;
        private int retainerCount;
        private int retainerCountHQ;

        /// <param name="ownedCache">
        ///     Held counts (inventory and retainers) already read in this pass, shared across every ingredient
        ///     being recounted: on a big list one item is checked for thousands of ingredients.
        /// </param>
        public int GetSubCraftCount(Dictionary<uint, int>? ownedCache = null)
        {
            int output = 0;
            SubSubMaterials.Clear();
            UsedInMaterialsListCount.Clear();
            // What's already in SubSubMaterials, so checking doesn't search every list in it each time
            var subSubSeen = new HashSet<uint>();

            foreach (var craft in UsedInCrafts)
            {
                var recipe = LuminaSheets.RecipeSheet[craft];
                var result = recipe.ItemResult.RowId;
                if (ownedCache is null || !ownedCache.TryGetValue(result, out var owned))
                {
                    owned = RetainerInfo.GetRetainerItemCount(result) + CraftingListUI.NumberOfIngredient(result);
                    ownedCache?.TryAdd(result, owned);
                }
                var numberUsedInRecipe = recipe.Ingredients().First(x => x.Item.RowId == Data.RowId).Amount;
                var numberOnList = IngredientHelper.EntryByRecipe.TryGetValue(craft, out var onList) ? onList.Quantity : OriginList.Recipes.First(x => x.ID == craft).Quantity; // * recipe.AmountResult; Did I want to multiply that? Answers on a postcard
                if (IngredientHelper.HelperLookup.TryGetValue(recipe.ItemResult.RowId, out var subing))
                {
                    if (subing.UsedInCrafts.Count > 0)
                    {
                        //output += subing.GetSubCraftCount() * numberUsedInRecipe;
                        foreach (var i in subing.UsedInMaterialsListCount)
                        {
                            if (i.Value == 0) continue;

                            if (SubSubMaterials.ContainsKey(recipe.RowId))
                            {
                                if (subSubSeen.Contains(i.Key))
                                    continue;
                                SubSubMaterials[recipe.RowId].Add(new Tuple<uint, int, int>(i.Key, i.Value * numberUsedInRecipe, i.Value));
                            }
                            else
                            {
                                SubSubMaterials[recipe.RowId] = new() { new Tuple<uint, int, int>(i.Key, i.Value * numberUsedInRecipe, i.Value) };
                            }
                            subSubSeen.Add(i.Key);
                        }
                    }
                }
                else
                {
                    continue;
                }

                UsedInMaterialsListCount[recipe.RowId] = Math.Min(numberUsedInRecipe * numberOnList, (int)Math.Floor((double)(owned / recipe.AmountResult) * numberUsedInRecipe));

                output += UsedInMaterialsListCount[recipe.RowId];
            }

            return output;

            //foreach (var material in UsedInMaterialsList)
            //{
            //    var owned = RetainerInfo.GetRetainerItemCount(material.Key) + CraftingListUI.NumberOfIngredient(material.Key);
            //    var recipe = LuminaSheets.RecipeSheet.Values.First(x => x.ItemResult.RowId == material.Key && x.UnkData5.Any(y => y.ItemIngredient == Data.RowId));
            //    var numberUsedInRecipe = recipe.UnkData5.First(x => x.ItemIngredient == Data.RowId).AmountIngredient;
            //    var listMaterialRequired = OriginListMaterials.Any(x => x.Key == material.Key) ? OriginListMaterials.FirstOrDefault(x => x.Key == material.Key).Value : 0;
            //    var stillToMake = Math.Max(listMaterialRequired - owned, 0);
            //    var technicallyAlreadyCrafted = Math.Ceiling((double)owned / recipe.AmountResult);

            //    if (listMaterialRequired % recipe.AmountResult == 0)
            //    {
            //        UsedInMaterialsListCount[recipe.RowId] = Math.Min((int)Math.Floor((double)(owned / recipe.AmountResult)) * numberUsedInRecipe, material.Value * numberUsedInRecipe);
            //    }
            //    else
            //    {
            //        UsedInMaterialsListCount[recipe.RowId] = (int)technicallyAlreadyCrafted * numberUsedInRecipe;
            //    }

            //    output += UsedInMaterialsListCount[recipe.RowId];
            //}
            //return output;
        }

        private int NumberCraftable(uint ItemId)
        {
            List<int> NumberOfUses = new();
            if (LuminaSheets.RecipesByResultItem![ItemId].TryGetFirst(x => true, out var recipe))
            {
                foreach (var ingredient in recipe.Ingredients().Where(x => x.Amount > 0))
                {
                    int invCount = CraftingListUI.NumberOfIngredient(ingredient.Item.RowId);
                    int retainerCount = RetainerInfo.GetRetainerItemCount(ingredient.Item.RowId);

                    int craftableCount = 0;
                    Recipe? subRecipe;
                    if (subRecipes.ContainsKey(ingredient.Item.RowId))
                    {
                        subRecipe = subRecipes[ingredient.Item.RowId];
                    }
                    else
                    {
                        subRecipe = CraftingListHelpers.GetIngredientRecipe(ingredient.Item.RowId);
                        subRecipes.Add(ingredient.Item.RowId, subRecipe);
                    }

                    if (subRecipe is not null)
                    {
                        craftableCount = NumberCraftable(ingredient.Item.RowId);
                    }

                    int total = invCount + retainerCount + craftableCount;

                    int uses = total / ingredient.Amount    ;

                    NumberOfUses.Add(uses);
                }

                return NumberOfUses.Min() * recipe.AmountResult;
            }
            else
                return -1;
        }
    }
}