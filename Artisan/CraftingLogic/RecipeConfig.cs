using Artisan.Autocraft;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using ECommons;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using Lumina.Excel.Sheets;
using System;
using System.Linq;
using System.Numerics;
using System.Runtime.Serialization;
using static Artisan.CraftingLogic.Solvers.ExpertSolverSettings;

namespace Artisan.CraftingLogic;

[Serializable]
public class RecipeConfig
{
    // IgnoreDataMember rather than Newtonsoft's JsonIgnore, which Dalamud doesn't recognise when Artisan has loaded a
    // Newtonsoft.Json of its own

    public const uint Default = 0;
    public const uint Disabled = 1;

    [NonSerialized]
    public string TempSolverType = "";
    [NonSerialized]
    public int TempSolverFlavour = -1;

    [IgnoreDataMember] // worked out from the fields, so not saved
    public string CurrentSolverType => TempSolverType != "" ? TempSolverType : SolverType;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public int CurrentSolverFlavour => TempSolverFlavour != -1 ? TempSolverFlavour : SolverFlavour;

    [NonSerialized]
    public uint TempRequiredFood = 0;
    [NonSerialized]
    public bool TempFoodHQ = true;
    [NonSerialized]
    public uint TempRequiredPotion = 0;
    [NonSerialized]
    public bool TempPotionHQ = true;
    [NonSerialized]
    public uint TempRequiredManual = 0;
    [NonSerialized]
    public uint TempRequiredSquadronManual = 0;

    [NonSerialized]
    public int? TempExpertProfileID = null;
    [NonSerialized]
    public uint? TempExpertMaxSteadyUses = null;
    [NonSerialized]
    public bool? TempExpertUseMaterialMiracle = null; // deprecated
    [NonSerialized]
    public uint? TempExpertMaxMaterialMiracleUses = null;
    [NonSerialized]
    public uint? TempExpertMinimumStepsBeforeMiracle = null;

    public string SolverType = ""; // TODO: ideally it should be a Type?, but that causes problems for serialization
    public int SolverFlavour;
    public int expertProfileID = (int)Default;

    public uint expertMaxSteadyUses = Default;
    public uint expertMaxMaterialMiracleUses = Default;
    public uint expertMinimumStepsBeforeMiracle = Default;
    public MMSet expertUseMMWhen = MMSet.Steps;

    public uint requiredFood = Default;
    public uint requiredPotion = Default;
    public uint requiredManual = Default;
    public uint requiredSquadronManual = Default;
    public bool requiredFoodHQ = true;
    public bool requiredPotionHQ = true;


    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool FoodEnabled => RequiredFood != Disabled;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool PotionEnabled => RequiredPotion != Disabled;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool ManualEnabled => RequiredManual != Disabled;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool SquadronManualEnabled => RequiredSquadronManual != Disabled;


    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint RequiredFood => TempRequiredFood != 0 ? TempRequiredFood : (requiredFood == Default ? P.Config.DefaultConsumables.requiredFood : requiredFood);
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint RequiredPotion => TempRequiredPotion != 0 ? TempRequiredPotion : (requiredPotion == Default ? P.Config.DefaultConsumables.requiredPotion : requiredPotion);
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint RequiredManual => TempRequiredManual != 0 ? TempRequiredManual : (requiredManual == Default ? P.Config.DefaultConsumables.requiredManual : requiredManual);
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint RequiredSquadronManual => TempRequiredSquadronManual != 0 ? TempRequiredSquadronManual : (requiredSquadronManual == Default ? P.Config.DefaultConsumables.requiredSquadronManual : requiredSquadronManual);
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool RequiredFoodHQ => TempRequiredFood != 0 ? TempFoodHQ : (requiredFood == Default ? P.Config.DefaultConsumables.requiredFoodHQ : requiredFoodHQ);
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool RequiredPotionHQ => TempRequiredPotion != 0 ? TempPotionHQ : (requiredPotion == Default ? P.Config.DefaultConsumables.requiredPotionHQ : requiredPotionHQ);


