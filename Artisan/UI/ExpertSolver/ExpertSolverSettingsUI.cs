using Artisan.CraftingLogic.CraftData;
using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using PunishLib.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;
using static Artisan.CraftingLogic.Solvers.ExpertSolverSettings;
using static Artisan.RawInformation.AddonExtensions;

namespace Artisan.UI;

internal class ExpertSolverSettingsUI
{
    public IDalamudTextureWrap? expertIcon;

    public enum SkillIconID
    {
        BasicSynthesis = 1501,
        CarefulSynthesis = 1986,
        RapidSynthesis = 1988,
        Groundwork = 1518,
        IntensiveSynthesis = 1514,
        PrudentSynthesis = 1520,
        MuscleMemory = 1994,

        BasicTouch = 1502,
        StandardTouch = 1516,
        AdvancedTouch = 1519,
        HastyTouch = 1989,
        PreparatoryTouch = 1507,
        PreciseTouch = 1524,
        PrudentTouch = 1535,
        TrainedFinesse = 1997,
        Reflect = 1982,
        RefinedTouch = 1522,
        DaringTouch = 1998,

        ByregotsBlessing = 1975,
        TrainedEye = 1981,
        DelicateSynthesis = 1503,

        Veneration = 1995,
        Innovation = 1987,
        GreatStrides = 1955,
        TricksOfTrade = 1990,
        MastersMend = 1952,
        Manipulation = 1985,
        WasteNot = 1992,
        WasteNot2 = 1993,
        Observe = 1954,
        CarefulObservation = 1984,
        FinalAppraisal = 1983,
        HeartAndSoul = 1996,
        QuickInnovation = 1999,
        ImmaculateMend = 1950,
        TrainedPerfection = 1926,

        MaterialMiracle = 61277,
        SteadyHand = 1953,
    }

    public Dictionary<string, Vector4> ConditionColors = new()
    {
        { "Normal",    new(1.000f, 1.000f, 1.000f, 1f) },
        { "Centered",  new(0.949f, 0.863f, 0.137f, 1f) },
        { "Sturdy",    new(0.153f, 0.718f, 0.871f, 1f) },
        { "Pliant",    new(0.043f, 0.831f, 0.043f, 1f) },
        { "Malleable", new(0.200f, 0.400f, 1.000f, 1f) },
        { "Primed",    new(0.769f, 0.220f, 0.984f, 1f) },
        { "Good",      new(1.000f, 0.353f, 0.408f, 1f) },
        { "Good Omen", new(1.000f, 0.843f, 0.722f, 1f) },
        { "Robust",    new(0.373f, 0.773f, 1.000f, 1f) },
        { "Excellent", new(0.992f, 0.820f, 1.000f, 1f) },
    };

    public ExpertSolverSettingsUI()
    {
        var tex = Svc.PluginInterface.UiBuilder.LoadUld("ui/uld/RecipeNoteBook.uld");
        expertIcon = tex?.LoadTexturePart("ui/uld/RecipeNoteBook_hr1.tex", 14);
    }

