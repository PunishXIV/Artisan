using Artisan.UI;
using Artisan.QuestSync;
using Artisan.RawInformation;
using Dalamud.Interface.Components;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Artisan.CraftingLists
{
    internal static class SpecialLists
    {
        private static string listName = string.Empty;
        private static Dictionary<uint, bool> JobSelected = LuminaSheets.ClassJobSheet.Values.Where(x => x.RowId >= 8 && x.RowId <= 15).ToDictionary(x => x.RowId, x => false);
        private static Dictionary<ushort, bool> Durabilities = LuminaSheets.RecipeSheet.Values.Where(x => x.Number > 0).Select(x => (ushort)(x.RecipeLevelTable.Value.Durability * ((float)x.DurabilityFactor / 100))).Distinct().Order().ToDictionary(x => x, x => false);

        private static int minLevel = 1;
        private static int maxLevel = 100;

        private static int minCraftsmanship = LuminaSheets.RecipeSheet.Values.Min(x => x.RequiredCraftsmanship);
        private static int minControl = LuminaSheets.RecipeSheet.Values.Min(x => x.RequiredControl);

        private static Dictionary<int, bool> isExpert = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> hasToBeUnlocked = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> questRecipe = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> isSecondary = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> alreadyCrafted = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> isLevelBased = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> isCollectable = new Dictionary<int, bool>() { [1] = false, [2] = false };
        private static Dictionary<int, bool> isHQAble = new Dictionary<int, bool>() { [1] = false, [2] = false };

        private static string Contains = string.Empty;

        private static Dictionary<int, bool> Yields = LuminaSheets.RecipeSheet.Values.DistinctBy(x => x.AmountResult).OrderBy(x => x.AmountResult).ToDictionary(x => (int)x.AmountResult, x => false);
        private static Dictionary<string, bool> Stars = LuminaSheets.RecipeLevelTableSheet.Values.DistinctBy(x => x.Stars).ToDictionary(x => "★".Repeat(x.Stars), x => false);
        private static Dictionary<int, bool> Stats = LuminaSheets.RecipeSheet.Values.SelectMany(x => x.ItemResult.Value.BaseParam).DistinctBy(x => x.Value.RowId).Where(x => x.RowId > 0).OrderBy(x => x.RowId).ToDictionary(x => (int)x.RowId, x => false);

        public static void Draw()
        {
            try
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(ListBuilderStrings.ThisSectionIsForBuildingListsBased);
                ImGui.PopStyleColor();
                ImGui.Spacing();

                // Name and the two build buttons: what you always need, kept together at the top
                using (Widgets.Card("listBuilderName"))
                {
                    Heading(CommonStrings.ListName);
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    ImGui.InputText("###NameInput", ref listName, 300);

                    ImGui.Spacing();
                    var gap = ImGui.GetStyle().ItemSpacing.X;
                    var buttonWidth = (ImGui.GetContentRegionAvail().X - gap) / 2f;
                    var stack = buttonWidth < MathF.Max(ImGui.CalcTextSize(ListBuilderStrings.BuildList).X, ImGui.CalcTextSize(ListBuilderStrings.BuildListWithSubcrafts).X) + Theme.Px(Theme.Space.Lg);
                    if (stack) buttonWidth = ImGui.GetContentRegionAvail().X;

                    if (ImGui.Button(ListBuilderStrings.BuildList, new Vector2(buttonWidth, 0)))
                        Build(false);
                    if (!stack) ImGui.SameLine(0, gap);
                    if (ImGui.Button(ListBuilderStrings.BuildListWithSubcrafts, new Vector2(buttonWidth, 0)))
                        Build(true);
                }

                using (Widgets.Card("listBuilderJobs"))
                {
                    Heading(ListBuilderStrings.SelectJobS);
                    ChipFlow("job", JobSelected, key => LuminaSheets.ClassJobSheet[key].Abbreviation.ToString().ToUpper());
                }

                using (Widgets.Card("listBuilderRanges"))
                {
                    using var table = ImRaii.Table("###ListBuilderRanges", GridColumns(Theme.Px(230f), 3), ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings);
                    if (table)
                    {
                        var (minCraft, maxCraft, minCtrl, maxCtrl) = StatBounds();

                        ImGui.TableNextColumn();
                        CellHeading(ListBuilderStrings.MinimumLevel);
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.SliderInt("###SpecialListMinLevel", ref minLevel, 1, 100);

                        ImGui.TableNextColumn();
                        CellHeading(ListBuilderStrings.MaxLevel);
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.SliderInt("###SpecialListMaxLevel", ref maxLevel, 1, 100);

                        ImGui.TableNextColumn();
                        CellHeading(ListBuilderStrings.NameContains);
                        ImGuiComponents.HelpMarker(ListBuilderStrings.SupportsRegEx);
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.InputText("###NameContains", ref Contains, 100);

                        ImGui.TableNextColumn();
                        CellHeading(ListBuilderStrings.MinCraftsmanship);
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.SliderInt("###MinCraftsmanship", ref minCraftsmanship, minCraft, maxCraft);

                        ImGui.TableNextColumn();
                        CellHeading(ListBuilderStrings.MinControl);
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.SliderInt("###MinControl", ref minControl, minCtrl, maxCtrl);
                    }
                }

                // The yes/no recipe filters, as many to a row as comfortably fit
                using (Widgets.Card("listBuilderFlags"))
                {
                    using var table = ImRaii.Table("###ListBuilderFlags", GridColumns(Theme.Px(300f), 3), ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings);
                    if (table)
                    {
                        YesNo("crafted", ListBuilderStrings.AlreadyCraftedRecipe, alreadyCrafted);
                        YesNo("collectable", ListBuilderStrings.CollectableRecipe, isCollectable);
                        YesNo("levelBased", ListBuilderStrings.LevelBasedRecipes, isLevelBased);
                        YesNo("hq", ListBuilderStrings.HQableRecipe, isHQAble);
                        YesNo("book", ListBuilderStrings.RecipeFromABook, hasToBeUnlocked);
                        YesNo("quest", ListBuilderStrings.QuestOnlyRecipe, questRecipe);
                        YesNo("expert", CommonStrings.ExpertRecipe, isExpert);
                        YesNo("secondary", ListBuilderStrings.SecondaryRecipe, isSecondary);
                    }
                }

                using (Widgets.Card("listBuilderValues"))
                {
                    Heading(ListBuilderStrings.MaxDurability);
                    ChipFlow("dur", Durabilities, key => key.ToString());

                    ImGui.Spacing();
                    Heading(ListBuilderStrings.AmountResult);
                    ChipFlow("yield", Yields, key => key.ToString());

                    ImGui.Spacing();
                    Heading(ListBuilderStrings.Stars);
                    ChipFlow("stars", Stars, key => key.Length == 0 ? "0★" : key);
                }

                using (Widgets.Card("listBuilderStats"))
                {
                    Heading(ListBuilderStrings.BaseStats);
                    var baseParams = LuminaSheets.Sheet<BaseParam>();
                    ChipFlow("stat", Stats, key => baseParams.GetRowOrDefault((uint)key)?.Name.GetText() ?? key.ToString());
                }
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        private static void Build(bool withSubcrafts)
        {
            if (listName.IsNullOrWhitespace())
            {
                Notify.Error(ListBuilderStrings.PleaseGiveYourListAName);
                return;
            }

            Notify.Info(ListBuilderStrings.YourListIsBeingCreatedPleaseWait);
            Task.Run(() => CreateList(withSubcrafts)).ContinueWith(result => NotifySuccess(result));
        }

        /// <summary>A small muted label above a control or group.</summary>
        private static void Heading(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }

        /// <summary>
        ///     A heading at the top of a table cell. Tables carry the text baseline of the tallest item across
        ///     a row, so after the first cell (which ends in a framed control) a plain text line starts lower.
        ///     Aligning every heading to the frame padding puts them all on the same line.
        /// </summary>
        private static void CellHeading(string text)
        {
            ImGui.AlignTextToFramePadding();
            Heading(text);
        }

        /// <summary>How many columns of at least <paramref name="minWidth"/> fit in the space available.</summary>
        private static int GridColumns(float minWidth, int max) =>
            Math.Clamp((int)(ImGui.GetContentRegionAvail().X / minWidth), 1, max);

        private static (int MinCraft, int MaxCraft, int MinControl, int MaxControl)? statBounds;

        /// <summary>The lowest and highest stat requirements of any recipe; worked out once, as it walks every recipe.</summary>
        private static (int MinCraft, int MaxCraft, int MinControl, int MaxControl) StatBounds() =>
            statBounds ??= (
                LuminaSheets.RecipeSheet.Values.Min(x => x.RequiredCraftsmanship),
                LuminaSheets.RecipeSheet.Values.Max(x => x.RequiredCraftsmanship),
                LuminaSheets.RecipeSheet.Values.Min(x => x.RequiredControl),
                LuminaSheets.RecipeSheet.Values.Max(x => x.RequiredControl));

        /// <summary>One selectable chip per entry, flowing onto as many lines as the width needs.</summary>
        private static void ChipFlow<T>(string id, Dictionary<T, bool> values, Func<T, string> label) where T : notnull
        {
            var gap = Theme.Px(Theme.Space.Xs);
            var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var first = true;
            T? clicked = default;
            var any = false;

            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
            foreach (var (key, selected) in values)
            {
                var text = label(key);
                var width = ImGui.CalcTextSize(text).X + Theme.Px(Theme.Space.Md) * 2f;
                if (!first)
                {
                    ImGui.SameLine(0, gap);
                    if (ImGui.GetCursorPosX() + width > right)
                        ImGui.NewLine();
                }
                first = false;

                if (Widgets.Chip($"###{id}{key}", text, selected))
                {
                    clicked = key;
                    any = true;
                }
            }
            ImGui.PopStyleVar();

            // Applied after the loop: the dictionary can't change while it is being walked
            if (any)
                values[clicked!] = !values[clicked!];
        }

        /// <summary>
        ///     A table cell with a filter's name and its Yes / No chips. The chips sit to the right of the
        ///     name when there is room and drop beneath it when there isn't.
        /// </summary>
        private static void YesNo(string id, string label, Dictionary<int, bool> value)
        {
            ImGui.TableNextColumn();

            var gap = Theme.Px(Theme.Space.Xs);
            var pad = Theme.Px(Theme.Space.Md) * 2f;
            var chipsWidth = ImGui.CalcTextSize(ListBuilderStrings.Yes).X + ImGui.CalcTextSize(ListBuilderStrings.No).X + pad * 2f + gap;
            var left = ImGui.GetCursorPosX();
            var avail = ImGui.GetContentRegionAvail().X;

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);

            if (ImGui.CalcTextSize(label).X + Theme.Px(Theme.Space.Md) + chipsWidth <= avail)
            {
                // Not SameLine(x): inside a table that adds the column's offset a second time, which
                // pushed the chips of every column after the first out of view.
                ImGui.SameLine();
                ImGui.SetCursorPosX(left + avail - chipsWidth);
            }

            if (Widgets.Chip($"###{id}Yes", ListBuilderStrings.Yes, value[1]))
                value[1] = !value[1];
            ImGui.SameLine(0, gap);
            if (Widgets.Chip($"###{id}No", ListBuilderStrings.No, value[2]))
                value[2] = !value[2];
        }

        private static bool NotifySuccess(Task<bool> result)
        {
            if (result.Result)
            {
                Notify.Success(string.Format(ListBuilderStrings.XHasBeenCreated, listName));
                return true;
            }
            return false;
        }

        private static bool CreateList(bool withSubcrafts)
        {
            var craftingList = new NewCraftingList();
            craftingList.Name = listName;
            var recipes = new List<Recipe>();

            foreach (var job in JobSelected)
            {
                if (job.Value)
                {
                    recipes.AddRange(LuminaSheets.RecipeSheet.Values.Where(x => x.Number > 0 && x.CraftType.RowId == job.Key - 8));

                    if (Stats.Any(x => x.Value))
                    {
                        recipes.RemoveAll(x => x.ItemResult.Value.BaseParam.All(y => y.RowId == 0));
                        foreach (var v in Stats.Where(x => x.Key > 0).OrderByDescending(x => x.Key == 70 || x.Key == 71 || x.Key == 72 || x.Key == 73).ThenBy(x => x.Key))
                        {
                            if (!v.Value)
                            {
                                recipes.RemoveAll(x => x.ItemResult.Value.BaseParam[0].RowId == v.Key);
                            }
                            else
                            {
                                recipes.AddRange(LuminaSheets.RecipeSheet.Values.Where(x => x.ItemResult.Value.BaseParam.Any(y => y.RowId == v.Key) && x.CraftType.RowId == job.Key - 8));
                            }
                        }
                    }
                }
            }

            foreach (var quest in QuestList.Quests)
            {
                recipes.RemoveAll(x => x.RowId == quest.Value.CRP);
                recipes.RemoveAll(x => x.RowId == quest.Value.BSM);
                recipes.RemoveAll(x => x.RowId == quest.Value.ARM);
                recipes.RemoveAll(x => x.RowId == quest.Value.GSM);
                recipes.RemoveAll(x => x.RowId == quest.Value.LTW);
                recipes.RemoveAll(x => x.RowId == quest.Value.WVR);
                recipes.RemoveAll(x => x.RowId == quest.Value.ALC);
                recipes.RemoveAll(x => x.RowId == quest.Value.CUL);
            }


            recipes.RemoveAll(x => x.RecipeLevelTable.Value.ClassJobLevel < minLevel);
            recipes.RemoveAll(x => x.RecipeLevelTable.Value.ClassJobLevel > maxLevel);
            recipes.RemoveAll(x => x.RequiredCraftsmanship < minCraftsmanship);
            recipes.RemoveAll(x => x.RequiredControl < minControl);


            if (Durabilities.Any(x => x.Value))
            {
                foreach (var dur in Durabilities)
                {
                    if (!dur.Value)
                    {
                        recipes.RemoveAll(x => (ushort)(x.RecipeLevelTable.Value.Durability * ((float)x.DurabilityFactor / 100)) == dur.Key);
                    }
                }
            }

            if (hasToBeUnlocked.Any(x => x.Value))
            {
                foreach (var v in hasToBeUnlocked)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.SecretRecipeBook.RowId > 0);
                        }
                        else
                        {
                            recipes.RemoveAll(x => x.SecretRecipeBook.RowId == 0);
                        }
                    }
                }
            }

            if (alreadyCrafted.Any(x => x.Value))
            {
                foreach (var v in alreadyCrafted)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.RowId >= 30000 || P.ri.HasRecipeCrafted(x.RowId));
                        }
                        else
                        {
                            recipes.RemoveAll(x => x.RowId >= 30000 || !P.ri.HasRecipeCrafted(x.RowId));
                        }
                    }
                }
            }

            if (isLevelBased.Any(x => x.Value))
            {
                foreach (var v in isLevelBased)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.RecipeNotebookList.RowId < 1000);
                        }
                        else
                        {
                            recipes.RemoveAll(x => x.RecipeNotebookList.RowId >= 1000);
                        }
                    }
                }
            }

            if (isExpert.Any(x => x.Value))
            {
                foreach (var v in isExpert)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.IsExpert);
                        }
                        else
                        {
                            recipes.RemoveAll(x => !x.IsExpert);
                        }
                    }
                }
            }

            if (questRecipe.Any(x => x.Value))
            {
                foreach (var v in questRecipe)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.Quest.RowId > 0);
                        }
                        else
                        {
                            recipes.RemoveAll(x => x.Quest.RowId == 0);
                        }
                    }
                }
            }

            if (isSecondary.Any(x => x.Value))
            {
                foreach (var v in isSecondary)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.IsSecondary);
                        }
                        else
                        {
                            recipes.RemoveAll(x => !x.IsSecondary);
                        }
                    }
                }
            }

            if (isCollectable.Any(x => x.Value))
            {
                foreach (var v in isCollectable)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.ItemResult.Value.AlwaysCollectable);
                        }
                        if (v.Key == 2)
                        {
                            recipes.RemoveAll(x => !x.ItemResult.Value.AlwaysCollectable);
                        }
                    }
                }
            }

            if (isHQAble.Any(x => x.Value))
            {
                foreach (var v in isHQAble)
                {
                    if (!v.Value)
                    {
                        if (v.Key == 1)
                        {
                            recipes.RemoveAll(x => x.CanHq);
                        }
                        if (v.Key == 2)
                        {
                            recipes.RemoveAll(x => !x.CanHq);
                        }
                    }
                }
            }

            if (Yields.Any(x => x.Value))
            {
                foreach (var v in Yields)
                {
                    if (!v.Value)
                    {
                        recipes.RemoveAll(x => x.AmountResult == v.Key);
                    }
                }
            }

            if (Stars.Any(x => x.Value))
            {
                foreach (var v in Stars)
                {
                    if (!v.Value)
                    {
                        recipes.RemoveAll(x => x.RecipeLevelTable.Value.Stars == v.Key.Length);
                    }
                }
            }

            if (!string.IsNullOrEmpty(Contains))
            {
                Regex regex = new Regex(Contains);
                recipes.RemoveAll(x => !regex.IsMatch(x.ItemResult.Value.Name.ToDalamudString().ToString()));
            }

            if (recipes.Count == 0)
            {
                Notify.Error(ListBuilderStrings.YourListHasNoItems);
                return false;
            }

            if (!withSubcrafts)
            {
                foreach (var recipe in recipes.Distinct())
                {
                    craftingList.Recipes.Add(new ListItem() { ID = recipe.RowId, Quantity = 1, ListItemOptions = new() });
                }
                CraftingListHelpers.TidyUpList(craftingList);
                craftingList.SetID();
                craftingList.Save(true);
            }
            else
            {
                foreach (var recipe in recipes.Distinct())
                {
                    Svc.Log.Debug($"{recipe.RowId.NameOfRecipe()}");
                    CraftingListUI.AddAllSubcrafts(recipe, craftingList, 1);
                    if (craftingList.Recipes.TryGetFirst(x => x.ID == recipe.RowId, out var existingRecipe))
                    {
                        existingRecipe.Quantity++;
                    }
                    else
                    {
                        craftingList.Recipes.Add(new ListItem() { ID = recipe.RowId, Quantity = 1, ListItemOptions = new() });
                    }
                }
                CraftingListHelpers.TidyUpList(craftingList);
                craftingList.SetID();
                craftingList.Save(true);
            }

            return true;
        }
    }
}