    [IgnoreDataMember] // worked out from the fields, so not saved
    public string FoodName => requiredFood == Default && TempRequiredFood == 0 ? $"{P.Config.DefaultConsumables.FoodName} (Default)" : RequiredFood == Disabled ? "Disabled" : $"{(RequiredFoodHQ ? " " : "")}{ConsumableChecker.Food.FirstOrDefault(x => x.Id == RequiredFood).Name} (Qty: {ConsumableChecker.NumberOfConsumable(RequiredFood, RequiredFoodHQ)})";
    [IgnoreDataMember] // worked out from the fields, so not saved
    public string PotionName => requiredPotion == Default && TempRequiredPotion == 0 ? $"{P.Config.DefaultConsumables.PotionName} (Default)" : RequiredPotion == Disabled ? "Disabled" : $"{(RequiredPotionHQ ? " " : "")}{ConsumableChecker.Pots.FirstOrDefault(x => x.Id == RequiredPotion).Name} (Qty: {ConsumableChecker.NumberOfConsumable(RequiredPotion, RequiredPotionHQ)})";
    [IgnoreDataMember] // worked out from the fields, so not saved
    public string ManualName => requiredManual == Default && TempRequiredManual == 0 ? $"{P.Config.DefaultConsumables.ManualName} (Default)" : RequiredManual == Disabled ? "Disabled" : $"{ConsumableChecker.Manuals.FirstOrDefault(x => x.Id == RequiredManual).Name} (Qty: {ConsumableChecker.NumberOfConsumable(RequiredManual, false)})";
    [IgnoreDataMember] // worked out from the fields, so not saved
    public string SquadronManualName => requiredSquadronManual == Default && TempRequiredSquadronManual == 0 ? $"{P.Config.DefaultConsumables.SquadronManualName} (Default)" : RequiredSquadronManual == Disabled ? "Disabled" : $"{ConsumableChecker.SquadronManuals.FirstOrDefault(x => x.Id == RequiredSquadronManual).Name} (Qty: {ConsumableChecker.NumberOfConsumable(RequiredSquadronManual, false)})";

    [IgnoreDataMember] // worked out from the fields, so not saved
    public int ExpertProfileID => TempExpertProfileID ?? expertProfileID;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint ExpertMaxSteadyUses => TempExpertMaxSteadyUses ?? expertMaxSteadyUses;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint ExpertMaxMaterialMiracleUses => TempExpertUseMaterialMiracle != null ? TempExpertUseMaterialMiracle == true ? (uint)1 : (uint)0 : TempExpertMaxMaterialMiracleUses ?? expertMaxMaterialMiracleUses;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public uint ExpertMinimumStepsBeforeMiracle => TempExpertMinimumStepsBeforeMiracle ?? expertMinimumStepsBeforeMiracle;

    /// <summary>
    ///     Width of the label column shared by the consumable, solver and profile rows: wide enough for
    ///     the longest label in the current language (the profile row also has an edit icon after it).
    /// </summary>
    private static float LabelColumnWidth()
    {
        var longest = 0f;
        foreach (var label in new[] { SolversStrings.FoodUsage, SolversStrings.MedicineUsage, SolversStrings.ManualUsage, SolversStrings.SquadronManual, SolversStrings.Solver })
            longest = MathF.Max(longest, ImGui.CalcTextSize(label).X);

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        longest = MathF.Max(longest, ImGui.CalcTextSize(SolversStrings.ExpertProfile).X + spacing + ImGui.GetFontSize() * 1.25f);
        return MathF.Max(130f.Scale(), longest + spacing * 2f);
    }

    /// <summary>
    ///     Continues the current line at the start of the control column. Measured from where the label
    ///     started rather than from the window edge, so it still lines up when indented or inside a table.
    /// </summary>
    private static void AlignToLabelColumn(float labelStart)
    {
        ImGui.SameLine();
        ImGui.SetCursorPosX(labelStart + LabelColumnWidth());
    }

    /// <summary>How wide the dropdowns are, before scaling: in the mini-menu's compact mode, and otherwise.</summary>
    private const float CompactComboWidth = 200f, FullComboWidth = 280f;

    public float GetLargestName() => (compact ? CompactComboWidth : FullComboWidth).Scale();

    /// <summary>
    ///     Sizes the dropdown after a label. A set width rather than whatever is left: the mini-menu sizes itself
    ///     to its content, so a dropdown that only took what was left would never let the window grow wide
    ///     enough to show what's chosen in it.
    /// </summary>
    private void SetComboWidth(bool hasButton)
    {
        if (hasButton) ImGuiEx.SetNextItemFullWidth(-120);
        else ImGui.SetNextItemWidth(GetLargestName());
    }

