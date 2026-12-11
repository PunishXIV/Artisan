using Artisan.Autocraft;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.ExcelServices;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.UI
{
    /// <summary>
    ///     The Simulator page. One setup (recipe, ingredients, crafter stats) feeds one simulated craft,
    ///     which a solver or hand-picked actions drive, and which a mass run can repeat many times over.
    /// </summary>
    public static partial class SimulatorUI
    {
        public class ConsumableChoice
        {
            public uint Id;
            public ConsumableStats Stats;
            public bool ConsumableHQ;
            public string ConsumableString => string.Join(", ", Stats.Stats.Where(x => x.Param != 0).Select(x => $"{LuminaSheets.Sheet<BaseParam>().GetRow((uint)x.Param).Name} +{x.Percent}% - max {x.Max}"));
        }

        private enum Mode { Solver, Manual }

        private const string HqGlyph = "";

        // Recipe
        private static Recipe? _recipe;
        private static RecipeConfig? _recipeConfig;
        private static string _recipeSearch = string.Empty;
        private static string? _recipeResultsFor;
        private static readonly List<Recipe> _recipeResults = new();
        private static bool _recipeResultsCut;
        private static List<(Recipe Recipe, string Name)>? _recipeNames;
        private static int _languageSeen = Localization.Revision;
        private const int RecipeResultLimit = 200;

        // Ingredients
        private sealed record Ingredient(int Index, uint ItemId, int Amount, bool CanBeHq);
        private static readonly List<Ingredient> _ingredients = new();
        /// <summary>How many of each ingredient are HQ, by recipe and by the ingredient's place in it.</summary>
        private static readonly Dictionary<uint, int[]> _hqLayouts = new();
        private static int _startQuality;

        // Crafter
        private readonly record struct GearsetInfo(int Id, string Name, int ItemLevel, bool MateriaDiffers);
        private static readonly List<GearsetInfo> _gearsets = new();
        private static int _gearsetId = -1;
        private static bool _customStats;
        private static int _customLevel = 100, _customCraftsmanship = 1, _customControl = 1, _customCP = 180;
        private static bool _customSplendorous, _customSpecialist, _customManipulation = true;
        private static ConsumableChoice? _food;
        private static ConsumableChoice? _medicine;
        private static CharacterStats _baseStats;
        private static CharacterStats _stats;
        private static bool _statsValid;

        private sealed record ConsumableOption(uint Id, bool HQ, string Label, ConsumableStats Stats);
        private static List<ConsumableOption>? _foodOptions;
        private static List<ConsumableOption>? _medicineOptions;
        private static string _consumableSearch = string.Empty;

        // Solver and conditions
        private static Mode _mode = Mode.Solver;
        private static ISolverDefinition.Desc? _solverDesc;
        private static bool _raphReady;
        private static bool _normalOnly;
        private static float[] _defaultOdds = [];
        /// <summary>Condition odds changed by hand for this recipe; null while the defaults are in use.</summary>
        private static float[]? _odds;
        private static bool _oddsOpen;

        // Keeping the craft in step with the setup
        private static bool _setupDirty = true;
        private static long _setupAt;
        private static int _craftKey;
        private static int _solverKey;
        private static bool _autoRunPending;
        private static string? _setupError;
        private static string? _lastDrawError;

        private static float ActionSize => P.Config.SimulatorActionSize;
        private static Job RecipeJob => Job.CRP.Add(_recipe!.Value.CraftType.RowId);
        private static bool SolverIsRaphael => _solverDesc?.Def is RaphaelSolverDefintion;

        public static void Draw()
        {
            try
            {
                _preview = null;
                RefreshLanguage();
                RefreshSetup();
                PollJob();
                PollSearch();
                PollMass();

                Widgets.PageHeader(Dalamud.Interface.FontAwesomeIcon.Flask, CommonStrings.Simulator, SimulatorStrings.SimulatorIntro);
                DrawSetupCard();
                if (_recipe is null || _craft is null || _initial is null)
                    return;

                DrawSimulationCard();
                DrawStepLog();
                DrawMassCard();
            }
            catch (Exception ex)
            {
                if (_lastDrawError != ex.Message)
                {
                    _lastDrawError = ex.Message;
                    ex.Log();
                }
            }
        }

        /// <summary>The recipe search and the chosen solver keep names, so get them again when the language changes.</summary>
        private static void RefreshLanguage()
        {
            if (!Localization.Changed(ref _languageSeen))
                return;

            _recipeNames = null;
            _recipeResultsFor = null;
            if (_solverDesc is { } chosen && _craft is not null)
            {
                var renamed = CraftingProcessor.GetAvailableSolversForRecipe(_craft, false)
                    .FirstOrDefault(x => x.Def == chosen.Def && x.Flavour == chosen.Flavour);
                if (renamed != default)
                    _solverDesc = renamed;
            }
        }

        /// <summary>Opens the simulator on a recipe, set up the way that recipe is configured to be crafted.</summary>
        public static void OpenFor(Recipe recipe, RecipeConfig? config = null)
        {
            config ??= P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId) ?? new RecipeConfig();

            _recipe = null;
            SelectRecipe(recipe);
            _recipeConfig = config;
            _mode = Mode.Solver;
            _customStats = false;
            _gearsetId = -1; // the best gearset for the job is picked on the next refresh

            _food = config.FoodEnabled
                ? new ConsumableChoice { Id = config.RequiredFood, ConsumableHQ = config.RequiredFoodHQ, Stats = new ConsumableStats(config.RequiredFood, config.RequiredFoodHQ) }
                : null;
            _medicine = config.PotionEnabled
                ? new ConsumableChoice { Id = config.RequiredPotion, ConsumableHQ = config.RequiredPotionHQ, Stats = new ConsumableStats(config.RequiredPotion, config.RequiredPotionHQ) }
                : null;
        }

        private static void SelectRecipe(Recipe recipe)
        {
            _recipe = recipe;
            _recipeConfig = null;
            _solverDesc = null;
            _odds = null;
            _craft = null;
            _craftKey = 0;
            _solverKey = 0;
            _setupError = null;
            _setupDirty = true;
            _autoRunPending = true;
            StopSearch();
            ClearMass();
            ClearSession();

            _ingredients.Clear();
            var index = 0;
            foreach (var ingredient in recipe.Ingredients())
            {
                var place = index++;
                if (ingredient.Amount <= 0 || ingredient.Item.RowId == 0)
                    continue;
                if (!LuminaSheets.ItemSheet.TryGetValue(ingredient.Item.RowId, out var item))
                    continue;
                _ingredients.Add(new Ingredient(place, item.RowId, ingredient.Amount, item.CanBeHq));
            }

            if (!_hqLayouts.ContainsKey(recipe.RowId))
                _hqLayouts[recipe.RowId] = new int[index];
        }

        /// <summary>The recipe being crafted, or failing that the one selected in the crafting log.</summary>
        private static unsafe Recipe? CraftingLogRecipe()
        {
            if (Crafting.CurRecipe != null)
                return Crafting.CurRecipe;

            var entry = Operations.GetSelectedRecipeEntry();
            if (entry != null && LuminaSheets.RecipeSheet != null && LuminaSheets.RecipeSheet.TryGetValue(entry->RecipeId, out var recipe))
                return recipe;

            return null;
        }

        // ---------------------------------------------------------------- keeping the craft current

        /// <summary>
        ///     Works out the crafter's stats and, when anything the craft depends on has changed, rebuilds
        ///     the craft and brings the session in line with it. Gear can change behind our back, so this
        ///     also runs a couple of times a second.
        /// </summary>
        private static unsafe void RefreshSetup()
        {
            var now = Environment.TickCount64;
            if (!_setupDirty && now - _setupAt < 500)
                return;
            _setupDirty = false;
            _setupAt = now;

            if (_recipe is not { } recipe)
            {
                _craft = null;
                return;
            }

            var job = RecipeJob;
            var module = RaptureGearsetModule.Instance();

            _gearsets.Clear();
            foreach (ref var gs in module->Entries)
            {
                if (!module->IsValidGearset(gs.Id) || (Job)gs.ClassJob != job)
                    continue;

                var materiaDiffers = false;
                foreach (var item in gs.Items)
                    materiaDiffers |= item.Flags.HasFlag(GearsetItemFlag.MateriaDiffers);
                _gearsets.Add(new GearsetInfo(gs.Id, gs.NameString, gs.ItemLevel, materiaDiffers));
            }

            _statsValid = false;
            if (_customStats)
            {
                _baseStats = new CharacterStats
                {
                    Level = _customLevel,
                    Craftsmanship = _customCraftsmanship,
                    Control = _customControl,
                    CP = _customCP,
                    SplendorCosmic = _customSplendorous,
                    Specialist = _customSpecialist,
                    Manipulation = _customManipulation,
                };
                _stats = _baseStats;
                _statsValid = true;
            }
            else
            {
                if (!_gearsets.Any(g => g.Id == _gearsetId))
                    _gearsetId = _gearsets.Count > 0 ? _gearsets.MaxBy(g => g.ItemLevel).Id : -1;

                foreach (ref var gs in module->Entries)
                {
                    if (_gearsetId < 0 || gs.Id != _gearsetId)
                        continue;

                    _baseStats = CharacterStats.GetBaseStatsGearset(ref gs);
                    _stats = _baseStats;
                    _stats.AddConsumables(_food?.Stats ?? new ConsumableStats(0, false), _medicine?.Stats ?? new ConsumableStats(0, false), CharacterInfo.FCCraftsmanshipbuff);
                    _statsValid = true;
                    break;
                }
            }

            if (!_statsValid)
            {
                _craft = null;
                _craftKey = 0;
                _solverKey = 0;
                ClearSession();
                return;
            }

            _startQuality = Calculations.GetStartingQuality(recipe, HqLayout(recipe));

            var craftKey = new HashCode();
            craftKey.Add(recipe.RowId);
            craftKey.Add(_stats.Craftsmanship);
            craftKey.Add(_stats.Control);
            craftKey.Add(_stats.CP);
            craftKey.Add(_stats.Level == 0 ? CharacterInfo.JobLevel(job) : _stats.Level);
            craftKey.Add(_stats.SplendorCosmic);
            craftKey.Add(_stats.Specialist);
            craftKey.Add(_stats.Manipulation);
            craftKey.Add(_startQuality);
            craftKey.Add(_normalOnly);
            if (_odds != null)
                foreach (var odd in _odds)
                    craftKey.Add(odd);

            var key = craftKey.ToHashCode();
            if (key == 0) key = 1;
            if (key != _craftKey || _craft == null)
            {
                _craftKey = key;
                BuildCraft(recipe, job);
            }

            if (_craft == null)
            {
                _solverKey = 0;
                ClearSession();
                return;
            }

            // With nothing chosen yet, the solver this recipe is set to be crafted with
            if (_solverDesc == null)
            {
                var config = _recipeConfig ?? P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId);
                var preferred = CraftingProcessor.GetSolverForRecipe(config, _craft);
                if (preferred != default)
                    _solverDesc = preferred;
            }

            _raphReady = SolverIsRaphael && RaphaelCache.HasSolution(_craft, RaphaelCache.GetRaphConfig(_craft, true), out _);

            var solverKey = HashCode.Combine(_craftKey, _solverDesc?.Def.GetType(), _solverDesc?.Flavour, _raphReady);
            if (solverKey == 0) solverKey = 1;
            if (solverKey != _solverKey)
            {
                _solverKey = solverKey;
                BuildSolverTemplate();
                OnSetupChanged();
            }

            if (_autoRunPending && SolverReady)
            {
                _autoRunPending = false;
                if (_mode == Mode.Solver && _steps.Count == 0)
                    Run(_seedRng.Next());
            }
        }

        private static void BuildCraft(Recipe recipe, Job job)
        {
            try
            {
                var craft = Crafting.BuildCraftStateForRecipe(_stats, job, recipe);
                craft.InitialQuality = _startQuality;

                _defaultOdds = DefaultOdds(craft, recipe);
                if (_odds != null && _odds.Length != _defaultOdds.Length)
                    _odds = null;
                craft.CraftConditionProbabilities = _normalOnly ? [] : (float[])(_odds ?? _defaultOdds).Clone();

                _craft = craft;
                _setupError = null;
            }
            catch (Exception ex)
            {
                if (_setupError != ex.Message)
                    ex.Log();
                _setupError = ex.Message;
                _craft = null;
            }
        }

        /// <summary>How likely each condition is to come up next, before any changes made here.</summary>
        private static float[] DefaultOdds(CraftState craft, Recipe recipe)
        {
            // Every set of possible conditions has its own measured odds
            return (craft with { CraftConditionProbabilities = [], ConditionFlags = (global::Artisan.CraftingLogic.CraftData.ConditionFlags)recipe.RecipeLevelTable.Value.ConditionsFlag }).ConditionOdds;
        }

        private static void BuildSolverTemplate()
        {
            _solverTemplate = null;
            if (_craft == null || _recipe is not { } recipe || _solverDesc is not { } desc)
                return;

            try
            {
                var solver = desc.CreateSolver(_craft);
                if (solver?.GetType().FullName?.Contains("Expert") == true)
                {
                    var config = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId) ?? new RecipeConfig();
                    var profile = P.Config.ExpertSolverProfiles.FindExpertProfile(config.ExpertProfileID) ?? P.Config.ExpertSolverProfiles.GetDefaultProfile();
                    profile.SetPerRecipeSettings(config);
                    solver.SetActiveProfile(profile);
                }
                _solverTemplate = solver;
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        private static int[] HqLayout(Recipe recipe)
        {
            if (!_hqLayouts.TryGetValue(recipe.RowId, out var layout))
                _hqLayouts[recipe.RowId] = layout = new int[recipe.Ingredients().Count()];
            return layout;
        }

        // ---------------------------------------------------------------- setup card

        private static void DrawSetupCard()
        {
            using var card = Widgets.Card("simSetup");
            Header(FontAwesomeIcon.Flask, CommonStrings.Simulator, SimulatorStrings.InThisSimulatorYouCanTestOut);

            DrawRecipeSelector();
            if (_recipe is not { } recipe)
            {
                ImGui.Spacing();
                Muted(SimulatorStrings.PleaseSelectARecipeToUseSimulator, true);
                return;
            }

            DrawRecipeSummary(recipe);
            ImGui.Spacing();

            // Ingredients beside the crafter; stacked when the window is narrow
            var wide = ImGui.GetContentRegionAvail().X >= Theme.Px(720f);
            using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(Theme.Space.Md), Theme.Px(2f))))
            using (var table = ImRaii.Table("###simSetupColumns", wide ? 2 : 1, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableNextColumn();
                    DrawIngredients(recipe);
                    ImGui.TableNextColumn();
                    DrawCrafter(recipe);
                }
            }

            if (_setupError is not null)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                    ImGui.TextWrapped(_setupError);
            }
        }

        private static string RecipeLabel(Recipe recipe, string name) =>
            $"{name} ({LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation} {recipe.RecipeLevelTable.Value.ClassJobLevel})";

        private static void DrawRecipeSelector()
        {
            var logRecipe = CraftingLogRecipe();

            float buttonWidth;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                buttonWidth = ImGui.CalcTextSize(FontAwesomeIcon.BookOpen.ToIconString()).X + ImGui.GetStyle().FramePadding.X * 2f;

            var preview = _recipe is { } current ? RecipeLabel(current, current.RowId.NameOfRecipe()) : CommonStrings.SelectRecipe;
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X);
            if (ImGui.BeginCombo("###simRecipe", preview, ImGuiComboFlags.HeightLarge))
            {
                try
                {
                    if (ImGui.IsWindowAppearing())
                        ImGui.SetKeyboardFocusHere();
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    ImGui.InputTextWithHint("###simRecipeSearch", CommonStrings.Search, ref _recipeSearch, 100);

                    foreach (var recipe in RecipeResults())
                    {
                        if (ImGui.Selectable($"{RecipeLabel(recipe, recipe.RowId.NameOfRecipe())}###simRecipe{recipe.RowId}", recipe.RowId == _recipe?.RowId))
                            SelectRecipe(recipe);
                    }

                    if (_recipeResultsCut)
                        Muted(string.Format(SimulatorStrings.ShowingFirstXResults, RecipeResultLimit), true);
                }
                catch (Exception ex)
                {
                    ex.Log();
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(logRecipe is null))
            {
                if (ImGuiComponents.IconButton("###simFromCraftingLog", FontAwesomeIcon.BookOpen) && logRecipe is { } picked)
                    OpenFor(picked);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                using (ImRaii.Tooltip())
                    ImGui.TextUnformatted(SimulatorStrings.UseCraftingLogRecipe);
            }
        }

        /// <summary>The recipes matching the search box, worked out again only when the search changes.</summary>
        private static List<Recipe> RecipeResults()
        {
            var search = _recipeSearch.Trim();
            if (_recipeResultsFor == search)
                return _recipeResults;

            _recipeNames ??= LuminaSheets.RecipeSheet!.Values
                .Select(r => (r, r.ItemResult.Localized().Name.ToDalamudString().ToString()))
                .Where(x => x.Item2.Length > 0)
                .ToList();

            _recipeResultsFor = search;
            _recipeResults.Clear();
            _recipeResultsCut = false;
            foreach (var (recipe, name) in _recipeNames)
            {
                if (search.Length > 0 && !name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                    continue;

                if (_recipeResults.Count >= RecipeResultLimit)
                {
                    _recipeResultsCut = true;
                    break;
                }
                _recipeResults.Add(recipe);
            }
            return _recipeResults;
        }

        /// <summary>Job, level and kind of recipe as badges, then the three targets the craft has to hit.</summary>
        private static void DrawRecipeSummary(Recipe recipe)
        {
            ImGui.Spacing();
            Widgets.Badge($"{LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation} {recipe.RecipeLevelTable.Value.ClassJobLevel}");
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            if (recipe.IsExpert)
                Widgets.Badge(CommonStrings.ExpertRecipe, Theme.Danger);
            else if (recipe.SecretRecipeBook.RowId > 0)
                Widgets.Badge(SimulatorStrings.MasterRecipe, Theme.Warning);
            else
                Widgets.Badge(SimulatorStrings.NormalRecipe, Theme.TextMuted);

            if (_craft is { } craft)
            {
                var targets = $"{CommonStrings.Progress} {craft.CraftProgress}  ·  {RaphaelCacheStrings.Quality} {craft.CraftQualityMax}  ·  {CommonStrings.Durability2} {craft.CraftDurability}";
                ImGui.SameLine(0, Theme.Px(Theme.Space.Md));
                if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(targets).X)
                    ImGui.NewLine();
                Muted(targets);
            }
        }

        private static void DrawIngredients(Recipe recipe)
        {
            Widgets.GroupLabel(SimulatorStrings.IngredientLayouts);

            var layout = HqLayout(recipe);
            var inputWidth = Theme.Px(92f);
            using (var table = ImRaii.Table("###simIngredients", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableSetupColumn(SimulatorStrings.Material, ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn(SimulatorStrings.NQ, ImGuiTableColumnFlags.WidthFixed, inputWidth);
                    ImGui.TableSetupColumn(SimulatorStrings.HQ, ImGuiTableColumnFlags.WidthFixed, inputWidth);
                    ImGui.TableHeadersRow();

                    foreach (var ingredient in _ingredients)
                    {
                        if (ingredient.Index >= layout.Length)
                            continue;

                        ref var hq = ref layout[ingredient.Index];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted(ingredient.ItemId.NameOfItem());

                        ImGui.TableNextColumn();
                        if (ingredient.CanBeHq)
                        {
                            var nq = ingredient.Amount - hq;
                            ImGui.SetNextItemWidth(inputWidth);
                            if (ImGui.InputInt($"###simNq{ingredient.Index}", ref nq))
                            {
                                hq = ingredient.Amount - Math.Clamp(nq, 0, ingredient.Amount);
                                _setupDirty = true;
                            }
                        }
                        else
                        {
                            ImGui.AlignTextToFramePadding();
                            Muted($"{ingredient.Amount}");
                        }

                        ImGui.TableNextColumn();
                        if (ingredient.CanBeHq)
                        {
                            var value = hq;
                            ImGui.SetNextItemWidth(inputWidth);
                            if (ImGui.InputInt($"###simHq{ingredient.Index}", ref value))
                            {
                                hq = Math.Clamp(value, 0, ingredient.Amount);
                                _setupDirty = true;
                            }
                        }
                        else
                        {
                            ImGui.AlignTextToFramePadding();
                            Muted("0");
                        }
                    }
                }
            }

            var max = _craft?.CraftQualityMax ?? Calculations.RecipeMaxQuality(recipe);
            var percent = max > 0 ? Math.Clamp(_startQuality * 100.0 / max, 0, 100) : 0;
            Muted(string.Format(SimulatorStrings.StartingQualityXXXHQChance, _startQuality, max, Calculations.GetHQChance(percent), percent.ToString("N0")), true);
        }

        private static void DrawCrafter(Recipe recipe)
        {
            Widgets.GroupLabel(SimulatorStrings.CrafterStats);

            if (Widgets.Chip("###simGearsetMode", SimulatorStrings.Gearset, !_customStats) && _customStats)
            {
                _customStats = false;
                _setupDirty = true;
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            if (Widgets.Chip("###simCustomMode", SimulatorStrings.CustomStats, _customStats) && !_customStats)
            {
                // Start from the stats on screen, so there's something sensible to adjust
                if (_statsValid)
                {
                    _customCraftsmanship = Math.Max(1, _stats.Craftsmanship);
                    _customControl = Math.Max(1, _stats.Control);
                    _customCP = Math.Max(1, _stats.CP);
                    _customLevel = Math.Clamp(_craft?.StatLevel ?? _customLevel, 1, 100);
                    _customSplendorous = _stats.SplendorCosmic;
                    _customSpecialist = _stats.Specialist;
                    _customManipulation = _stats.Manipulation;
                }
                _customStats = true;
                _setupDirty = true;
            }
            ImGui.Spacing();

            if (_customStats)
            {
                DrawCustomStats();
                return;
            }

            if (_gearsets.Count == 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                    ImGui.TextWrapped(string.Format(SimulatorStrings.PleaseAddAGearsetForX, LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation));
                return;
            }

            DrawGearsetCombo();
            if (DrawConsumableCombo("###simFood", SimulatorStrings.SelectFood, ref _food, _foodOptions ??= BuildConsumables(ConsumableChecker.GetFood(), false)))
                _setupDirty = true;
            if (DrawConsumableCombo("###simMedicine", SimulatorStrings.SelectMedicine, ref _medicine, _medicineOptions ??= BuildConsumables(ConsumableChecker.GetPots(), true)))
                _setupDirty = true;

            ImGui.Spacing();
            DrawStatSummary();
        }

        private static string GearsetLabel(GearsetInfo gearset) => string.Format(SimulatorStrings.GearsetNameAndItemLevel, gearset.Name, gearset.ItemLevel);

        private static void DrawGearsetCombo()
        {
            var index = _gearsets.FindIndex(g => g.Id == _gearsetId);
            var preview = index >= 0 ? GearsetLabel(_gearsets[index]) : SimulatorStrings.SelectGearset;

            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            using (var combo = ImRaii.Combo("###simGearset", preview))
            {
                if (combo)
                {
                    foreach (var gearset in _gearsets)
                    {
                        if (ImGui.Selectable($"{GearsetLabel(gearset)}###simGearset{gearset.Id}", gearset.Id == _gearsetId))
                        {
                            _gearsetId = gearset.Id;
                            _setupDirty = true;
                        }
                    }
                }
            }

            if (index >= 0 && _gearsets[index].MateriaDiffers)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                    ImGui.TextWrapped(SimulatorStrings.WarningDetectedMateriaDifference);
            }
        }

        private static List<ConsumableOption> BuildConsumables((uint Id, string Name)[] items, bool medicine)
        {
            var options = new List<ConsumableOption>();
            foreach (var (id, name) in items.OrderBy(x => x.Id))
            {
                if (!LuminaSheets.ItemSheet.TryGetValue(id, out var item))
                    continue;

                if (medicine && ConsumableChecker.GetItemConsumableProperties(item, false) is { } properties
                    && properties.Params.Any(x => x.BaseParam.RowId is 69 or 68))
                    continue;

                foreach (var hq in new[] { false, true })
                {
                    if (hq && !item.CanBeHq)
                        continue;

                    var choice = new ConsumableChoice { Id = id, ConsumableHQ = hq, Stats = new ConsumableStats(id, hq) };
                    options.Add(new ConsumableOption(id, hq, $"{(hq ? HqGlyph + " " : "")}{name} ({choice.ConsumableString})", choice.Stats));
                }
            }
            return options;
        }

        /// <summary>A searchable dropdown of food or medicine. True when the choice changed.</summary>
        private static bool DrawConsumableCombo(string id, string hint, ref ConsumableChoice? choice, List<ConsumableOption> options)
        {
            var changed = false;
            var preview = hint;
            if (choice is { } chosen)
                preview = $"{(chosen.ConsumableHQ ? HqGlyph + " " : "")}{chosen.Id.NameOfItem()} ({chosen.ConsumableString})";

            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            using var colour = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted, choice is null);
            using var combo = ImRaii.Combo(id, preview, ImGuiComboFlags.HeightLarge);
            colour.Pop();
            if (!combo)
                return false;

            if (ImGui.IsWindowAppearing())
            {
                _consumableSearch = string.Empty;
                ImGui.SetKeyboardFocusHere();
            }
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            ImGui.InputTextWithHint($"{id}Search", CommonStrings.Search, ref _consumableSearch, 100);

            if (ImGui.Selectable($"-{id}None", choice is null))
            {
                choice = null;
                changed = true;
            }

            var search = _consumableSearch.Trim();
            foreach (var option in options)
            {
                if (search.Length > 0 && !option.Label.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                    continue;

                var selected = choice is not null && choice.Id == option.Id && choice.ConsumableHQ == option.HQ;
                if (ImGui.Selectable($"{option.Label}{id}{option.Id}{option.HQ}", selected))
                {
                    choice = new ConsumableChoice { Id = option.Id, ConsumableHQ = option.HQ, Stats = option.Stats };
                    changed = true;
                }
            }

            return changed;
        }

        private static void DrawCustomStats()
        {
            using (var table = ImRaii.Table("###simCustomStats", 2, ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableSetupColumn("###label", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("###value", ImGuiTableColumnFlags.WidthStretch);

                    CustomStat(SimulatorStrings.Level, ref _customLevel, 1, 100);
                    CustomStat(RaphaelCacheStrings.Craftsmanship, ref _customCraftsmanship, 1, 99999);
                    CustomStat(RaphaelCacheStrings.Control, ref _customControl, 1, 99999);
                    CustomStat(CommonStrings.CP, ref _customCP, 1, 99999);
                }
            }

            ImGui.Spacing();
            _setupDirty |= Widgets.ToggleSwitchLabeled($"{RaphaelCacheStrings.Specialist}###simCustomSpecialist", ref _customSpecialist);
            _setupDirty |= Widgets.ToggleSwitchLabeled($"{SimulatorStrings.SplendorousCosmicTool}###simCustomSplendorous", ref _customSplendorous);
            _setupDirty |= Widgets.ToggleSwitchLabeled($"{RaphaelCacheStrings.Manipulation}###simCustomManipulation", ref _customManipulation);
        }

        private static void CustomStat(string label, ref int value, int min, int max)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            Muted(label);
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X, Theme.Px(160f)));
            if (ImGui.InputInt($"###simCustom{label}", ref value, 0, 0))
                _setupDirty = true;
            value = Math.Clamp(value, min, max);
        }

        /// <summary>The stats the craft is simulated with: each total, and how much of it the consumables add.</summary>
        private static void DrawStatSummary()
        {
            if (!_statsValid)
                return;

            using (var table = ImRaii.Table("###simStats", 3, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    StatTile(RaphaelCacheStrings.Craftsmanship, _stats.Craftsmanship, _baseStats.Craftsmanship);
                    StatTile(RaphaelCacheStrings.Control, _stats.Control, _baseStats.Control);
                    StatTile(CommonStrings.CP, _stats.CP, _baseStats.CP);
                }
            }

            ImGui.Spacing();
            TraitBadge(RaphaelCacheStrings.Specialist, _stats.Specialist, string.Format(SimulatorStrings.SpecialistX, _stats.Specialist));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            TraitBadge(SimulatorStrings.SplendorousCosmicTool, _stats.SplendorCosmic, string.Format(SimulatorStrings.SplendorousCosmicToolX, _stats.SplendorCosmic));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            if (ImGui.GetContentRegionAvail().X < Widgets.BadgeWidth(RaphaelCacheStrings.Manipulation))
                ImGui.NewLine();
            TraitBadge(RaphaelCacheStrings.Manipulation, _stats.Manipulation, string.Format(SimulatorStrings.ManipulationUnlockedX, _stats.Manipulation));
        }

        private static void StatTile(string label, int total, int fromGear)
        {
            ImGui.TableNextColumn();
            Muted(label);
            ImGui.TextUnformatted($"{total}");
            if (total != fromGear)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Success))
                    ImGui.TextUnformatted($"+{total - fromGear}");
            }
        }

        private static void TraitBadge(string label, bool on, string tooltip)
        {
            Widgets.Badge(label, on ? Theme.Success : Theme.TextFaint);
            if (ImGui.IsItemHovered())
            {
                using (ImRaii.Tooltip())
                    ImGui.TextUnformatted(tooltip);
            }
        }

        // ---------------------------------------------------------------- shared drawing helpers

        private static void Muted(string text, bool wrap = false)
        {
            using var colour = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted);
            if (wrap)
                ImGui.TextWrapped(text);
            else
                ImGui.TextUnformatted(text);
        }

        /// <summary>A card's title: an accent icon, the title, an optional help marker, and a hairline beneath.</summary>
        private static void Header(FontAwesomeIcon icon, string title, string? help = null)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(icon.ToIconString());
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(title);
            if (help is not null)
                Widgets.HelpMarker(help);
            ImGui.Separator();
            ImGui.Spacing();
        }

        /// <summary>A button in the accent colour, for the main thing to do in a card.</summary>
        private static bool PrimaryButton(string label, FontAwesomeIcon? icon = null)
        {
            var accent = Theme.Accent;
            var active = Theme.Lerp(accent, Theme.Ink, 0.15f);
            using var text = ImRaii.PushColor(ImGuiCol.Text, Theme.OnColour(accent));
            if (icon is { } glyph)
                return ImGuiComponents.IconButtonWithText(glyph, label, accent, active, Theme.AccentHover);

            using var colours = ImRaii.PushColor(ImGuiCol.Button, accent).Push(ImGuiCol.ButtonHovered, Theme.AccentHover).Push(ImGuiCol.ButtonActive, active);
            return ImGui.Button(label);
        }

        /// <summary>Continues the current line if the next item fits on it, and starts a new one if not.</summary>
        private static void Flow(float nextWidth, float spacing = -1f)
        {
            ImGui.SameLine(0, spacing);
            if (ImGui.GetContentRegionAvail().X < nextWidth)
                ImGui.NewLine();
        }

        private static float IconTextButtonWidth(string label) => ImGui.CalcTextSize(label).X + Theme.Px(44f);

        private static Vector4 ConditionColour(Condition condition) => Theme.Readable(condition switch
        {
            Condition.Good => new Vector4(0.96f, 0.47f, 0.47f, 1f),
            Condition.Excellent => new Vector4(1f, 0.78f, 0.35f, 1f),
            Condition.Poor => new Vector4(0.62f, 0.55f, 0.70f, 1f),
            Condition.Centered => new Vector4(0.95f, 0.87f, 0.40f, 1f),
            Condition.Sturdy => new Vector4(0.42f, 0.76f, 0.96f, 1f),
            Condition.Pliant => new Vector4(0.45f, 0.86f, 0.55f, 1f),
            Condition.Malleable => new Vector4(0.42f, 0.55f, 0.97f, 1f),
            Condition.Primed => new Vector4(0.72f, 0.55f, 0.97f, 1f),
            Condition.GoodOmen => new Vector4(0.97f, 0.62f, 0.78f, 1f),
            Condition.Robust => new Vector4(0.50f, 0.86f, 0.84f, 1f),
            _ => Theme.TextMuted,
        });

        private static string StatusLabel(Simulator.CraftStatus status) => status switch
        {
            Simulator.CraftStatus.InProgress => SimulatorStrings.CraftInProgress,
            Simulator.CraftStatus.FailedDurability => SimulatorStrings.FailureDueToDurabilityRunningOut,
            Simulator.CraftStatus.FailedMinQuality => SimulatorStrings.FailureDueToLackOfQuality,
            Simulator.CraftStatus.SucceededQ1 => SimulatorStrings.Breakpoint1Success,
            Simulator.CraftStatus.SucceededQ2 => SimulatorStrings.Breakpoint2Success,
            Simulator.CraftStatus.SucceededQ3 => SimulatorStrings.Breakpoint3Success,
            Simulator.CraftStatus.SucceededMaxQuality => SimulatorStrings.MaxQuality,
            Simulator.CraftStatus.SucceededSomeQuality => SimulatorStrings.SuccessSomeQuality,
            Simulator.CraftStatus.SucceededNoQualityReq => SimulatorStrings.SuccessNoQualityNeeded,
            Simulator.CraftStatus.SucceededMetQualityReq => SimulatorStrings.SuccessRequiredQualityMet,
            _ => status.ToString(),
        };

        private static Vector4 StatusColour(Simulator.CraftStatus status) => status switch
        {
            Simulator.CraftStatus.InProgress => Theme.TextMuted,
            Simulator.CraftStatus.FailedDurability or Simulator.CraftStatus.FailedMinQuality => Theme.Danger,
            Simulator.CraftStatus.SucceededQ1 or Simulator.CraftStatus.SucceededQ2 or Simulator.CraftStatus.SucceededSomeQuality => Theme.Warning,
            _ => Theme.Success,
        };
    }
}