    public bool DrawGeneralSettings(ExpertSolverSettings s)
    {
        bool changed = false;

        ImGui.PushItemWidth(250);
        changed |= SliderIntWithIcons("ImmacMissingDura", ref s.ImmacMissingDura, 30, 80, ExpertSolverStrings.PrioritizeSImmaculateMendWhenMissingThisMuch, [DurabilityString.ToLower()]);

        ImGui.PushItemWidth(250);
        changed |= SliderIntWithIcons("ManipClipTurns", ref s.ManipClipTurns, 0, 10, ExpertSolverStrings.ReUpSManipulationWithThisMany);

        ImGui.Dummy(new Vector2(0, 5f));
        DrawIconText(ExpertSolverStrings.UseSTrainedPerfectionOn);
        HelpMarkerWithIcons([ExpertSolverStrings.TheLateOptionWillTryToUse, ExpertSolverStrings.EitherActionDefaultsToSGroundworkOn], [ConditionString.ToLower()]);
        ImGui.PushItemWidth(400);
        if (ImGui.BeginCombo("##midUseTPSetting", s.GetMidUseTPSettingName(s.MidUseTP)))
        {
            foreach (MidUseTPSetting x in Enum.GetValues<MidUseTPSetting>())
            {
                if (ImGui.Selectable(s.GetMidUseTPSettingName(x)))
                {
                    s.MidUseTP = x;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        if (s.MidUseTP != MidUseTPSetting.MidUseTPDuringQuality)
        {
            ImGui.PushItemWidth(150);
            changed |= SliderIntWithIcons("MidMaxBaitStepsForTP", ref s.MidMaxBaitStepsForTP, 0, 5, ExpertSolverStrings.SObserveThisManyTimesForBetter, [ConditionString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.LooksForCMalleableForSGroundwork, ExpertSolverStrings.LooksForCGoodOrCPliant]);
        }

        ImGui.Dummy(new Vector2(0, 5f));
        SettingsSearch.Row(ExpertSolverStrings.IshgardianRestoration, heading: true);
        ImGui.TextWrapped(ExpertSolverStrings.IshgardianRestoration);
        ImGui.Indent();
        changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.MaxOutIshgardRestorationRecipesInsteadOf, ref s.MaxIshgardRecipes);
        ImGuiComponents.HelpMarker(ExpertSolverStrings.ThisWillTryToMaximiseQualityTo);
        ImGui.Unindent();

        SettingsSearch.Row(CommonStrings.CosmicExploration, heading: true);
        ImGui.TextWrapped(CommonStrings.CosmicExploration);
        ImGui.Indent();
        changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.MaxOutCosmicExplorationRecipesInsteadOf, ref s.MaxCosmicRecipes);
        changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.OverridePerRecipeCosmicExplorationSettings + "###overrideCosmic", ref s.OverrideCosmicRecipeSettings);
        ImGuiComponents.HelpMarker(ExpertSolverStrings.ByDefaultCosmicExplorationSettingsAreTracked);
        ImGui.Indent();
        if (!s.OverrideCosmicRecipeSettings) ImGui.BeginDisabled();
        ImGui.Dummy(new Vector2(0, 2f));
        DrawIconText(ExpertSolverStrings.SMaterialMiracleUsage);
        ImGui.Indent();
        ImGui.PushItemWidth(250);
        changed |= SliderIntWithIcons("MaxMaterialMiracleUses", ref s.MaxMaterialMiracleUses, 0, 3, ExpertSolverStrings.MaxUsesPerCraft);
        ImGuiComponents.HelpMarker(ExpertSolverStrings.IfBeingUsedMoreThanOnceThe);
        if (s.MaxMaterialMiracleUses > 0)
        {
            ImGui.PushItemWidth(250);
            SettingsSearch.Row(ExpertSolverStrings.WhenToStart);
            if (ImGui.BeginCombo(ExpertSolverStrings.WhenToStart + "##mmSet", s.GetMMSet(s.UseMMWhen)))
            {
                foreach (MMSet x in Enum.GetValues<MMSet>())
                {
                    if (ImGui.Selectable(s.GetMMSet(x)))
                    {
                        s.UseMMWhen = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (s.UseMMWhen == MMSet.Steps)
            {
                ImGui.PushItemWidth(250);
                changed |= SliderIntWithIcons("MinimumStepsBeforeMiracle", ref s.MinimumStepsBeforeMiracle, 0, 20, ExpertSolverStrings.NumberOfSteps);
            }
        }
        ImGui.Unindent();

        ImGui.Dummy(new Vector2(0, 5f));
        ImGui.PushItemWidth(250);
        changed |= SliderIntWithIcons("MaxSteadyUses", ref s.MaxSteadyUses, 0, 2, CommonStrings.MaxSSteadyHandUsesPerCraft);
        HelpMarkerWithIcons([ExpertSolverStrings.SSteadyHandWillBeUsedASAPTo, ExpertSolverStrings.SetTo0ToDisable]);
        if (!s.OverrideCosmicRecipeSettings) ImGui.EndDisabled();
        ImGui.Unindent();
        ImGui.Unindent();

        return changed;
    }

    public bool DrawOpenerSettings(ExpertSolverSettings s)
    {
        bool changed = false;
        try
        {
            SettingsSearch.Row(ExpertSolverStrings.OpenerAction);
            ImGui.TextWrapped(ExpertSolverStrings.OpenerAction);
            ImGui.PushItemWidth(400);
            if (ImGui.BeginCombo("##OpenerAction", s.GetOpenerSet(s.OpenerAction)))
            {
                foreach (OpenerSet x in Enum.GetValues<OpenerSet>())
                {
                    if (ImGui.Selectable(s.GetOpenerSet(x)))
                    {
                        s.OpenerAction = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            if (s.OpenerAction != OpenerSet.MuMe)
            {
                ImGui.Dummy(new Vector2(0, 5f));
                changed |= CheckboxWithIcons("ReflectQuickInno", ref s.ReflectQuickInno, ExpertSolverStrings.UseSQuickInnovationBeforeSReflect);
            }

            if (s.OpenerAction != OpenerSet.Reflect)
            {
                ImGui.Dummy(new Vector2(0, 5f));
                DrawIconText(ExpertSolverStrings.WhileTheSMuscleMemoryBuffIsActive);
                ImGui.Indent();
                changed |= CheckboxWithIcons("MuMeIntensiveGood", ref s.MuMeIntensiveGood, ExpertSolverStrings.WhenCGoodPrioritizeSIntensiveSynthesis400);
                changed |= CheckboxWithIcons("MuMeIntensiveMalleable", ref s.MuMeIntensiveMalleable, ExpertSolverStrings.WhenCMalleableUseSHeartAndSoulS);
                changed |= CheckboxWithIcons("MuMePrimedManip", ref s.MuMePrimedManip, ExpertSolverStrings.WhenCPrimedAndSVenerationIs);
                HelpMarkerWithIcons(ExpertSolverStrings.IfThisIsDisabledSManipulationWill);
                changed |= CheckboxWithIcons("MuMeAllowObserve", ref s.MuMeAllowObserve, ExpertSolverStrings.WhenCNormalOrOtherIrrelevantX, [ConditionString.ToLower()]);
                HelpMarkerWithIcons(ExpertSolverStrings.ThisSavesXAtTheCostOf, [DurabilityString.ToLower()]);
                changed |= CheckboxWithIcons("MuMeIntensiveLastResort", ref s.MuMeIntensiveLastResort, ExpertSolverStrings.When1StepLeftOnSMuscleMemory);
                HelpMarkerWithIcons(ExpertSolverStrings.SRapidSynthesisWillStillBeUsedIf);

                ImGui.Dummy(new Vector2(0, 5f));
                DrawIconText(ExpertSolverStrings.UseTheseSkillsOnlyIfSMuscleMemory);
                ImGuiComponents.HelpMarker(string.Format(ExpertSolverStrings.TheSolverWillStillOnlyUseThese, ConditionString.ToLower()));
                // these have a minimum of 1 to avoid using a buff on the final turn of MuMe
                ImGui.PushItemWidth(250);
                SliderIntWithIcons("MuMeMinStepsForManip", ref s.MuMeMinStepsForManip, 1, 5, ExpertSolverStrings.SManipulation);
                ImGui.PushItemWidth(250);
                SliderIntWithIcons("MuMeMinStepsForVene", ref s.MuMeMinStepsForVene, 1, 5, ExpertSolverStrings.SVeneration);
                ImGui.Unindent();
            }
        }
        catch (Exception ex)
        {
            ex.Log();
        }
        return changed;
    }

    public bool DrawPreQualitySettings(ExpertSolverSettings s)
    {
        bool changed = false;
        try
        {
            ImGuiEx.TextWrapped(Theme.Readable(ImGuiColors.DalamudYellow), string.Format(ExpertSolverStrings.TheseSettingsApplyAfterTheOpenerBut, Buffs.InnerQuiet.NameOfBuff()));

            // Pre-quality dura/CP settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row(CommonStrings.General, heading: true);
            ImGui.TextWrapped(CommonStrings.General);
            ImGui.Indent();

            changed |= CheckboxWithIcons("MidBaitPliantWithObservePreQuality", ref s.MidBaitPliantWithObservePreQuality, ExpertSolverStrings.WhenXIsCriticalUseSObserve, [DurabilityString.ToLower(), ConditionString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.FishesForCPliantAndCPrimed, ExpertSolverStrings.IfDisabledSManipulationWillBeUsed], [ConditionString.ToLower()]);

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.UseSManipulationDuringCPrimed);
            ImGui.PushItemWidth(400);
            if (ImGui.BeginCombo("##PQPrimedManip", s.GetPQPrimedManipSet(s.PQPrimedManip)))
            {
                foreach (PQPrimedManipSet x in Enum.GetValues<PQPrimedManipSet>())
                {
                    if (ImGui.Selectable(s.GetPQPrimedManipSet(x)))
                    {
                        s.PQPrimedManip = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.UseSWasteNot);
            ImGui.PushItemWidth(300);
            if (ImGui.BeginCombo("##PQWasteNot", s.GetPQWasteNotSet(s.PQWasteNot)))
            {
                foreach (PQWasteNotSet x in Enum.GetValues<PQWasteNotSet>())
                {
                    if (ImGui.Selectable(s.GetPQWasteNotSet(x)))
                    {
                        s.PQWasteNot = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (s.PQWasteNot != PQWasteNotSet.Never)
            {
                ImGui.Indent();
                ImGui.PushItemWidth(250);
                changed |= SliderIntWithIcons("PQWasteNotMaxIQ", ref s.PQWasteNotMaxIQ, 0, 9, ExpertSolverStrings.OnlyAtXXStacks, [Buffs.InnerQuiet.NameOfBuff()]);
                ImGui.Unindent();
            }

            ImGui.Unindent();

            // Pre-quality progress settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row($"{ProgressString}", heading: true);
            ImGui.TextWrapped($"{ProgressString}");
            ImGui.Indent();
            DrawIconText(ExpertSolverStrings.EnsureXIsFinished, [ProgressString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.NormallyTheSolverWillUseEachX, ExpertSolverStrings.UnderSInnovationAtMaxXStacks, ExpertSolverStrings.UseThisSettingToEnsureXFinishes], [ConditionString.ToLower(), ProgressString.ToLower(), QualityString.ToLower(), Buffs.InnerQuiet.NameOfBuff()]);
            ImGui.PushItemWidth(400);
            if (ImGui.BeginCombo("##whenToForceProgressSetting", s.GetWhenToForceProgressSettingName(s.WhenToForceProgress)))
            {
                foreach (WhenToForceProgressSetting x in Enum.GetValues<WhenToForceProgressSetting>())
                {
                    if (ImGui.Selectable(s.GetWhenToForceProgressSettingName(x)))
                    {
                        s.WhenToForceProgress = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (s.WhenToForceProgress != WhenToForceProgressSetting.WhenToForceProgressNever)
            {
                ImGui.Dummy(new Vector2(0, 3f));
                ImGui.Indent();
                changed |= CheckboxWithIcons("ForceProgressVene", ref s.ForceProgressVene, ExpertSolverStrings.UseSVenerationWhenForcingXWith, [ProgressString.ToLower()]);
                DrawIconText(ExpertSolverStrings.WhenForcingXSObserveThisMany, [ConditionString.ToLower(), ProgressString.ToLower()]);
                HelpMarkerWithIcons(ExpertSolverStrings.LooksForCCenteredCSturdyC);
                ImGui.PushItemWidth(250);
                SettingsSearch.Row(ExpertSolverStrings.N1ForNoLimit0ToDisable);
                changed |= ImGui.SliderInt(ExpertSolverStrings.N1ForNoLimit0ToDisable + "##ForceProgressMaxBait", ref s.ForceProgressMaxBait, -1, 10);
                ImGui.Unindent();
            }

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.WhenXStartsToRunLowAnd, [DurabilityString.ToLower()]);
            ImGui.PushItemWidth(400);
            if (ImGui.BeginCombo("##midKeepHighDuraSetting", s.GetMidKeepHighDuraSettingName(s.MidKeepHighDura)))
            {
                foreach (MidKeepHighDuraSetting x in Enum.GetValues<MidKeepHighDuraSetting>())
                {
                    if (ImGui.Selectable(s.GetMidKeepHighDuraSettingName(x)))
                    {
                        s.MidKeepHighDura = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.WhenCGoodAndStillWorkingOn, [ProgressString.ToLower()]);
            HelpMarkerWithIcons(ExpertSolverStrings.IfDisabledCGoodWillBeUsed, [ProgressString.ToLower()]);
            if (ImGui.BeginCombo("##midAllowIntensiveSetting", s.GetMidAllowIntensiveSettingName(s.MidAllowIntensive)))
            {
                foreach (MidAllowIntensiveSetting x in Enum.GetValues<MidAllowIntensiveSetting>())
                {
                    if (ImGui.Selectable(s.GetMidAllowIntensiveSettingName(x)))
                    {
                        s.MidAllowIntensive = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.Dummy(new Vector2(0, 5f));
            changed |= CheckboxWithIcons("MidAllowVenerationGoodOmen", ref s.MidAllowVenerationGoodOmen, ExpertSolverStrings.UseSVenerationDuringCGoodOmenWith, [ProgressString.ToLower()]);
            HelpMarkerWithIcons(ExpertSolverStrings.SpecificallyIfTheUpcomingCGoodSteps, [ProgressString.ToLower()]);
            ImGui.Unindent();

            // Pre-quality Inner Quiet settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row($"{Buffs.InnerQuiet.NameOfBuff()}", heading: true);
            ImGui.TextWrapped($"{Buffs.InnerQuiet.NameOfBuff()}");
            ImGui.Indent();
            DrawIconText(ExpertSolverStrings.WhenCGoodUseSPreciseTouch);
            ImGui.PushItemWidth(300);
            if (ImGui.BeginCombo("##PQGoodPrecise", s.GetPQGoodPreciseSet(s.PQGoodPrecise)))
            {
                foreach (PQGoodPreciseSet x in Enum.GetValues<PQGoodPreciseSet>())
                {
                    if (ImGui.Selectable(s.GetPQGoodPreciseSet(x)))
                    {
                        s.PQGoodPrecise = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.UseSHeartAndSoulToForceSPreciseTouch);
            ImGui.Indent();
            changed |= CheckboxWithIcons("MidAllowSturdyPreсise", ref s.MidAllowSturdyPreсise, ExpertSolverStrings.WhenCSturdyCRobust);
            ImGui.PushItemWidth(250);
            changed |= SliderIntWithIcons("MidMinIQForHSPrecise", ref s.MidMinIQForHSPrecise, 0, 10, ExpertSolverStrings.AtThisManyXStacks10To, [Buffs.InnerQuiet.NameOfBuff()]);
            ImGui.Unindent();

            ImGui.Dummy(new Vector2(0, 5f));
            changed |= CheckboxWithIcons("PQAdvancedCombo", ref s.PQAdvancedCombo, ExpertSolverStrings.PreferSObserveSAdvancedTouchOverS);

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.UseSHastyTouchAndSDaringTouch);
            ImGui.Indent();
            changed |= CheckboxWithIcons("MidAllowCenteredHasty", ref s.MidAllowCenteredHasty, ExpertSolverStrings.WhenCCentered85Success10X, [DurabilityString.ToLower()]);
            changed |= CheckboxWithIcons("MidAllowSturdyHasty", ref s.MidAllowSturdyHasty, ExpertSolverStrings.WhenCSturdyCRobust60Success, [DurabilityString.ToLower()]);
            ImGui.Unindent();

            ImGui.Unindent();

            // Pre-quality quality settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row($"{QualityString}", heading: true);
            ImGui.TextWrapped($"{QualityString}");
            ImGui.Indent();

            DrawIconText(ExpertSolverStrings.UseSInnovationWithXXStacks, [Buffs.InnerQuiet.NameOfBuff()]);
            ImGui.Indent();
            ImGui.PushItemWidth(250);
            changed |= SliderIntWithIcons("PQPrimedInnoIQ", ref s.PQPrimedInnoIQ, 0, 10, ExpertSolverStrings.OnCPrimed);
            ImGui.PushItemWidth(250);
            changed |= SliderIntWithIcons("PQOtherInnoIQ", ref s.PQOtherInnoIQ, 0, 10, ExpertSolverStrings.OnAnyOtherX, [ConditionString.ToLower()]);
            ImGui.Unindent();

            ImGui.Unindent();
        }
        catch (Exception ex)
        {
            ex.Log();
        }
        return changed;
    }

    public bool DrawQualitySettings(ExpertSolverSettings s)
    {
        bool changed = false;
        try
        {
            ImGuiEx.TextWrapped(Theme.Readable(ImGuiColors.DalamudYellow), string.Format(ExpertSolverStrings.TheseSettingsApplyAfterReachingMaxX, Buffs.InnerQuiet.NameOfBuff()));

            // Mid-quality dura/CP settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row(CommonStrings.General, heading: true);
            ImGui.TextWrapped(CommonStrings.General);
            ImGui.Indent();
            changed |= CheckboxWithIcons("MidBaitPliantWithObserveAfterIQ", ref s.MidBaitPliantWithObserveAfterIQ, ExpertSolverStrings.WhenXIsVeryLowUseS, [DurabilityString.ToLower(), ConditionString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.FishesForCPliantAndPossiblyC, ExpertSolverStrings.IfDisabledActionsThatRestoreOrRequire], [DurabilityString.ToLower(), ConditionString.ToLower()]);
            changed |= CheckboxWithIcons("MidPrimedManipAfterIQ", ref s.MidPrimedManipAfterIQ, ExpertSolverStrings.UseSManipulationDuringCPrimedIf, [DurabilityString.ToLower()]);
            changed |= CheckboxWithIcons("MidObserveGoodOmenForTricks", ref s.MidObserveGoodOmenForTricks, ExpertSolverStrings.OnCGoodOmenPrioritizeSObserveS);
            HelpMarkerWithIcons([ExpertSolverStrings.IfDisabledTheSolverWillPrioritizeA, ExpertSolverStrings.EnablingThisOptionIsGenerallyMoreEfficient], [ProgressString.ToLower(), QualityString.ToLower()]);
            ImGui.Unindent();

            // Mid-quality progress settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row($"{ProgressString}", heading: true);
            ImGui.TextWrapped($"{ProgressString}");
            ImGui.Indent();
            changed |= CheckboxWithIcons("MidAllowVenerationAfterIQ", ref s.MidAllowVenerationAfterIQ, ExpertSolverStrings.UseSVenerationWithLargeXDeficit, [ProgressString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.SpecificallyIfASingleSIntensiveSynthesis, ExpertSolverStrings.OverriddenByThePrioritizeXSettingIf], [ProgressString.ToLower()]);
            ImGui.Unindent();

            // Mid-quality action settings
            ImGui.Dummy(new Vector2(0, 5f));
            SettingsSearch.Row($"{QualityString}", heading: true);
            ImGui.TextWrapped($"{QualityString}");
            ImGui.Indent();

            DrawIconText(ExpertSolverStrings.UseSPreparatoryTouch);
            ImGui.Indent();
            changed |= CheckboxWithIcons("MidAllowGoodPrep", ref s.MidAllowGoodPrep, ExpertSolverStrings.UnderCGoodSInnovationSGreatStrides);
            HelpMarkerWithIcons(ExpertSolverStrings.LessEfficientThanSPreciseTouchDespiteThe);
            changed |= CheckboxWithIcons("MidAllowSturdyPrep", ref s.MidAllowSturdyPrep, ExpertSolverStrings.UnderCSturdyCRobustSInnovation);
            ImGui.Unindent();

            ImGui.Dummy(new Vector2(0, 5f));
            changed |= CheckboxWithIcons("MidGSBeforeInno", ref s.MidGSBeforeInno, ExpertSolverStrings.UseSGreatStridesBeforeNonFinisherX, [QualityString.ToLower()]);
            HelpMarkerWithIcons([ExpertSolverStrings.ExSInnovationSObserveSAdvancedTouch, ExpertSolverStrings.EnablingThisUsesMoreCPButLess], [DurabilityString.ToLower()]);

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.WhenCGoodAndOnlySGreatStrides);
            HelpMarkerWithIcons([ExpertSolverStrings.FreeSPreparatoryTouchRefersToS, ExpertSolverStrings.SavingSQuickInnovationForAnEmergencyS], [QualityString]);
            ImGui.PushItemWidth(350);
            if (ImGui.BeginCombo("##midAllowQuickInnoGoodSetting", s.GetQQuickInnoGoodSet(s.QQuickInnoGood)))
            {
                foreach (QQuickInnoGoodSet x in Enum.GetValues<QQuickInnoGoodSet>())
                {
                    if (ImGui.Selectable(s.GetQQuickInnoGoodSet(x)))
                    {
                        s.QQuickInnoGood = x;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            ImGui.Unindent();
        }
        catch (Exception ex)
        {
            ex.Log();
        }
        return changed;
    }

    public bool DrawFinisherSettings(ExpertSolverSettings s)
    {
        bool changed = false;
        try
        {
            ImGuiEx.TextWrapped(Theme.Readable(ImGuiColors.DalamudYellow), string.Format(ExpertSolverStrings.TheseSettingsApplyWhenCloseToMax, QualityString.ToLower()));

            ImGui.Dummy(new Vector2(0, 5f));
            DrawIconText(ExpertSolverStrings.UseSCarefulObservationToTryAndProc);
            ImGui.Indent();
            changed |= CheckboxWithIcons("FinisherBaitGoodByregot", ref s.FinisherBaitGoodByregot, ExpertSolverStrings.ForSByregotsBlessingAsAMakeshiftS);
            HelpMarkerWithIcons(ExpertSolverStrings.InvokedWhenSGreatStridesSByregotsBlessingWould);
            changed |= CheckboxWithIcons("EmergencyCPBaitGood", ref s.EmergencyCPBaitGood, ExpertSolverStrings.ForSTricksOfTradeIfReallyLowOn);
            HelpMarkerWithIcons(ExpertSolverStrings.InvokedWhenTotallyOutOfOtherOptions, [QualityString.ToLower()]);
            ImGui.Unindent();

            ImGui.Dummy(new Vector2(0, 5f));
            changed |= CheckboxWithIcons("FinisherUseQuickInno", ref s.FinisherUseQuickInno, ExpertSolverStrings.UseSQuickInnovationToFinishWhenLow);
            HelpMarkerWithIcons(ExpertSolverStrings.WhenTheresNotEnoughCPToUse, [QualityString.ToLower()]);
            changed |= CheckboxWithIcons("RapidSynthYoloAllowed", ref s.RapidSynthYoloAllowed, ExpertSolverStrings.AllowFinishingWithSRapidSynthesisWhenOut);
            ImGuiComponents.HelpMarker(string.Format(ExpertSolverStrings.IfDisabledTheSolverWillDoNothing, DurabilityString.ToLower()));
        }
        catch (Exception ex)
        {
            ex.Log();
        }
        return changed;
    }

    public bool DrawAllSettings(ExpertSolverSettings s, bool startOpen)
    {
        bool changed = false;

        ImGuiTreeNodeFlags flags = startOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (SettingsSearch.Header(CommonStrings.General, flags))
        {
            ImGui.Dummy(new Vector2(0, 5f));
            changed |= DrawGeneralSettings(s);
            ImGui.Dummy(new Vector2(0, 5f));
        }
        if (SettingsSearch.Header(ExpertSolverStrings.Opener, flags))
        {
            ImGui.Dummy(new Vector2(0, 5f));
            changed |= DrawOpenerSettings(s);
            ImGui.Dummy(new Vector2(0, 5f));
        }

        if (SettingsSearch.Header(string.Format(ExpertSolverStrings.MainRotationPreXPhase, QualityString), flags))
        {
            ImGui.Dummy(new Vector2(0, 5f));
            changed |= DrawPreQualitySettings(s);
            ImGui.Dummy(new Vector2(0, 5f));
        }

        if (SettingsSearch.Header(string.Format(ExpertSolverStrings.MainRotationXPhase, QualityString), flags))
        {
            ImGui.Dummy(new Vector2(0, 5f));
            changed |= DrawQualitySettings(s);
            ImGui.Dummy(new Vector2(0, 5f));
        }

        if (SettingsSearch.Header(ExpertSolverStrings.Finisher, flags))
        {
            ImGui.Dummy(new Vector2(0, 5f));
            changed |= DrawFinisherSettings(s);
        }

#if DEBUG
        ImGui.Dummy(new Vector2(0, 5f));
        changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.DEBUGObserveOnly + "###debugObserve", ref s.DebugObserveOnly);
        HelpMarkerWithIcons(ExpertSolverStrings.CAUTIONWillOnlySpamSObserveAnd);
        changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.DEBUGInnovationOnly + "###debugInnovate", ref s.DebugInnovateOnly);
        HelpMarkerWithIcons(ExpertSolverStrings.CAUTIONWillOnlySpamSInnovationTo);
#endif

        return changed;
    }

    public bool DrawGlobalSettings(ExpertSolverSettings s)
    {
        bool changed = false;
        try
        {
            ImGui.TextWrapped(ExpertSolverStrings.TheExpertRecipeSolverIsNotAn);
            if (expertIcon != null)
            {
                ImGui.TextWrapped(ExpertSolverStrings.ThisSolverOnlyAppliesToRecipesWith);
                ImGui.SameLine();
                ImGui.Image(expertIcon.Handle, expertIcon.Size, new Vector2(0, 0), new Vector2(1, 1), new Vector4(0.94f, 0.57f, 0f, 1f));
                ImGui.SameLine();
                ImGui.TextWrapped(ExpertSolverStrings.IconInTheCraftingLog);
            }

            ImGui.Dummy(new Vector2(0, 5f));
            // Not one of the tuned rules below, so it stays out from behind the acknowledgement
            SettingsSearch.Row(SettingsStrings.ExpertSolverLookahead);
            changed |= Widgets.ToggleSwitchLabeled(SettingsStrings.ExpertSolverLookahead, ref P.Config.ExpertSolverLookahead);
            ImGuiComponents.HelpMarker(SettingsStrings.ExpertSolverLookaheadHelp);

            ImGui.Dummy(new Vector2(0, 5f));
            ImGuiEx.TextWrapped(Theme.Readable(ImGuiColors.DalamudYellow), ExpertSolverStrings.IMPORTANTTheseSettingsHaveBeenSelectedFor);
            if (Widgets.ToggleSwitchLabeled(ExpertSolverStrings.IUnderstandLetMeIn, ref P.Config.AcknowledgeExpertSettings))
            {
                P.Config.Save();
            }

            ImGui.Dummy(new Vector2(0, 5f));

            if (P.Config.AcknowledgeExpertSettings)
            {
                ImGui.Indent();
                changed |= DrawAllSettings(s, false);
                ImGui.Unindent();

                ImGui.Indent();
                SettingsSearch.Row(CommonStrings.ExpertProfiles, heading: true);
                ImGui.TextWrapped(CommonStrings.ExpertProfiles);
                ImGui.Indent();
                changed |= Widgets.ToggleSwitchLabeled(ExpertSolverStrings.UseExpertSolverProfiles, ref s.EnableExpertProfiles);
                ImGuiComponents.HelpMarker(ExpertSolverStrings.ProfilesLetYouSetDifferentExpertSolver);

                if (s.EnableExpertProfiles)
                {
                    if (IconButtons.IconTextButton(FontAwesomeIcon.ExternalLinkAlt, "Create/Edit Expert Solver Profiles"))
                    {
                        P.PluginUi.OpenWindow = OpenWindow.ExpertProfiles;
                    }
                }
                ImGui.Unindent();

                ImGui.Dummy(new Vector2(0, 5f));
                SettingsSearch.Row(ExpertSolverStrings.ResetExpertSolverSettingsToDefault);
                if (ImGuiEx.ButtonCtrl(ExpertSolverStrings.ResetExpertSolverSettingsToDefault))
                {
                    P.Config.ExpertSolverConfig = new();
                    changed |= true;
                }

                ImGui.Dummy(new Vector2(0, 10f));
                ImGui.Unindent();
            }

            return changed;
        }
        catch { }
        return changed;
    }

    /// <summary>
    /// Custom HelpMarker that supports skill icons and colorful condition dots.
    /// </summary>
    /// <param name="str">The helpText string with custom markup.</param>
    /// <param name="args">Substitution strings for the helpText string.</param>
    public void HelpMarkerWithIcons(string str, object[]? args = null) => HelpMarkerWithIcons([str], args);

    /// <summary>
    /// Custom HelpMarker that supports skill icons and colorful condition dots.
    /// </summary>
    /// <param name="lines">An Array of helpText strings with custom markup.</param>
    /// <param name="args">Substitution strings for each helpText string.</param>
    public void HelpMarkerWithIcons(string[] lines, object[]? args = null)
    {
        if (args == null)
            args = [];

        ImGui.SameLine();

        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextDisabled(FontAwesomeIcon.InfoCircle.ToIconString());

        if (ImGui.IsItemHovered())
        {
            using (ImRaii.Tooltip())
            {
                foreach (string str in lines)
                    DrawIconText(str, args, searchable: false);
            }
        }
    }

    /// <summary>
    /// Custom ImGui.Checkbox that supports skill icons and colorful condition dots in its label.
    /// </summary>
    /// <param name="ID">A unique ID for the checkbox.</param>
    /// <param name="val">The boolean setting to attach to the checkbox.</param>
    /// <param name="str">The string with custom markup for the checkbox's label.</param>
    /// <param name="args">Substitution strings for the checkbox's label.</param>
    public bool CheckboxWithIcons(string ID, ref bool val, string str, object[]? args = null)
    {
        if (args == null)
            args = [];

        bool changed = false;

        SettingsSearch.Row(PlainText(String.Format(str, args)));
        ImGui.PushID(ID);
        changed |= Widgets.ToggleSwitchLabeled($"##{ID}", ref val);
        ImGui.SameLine(0.0f, 4.0f);

        DrawIconText(str, args, searchable: false);

        ImGui.PopID();
        return changed;
    }

    /// <summary>
    /// Custom ImGui.SliderInt that supports skill icons and colorful condition dots in its label.
    /// </summary>
    /// <param name="ID">A unique ID for the slider.</param>
    /// <param name="val">The int setting to attach to the slider.</param>
    /// <param name="min">Minimum value for the slider.</param>
    /// <param name="max">Maximum value for the slider.</param>
    /// <param name="str">The string with custom markup for the slider's label.</param>
    /// <param name="args">Substitution strings for the slider's label.</param>
    public bool SliderIntWithIcons(string ID, ref int val, int min, int max, string str, object[]? args = null)
    {
        if (args == null)
            args = [];

        bool changed = false;

        SettingsSearch.Row(PlainText(String.Format(str, args)));
        ImGui.PushID(ID);
        changed |= ImGui.SliderInt($"##{ID}", ref val, min, max);
        ImGui.SameLine(0.0f, 4.0f);

        DrawIconText(str, args, searchable: false);

        ImGui.PopID();
        return changed;
    }

    /// <summary>What a string with custom markup reads as once drawn: the markup swapped for the names shown in its place.</summary>
    private static string PlainText(string formatted) =>
        Regex.Replace(formatted, @"\[(s|c)!(.+?)\]", m =>
            m.Groups[1].Value == "s"
                ? Enum.TryParse<Skills>(m.Groups[2].Value, out var s) ? s.NameOfAction() : m.Groups[2].Value
                : Enum.TryParse<Condition>(m.Groups[2].Value, out var c) ? c.ToLocalizedString() : m.Groups[2].Value).Replace("[ex]", string.Empty);

    /// <summary>
    /// Draws Text, colorized Text, and Image elements from a string with custom markup.
    /// </summary>
    /// <param name="str">The string with custom markup to be rendered.</param>
    /// <param name="args">Substitution strings for the primary string.</param>
    /// <param name="color">The color to be used for standard strings.</param>
    /// <param name="searchable">Whether this text starts a setting the settings search can find. Off for text in tooltips, and for a label whose control has already started the row.</param>
    public void DrawIconText(string str, object[]? args = null, Vector4? color = null, bool searchable = true)
    {
        if (args == null)
            args = [];
        if (color == null)
            color = Theme.Text;


        SkillIconID skillIcon;
        Condition condition;
        Skills skill;
        string formatStr = String.Format(str, args);
        if (searchable)
            SettingsSearch.Row(PlainText(formatStr));
        string[] parts = Regex.Split(formatStr, @"(\[.+?\])");
        for (int i = 0; i < parts.Length; i++)
        {
            float spacing = 2.0f;
            string part = parts[i];
            if (part.StartsWith("[c!"))
            {
                // Render a condition dot (●) with the appropriate color and the localized condition name
                Vector4 condColor;
                string c = part[3..^1];
                if (ConditionColors.TryGetValue(c, out condColor))
                {
                    ImGuiEx.Text(c == "Normal" ? Theme.Text : Theme.Readable(condColor), "● ");
                    ImGui.SameLine(0.0f, 0.0f);
                }
                if (Enum.TryParse(c, out condition))
                    ImGuiEx.Text(color, condition.ToLocalizedString());
                spacing = 0.0f;
            }
            else if (part.StartsWith("[s!"))
            {
                // Render a skill icon and the localized skill name
                string s = part[3..^1];
                if (Enum.TryParse(s, out skillIcon))
                {
                    uint iconID = (uint)skillIcon;
                    ImGui.Image(P.Icons.TryLoadIconAsync(iconID).Result.Handle, new Vector2(20f, 20f));
                    ImGui.SameLine(0.0f, 4.0f);
                }
                if (Enum.TryParse(s, out skill))
                {
                    ImGuiEx.Text(color, skill.NameOfAction());
                    spacing = 0.0f;
                }
            }
            else if (part == "[ex]")
            {
                // Render the expert crafting icon
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4.0f);
                ImGui.Image(expertIcon.Handle, new Vector2(36f, 18f), new Vector2(0, 0), new Vector2(1, 1), new Vector4(0.94f, 0.57f, 0f, 1f));
                spacing = 4.0f;
            }
            else
            {
                // Plain text
                ImGuiEx.Text(color, part);
            }

            if (i < parts.Length - 1)
                ImGui.SameLine(0.0f, spacing);
        }
    }
}