    /// <summary>
    ///     Set while the mini-menu is being drawn in its compact mode: the dropdowns are narrower, the
    ///     section headings are left out, and text that would widen the window wraps instead.
    /// </summary>
    [NonSerialized]
    private static bool compact;

    /// <summary>In compact mode a dropdown is often too narrow for what's chosen in it, so hovering shows it in full.</summary>
    private static void CompactTooltip(string preview)
    {
        if (compact && !string.IsNullOrEmpty(preview) && ImGui.IsItemHovered())
            ImGuiEx.Tooltip(preview);
    }

    /// <summary>A section heading, left out in compact mode.</summary>
    private static void SectionLabel(string text)
    {
        if (!compact)
            Widgets.GroupLabel(text);
    }

    /// <summary>A line of text across the window: centred as it is, or wrapped to the window's width in compact mode so it can't widen it.</summary>
    private static void CentredOrWrapped(Vector4? colour, string text)
    {
        if (compact)
        {
            if (colour is { } c) ImGui.PushStyleColor(ImGuiCol.Text, c);
            ImGui.TextWrapped(text);
            if (colour is not null) ImGui.PopStyleColor();
        }
        else if (colour is { } c)
            ImGuiEx.TextCentered(c, text);
        else
            ImGuiEx.TextCentered(text);
    }

    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool SolverIsRaph => CurrentSolverType == typeof(RaphaelSolverDefintion).FullName!;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool SolverIsStandard => CurrentSolverType == typeof(StandardSolverDefinition).FullName!;
    [IgnoreDataMember] // worked out from the fields, so not saved
    public bool SolverIsExpert => CurrentSolverType == typeof(ExpertSolverDefinition).FullName!;

    public bool Draw(uint recipeId, bool compactLayout = false)
    {
        compact = compactLayout;
        try
        {
            return DrawInner(recipeId);
        }
        finally
        {
            compact = false;
        }
    }

