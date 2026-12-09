using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.IPC;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Windowing;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Linq;
using static Artisan.CraftingLogic.Solvers.ExpertSolverProfiles;
using static Artisan.CraftingLogic.Solvers.ExpertSolverSettings;

namespace Artisan.UI
{
    internal class CraftMenuWindowUI : Window
    {
        public ExpertSolverSettingsUI ExpertSettingsUI = new();

        public CraftMenuWindowUI(string windowName, ImGuiWindowFlags flags) : base(windowName, flags)
        {
            IsOpen = false;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            DisableWindowSounds = true;
            PositionCondition = ImGuiCond.Appearing;

            TitleBarButtons.Add(new()
            {
                Icon = FontAwesomeIcon.Cog,
                ShowTooltip = () => ImGui.SetTooltip(CommonStrings.OpenConfig),
                Click = (x) => P.PluginUi.IsOpen = true,
            });

            TitleBarButtons.Add(new()
            {
                Icon = FontAwesomeIcon.CompressAlt,
                ShowTooltip = () => ImGui.SetTooltip(SettingsStrings.CompactMiniMenu),
                Click = (x) =>
                {
                    P.Config.CompactMiniMenu = !P.Config.CompactMiniMenu;
                    P.Config.Save();
                },
            });
        }

        public override bool DrawConditions()
        {
            return IsOpen;
        }

        private ImGuiDir _menuButtonSide;

        // Dalamud draws its menu icon hard against the collapse arrow and has no spacing to adjust, so for
        // this window the arrow goes to the left end of the title bar instead, well away from it.
        public override void PreDraw()
        {
            Theme.PushForWindow();
            var style = ImGui.GetStyle();
            _menuButtonSide = style.WindowMenuButtonPosition;
            style.WindowMenuButtonPosition = ImGuiDir.Left;
        }

        public override void PostDraw()
        {
            ImGui.GetStyle().WindowMenuButtonPosition = _menuButtonSide;
            Theme.PopForWindow();
        }

        public bool SolverIs(RecipeConfig config, string type)
        {
            // if no solver is loaded, check the default so things can render correctly
            bool solverLoaded = config.CurrentSolverType != "";
            switch (type)
            {
                case "standard":
                    return solverLoaded ? config.SolverIsStandard : !LuminaSheets.RecipeSheet[Endurance.RecipeID].IsExpert;
                case "expert":
                    return solverLoaded ? config.SolverIsExpert : LuminaSheets.RecipeSheet[Endurance.RecipeID].IsExpert;
                case "raph":
                case "raphael":
                    return solverLoaded ? config.SolverIsRaph : false;
                default: return false;
            }
        }

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                if (!IsOpen)
                {
                    return;
                }
                Theme.TitleBarAccent();

                var changed = false;
                var foundRecipe = P.Config.RecipeConfigs.GetValueOrDefault(Endurance.RecipeID);
                var config = foundRecipe ?? new();
                var autoMode = P.Config.AutoMode;
                var expertRecipe = LuminaSheets.RecipeSheet[Endurance.RecipeID].IsExpert;
                var compact = P.Config.CompactMiniMenu;
                // The widest sliders, which would otherwise set the window's width in compact mode
                var wideItem = compact ? 150f.Scale() : 250f;

                // save a new config entry for expert recipes so per-recipe settings work as expected
                if (foundRecipe == null && expertRecipe)
                    changed = true;

                if (Widgets.ToggleSwitchLabeled(CraftingStrings.AutomaticActionExecutionMode, ref autoMode))
                {
                    P.Config.AutoMode = autoMode;
                    P.Config.Save();
                }

                var enable = Endurance.Enable;
                var recipe = LuminaSheets.RecipeSheet!.First(x => x.Key == Endurance.RecipeID).Value;

                // Endurance is started with the native Craft button in the crafting log; from here it can only be stopped
                if (enable && Widgets.ToggleSwitchLabeled(CraftingStrings.EnduranceModeToggle, ref enable) && !enable)
                {
                    Endurance.StopByPlayer();
                }

