namespace Artisan.UI;

using Autocraft;
using CraftingLists;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using ECommons.Reflection;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using global::Artisan.CraftingLogic;
using global::Artisan.CraftingLogic.Solvers;
using global::Artisan.GameInterop;
using global::Artisan.RawInformation.Character;
using global::Artisan.UI.Tables;
using IPC;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using PunishLib.ImGuiMethods;
using RawInformation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal class ListEditor : Window, IDisposable
{
    public bool Minimized = false;

    private Task? RegenerateTask = null;
    private CancellationTokenSource source = new CancellationTokenSource();
    private CancellationToken token;

    public bool Processing = false;

    internal List<uint> jobs = new();

    internal Recipe? SelectedRecipe;

    internal Dictionary<uint, int> SelectedRecipeRawIngredients = new();

    internal Dictionary<uint, int> subtableList = new();

    private int timesToAdd = 1;

    public readonly RecipeSelector RecipeSelector;

    public readonly NewCraftingList SelectedList;

    private string newName = string.Empty;

    private bool RenameMode;

    internal string Search = string.Empty;

    public IngredientsView? Table;


    private bool HQSubcraftsOnly = false;

    private bool NeedsToRefreshTable = false;

    NewCraftingList? copyList;

    IngredientHelpers IngredientHelper = new();

    private bool hqSim = false;

    public bool loading;

    public ListEditor(NewCraftingList list)
        : base($"List Editor###{list.ID}")
    {
        SelectedList = list;
        RecipeSelector = new RecipeSelector(SelectedList);
        RecipeSelector.ItemAdded += RefreshTable;
        RecipeSelector.ItemDeleted += RefreshTable;
        RecipeSelector.ItemSkipTriggered += RefreshTable;
        IsOpen = true;
        P.ws.AddWindow(this);
        Size = new Vector2(1000, 600);
        SizeCondition = ImGuiCond.Appearing;
        ShowCloseButton = true;
        RespectCloseHotkey = false;
        NeedsToRefreshTable = true;

        if (P.Config.DefaultHQCrafts) HQSubcraftsOnly = true;
    }

    public void GenerateTable(CancellationTokenSource source)
    {
        Table?.Dispose();
        var list = IngredientHelper.GenerateList(SelectedList, source.Token);
        if (list is null || source.IsCancellationRequested)
        {
            Svc.Log.Debug($"Table list empty, aborting.");
            return;
        }
        Table = new IngredientsView(list, SelectedList);
    }

    /// <summary>The list's recipes were changed from outside the editor: pick up the new order and ingredients.</summary>
    public void ListChanged()
    {
        RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();
        RefreshTable(null, true);
    }

    public void RefreshTable(object? sender, bool e)
    {
        token = source.Token;
        Table = null;
        P.UniversalsisClient.PlayerWorld = Svc.ClientState.IsLoggedIn ? Svc.Objects.LocalPlayer?.CurrentWorld.RowId : 0;
        if (RegenerateTask == null || RegenerateTask.IsCompleted)
        {
            Svc.Log.Debug($"Starting regeneration");
            RegenerateTask = Task.Run(() => GenerateTable(source), token);
        }
        else
        {
            Svc.Log.Debug($"Stopping and restarting regeneration");
            if (source != null)
                source.Cancel();

            source = new();
            token = source.Token;
            RegenerateTask = Task.Run(() => GenerateTable(source), token);
        }
    }

    public override void PreDraw() => Theme.PushForWindow();

    public override void PostDraw() => Theme.PopForWindow();

    private static bool GatherBuddy =>
        DalamudReflector.TryGetDalamudPlugin("GatherBuddy", out var gb, false, true);

    private static bool ItemVendor =>
        DalamudReflector.TryGetDalamudPlugin("Item Vendor Location", out var ivl, false, true);

    private static bool MonsterLookup =>
        DalamudReflector.TryGetDalamudPlugin("Monster Loot Hunter", out var mlh, false, true);

    private static unsafe void SearchItem(uint item) => ItemFinderModule.Instance()->SearchForItem(item);

    public class ListOrderCheck
    {
        public uint RecID;
        public int RecipeDepth = 0;
        public int RecipeDiff => Calculations.RecipeDifficulty(LuminaSheets.RecipeSheet[RecID]);
        public uint CraftType => LuminaSheets.RecipeSheet[RecID].CraftType.RowId;

        public int ListQuantity = 0;
        public ListItemOptions? ops;

        public string Name => RecID.NameOfRecipe();
    }

    public async override void Draw()
    {
        try
        {
            // Read once: starting the list flips this mid-frame, and the Begin/EndDisabled calls below must pair up
            var busy = Endurance.Enable || CraftingListUI.Processing;
            var btn = ImGuiHelpers.GetButtonSize(ListsStrings.BeginCraftingList);

            // Nothing to craft means nothing to start
            var cannotStart = busy || !ListPlan.HasCrafts(SelectedList);
            if (cannotStart)
                ImGui.BeginDisabled();

            if (ImGui.Button(ListsStrings.BeginCraftingList))
            {
                if (ListPreflightWindow.Start(this.SelectedList))
                    this.IsOpen = false;
            }

            if (cannotStart)
                ImGui.EndDisabled();

            if (!busy && cannotStart && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(ListsStrings.ListHasNothingToCraft);

            ImGui.SameLine();
            var export = ImGuiHelpers.GetButtonSize(ListsStrings.ExportList);

            if (ImGui.Button(ListsStrings.ExportList))
            {
                ImGui.SetClipboardText(JsonConvert.SerializeObject(this.SelectedList));
                Notify.Success(ListsStrings.ListExportedToClipboard);
            }

            var restock = ImGuiHelpers.GetButtonSize(ListsStrings.RestockFromRetainers);
            if (RetainerInfo.ATools)
            {
                ImGui.SameLine();

                if (busy)
                    ImGui.BeginDisabled();

                if (ImGui.Button(ListsStrings.RestockFromRetainers))
                {
                    BellPromptWindow.Restock(() => Task.Run(() => RetainerInfo.RestockFromRetainers(SelectedList)));
                }

                ImGui.SameLine();
                if (Widgets.ToggleSwitchLabeled(ListsStrings.OnlyRestockNonCraftedItems, ref SelectedList.OnlyRestockNonCrafted))
                    P.Config.Save();
                ImGuiComponents.HelpMarker(ListsStrings.EffectRestockNonCrafted);

                if (busy)
                    ImGui.EndDisabled();
            }
            else
            {
                ImGui.SameLine();

                if (!RetainerInfo.AToolsInstalled)
                    ImGuiEx.Text(ImGuiColors.DalamudYellow, ListsStrings.PleaseInstallAllaganToolsForRetainerFeatures);

                if (RetainerInfo.AToolsInstalled && !RetainerInfo.AToolsEnabled)
                    ImGuiEx.Text(ImGuiColors.DalamudYellow, ListsStrings.PleaseEnableAllaganToolsForRetainerFeatures);

                if (RetainerInfo.AToolsEnabled)
                    ImGuiEx.Text(ImGuiColors.DalamudYellow, ListsStrings.YouHaveTurnedOffAllaganToolsIntegration);
            }

            if (ImGui.BeginTabBar("CraftingListEditor", ImGuiTabBarFlags.None))
            {
                if (ImGui.BeginTabItem(ListsStrings.Recipes))
                {
                    DrawRecipes();
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem(ListsStrings.Ingredients))
                {
                    if (NeedsToRefreshTable)
                    {
                        RefreshTable(null, true);
                        NeedsToRefreshTable = false;
                    }

                    DrawIngredients();
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem(CommonStrings.ListSettings))
                {
                    DrawListSettings();
                    ImGui.EndTabItem();
                }

                if (!SelectedList.IsPremade)
                {
                    if (ImGui.BeginTabItem(ListsStrings.CopyFromOtherList))
                    {
                        DrawCopyFromList();
                        ImGui.EndTabItem();
                    }
                }

                ImGui.EndTabBar();
            }
        }
        catch { }
    }


    private void DrawCopyFromList()
    {
        ImGuiEx.TextWrapped(ListsStrings.SelectList);
        if (ImGui.BeginTabBar($"##CopyListSelector"))
        {
            if (ImGui.BeginTabItem(ListsStrings.UserLists + "##SelectorUserLists"))
            {
                ImGuiEx.SetNextItemFullWidth();
                if (ImGui.BeginCombo("###ListCopyComboUser", copyList is null ? "" : copyList.Name))
                {
                    if (ImGui.Selectable($""))
                    {
                        copyList = null;
                    }
                    foreach (var list in P.Config.NewCraftingLists.Where(x => x.ID != SelectedList.ID))
                    {
                        if (ImGui.Selectable($"{list.Name}###CopyListUser{list.ID}"))
                        {
                            copyList = list.JSONClone();
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(ListsStrings.PremadeLists + "##SelectorPremadeLists"))
            {
                ImGuiEx.SetNextItemFullWidth();
                if (ImGui.BeginCombo("###ListCopyComboPremade", copyList is null ? "" : copyList.Name))
                {
                    if (ImGui.Selectable($""))
                    {
                        copyList = null;
                    }
                    foreach (var list in P.PremadeLists.PremadeCraftingLists.Where(x => x.ID != SelectedList.ID))
                    {
                        if (ImGui.Selectable($"{list.Name}###CopyListPremade{list.ID}"))
                        {
                            copyList = list.JSONClone();
                        }
                    }

                    ImGui.EndCombo();
                }
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
        

        if (copyList != null)
        {
            ImGui.Text(ListsStrings.ThisWillCopy);
            ImGui.Indent();
            if (ImGui.BeginListBox("###ItemList", new(ImGui.GetContentRegionAvail().X, ImGui.GetContentRegionAvail().Y - 30f)))
            {
                foreach (var rec in copyList.Recipes.Distinct())
                {
                    ImGui.Text($"- {LuminaSheets.RecipeSheet[rec.ID].ItemResult.Value.Name.ToDalamudString()} x{rec.Quantity}");
                }

                ImGui.EndListBox();
            }
            ImGui.Unindent();
            if (ImGui.Button(ListsStrings.CopyItems))
            {
                foreach (var recipe in copyList.Recipes)
                {
                    if (SelectedList.Recipes.TryGetFirst(x => x.ID == recipe.ID, out var existingRecipe))
                        existingRecipe.Quantity += recipe.Quantity;
                    else
                        SelectedList.Recipes.Add(new ListItem() { Quantity = recipe.Quantity, ID = recipe.ID });
                }
                Notify.Success(string.Format(ListsStrings.AllItemsCopiedFromXToX, copyList.Name, SelectedList.Name));
                RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();
                RefreshTable(null, true);
                P.Config.Save();
            }
        }
    }

    public void DrawRecipeSubTable()
    {
        int colCount = RetainerInfo.ATools ? 4 : 3;
        if (ImGui.BeginTable("###SubTableRecipeData", colCount, ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn(ListsStrings.Ingredient, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(ListsStrings.Required, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(CommonStrings.Inventory, ImGuiTableColumnFlags.WidthFixed);
            if (RetainerInfo.ATools)
                ImGui.TableSetupColumn(CommonStrings.Retainers, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();

            if (subtableList.Count == 0)
                subtableList = SelectedRecipeRawIngredients;

            try
            {
                foreach (var item in subtableList)
                {
                    if (LuminaSheets.ItemSheet.ContainsKey(item.Key))
                    {
                        if (CraftingListHelpers.SelectedRecipesCraftable[item.Key]) continue;
                        ImGui.PushID($"###SubTableItem{item}");
                        var sheetItem = LuminaSheets.ItemSheet[item.Key];
                        var name = sheetItem.Name.ToString();
                        var count = item.Value;

                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.Text($"{name}");
                        ImGui.TableNextColumn();
                        ImGui.Text($"{count}");
                        ImGui.TableNextColumn();
                        var invcount = CraftingListUI.NumberOfIngredient(item.Key);
                        if (invcount >= count)
                        {
                            var color = ImGuiColors.HealerGreen;
                            color.W -= 0.3f;
                            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                        }

                        ImGui.Text($"{invcount}");

                        if (RetainerInfo.ATools && RetainerInfo.CacheBuilt)
                        {
                            ImGui.TableNextColumn();
                            int retainerCount = 0;
                            retainerCount = RetainerInfo.GetRetainerItemCount(sheetItem.RowId);

                            ImGuiEx.Text($"{retainerCount}");

                            if (invcount + retainerCount >= count)
                            {
                                var color = ImGuiColors.HealerGreen;
                                color.W -= 0.3f;
                                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                            }

                        }

                        ImGui.PopID();

                    }
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "SubTableRender");
            }

            ImGui.EndTable();
        }
    }
    public void DrawRecipeData()
    {
        var showOnlyCraftable = P.Config.ShowOnlyCraftable;

        if (Widgets.ToggleSwitchLabeled("###ShowCraftableCheckbox", ref showOnlyCraftable))
        {
            P.Config.ShowOnlyCraftable = showOnlyCraftable;
            P.Config.Save();

            if (showOnlyCraftable)
            {
                RetainerInfo.TM.Abort();
                RetainerInfo.TM.Enqueue(async () => await RetainerInfo.LoadCache());
            }
        }

        ImGui.SameLine();
        ImGui.TextWrapped(ListsStrings.ShowOnlyRecipesYouHaveMaterialsFor);

        if (P.Config.ShowOnlyCraftable && RetainerInfo.ATools)
        {
            var showOnlyCraftableRetainers = P.Config.ShowOnlyCraftableRetainers;
            if (Widgets.ToggleSwitchLabeled("###ShowCraftableRetainersCheckbox", ref showOnlyCraftableRetainers))
            {
                P.Config.ShowOnlyCraftableRetainers = showOnlyCraftableRetainers;
                P.Config.Save();

                CraftingListUI.CraftableItems.Clear();
                RetainerInfo.TM.Abort();
                RetainerInfo.TM.Enqueue(async () => await RetainerInfo.LoadCache());
            }

            ImGui.SameLine();
            ImGui.TextWrapped(ListsStrings.IncludeRetainers);
        }

        var preview = SelectedRecipe is null
                          ? string.Empty
                          : $"{SelectedRecipe!.Value.ItemResult.Value.Name.ToDalamudString().ToString()} ({LuminaSheets.ClassJobSheet[SelectedRecipe!.Value.CraftType.RowId + 8].Abbreviation.ToString()})";

        if (ImGui.BeginCombo(CommonStrings.SelectRecipe, preview))
        {
            DrawRecipeList();

            ImGui.EndCombo();
        }

        if (SelectedRecipe! != null)
        {
            if (ImGui.CollapsingHeader(ListsStrings.RecipeInformation)) DrawRecipeOptions();
            if (SelectedRecipeRawIngredients.Count == 0)
                CraftingListHelpers.AddRecipeIngredientsToList(SelectedRecipe!, ref SelectedRecipeRawIngredients);

            if (ImGui.CollapsingHeader(ListsStrings.RawIngredients))
            {
                ImGui.Text(ListsStrings.RawIngredientsRequired);
                DrawRecipeSubTable();
            }

            ImGui.Spacing();
            ImGui.PushItemWidth(ImGui.GetContentRegionAvail().Length() / 2f);
            ImGui.TextWrapped(ListsStrings.NumberOfTimesToAdd);
            ImGui.SameLine();
            ImGui.InputInt("###TimesToAdd", ref timesToAdd, 1, 5);
            ImGui.PushItemWidth(-1f);

            if (timesToAdd < 1)
                ImGui.BeginDisabled();

            if (ImGui.Button(ListsStrings.AddToList, new Vector2(ImGui.GetContentRegionAvail().X / 2, 30)))
            {
                AddToList(SelectedRecipe!.Value, false, true);
            }

            ImGui.SameLine();
            if (ImGui.Button(ListsStrings.AddToListWithAllSubCrafts, new Vector2(ImGui.GetContentRegionAvail().X, 30)))
            {
                AddToList(SelectedRecipe!.Value, true, true);
            }

            if (timesToAdd < 1)
                ImGui.EndDisabled();


        }
        if (Widgets.ToggleSwitchLabeled(ListsStrings.AdjustAllSubCraftsAfterChangingQuantities, ref SelectedList.TidyAfter))
            P.Config.Save();

        ImGuiComponents.HelpMarker(ListsStrings.ThisHasBeenReworkedHavingThisEnabled);
        ImGui.Separator();

        if (ImGui.Button(ListsStrings.Sort))
        {
            SelectedList.SortList();
            RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();
        }
        if (ImGui.IsItemHovered())
        {
            ImGuiEx.Tooltip(string.Format(ListsStrings.ThisWillSortYourListByRecipe, LuminaSheets.RecipeSheet[35508].ItemResult.Value.Name.ToDalamudString(), LuminaSheets.ItemSheet[36186].Name, LuminaSheets.ItemSheet[36189].Name, LuminaSheets.RecipeSheet[5299].ItemResult.Value.Name.ToDalamudString()));
        }

        ImGui.SameLine();
        if (ImGui.Button(ListsStrings.Toggle))
        {
            ToggleList();
        }
        if (ImGui.IsItemHovered())
        {
            ImGuiEx.Tooltip(ListsStrings.ThisWillToggleAllItemsInThis);
        }

        Task.Run(() =>
        {
            listTime = CraftingListUI.GetListTimer(SelectedList);
        });
        string duration = listTime == TimeSpan.Zero ? "Unknown" : string.Format("{0:D2}d {1:D2}h {2:D2}m {3:D2}s", listTime.Days, listTime.Hours, listTime.Minutes, listTime.Seconds);
        ImGui.SameLine();
        ImGui.Text(string.Format(ListsStrings.ApproximateListTimeX, duration));

        if (loading)
        {
            ImGui.SameLine();
            ImGuiEx.LineCentered(() => ImGuiEx.TextUnderlined(GradientColor.Get(ImGuiColors.DalamudWhite, ImGuiColors.DalamudYellow, 200), ListsStrings.REFRESHINGLISTQUANTITIES));
        }

    }

    private void AddToList(Recipe r, bool withSubcrafts, bool regenerate = false)
    {
        if (withSubcrafts)
            CraftingListUI.AddAllSubcrafts(r, SelectedList, 1, timesToAdd);

        Svc.Log.Debug($"Adding: {r.ItemResult.Value.Name.ToDalamudString().ToString()} {timesToAdd} times");
        if (!SelectedList.Recipes.TryGetFirst(x => x.ID == r.RowId, out var listItem))
        {
            listItem = new ListItem() { ID = r.RowId, Quantity = 0 };
            SelectedList.Recipes.Add(listItem);
        }
        listItem.Quantity += timesToAdd;

        if (SelectedList.TidyAfter && regenerate)
            CraftingListHelpers.TidyUpList(SelectedList);

        listItem.ListItemOptions ??= new ListItemOptions();
        listItem.ListItemOptions.NQOnly = SelectedList.AddAsQuickSynth;

        RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();

        if (regenerate)
        {
            RefreshTable(null, true);

            P.Config.Save();
            if (P.Config.ResetTimesToAdd)
                timesToAdd = 1;
        }
    }

    //private void SortList()
    //{
    //    List<ListItem> newList = new();
    //    List<ListOrderCheck> order = new();
    //    foreach (var item in SelectedList.Recipes.Distinct())
    //    {
    //        var orderCheck = new ListOrderCheck();
    //        var r = LuminaSheets.RecipeSheet[item.ID];
    //        orderCheck.RecID = r.RowId;
    //        int maxDepth = 0;
    //        foreach (var ing in r.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
    //        {
    //            CheckIngredientRecipe(ing, orderCheck);
    //            if (orderCheck.RecipeDepth > maxDepth)
    //            {
    //                maxDepth = orderCheck.RecipeDepth;
    //            }
    //            orderCheck.RecipeDepth = 0;
    //        }
    //        orderCheck.RecipeDepth = maxDepth;
    //        orderCheck.ListQuantity = item.Quantity;
    //        orderCheck.ops = item.ListItemOptions ?? new ListItemOptions();
    //        order.Add(orderCheck);
    //    }

    //    foreach (var ord in order.OrderBy(x => x.RecipeDepth).ThenBy(x => x.RecipeDiff).ThenBy(x => x.CraftType))
    //    {
    //        newList.Add(new ListItem() { ID = ord.RecID, Quantity = ord.ListQuantity, ListItemOptions = ord.ops });
    //    }

    //    SelectedList.Recipes = newList;
    //    P.Config.Save();
    //}

    bool toggleLast;

    private void ToggleList()
    {
        toggleLast = !toggleLast;
        foreach (var result in SelectedList.Recipes)
        {
            result.ListItemOptions.Skipping = toggleLast;
        }
    }

    TimeSpan listTime;

    //private void CheckIngredientRecipe(uint ing, ListOrderCheck orderCheck)
    //{
    //    foreach (var result in SelectedList.Recipes.Distinct().Select(x => LuminaSheets.RecipeSheet[x.ID]))
    //    {
    //        if (result.ItemResult.RowId == ing)
    //        {
    //            orderCheck.RecipeDepth += 1;
    //            foreach (var subIng in result.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
    //            {
    //                CheckIngredientRecipe(subIng, orderCheck);
    //            }
    //            return;
    //        }
    //    }
    //}

    private Dictionary<uint, string> RecipeLabels = new Dictionary<uint, string>();
    private void DrawRecipeList()
    {
        if (P.Config.ShowOnlyCraftable && !RetainerInfo.CacheBuilt)
        {
            if (RetainerInfo.ATools)
            {
                var cachedRetainerItems = RetainerInfo.RetainerData.Values.FirstOrDefault()?.Count ?? 0;
                ImGui.TextWrapped(string.Format(ListsStrings.BuildingRetainerCacheXX, cachedRetainerItems, LuminaSheets.RecipeSheet!.Select(x => x.Value).SelectMany(x => x.Ingredients()).Where(x => x.Item.RowId != 0 && x.Amount > 0).DistinctBy(x => x.Item.RowId).Count()));
            }
            ImGui.TextWrapped(string.Format(ListsStrings.BuildingCraftableItemsListXX, CraftingListUI.CraftableItems.Count, LuminaSheets.RecipeSheet.Count));
            ImGui.Spacing();
        }

        ImGui.Text(CommonStrings.Search);
        ImGui.SameLine();
        ImGui.InputText("###RecipeSearch", ref Search, 150);
        if (ImGui.Selectable(string.Empty, SelectedRecipe == null))
        {
            SelectedRecipe = null;
        }

        IEnumerable<Recipe> recipes = P.Config.ShowOnlyCraftable && RetainerInfo.CacheBuilt
    ? CraftingListUI.CraftableItems
        .Where(x => x.Value)
        .Select(x => x.Key)
    : LuminaSheets.RecipeSheet.Values;

        recipes = recipes.Where(x => IsValidRecipe(x));

        if (Search.Length > 0 && ImGui.Selectable(ListsStrings.AddAllVisible))
        {
            Task.Run(() =>
            {
                foreach (var r in recipes)
                {
                    AddToList(r, false);
                }
            }).ContinueWith(_ => { RefreshTable(null, true); P.Config.Save(); });
        }

        if (Search.Length > 0 && ImGui.Selectable(ListsStrings.AddAllVisibleWithSubCrafts))
        {
            Task.Run(() =>
            {
                foreach (var r in recipes)
                {
                    AddToList(r, true);
                }
            }).ContinueWith(_ => { RefreshTable(null, true); P.Config.Save(); });
        }

        ImGui.Separator();

        foreach (var recipe in recipes)
        {
            try
            {
                DrawRecipe(recipe);
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "DrawRecipeList");
            }
        }

        bool IsValidRecipe(Recipe recipe)
        {
            if (recipe.Number == 0) return false;
            if (recipe.ItemResult.RowId == 0) return false;

            if (!string.IsNullOrEmpty(Search))
            {
                return Regex.IsMatch(
                    recipe.ItemResult.Value.Name.GetText(true),
                    Search,
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            }

            return true;
        }

        void DrawRecipe(Recipe recipe)
        {
            ImGui.PushID((int)recipe.RowId);

            if (!RecipeLabels.TryGetValue(recipe.RowId, out var label))
            {
                label =
                    $"{recipe.ItemResult.Value.Name.ToDalamudString()} " +
                    $"({LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation} " +
                    $"{recipe.RecipeLevelTable.Value.ClassJobLevel})";

                RecipeLabels[recipe.RowId] = label;
            }

            if (ImGui.Selectable(label, recipe.RowId == SelectedRecipe?.RowId))
            {
                subtableList.Clear();
                SelectedRecipeRawIngredients.Clear();
                SelectedRecipe = recipe;
            }

            ImGui.PopID();
        }

    }


    private void DrawRecipeOptions()
    {
        {
            List<uint> craftingJobs = LuminaSheets.RecipeSheet.Values.Where(x => x.ItemResult.Value.Name.ToDalamudString().ToString() == SelectedRecipe!.Value.ItemResult.Value.Name.ToDalamudString().ToString()).Select(x => x.CraftType.Value.RowId + 8).ToList();
            string[]? jobstrings = LuminaSheets.ClassJobSheet.Values.Where(x => craftingJobs.Any(y => y == x.RowId)).Select(x => x.Abbreviation.ToString()).ToArray();
            ImGui.Text(string.Format(ListsStrings.CraftedByX, string.Join(", ", jobstrings)));
        }

        var ItemsRequired = SelectedRecipe!.Value.Ingredients();

        int numRows = RetainerInfo.ATools ? 6 : 5;
        if (ImGui.BeginTable("###RecipeTable", numRows, ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn(ListsStrings.Ingredient, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(ListsStrings.Required, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(CommonStrings.Inventory, ImGuiTableColumnFlags.WidthFixed);
            if (RetainerInfo.ATools)
                ImGui.TableSetupColumn(CommonStrings.Retainers, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(ListsStrings.Method, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(ListsStrings.Source, ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            try
            {
                foreach (var value in ItemsRequired.Where(x => x.Amount > 0))
                {
                    jobs.Clear();
                    string ingredient = LuminaSheets.ItemSheet[value.Item.RowId].Name.ToString();
                    Recipe? ingredientRecipe = CraftingListHelpers.GetIngredientRecipe(value.Item.RowId);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGuiEx.Text($"{ingredient}");
                    ImGui.TableNextColumn();
                    ImGuiEx.Text($"{value.Amount}");
                    ImGui.TableNextColumn();
                    var invCount = CraftingListUI.NumberOfIngredient(value.Item.RowId);
                    ImGuiEx.Text($"{invCount}");

                    if (invCount >= value.Amount)
                    {
                        var color = ImGuiColors.HealerGreen;
                        color.W -= 0.3f;
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                    }

                    ImGui.TableNextColumn();
                    if (RetainerInfo.ATools && RetainerInfo.CacheBuilt)
                    {
                        int retainerCount = 0;
                        retainerCount = RetainerInfo.GetRetainerItemCount(value.Item.RowId);

                        ImGuiEx.Text($"{retainerCount}");

                        if (invCount + retainerCount >= value.Amount)
                        {
                            var color = ImGuiColors.HealerGreen;
                            color.W -= 0.3f;
                            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                        }

                        ImGui.TableNextColumn();
                    }

                    if (ingredientRecipe is not null)
                    {
                        if (ImGui.Button(ListsStrings.Crafted + $"###search{ingredientRecipe.Value.RowId}"))
                        {
                            SelectedRecipe = ingredientRecipe;
                        }
                    }
                    else
                    {
                        ImGui.Text(ListsStrings.Gathered);
                    }

                    ImGui.TableNextColumn();
                    if (ingredientRecipe is not null)
                    {
                        try
                        {
                            jobs.AddRange(LuminaSheets.RecipeSheet.Values.Where(x => x.ItemResult.RowId == ingredientRecipe.Value.ItemResult.RowId).Select(x => x.CraftType.RowId + 8));
                            string[]? jobstrings = LuminaSheets.ClassJobSheet.Values.Where(x => jobs.Any(y => y == x.RowId)).Select(x => x.Abbreviation.ToString()).ToArray();
                            ImGui.Text(string.Join(", ", jobstrings));
                        }
                        catch (Exception ex)
                        {
                            Svc.Log.Error(ex, "JobStrings");
                        }

                    }
                    else
                    {
                        try
                        {
                            var gatheringItem = LuminaSheets.GatheringItemSheet?.Where(x => x.Value.Item.RowId == value.Item.RowId).FirstOrDefault().Value;
                            if (gatheringItem != null)
                            {
                                var jobs = LuminaSheets.GatheringPointBaseSheet?.Values.Where(x => x.Item.Any(y => y.RowId == gatheringItem.Value.RowId)).Select(x => x.GatheringType).ToList();
                                List<string> tempArray = new();
                                if (jobs!.Any(x => x.Value.RowId is 0 or 1)) tempArray.Add(LuminaSheets.ClassJobSheet[16].Abbreviation.ToString());
                                if (jobs!.Any(x => x.Value.RowId is 2 or 3)) tempArray.Add(LuminaSheets.ClassJobSheet[17].Abbreviation.ToString());
                                if (jobs!.Any(x => x.Value.RowId is 4 or 5)) tempArray.Add(LuminaSheets.ClassJobSheet[18].Abbreviation.ToString());
                                ImGui.Text($"{string.Join(", ", tempArray)}");
                                continue;
                            }

                            var spearfish = LuminaSheets.SpearfishingItemSheet?.Where(x => x.Value.Item.Value.RowId == value.Item.RowId).FirstOrDefault().Value;
                            if (spearfish != null && spearfish.Value.Item.Value.Name.ToString() == ingredient)
                            {
                                ImGui.Text($"{LuminaSheets.ClassJobSheet[18].Abbreviation.ToString()}");
                                continue;
                            }

                            var fishSpot = LuminaSheets.FishParameterSheet?.Where(x => x.Value.Item.RowId == value.Item.RowId).FirstOrDefault().Value;
                            if (fishSpot != null)
                            {
                                ImGui.Text($"{LuminaSheets.ClassJobSheet[18].Abbreviation.ToString()}");
                            }


                        }
                        catch (Exception ex)
                        {
                            Svc.Log.Error(ex, "JobStrings");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "RecipeIngreds");
            }

            ImGui.EndTable();
        }

    }

    public override void OnClose()
    {
        Table?.Dispose();
        source.Cancel();
        P.ws.RemoveWindow(this);
    }

    private void DrawIngredients()
    {
        if (SelectedList.ID != 0)
        {
            if (SelectedList.Recipes.Count > 0)
            {
                DrawTotalIngredientsTable();
            }
            else
            {
                ImGui.Text(ListsStrings.PleaseAddItemsToYourListTo);
            }
        }
    }
    private void DrawTotalIngredientsTable()
    {
        if (Table == null && RegenerateTask.IsCompleted)
        {
            if (ImGui.Button(ListsStrings.SomethingWentWrongCreatingTheTableTry))
            {
                RefreshTable(null, true);
            }
            return;
        }
        if (Table == null)
        {
            ImGui.TextUnformatted(ListsStrings.IngredientTableIsStillPopulatingPleaseWait);
            var a = IngredientHelper.CurrentIngredient;
            var b = IngredientHelper.MaxIngredient;
            var progress = b == 0 ? 0 : (float)a / b;
            ImGui.ProgressBar(progress, new(ImGui.GetContentRegionAvail().X, default), $"{progress * 100:f2}%");
            return;
        }
        var frameTimer = System.Diagnostics.Stopwatch.StartNew();
        Table.Draw(ref HQSubcraftsOnly);
        if (frameTimer.ElapsedMilliseconds > 50)
            Svc.Log.Debug($"[Ingredients] Slow frame: {frameTimer.ElapsedMilliseconds} ms for {Table.ListItems.Count} items");
    }

    private long skippedCountedAt;
    private (int Skipped, int Total) skippedNow;

    /// <summary>A line under a setting saying what it does to another part of the list: "Ingredients: ...".</summary>
    private static void EffectLine(FontAwesomeIcon icon, string area, string effect)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            ImGui.TextUnformatted(icon.ToIconString());
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            ImGui.TextUnformatted(area);

        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextWrapped(effect);
        ImGui.Spacing();
    }

    /// <summary>Indents what follows so that it lines up under the label of the switch above it.</summary>
    private static IDisposable SubOption() =>
        ImRaii.PushIndent(ImGui.GetFrameHeight() * 0.8f * 1.8f + Theme.Px(Theme.Space.Sm), false);

    private void DrawListSettings()
    {
        using var scroll = ImRaii.Child("ListSettings", ImGui.GetContentRegionAvail(), false);
        if (!scroll)
            return;

        // ---------------------------------------------------------------- skipping
        using (Widgets.Card("listSettingsSkipping"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Forward, ListsStrings.SettingsSkipping);

            var skipIfEnough = SelectedList.SkipIfEnough;
            if (Widgets.ToggleSwitchLabeled(ListsStrings.SkipCraftingUnnecessaryMaterials, ref skipIfEnough))
            {
                SelectedList.SkipIfEnough = skipIfEnough;
                skippedCountedAt = 0;
                P.Config.Save();
            }
            Widgets.HelpMarker(ListsStrings.WillSkipCraftingAnyUnnecessaryMaterials);

            if (skipIfEnough)
            {
                using (SubOption())
                {
                    if (Widgets.ToggleSwitchLabeled(ListsStrings.SkipUpToListAmount, ref SelectedList.SkipLiteral))
                    {
                        skippedCountedAt = 0;
                        P.Config.Save();
                    }
                    Widgets.HelpMarker(ListsStrings.WillContinueToCraftMaterialsWhilstYour);
                }
            }

            // What the switches above mean for the Ingredients tab and for the check made before starting,
            // set apart as a callout with an accent bar down its left edge
            ImGui.Spacing();
            var literal = skipIfEnough && SelectedList.SkipLiteral;
            var barWidth = Theme.Px(3f);
            var calloutStart = ImGui.GetCursorScreenPos();
            using (ImRaii.PushIndent(barWidth + Theme.Px(Theme.Space.Md), false))
            {
                ImGui.BeginGroup();
                EffectLine(FontAwesomeIcon.Boxes, ListsStrings.Ingredients, literal ? ListsStrings.EffectIngredientsCounted : ListsStrings.EffectIngredientsDiscounted);
                EffectLine(FontAwesomeIcon.ClipboardCheck, ListsStrings.PreStartCheck, !skipIfEnough ? ListsStrings.EffectCheckNoSkip : literal ? ListsStrings.EffectCheckSkipLiteral : ListsStrings.EffectCheckSkipUsed);
                if (skipIfEnough)
                {
                    // Counting means reading the inventory, so not every frame
                    var now = Environment.TickCount64;
                    if (now - skippedCountedAt > 1000)
                    {
                        skippedCountedAt = now;
                        skippedNow = ListPlan.CountSkipped(SelectedList);
                    }
                    ImGui.Spacing();
                    Widgets.Badge(string.Format(ListsStrings.EffectSkippedNow, skippedNow.Skipped, skippedNow.Total), skippedNow.Skipped > 0 ? Theme.Info : Theme.TextMuted);
                }
                ImGui.EndGroup();
            }
            var calloutEnd = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRectFilled(calloutStart, new Vector2(calloutStart.X + barWidth, calloutEnd.Y), Theme.U32(Theme.Accent with { W = 0.7f }), barWidth / 2f);
        }

        ImGui.Spacing();

        // ---------------------------------------------------------------- upkeep
        using (Widgets.Card("listSettingsUpkeep"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Tools, ListsStrings.SettingsUpkeep);

            var canExtract = CharacterInfo.MateriaExtractionUnlocked();
            using (ImRaii.Disabled(!canExtract))
            {
                var materia = SelectedList.Materia;
                if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticallyExtractMateria, ref materia))
                {
                    SelectedList.Materia = materia;
                    P.Config.Save();
                }
            }
            Widgets.HelpMarker(canExtract ? CommonStrings.WillAutomaticallyExtractMateriaFromAnyEquipped : CommonStrings.ThisCharacterHasNotUnlockedMateriaExtraction);

            var repair = SelectedList.Repair;
            if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticRepairs, ref repair))
            {
                SelectedList.Repair = repair;
                P.Config.Save();
            }
            Widgets.HelpMarker(string.Format(CommonStrings.IfEnabledArtisanWillAutomaticallyRepairYour, RepairManager.GetMinEquippedPercent(), RepairManager.GetNPCRepairPrice()));

            if (SelectedList.Repair)
            {
                using (SubOption())
                {
                    ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
                    if (ImGui.SliderInt("##repairp", ref SelectedList.RepairPercent, 10, 100, "%d%%"))
                        P.Config.Save();
                }
            }
        }

        ImGui.Spacing();

        // ---------------------------------------------------------------- adding recipes
        using (Widgets.Card("listSettingsAdding"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Plus, ListsStrings.SettingsAddingRecipes);

            if (Widgets.ToggleSwitchLabeled(ListsStrings.SetNewItemsAddedToListAs, ref SelectedList.AddAsQuickSynth))
                P.Config.Save();
        }
    }

    private void DrawRecipes()
    {
        if (!SelectedList.IsPremade)
            DrawRecipeData();

        ImGui.Spacing();
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
        {
            var active = SelectedList.Recipes.Where(x => x.Quantity > 0 && x.ListItemOptions is not { Skipping: true }).ToList();
            ImGui.TextUnformatted(string.Format(ListsStrings.XRecipesYCrafts, active.Count, active.Sum(x => x.Quantity)));
        }
        RecipeSelector.Draw(MathF.Max(RecipeSelector.maxSize, Theme.Px(220f)) + 16f + ImGui.GetStyle().ScrollbarSize);
        ImGui.SameLine();

        if (RecipeSelector.Current?.ID > 0)
            ItemDetailsWindow.Draw("Recipe Options", DrawRecipeSettingsHeader, DrawRecipeSettings);
    }

    private void DrawRecipeSettings()
    {
        var selectedListItem = RecipeSelector.Items[RecipeSelector.CurrentIdx].ID;
        var recipe = LuminaSheets.RecipeSheet[RecipeSelector.Current.ID];
        var count = RecipeSelector.Items[RecipeSelector.CurrentIdx].Quantity;

        // Which recipe this is: its icon and name, a little larger than the options beneath
        {
            var iconTask = P.Icons.TryLoadIconAsync(recipe.ItemResult.Value.Icon);
            var iconSize = ImGui.GetFrameHeight();
            if (iconTask.IsCompletedSuccessfully && iconTask.Result is { } icon)
            {
                ImGui.Image(icon.Handle, new Vector2(iconSize));
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            }
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{recipe.ItemResult.Value.Name}");
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
            Widgets.Badge(LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation.ToString(), Theme.Info);
            ImGui.Spacing();
        }

        Widgets.SectionHeader(FontAwesomeIcon.Hashtag, ListsStrings.SectionQuantity);

        var disabled = SelectedList.IsPremade;

        if (disabled)
            ImGui.BeginDisabled();
        ImGuiEx.SetNextItemFullWidth(-30);
        ImGui.InputInt("###AdjustQuantity", ref count);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            if (count >= 0)
            {
                Task.Run(() =>
                {
                    loading = true;
                    SelectedList.Recipes.First(x => x.ID == selectedListItem).Quantity = count;

                    if (SelectedList.TidyAfter)
                    {
                        CraftingListUI.AddAllSubcrafts(recipe, SelectedList, 1, count);
                        RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();

                        CraftingListHelpers.TidyUpList(SelectedList);

                        SelectedList.SortList();
                        RecipeSelector.Items = SelectedList.Recipes.Distinct().ToList();
                        var newIdx = RecipeSelector.Items.IndexOf(x => x.ID == selectedListItem);
                        RecipeSelector.SetCurrent(newIdx);
                    }

                    P.Config.Save();
                    loading = false;
                });
            }
            NeedsToRefreshTable = true;
        }

        if (disabled)
            ImGui.EndDisabled();

        if (SelectedList.Recipes.First(x => x.ID == selectedListItem).ListItemOptions is null)
        {
            SelectedList.Recipes.First(x => x.ID == selectedListItem).ListItemOptions = new();
        }

        var options = SelectedList.Recipes.First(x => x.ID == selectedListItem).ListItemOptions;

        if (recipe.CanQuickSynth)
        {
            var NQOnly = options.NQOnly;
            if (Widgets.ToggleSwitchLabeled(ListsStrings.QuickSynthesisThisItem, ref NQOnly))
            {
                options.NQOnly = NQOnly;
                P.Config.Save();
            }

            ImGui.SameLine();
            if (ImGui.Button(ListsStrings.ApplyToAll + "###QuickSynthAll"))
            {
                foreach (var r in SelectedList.Recipes.Where(n => LuminaSheets.RecipeSheet[n.ID].CanQuickSynth))
                {
                    if (r.ListItemOptions == null)
                    { r.ListItemOptions = new(); }
                    r.ListItemOptions.NQOnly = options.NQOnly;
                }
                Notify.Success(ListsStrings.QuickSynthAppliedToAllListItems);
                P.Config.Save();
            }

            if (NQOnly && !P.Config.UseConsumablesQuickSynth)
            {
                if (Widgets.ToggleSwitchLabeled(ListsStrings.YouDoNotHaveQuickSynthConsumables, ref P.Config.UseConsumablesQuickSynth))
                    P.Config.Save();
            }
        }
        else
        {
            ImGui.TextWrapped(ListsStrings.ThisItemCannotBeQuickSynthed);
        }

        if (disabled)
            ImGui.BeginDisabled();
        var matchingRecipes = LuminaSheets.recipeLookup[selectedListItem.NameOfRecipe()].ToList();

        if (matchingRecipes.Count > 1)
        {
            var pre = $"{LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation.ToString()}";
            ImGui.TextWrapped(ListsStrings.SwitchCraftedJob);
            ImGuiEx.SetNextItemFullWidth(-30);
            if (ImGui.BeginCombo("###SwitchJobCombo", pre))
            {
                foreach (var altJob in matchingRecipes)
                {
                    var altJ = $"{LuminaSheets.ClassJobSheet[altJob.CraftType.RowId + 8].Abbreviation.ToString()}";
                    if (ImGui.Selectable($"{altJ}"))
                    {
                        try
                        {
                            var selectedRecipe = SelectedList.Recipes.First(x => x.ID == selectedListItem);
                            if (SelectedList.Recipes.TryGetFirst(x => x.ID == altJob.RowId, out var existingRecipe))
                            {
                                existingRecipe.Quantity += selectedRecipe.Quantity;
                                SelectedList.Recipes.Remove(selectedRecipe);
                                RecipeSelector.Items.RemoveAt(RecipeSelector.CurrentIdx);
                                RecipeSelector.Current = RecipeSelector.Items.First(x => x.ID == altJob.RowId);
                                RecipeSelector.CurrentIdx = RecipeSelector.Items.IndexOf(RecipeSelector.Current);
                            }
                            else
                            {
                                selectedRecipe.ID = altJob.RowId;
                                RecipeSelector.Items[RecipeSelector.CurrentIdx].ID = altJob.RowId;
                                RecipeSelector.Current = RecipeSelector.Items[RecipeSelector.CurrentIdx];
                            }
                            NeedsToRefreshTable = true;

                            P.Config.Save();
                        }
                        catch
                        {

                        }
                    }
                }

                ImGui.EndCombo();
            }
        }

        if (disabled)
            ImGui.EndDisabled();

        ImGui.Spacing();
        ImGui.Spacing();
        Widgets.SectionHeader(FontAwesomeIcon.Utensils, SettingsStrings.Consumables);

        var config = P.Config.RecipeConfigs.GetValueOrDefault(selectedListItem) ?? new();
        {
            if (config.DrawFood(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###FoodApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredFood = config.requiredFood;
                    o.requiredFoodHQ = config.requiredFoodHQ;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }

        }
        {
            if (config.DrawPotion(true))
            {
                Svc.Log.Debug($"Updated pot for {selectedListItem}");
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###PotionApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredPotion = config.requiredPotion;
                    o.requiredPotionHQ = config.requiredPotionHQ;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }

        }

        {
            if (config.DrawManual(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###ManualApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredManual = config.requiredManual;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }

        }

        {
            if (config.DrawSquadronManual(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###SquadManualApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredSquadronManual = config.requiredSquadronManual;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }

        }

        // One button for all four, rather than one beside each
        if (ImGui.Button(ListsStrings.ApplyConsumablesToAll))
        {
            foreach (var r in SelectedList.Recipes.Distinct())
            {
                var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                o.requiredFood = config.requiredFood;
                o.requiredFoodHQ = config.requiredFoodHQ;
                o.requiredPotion = config.requiredPotion;
                o.requiredPotionHQ = config.requiredPotionHQ;
                o.requiredManual = config.requiredManual;
                o.requiredSquadronManual = config.requiredSquadronManual;
                P.Config.RecipeConfigs[r.ID] = o;
            }
            P.Config.Save();
            Notify.Success(ListsStrings.ConsumablesAppliedToAll);
        }

        ImGui.Spacing();
        ImGui.Spacing();
        Widgets.SectionHeader(FontAwesomeIcon.Cogs, ListsStrings.SectionSolver);

        var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
        stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
        var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);
        craft.InitialQuality = Simulator.GetStartingQuality(recipe, hqSim, craft.StatLevel);
        if (config.DrawSolver(craft, true, false))
        {
            P.Config.RecipeConfigs[selectedListItem] = config;
            P.Config.Save();
        }

        ImGui.SameLine();

        if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###SolverOnAll"))
        {
            foreach (var r in SelectedList.Recipes.Distinct())
            {
                var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                o.SolverType = config.SolverType;
                o.SolverFlavour = config.SolverFlavour;
                P.Config.RecipeConfigs[r.ID] = o;
            }
            P.Config.Save();
        }

        if (P.Config.ExpertSolverConfig.EnableExpertProfiles)
        {
            if (config.DrawExpertProfiles(craft, true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            if (config.CurrentSolverType.Contains("Expert") || config.CurrentSolverType == "" && craft.CraftExpert)
            {
                ImGui.SameLine();
                if (ImGui.Button(ListsStrings.ApplyToAll2 + $"###ExpertProfileOnAll"))
                {
                    foreach (var r in SelectedList.Recipes.Distinct())
                    {
                        var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                        o.expertProfileID = config.expertProfileID;
                        P.Config.RecipeConfigs[r.ID] = o;
                    }
                    P.Config.Save();
                }
            }
        }

        config.DrawWarnings(craft);

        RaphaelCache.DrawRaphaelDropdown(craft, false);

        ImGuiEx.TextV(ListsStrings.Requirements);
        ImGui.SameLine();
        using var style = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, ImGui.GetStyle().ItemSpacing.Y));
        ImGui.SameLine(137.6f.Scale());
        ImGui.TextWrapped(string.Format(ListsStrings.DifficultyXDurabilityXQualityX, craft.CraftProgress, craft.CraftDurability, (craft.CraftCollectible ? craft.CraftQualityMin3 : craft.CraftQualityMax)));
        ImGuiComponents.HelpMarker(ListsStrings.ShowsTheCraftingRequirementsProgressNeededTo);

        Widgets.ToggleSwitchLabeled(ListsStrings.AssumeMaxStartingQualityForSimulator, ref hqSim);

        var solverHint = Simulator.SimulatorResult(recipe, config, craft, out var hintColor, hqSim);
        if (!recipe.IsExpert)
            ImGuiEx.TextWrapped(hintColor, solverHint);
        else
            ImGuiEx.TextWrapped(ListsStrings.PleaseRunThisRecipeInTheSimulator);
    }

    private void DrawRecipeSettingsHeader()
    {
        if (!RenameMode)
        {
            if (IconButtons.IconTextButton(FontAwesomeIcon.Pen, $"{SelectedList.Name.Replace($"%", "%%")}"))
            {
                newName = SelectedList.Name;
                RenameMode = true;
            }
        }
        else
        {
            if (ImGui.InputText("###RenameMode", ref newName, 200, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                if (newName.Length > 0)
                {
                    SelectedList.Name = newName;
                    P.Config.Save();
                }
                RenameMode = false;
            }
        }
    }

    public void Dispose()
    {
        source.Cancel();
        RecipeSelector.ItemAdded -= RefreshTable;
        RecipeSelector.ItemDeleted -= RefreshTable;
        RecipeSelector.ItemSkipTriggered -= RefreshTable;
    }
}

internal class RecipeSelector : ItemSelector<ListItem>
{
    public float maxSize = 100;

    private readonly NewCraftingList List;

    public RecipeSelector(NewCraftingList list)
        : base(list.Recipes.Distinct().ToList(),
            Flags.Add | Flags.Delete | Flags.Move | Flags.Filter)
    {
        List = list;
        if (list.IsPremade)
            this.ListFlags = Flags.Move | Flags.Filter;
    }

    protected override bool Filtered(int idx)
    {
        return Filter.Length > 0 && !Items[idx].ID.NameOfRecipe().Contains(Filter, StringComparison.CurrentCultureIgnoreCase);
    }

    protected override bool OnAdd(string name)
    {
        Recipe? recipe = null;
        if (name.Trim().All(char.IsDigit))
        {
            var id = Convert.ToUInt32(name);
            if (LuminaSheets.RecipeSheet.Values.TryGetFirst(x => x.ItemResult.RowId == id, out var recipeById))
                recipe = recipeById;
        }
        else if (LuminaSheets.RecipeSheet.Values.TryGetFirst(
                     x => x.ItemResult.Value.Name.ToDalamudString().ToString().Equals(name, StringComparison.CurrentCultureIgnoreCase),
                     out var recipeByName))
        {
            recipe = recipeByName;
        }

        if (recipe is { } selectedRecipe)
        {
            if (selectedRecipe.Number == 0) return false;
            if (!List.Recipes.TryGetFirst(x => x.ID == selectedRecipe.RowId, out var listItem))
            {
                listItem = new ListItem() { ID = selectedRecipe.RowId, Quantity = 0 };
                List.Recipes.Add(listItem);
            }
            listItem.Quantity++;

            if (!Items.Any(x => x.ID == selectedRecipe.RowId)) Items.Add(listItem);
        }

        P.Config.Save();

        return true;
    }

    protected override bool OnDelete(int idx)
    {
        var ItemId = Items[idx];
        List.Recipes.Remove(ItemId);
        Items.RemoveAt(idx);
        P.Config.Save();
        return true;
    }

    // ---------------------------------------------------------------- what the rows show

    /// <summary>What a row needs to know about its recipe beyond the list entry itself.</summary>
    private sealed class RowInfo
    {
        public string Name = string.Empty;
        public Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? Icon;
        public int Makes;
        /// <summary>How many of the result the rest of the list uses up.</summary>
        public int Used;
        /// <summary>The other recipes on the list this one feeds.</summary>
        public List<string> FeedsInto = new();
        /// <summary>How many more of the result the list needs than it makes and the player holds.</summary>
        public int Short;
        /// <summary>The list would skip this for already holding enough of it.</summary>
        public bool HaveEnough;
    }

    private readonly Dictionary<uint, RowInfo> rowInfo = new();
    private long rowInfoAt;
    private float nameColumn, quantityColumn, totalColumn;

    /// <summary>
    ///     Reads the inventory and walks the list, so it runs twice a second rather than for every row of
    ///     every frame. Also measures the columns, so quantities line up down the list.
    /// </summary>
    private void RefreshRowInfo()
    {
        var now = Environment.TickCount64;
        if (now - rowInfoAt < 500 && Items.All(x => rowInfo.ContainsKey(x.ID)))
            return;
        rowInfoAt = now;

        var materials = List.ListMaterials();
        var skipped = ListPlan.SkippedRecipes(List);
        var shorts = ListPlan.Examine(List).Gaps.ToDictionary(x => x.Item.RowId, x => x.Short);

        rowInfo.Clear();
        nameColumn = quantityColumn = totalColumn = 0f;
        foreach (var entry in Items)
        {
            if (!LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                continue;

            var result = recipe.ItemResult.RowId;
            var item = recipe.ItemResult.Value;
            var iconTask = P.Icons.TryLoadIconAsync(item.Icon);
            var info = new RowInfo
            {
                Name = entry.ID.NameOfRecipe(),
                Icon = iconTask.IsCompletedSuccessfully ? iconTask.Result : null,
                Makes = entry.Quantity * recipe.AmountResult,
                Used = materials.TryGetValue(result, out var used) ? used : 0,
                Short = shorts.TryGetValue(result, out var shortBy) ? shortBy : 0,
                HaveEnough = skipped.Contains(entry.ID),
            };
            foreach (var other in List.Recipes)
            {
                if (other.ID == entry.ID || other.Quantity <= 0 || other.ListItemOptions is { Skipping: true })
                    continue;
                if (LuminaSheets.RecipeSheet.TryGetValue(other.ID, out var otherRecipe) && otherRecipe.Ingredients().Any(x => x.Amount > 0 && x.Item.RowId == result))
                    info.FeedsInto.Add(other.ID.NameOfRecipe());
            }
            rowInfo[entry.ID] = info;

            nameColumn = MathF.Max(nameColumn, ImGui.CalcTextSize(info.Name).X);
            quantityColumn = MathF.Max(quantityColumn, ImGui.CalcTextSize($"\u00d7{entry.Quantity}").X);
            if (info.Makes != entry.Quantity)
                totalColumn = MathF.Max(totalColumn, ImGui.CalcTextSize(string.Format(ListsStrings.XTotal, info.Makes)).X);
        }

        maxSize = ImGui.GetTextLineHeight() + nameColumn + quantityColumn + totalColumn + ImGui.GetTextLineHeight() * 2f + Theme.Px(Theme.Space.Sm) * 5f;
    }

    /// <summary>
    ///     One line per recipe: icon, name, then the quantity in a column of its own with the total made
    ///     beside it when that differs. A healthy row is plain; colour only appears when something is worth
    ///     a look (skipped, short, or already covered). Everything else is in the tooltip.
    /// </summary>
    protected override bool OnDraw(int idx, out bool changes)
    {
        changes = false;
        var entry = Items[idx];
        if (entry.ListItemOptions is null)
        {
            entry.ListItemOptions = new();
            P.Config.Save();
        }

        RefreshRowInfo();
        rowInfo.TryGetValue(entry.ID, out var info);
        info ??= new RowInfo { Name = entry.ID.NameOfRecipe() };

        var skipping = entry.ListItemOptions.Skipping;
        var empty = entry.Quantity == 0;
        var line = ImGui.GetTextLineHeight();
        var gap = Theme.Px(Theme.Space.Sm);

        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var clicked = ImGui.Selectable("###row", idx == CurrentIdx, ImGuiSelectableFlags.None, new Vector2(width, line));
        var hovered = ImGui.IsItemHovered();
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);

        var draw = ImGui.GetWindowDrawList();
        var right = pos.X + width;

        // Far right: the skip control, which only shows on the row under the pointer
        var skipSlot = new Vector2(right - line, pos.Y);
        var overSkip = hovered && ImGui.IsMouseHoveringRect(skipSlot, skipSlot + new Vector2(line, line));
        if (hovered || skipping)
        {
            var glyph = (skipping ? FontAwesomeIcon.Ban : FontAwesomeIcon.Forward).ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(glyph);
                var scale = MathF.Min(1f, (line - 2f) / MathF.Max(1f, g.Y));
                draw.AddText(UiBuilder.IconFont, ImGui.GetFontSize() * scale, skipSlot + (new Vector2(line, line) - g * scale) / 2f,
                    Theme.U32(skipping ? Theme.Danger : overSkip ? Theme.Text : Theme.TextMuted), glyph);
            }
        }

        // Next to it: a dot when the list makes too few of this
        var dotSlot = skipSlot.X - gap - line / 2f;
        if (info.Short > 0 && !skipping)
            draw.AddCircleFilled(new Vector2(dotSlot + line / 4f, pos.Y + line / 2f), line * 0.22f, Theme.U32(Theme.Warning));

        // Then the total made (when it isn't simply the quantity) and the quantity, each in its own column
        var totalRight = dotSlot - gap;
        if (info.Makes != entry.Quantity && !empty)
        {
            var total = string.Format(ListsStrings.XTotal, info.Makes);
            draw.AddText(new Vector2(totalRight - totalColumn, pos.Y), Theme.U32(Theme.TextMuted), total);
        }
        var quantityRight = totalRight - totalColumn - (totalColumn > 0f ? gap : 0f);
        var quantity = $"\u00d7{entry.Quantity}";
        var quantityColour = empty || skipping ? Theme.TextMuted : info.HaveEnough ? Theme.Success : Theme.Text;
        draw.AddText(new Vector2(quantityRight - ImGui.CalcTextSize(quantity).X, pos.Y), Theme.U32(quantityColour), quantity);

        // Left: icon and name, clipped so a long name can't run under the numbers
        var x = pos.X + Theme.Px(2f);
        if (info.Icon is not null)
            draw.AddImage(info.Icon.Handle, new Vector2(x, pos.Y), new Vector2(x + line, pos.Y + line), Vector2.Zero, Vector2.One,
                Theme.U32(new Vector4(1f, 1f, 1f, skipping ? 0.4f : 1f)));
        x += line + gap;

        var nameRight = quantityRight - quantityColumn - gap;
        draw.PushClipRect(new Vector2(x, pos.Y), new Vector2(MathF.Max(x, nameRight), pos.Y + line), true);
        draw.AddText(new Vector2(x, pos.Y), Theme.U32(skipping ? Theme.TextMuted : Theme.Text), info.Name);
        if (skipping)
        {
            var nameWidth = ImGui.CalcTextSize(info.Name).X;
            draw.AddLine(new Vector2(x, pos.Y + line / 2f), new Vector2(x + nameWidth, pos.Y + line / 2f), Theme.U32(Theme.TextMuted), 1f);
        }
        draw.PopClipRect();

        if (hovered)
            DrawRowTooltip(entry, info, skipping, overSkip);

        // A click on the skip control (or a right click anywhere) toggles skipping instead of selecting
        if (rightClicked || (clicked && overSkip))
        {
            entry.ListItemOptions.Skipping = !skipping;
            rowInfoAt = 0;
            changes = true;
            P.Config.Save();
            return false;
        }

        return clicked;
    }

    private static void DrawRowTooltip(ListItem entry, RowInfo info, bool skipping, bool overSkip)
    {
        using var tt = ImRaii.Tooltip();
        using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f);

        if (overSkip)
        {
            ImGui.TextUnformatted(skipping ? ListsStrings.RightClickToEnableThisRecipe : ListsStrings.RightClickToSkipThisRecipe);
            return;
        }

        ImGui.TextUnformatted(info.Name);
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
        {
            // What the recipe is on the list for
            ImGui.TextUnformatted(info.FeedsInto.Count == 0
                ? ListsStrings.RoleFinalProduct
                : string.Format(ListsStrings.RoleSubcraftForX, string.Join(", ", info.FeedsInto)));

            if (info.FeedsInto.Count > 0 && entry.Quantity > 0)
                ImGui.TextUnformatted(string.Format(ListsStrings.MakesXUsedYKeptZ, info.Makes, Math.Min(info.Used, info.Makes), Math.Max(0, info.Makes - info.Used)));
        }

        if (skipping)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                ImGui.TextUnformatted(ListsStrings.SkippedRecipe);
        }
        else
        {
            if (info.Short > 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                    ImGui.TextUnformatted(string.Format(ListsStrings.ShortByX, info.Short));
            }
            if (info.HaveEnough)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Success))
                    ImGui.TextUnformatted(ListsStrings.HaveEnoughWillSkip);
            }
        }

        ImGui.Separator();
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextUnformatted(skipping ? ListsStrings.RightClickToEnableThisRecipe : ListsStrings.RightClickToSkipThisRecipe);
    }

    protected override bool OnMove(int idx1, int idx2)
    {
        // With rows hidden by the search, "the next row" isn't the one the player sees
        if (Filter.Length > 0)
            return false;

        List.Recipes.Move(idx1, idx2);
        Items.Move(idx1, idx2);
        if (!List.IsPremade)
            P.Config.Save();
        return true;
    }
}