    private bool DrawInner(uint recipeId)
    {
        var recipe = LuminaSheets.RecipeSheet[recipeId];
        DrawRecipeHeader(recipe);
        var config = this;
        var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
        stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
        var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);
        if (craft.InitialQuality == 0)
            craft.InitialQuality = Simulator.GetStartingQuality(recipe, false, craft.StatLevel);
        var liveStats = Player.ClassJob.RowId == craft.Recipe.CraftType.RowId + 8;
        bool changed = false;
        SectionLabel(SettingsStrings.Consumables);
        changed |= DrawFood();
        changed |= DrawPotion();
        changed |= DrawManual();
        changed |= DrawSquadronManual();
        SectionLabel(SolversStrings.Solver.TrimEnd(':', '：', ' '));
        changed |= DrawSolver(craft, liveStats: liveStats);
        if (P.Config.ExpertSolverConfig.EnableExpertProfiles)
            changed |= DrawExpertProfiles(craft);
        DrawWarnings(craft);
        RaphaelCache.DrawRaphaelDropdown(craft, liveStats);
        if (!P.Config.HideRecipeWindowSimulator)
            SectionLabel(CommonStrings.Simulator);
        DrawSimulator(craft);
        return changed;
    }

    /// <summary>The recipe's icon and name over an accent rule. Drawn without a width of its own, so an auto-sized window can still shrink.</summary>
    private static void DrawRecipeHeader(Recipe recipe)
    {
        var name = recipe.ItemResult.Localized().Name.ToDalamudString().ToString();
        var height = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var x = pos.X;

        try
        {
            if (P.Icons.TryLoadIconAsync(recipe.ItemResult.Value.Icon).Result is { } icon)
            {
                draw.AddImageRounded(icon.Handle, new Vector2(x, pos.Y), new Vector2(x + height, pos.Y + height), Vector2.Zero, Vector2.One, 0xFFFFFFFF, Theme.Px(Theme.Radius.Sm));
                x += height + Theme.Px(Theme.Space.Sm);
            }
        }
        catch { }

        draw.AddText(new Vector2(x, pos.Y + (height - ImGui.GetTextLineHeight()) / 2f), Theme.U32(Theme.Text), name);
        // Only the name's width counts towards the window's; in compact mode not even all of that, so a
        // long name is cut off at the window's edge and shown in full on hover
        var nameWidth = x - pos.X + ImGui.CalcTextSize(name).X;
        var room = compact ? MathF.Min(nameWidth, LabelColumnWidth() + CompactComboWidth.Scale()) : nameWidth;
        ImGui.Dummy(new Vector2(room, height));
        if (room < nameWidth)
            CompactTooltip(name);

        var rule = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var from = Theme.U32(Theme.AccentFrom);
        var to = Theme.U32(Theme.AccentTo with { W = 0f });
        draw.AddRectFilledMultiColor(rule, rule + new Vector2(width, Theme.Px(1.5f)), from, to, to, from);
        ImGui.Dummy(new Vector2(0, Theme.Px(1.5f)));
    }

    public bool DrawFood(bool hasButton = false)
    {
        bool changed = false;
        var labelStart = ImGui.GetCursorPosX();
        ImGuiEx.TextV(SolversStrings.FoodUsage);
        AlignToLabelColumn(labelStart);
        SetComboWidth(hasButton);
        if (ImGui.BeginCombo("##foodBuff", FoodName))
        {
            if (this != P.Config.DefaultConsumables)
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XDefault, P.Config.DefaultConsumables.FoodName)))
                {
                    requiredFood = Default;
                    requiredFoodHQ = false;
                    changed = true;
                }
            }
            if (ImGui.Selectable(SolversStrings.Disable))
            {
                requiredFood = Disabled;
                requiredFoodHQ = false;
                changed = true;
            }
            foreach (var x in ConsumableChecker.GetFood(true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, false))))
                {
                    requiredFood = x.Id;
                    requiredFoodHQ = false;
                    changed = true;
                }
            }
            foreach (var x in ConsumableChecker.GetFood(true, true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX2, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, true))))
                {
                    requiredFood = x.Id;
                    requiredFoodHQ = true;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        CompactTooltip(FoodName);
        return changed;
    }

    public bool DrawPotion(bool hasButton = false)
    {
        bool changed = false;
        var labelStart = ImGui.GetCursorPosX();
        ImGuiEx.TextV(SolversStrings.MedicineUsage);
        AlignToLabelColumn(labelStart);
        SetComboWidth(hasButton);
        if (ImGui.BeginCombo("##potBuff", PotionName))
        {
            if (this != P.Config.DefaultConsumables)
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XDefault, P.Config.DefaultConsumables.PotionName)))
                {
                    requiredPotion = Default;
                    requiredPotionHQ = false;
                    changed = true;
                }
            }
            if (ImGui.Selectable(SolversStrings.Disable))
            {
                requiredPotion = Disabled;
                requiredPotionHQ = false;
                changed = true;
            }
            foreach (var x in ConsumableChecker.GetPots(true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, false))))
                {
                    requiredPotion = x.Id;
                    requiredPotionHQ = false;
                    changed = true;
                }
            }
            foreach (var x in ConsumableChecker.GetPots(true, true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX2, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, true))))
                {
                    requiredPotion = x.Id;
                    requiredPotionHQ = true;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        CompactTooltip(PotionName);
        return changed;
    }

    public bool DrawManual(bool hasButton = false)
    {
        bool changed = false;
        var labelStart = ImGui.GetCursorPosX();
        ImGuiEx.TextV(SolversStrings.ManualUsage);
        AlignToLabelColumn(labelStart);
        SetComboWidth(hasButton);
        if (ImGui.BeginCombo("##manualBuff", ManualName))
        {
            if (this != P.Config.DefaultConsumables)
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XDefault, P.Config.DefaultConsumables.ManualName)))
                {
                    requiredManual = Default;
                    changed = true;
                }
            }
            if (ImGui.Selectable(SolversStrings.Disable))
            {
                requiredManual = Disabled;
                changed = true;
            }
            foreach (var x in ConsumableChecker.GetManuals(true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, false))))
                {
                    requiredManual = x.Id;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        CompactTooltip(ManualName);
        return changed;
    }

    public bool DrawSquadronManual(bool hasButton = false)
    {
        bool changed = false;
        var labelStart = ImGui.GetCursorPosX();
        ImGuiEx.TextV(SolversStrings.SquadronManual);
        AlignToLabelColumn(labelStart);
        SetComboWidth(hasButton);
        if (ImGui.BeginCombo("##squadronManualBuff", SquadronManualName))
        {
            if (this != P.Config.DefaultConsumables)
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XDefault, P.Config.DefaultConsumables.SquadronManualName)))
                {
                    requiredSquadronManual = Default;
                    changed = true;
                }
            }
            if (ImGui.Selectable(SolversStrings.Disable))
            {
                requiredSquadronManual = Disabled;
                changed = true;
            }
            foreach (var x in ConsumableChecker.GetSquadronManuals(true))
            {
                if (ImGui.Selectable(string.Format(SolversStrings.XQtyX, x.Name, ConsumableChecker.NumberOfConsumable(x.Id, false))))
                {
                    requiredSquadronManual = x.Id;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        CompactTooltip(SquadronManualName);
        return changed;
    }

    public bool DrawSolver(CraftState craft, bool hasButton = false, bool liveStats = true)
    {
        bool changed = false;
        var solver = CraftingProcessor.GetSolverForRecipe(this, craft);
        bool exists = P.Config.RecipeConfigs.ContainsKey(craft.RecipeId);
        if (!exists && P.Config.RaphaelSolverConfig.DefaultRaphSolver)
        {
            if (craft.StatLevel < 7 && P.Config.RaphaelSolverConfig.FallbackToSolverIfRaphaelLocked)
            {
                this.SolverType = P.Config.RaphaelSolverConfig.FallbackSolverType;
                this.SolverFlavour = P.Config.RaphaelSolverConfig.FallbackSolverFlavour;
                changed = true;
            }
            else
            {
                this.SolverFlavour = 3;
                this.SolverType = typeof(RaphaelSolverDefintion).FullName!;
                changed = true;
            }
        }
        else if (exists && craft.StatLevel < 7 && this.SolverType == typeof(RaphaelSolverDefintion).FullName! && P.Config.RaphaelSolverConfig.FallbackToSolverIfRaphaelLocked)
        {
            this.SolverType = P.Config.RaphaelSolverConfig.FallbackSolverType;
            this.SolverFlavour = P.Config.RaphaelSolverConfig.FallbackSolverFlavour;
            changed = true;
        }
        if (string.IsNullOrEmpty(solver.Name))
        {
            ImGuiEx.Text(Theme.Readable(ImGuiColors.DalamudRed), SolversStrings.UnableToSelectDefaultSolverPleaseSelect);
        }
        var labelStart = ImGui.GetCursorPosX();
        ImGuiEx.TextV(SolversStrings.Solver);
        AlignToLabelColumn(labelStart);
        SetComboWidth(hasButton);

        if (ImGui.BeginCombo("##solver", solver.Name))
        {
            foreach (var opt in CraftingProcessor.GetAvailableSolversForRecipe(craft, true).OrderBy(x => x.Priority))
            {
                if (opt == default) continue;
                if (opt.UnsupportedReason.Length > 0)
                {
                    ImGui.Text(string.Format(SolversStrings.XIsUnsupportedX, opt.Name, opt.UnsupportedReason));
                }
                else
                {
                    bool selected = opt.Name == solver.Name && opt.Flavour == solver.Flavour;
                    if (ImGui.Selectable($"{opt.Name}###{opt.Name}{opt.Flavour}", selected))
                    {
                        IPC.IPC.SetTempSolverBackToNormal(craft.RecipeId);
                        SolverType = opt.Def.GetType().FullName!;
                        SolverFlavour = opt.Flavour;
                        changed = true;
                    }
                }
            }

            ImGui.EndCombo();
        }
        CompactTooltip(solver.Name);

        return changed;
    }

    public bool DrawExpertProfiles(CraftState craft, bool hasButton = false)
    {
        bool changed = false;
        if (this.CurrentSolverType.Contains("Expert") || this.CurrentSolverType == "" && craft.CraftExpert)
        {
            var expertProfile = CraftingProcessor.GetExpertProfileForRecipe(this);
            if (string.IsNullOrEmpty(expertProfile.Name))
            {
                ImGuiEx.Text(Theme.Readable(ImGuiColors.DalamudRed), SolversStrings.UnableToSelectAnExpertSolverProfile);
            }

            var labelStart = ImGui.GetCursorPosX();
            ImGuiEx.TextV(SolversStrings.ExpertProfile);
            ImGui.SameLine();

            ImGuiEx.IconWithTooltip(new Vector4(0.5f, 0.5f, 0.5f, 1f), FontAwesomeIcon.PencilAlt, SolversStrings.AddOrEditExpertSolverProfiles);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            if (ImGui.IsItemClicked())
            {
                P.PluginUi.OpenWindow = OpenWindow.ExpertProfiles;
                P.PluginUi.IsOpen = true;
            }
            AlignToLabelColumn(labelStart);

            SetComboWidth(hasButton);
            if (ImGui.BeginCombo("##expertProfile", expertProfile.Name))
            {
                foreach (var c in P.Config.ExpertSolverProfiles.GetExpertProfilesWithDefault())
                {
                    bool selected = c.Name == expertProfile.Name;
                    if (ImGui.Selectable(c.Name, selected))
                    {
                        expertProfileID = c.ID;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            CompactTooltip(expertProfile.Name);
        }
        return changed;
    }

    public void DrawWarnings(CraftState craft)
    {
        if (craft.StatLevel >= 65 && !craft.UnlockedManipulation)
        {
            CentredOrWrapped(Theme.Readable(ImGuiColors.DalamudYellow), SolversStrings.YouCanNowGoUnlockManipulationFor);
            CentredOrWrapped(Theme.Readable(ImGuiColors.DalamudYellow), SolversStrings.ItIsHighlyRecommendedToDoSo);
        }
        if (!Crafting.EnoughDelinsForCraft(this, craft, out var req))
        {
            CentredOrWrapped(Theme.Readable(ImGuiColors.DalamudRed), string.Format(SolversStrings.YouDoNotHaveEnoughXFor, LuminaSheets.Sheet<Item>().GetRow(28724).Name, req));
            if (this.CurrentSolverType.Contains("Raphael"))
            {
                CentredOrWrapped(Theme.Readable(ImGuiColors.DalamudYellow), SolversStrings.AnAlternativeSolutionWillBeUsedGenerated);
            }
        }

        if (ConsumableChecker.SkippingConsumablesByConfig(craft.Recipe))
            ImGuiEx.Text(Theme.Readable(ImGuiColors.DalamudRed), SolversStrings.ConsumablesWillNotBeUsedDueTo);
    }

    public unsafe void DrawSimulator(CraftState craft)
    {
        if (!P.Config.HideRecipeWindowSimulator)
        {
            var recipe = craft.Recipe;
            var config = this;
            var solverHint = Simulator.SimulatorResult(recipe, config, craft, out var hintColor);
            var solver = CraftingProcessor.GetSolverForRecipe(config, craft);

            if (solver.Def is not ExpertSolverDefinition)
            {
                if (craft.MissionHasMaterialMiracle && solver.Def is StandardSolverDefinition && P.Config.StandardMMUses > 0)
                    CentredOrWrapped(null, SolversStrings.MaterialMiracleWillGiveInconsistentSimulator);
                else
                    if (solver.Def is RaphaelSolverDefintion && !RaphaelCache.HasSolution(craft, out _))
                        CentredOrWrapped(null, SolversStrings.UnableToGenerateASimulatorWithoutA);
                    else
                        CentredOrWrapped(hintColor, $"[{(solver.Def is StandardSolverDefinition ? SolversStrings.StandardSolverShort : solver.Def is RaphaelSolverDefintion ? "Raphael" : solver.Def is ProgressOnlySolverDefinition ? CommonStrings.Progress : solver.Name.Split(' ')[0].Trim(":"))}] {solverHint}");
            }
            else
                CentredOrWrapped(null, SolversStrings.ExpertPleaseRunThisRecipeInThe);

            if (ImGui.IsItemClicked())
            {
                P.PluginUi.OpenWindow = OpenWindow.Simulator;
                P.PluginUi.IsOpen = true;
                SimulatorUI.OpenFor(recipe, config);
            }

            if (ImGui.IsItemHovered())
            {
                ImGuiEx.Tooltip(SolversStrings.ClickToOpenInSimulator);
            }


        }
    }
}