                if (!CraftingListFunctions.HasItemsForRecipe(Endurance.RecipeID) && !Endurance.Enable)
                {
                    ImGuiEx.Text(Theme.Warning, string.Format(CraftingStrings.MissingIngredientsList, string.Join("\r\n- ", PreCrafting.MissingIngredients(recipe))));
                }

                ExpertProfile profile = CraftingProcessor.GetExpertProfileForRecipe(config);
                ExpertSolverSettings expCfg = profile.ID == 0 ? P.Config.ExpertSolverConfig : profile.Settings;

                var miracleSettings = Crafting.MaterialMiracleCharges() > 0 && (SolverIs(config, "standard") || SolverIs(config, "expert"));
                if (!compact && (miracleSettings || Crafting.SteadyHandCharges() > 0))
                    Widgets.GroupLabel(CommonStrings.CosmicExploration);

                if (miracleSettings)
                {
                    int maxMiracles = SolverIs(config, "expert") ? expCfg.OverrideCosmicRecipeSettings ? expCfg.MaxMaterialMiracleUses : (int)config.ExpertMaxMaterialMiracleUses : P.Config.StandardMMUses;
                    int delayMatMiracle = SolverIs(config, "expert") ? expCfg.OverrideCosmicRecipeSettings ? expCfg.MinimumStepsBeforeMiracle : (int)config.ExpertMinimumStepsBeforeMiracle : P.Config.StandardMMSteps;
                    MMSet useMMWhen = SolverIs(config, "expert") ? expCfg.OverrideCosmicRecipeSettings ? expCfg.UseMMWhen : config.expertUseMMWhen : MMSet.Steps;

                    if (expCfg.OverrideCosmicRecipeSettings && SolverIs(config, "expert"))
                    {
                        ImGui.TextWrapped(CraftingStrings.TheseSettingsAreOverriddenByYourCurrent);
                        ImGui.BeginDisabled();
                    }

                    ImGui.PushItemWidth(100);
                    if (ExpertSettingsUI.SliderIntWithIcons("MaxMaterialMiracles", ref maxMiracles, 0, 3, $"{(SolverIs(config, "expert") ? "[ex] " : "")}Max [s!MaterialMiracle] uses"))
                    {
                        if (SolverIs(config, "expert"))
                        {
                            if (expCfg.OverrideCosmicRecipeSettings)
                                expCfg.MaxMaterialMiracleUses = maxMiracles;
                            else
                                config.expertMaxMaterialMiracleUses = (uint)maxMiracles;
                        }
                        else
                            P.Config.MaxMaterialMiracles = maxMiracles;
                        changed = true;
                    }
                    ImGui.PopItemWidth();

                    if (expCfg.OverrideCosmicRecipeSettings && SolverIs(config, "expert")) ImGui.EndDisabled();
                    var mmNote = "To change Raphael solver usage, go to Settings > Raphael Solver Settings.";
                    if (SolverIs(config, "expert"))
                        ImGuiComponents.HelpMarker(string.Format(CraftingStrings.ThisSettingOnlyAppliesToTheExpert, mmNote));
                    if (SolverIs(config, "standard"))
                        ImGuiComponents.HelpMarker(string.Format(CraftingStrings.ThisWillSwitchTheStandardRecipeSolver, mmNote));

                    if (expCfg.OverrideCosmicRecipeSettings && SolverIs(config, "expert")) ImGui.BeginDisabled();

                    if (maxMiracles > 0)
                    {
                        if (SolverIs(config, "expert"))
                        {
                            ImGui.PushItemWidth(wideItem);
                            if (ImGui.BeginCombo("##mmSet", expCfg.GetMMSet(useMMWhen)))
                            {
                                foreach (MMSet x in Enum.GetValues<MMSet>())
                                {
                                    if (ImGui.Selectable(expCfg.GetMMSet(x)))
                                    {
                                        if (expCfg.OverrideCosmicRecipeSettings)
                                            expCfg.UseMMWhen = x;
                                        else
                                            config.expertUseMMWhen = x;
                                        changed = true;
                                    }
                                }
                                ImGui.EndCombo();
                            }
                            ImGui.PopItemWidth();
                            ImGui.SameLine(0.0f, 4.0f);
                            ExpertSettingsUI.DrawIconText(CraftingStrings.ExWhenToStart);
                        }
                        else
                            ImGui.Text(CraftingStrings.UseAfterThisManySteps);

                        if ((SolverIs(config, "expert") && useMMWhen == MMSet.Steps) || SolverIs(config, "standard"))
                        {
                            ImGui.PushItemWidth(wideItem);
                            if (ImGui.SliderInt($"###MaterialMiracleSlider", ref delayMatMiracle, 0, 20))
                            {
                                if (SolverIs(config, "expert"))
                                {
                                    if (expCfg.OverrideCosmicRecipeSettings)
                                        expCfg.MinimumStepsBeforeMiracle = delayMatMiracle;
                                    else
                                        config.expertMinimumStepsBeforeMiracle = (uint)delayMatMiracle;
                                }
                                else
                                    P.Config.MinimumStepsBeforeMiracle = delayMatMiracle;
                                changed = true;
                            }
                            ImGui.PopItemWidth();
                            if (SolverIs(config, "expert"))
                            {
                                ImGui.SameLine(0.0f, 4.0f);
                                ExpertSettingsUI.DrawIconText(CraftingStrings.ExNumberOfSteps);
                            }
                        }
                    }
                    if (expCfg.OverrideCosmicRecipeSettings && SolverIs(config, "expert")) ImGui.EndDisabled();
                }

