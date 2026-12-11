using Artisan.RawInformation;
using Artisan.UI;
using Dalamud.Interface.Components;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Artisan.CraftingLists
{
    internal static class Teamcraft
    {
        internal static string importListName = "";
        internal static string importListPreCraft = "";
        internal static string importListItems = "";
        internal static bool openImportWindow = false;
        private static bool precraftQS = false;
        private static bool finalitemQS = false;

        internal static void ExportSelectedListToTC()
        {
            string baseUrl = "https://ffxivteamcraft.com/import/";
            string exportItems = "";

            var sublist = CraftingListUI.selectedList.Recipes.Distinct().Reverse().ToList();
            for (int i = 0; i < sublist.Count; i++)
            {
                if (i >= sublist.Count) break;

                var recipe = LuminaSheets.RecipeSheet[sublist[i].ID];
                Svc.Log.Debug($"{recipe.ItemResult.Localized().Name.ToDalamudString().ToString()} {sublist.Count}");
                ExtractRecipes(sublist, recipe);
            }

            foreach (var item in sublist)
            {
                var recipe = LuminaSheets.RecipeSheet[item.ID];
                // Teamcraft counts items, the list counts crafts
                int number = item.Quantity * Math.Max(1, (int)recipe.AmountResult);
                var ItemId = recipe.ItemResult.Value.RowId;

                exportItems += $"{ItemId},null,{number};";
            }

            exportItems = exportItems.TrimEnd(';');

            var plainTextBytes = Encoding.UTF8.GetBytes(exportItems);
            string base64 = Convert.ToBase64String(plainTextBytes);

            Svc.Log.Debug($"{baseUrl}{base64}");
            ImGui.SetClipboardText($"{baseUrl}{base64}");
            Notify.Success(ListsStrings.LinkCopiedToClipboard);
        }

        private static void ExtractRecipes(List<ListItem> sublist, Recipe recipe)
        {
            foreach (var ing in recipe.Ingredients().Where(x => x.Amount > 0))
            {
                var subRec = CraftingListHelpers.GetIngredientRecipe(ing.Item.RowId);
                if (subRec != null)
                {
                    if (sublist.Any(x => x.ID == subRec.Value.RowId))
                    {
                        foreach (var subIng in subRec.Value.Ingredients().Where(x => x.Amount > 0))
                        {
                            var subSubRec = CraftingListHelpers.GetIngredientRecipe(subIng.Item.RowId);
                            if (subSubRec != null)
                            {
                                if (sublist.Any(x => x.ID == subSubRec.Value.RowId))
                                {
                                    sublist.RemoveAll(x => x.ID == subSubRec.Value.RowId);
                                }
                            }
                        }

                        sublist.RemoveAll(x => x.ID == subRec.Value.RowId);
                    }
                }
            }
        }

        internal static void DrawImportWindow()
        {
            if (!openImportWindow) return;


            ImGui.SetNextWindowSize(new Vector2(1, 1), ImGuiCond.Appearing);
            if (ImGui.Begin("Teamcraft Import###TCImport", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.Text(CommonStrings.ListName);
                ImGui.SameLine();
                ImGuiComponents.HelpMarker(ListsStrings.GuideToImportingListsStep1Open);
                ImGui.InputText("###ImportListName", ref importListName, 50);
                ImGui.Text(ListsStrings.PreCraftItems);
                ImGui.InputTextMultiline("###PrecraftItems", ref importListPreCraft, 5000000, new Vector2(ImGui.GetContentRegionAvail().X, 100));

                if (!P.Config.DefaultListQuickSynth)
                    Widgets.ToggleSwitchLabeled(ListsStrings.ImportAsQuickSynth + "###ImportQSPre", ref precraftQS);
                else
                    ImGui.TextWrapped(string.Format(ListsStrings.TheseItemsWillTryToBeAdded));
                ImGui.Text(ListsStrings.FinalItems);
                ImGui.InputTextMultiline("###FinalItems", ref importListItems, 5000000, new Vector2(ImGui.GetContentRegionAvail().X, 100));
                if (!P.Config.DefaultListQuickSynth)
                    Widgets.ToggleSwitchLabeled(ListsStrings.ImportAsQuickSynth + "###ImportQSFinal", ref finalitemQS);
                else
                    ImGui.TextWrapped(string.Format(ListsStrings.TheseItemsWillTryToBeAdded));

                try
                {
                    if (ImGui.Button(ListsStrings.Import))
                    {
                        NewCraftingList? importedList = ParseImport(precraftQS, finalitemQS);
                        if (importedList is not null)
                        {
                            if (GenericHelpers.IsNullOrEmpty(importedList.Name))
                                importedList.Name = importedList.Recipes.FirstOrDefault().ID.NameOfRecipe();
                            importedList.SetID();
                            importedList.Save();
                            openImportWindow = false;
                            importListName = "";
                            importListPreCraft = "";
                            importListItems = "";

                        }
                        else
                        {
                            Notify.Error(ListsStrings.TheImportedListHasNoItemsPlease);
                        }

                    }
                }
                catch (Exception ex)
                {
                    ex.Log();
                }
                ImGui.SameLine();
                if (ImGui.Button(ListsStrings.Cancel))
                {
                    openImportWindow = false;
                    importListName = "";
                    importListPreCraft = "";
                    importListItems = "";
                }
                ImGui.End();
            }
        }

        private static NewCraftingList? ParseImport(bool precraftQS, bool finalitemQS)
        {
            if (string.IsNullOrEmpty(importListName) && string.IsNullOrEmpty(importListItems) && string.IsNullOrEmpty(importListPreCraft)) return null;
            NewCraftingList output = new NewCraftingList();
            output.Name = importListName;
            AddImportedRecipes(importListPreCraft, output, precraftQS, true);
            AddImportedRecipes(importListItems, output, finalitemQS, false);

            if (output.Recipes.Count == 0) return null;

            return output;
        }

        private static void AddImportedRecipes(string items, NewCraftingList output, bool quickSynth, bool logItems)
        {
            using var reader = new System.IO.StringReader(items);
            string line;
            while ((line = reader.ReadLine()!) != null)
            {
                var parts = line.Split(" ", StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || parts[0][^1] != 'x')
                    continue;

                if (!int.TryParse(parts[0][..^1], System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out var numberOfItem))
                    continue; // not an item line
                var item = string.Join(" ", parts.Skip(1));
                if (logItems || DebugTab.Debug)
                    Svc.Log.Debug($"{numberOfItem} x {item}");

                var recipe = GenericHelpers.FindRow<Recipe>(x => x.ItemResult.ValueNullable?.RowId > 0 && x.ItemResult.ValueNullable?.Name.ToDalamudString().ToString() == item);
                if (recipe is not { RowId: > 0 }) continue;

                int quantity = (int)Math.Ceiling(numberOfItem / (double)recipe.Value.AmountResult);
                if (!output.Recipes.TryGetFirst(x => x.ID == recipe.Value.RowId, out var listItem))
                {
                    listItem = new ListItem() { ID = recipe.Value.RowId, Quantity = 0, ListItemOptions = new() };
                    output.Recipes.Add(listItem);
                }
                listItem.Quantity += quantity;

                if (quickSynth && recipe.Value.CanQuickSynth)
                    listItem.ListItemOptions.NQOnly = true;
            }
        }
    }
}