                // todo: should this set the raph setting, not just tell users where to set it?
                if (Crafting.SteadyHandCharges() > 0)
                {
                    if (expertRecipe && SolverIs(config, "expert"))
                    {
                        int maxSteady = expCfg.OverrideCosmicRecipeSettings ? expCfg.MaxSteadyUses : (int)config.ExpertMaxSteadyUses;

                        ImGui.PushItemWidth(100);
                        if (expCfg.OverrideCosmicRecipeSettings && SolverIs(config, "expert"))
                        {
                            ImGui.TextWrapped(CraftingStrings.ThisSettingIsOverriddenByYourCurrent);
                            ImGui.BeginDisabled();
                        }
                        if (ExpertSettingsUI.SliderIntWithIcons("MaxSteadyUses", ref maxSteady, 0, 2, CraftingStrings.ExMaxSSteadyHandUses))
                        {
                            if (expCfg.OverrideCosmicRecipeSettings)
                                expCfg.MaxSteadyUses = maxSteady;
                            else
                                config.expertMaxSteadyUses = (uint)maxSteady;
                            changed = true;
                        }
                        ImGui.PopItemWidth();
                        if (expCfg.OverrideCosmicRecipeSettings) ImGui.EndDisabled();
                        ImGuiComponents.HelpMarker(CraftingStrings.ThisSettingOnlyAppliesToTheExpert2);
                    }
                    else if (config.SolverIsRaph || config.SolverIsStandard)
                    {
                        ImGui.TextWrapped(string.Format(CraftingStrings.ThisMissionSupportsXToConfigureIts, Skills.SteadyHand.NameOfAction()));
                    }
                }

                ImGui.Spacing();

                if (SimpleTweaks.IsFocusTweakEnabled())
                {
                    ImGuiEx.TextWrapped(Theme.Danger, string.Format(CraftingStrings.WarningYouHaveTheAutoFocusRecipe));
                }

                if (Endurance.RecipeID == 0)
                {
                    return;
                }

                changed |= config.Draw(Endurance.RecipeID, compact);

                if (changed)
                {
                    P.Config.RecipeConfigs[Endurance.RecipeID] = config;
                    P.Config.Save();
                }

            }
            catch { }
        }
    }
}
