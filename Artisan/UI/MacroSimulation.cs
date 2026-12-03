using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.ExcelServices;
using System;
using System.Collections.Generic;
using System.Linq;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.UI;

/// <summary>
///     A dry run of a macro against one recipe, used by the macro editor to show what each step leaves
///     behind. It follows the same rules as <see cref="MacroSolver"/>, with two simplifications: the
///     condition is always Normal, and every action succeeds.
/// </summary>
internal sealed class MacroSimulation
{
    public enum StepKind
    {
        /// <summary>The action was used; <see cref="StepResult.After"/> is the state it left.</summary>
        Used,
        /// <summary>The macro's own settings skip this step (a skip condition, quality already met, and so on).</summary>
        Skipped,
        /// <summary>The action can't be used at this point; <see cref="StepResult.Reason"/> says why.</summary>
        CantUse,
        /// <summary>The craft had already succeeded or failed before this step.</summary>
        CraftOver,
        /// <summary>This step, or one before it, defers to Artisan's recommendation, which isn't simulated.</summary>
        Unknown,
    }

    public enum EventTone { Neutral, Good, Warning }

    /// <summary>Something worth pointing out that happened when a step was used.</summary>
    public readonly record struct SimEvent(string Text, EventTone Tone);

    public readonly record struct StepResult(
        StepKind Kind, Skills Action, StepState? After, string Reason,
        StepState? Before = null, IReadOnlyList<SimEvent>? Events = null);

    public required uint RecipeId { get; init; }
    public required CraftState Craft { get; init; }
    public required List<StepResult> Steps { get; init; }
    public required StepState Final { get; init; }
    public required Simulator.CraftStatus Status { get; init; }

    /// <summary>True when a step deferred to Artisan's recommendation, so the end state is only partial.</summary>
    public required bool Incomplete { get; init; }

    public static MacroSimulation? Run(MacroSolverSettings.Macro macro, uint recipeId)
    {
        if (LuminaSheets.RecipeSheet is null || !LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe))
            return null;

        var job = (Job)((uint)Job.CRP + recipe.CraftType.RowId);
        var stats = CharacterStats.GetBaseStatsForClassHeuristic(job);
        var config = P.Config.RecipeConfigs.TryGetValue(recipeId, out var saved) ? saved : new RecipeConfig();
        stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
        var craft = Crafting.BuildCraftStateForRecipe(stats, job, recipe);

        var step = Simulator.CreateInitial(craft, 0);
        var results = new List<StepResult>(macro.Steps.Count);
        var unknown = false;

        foreach (var s in macro.Steps)
        {
            if (unknown)
            {
                results.Add(new(StepKind.Unknown, s.Action, null, ""));
                continue;
            }

            if (Simulator.Status(craft, step) != Simulator.CraftStatus.InProgress)
            {
                results.Add(new(StepKind.CraftOver, s.Action, null, ""));
                continue;
            }

            var action = s.Action;

            // The same order of checks as MacroSolver.Solve, with the condition fixed at Normal
            if (s.ExcludeNormal)
            {
                if (!s.ReplaceOnExclude)
                {
                    results.Add(new(StepKind.Skipped, action, null, ""));
                    continue;
                }
                action = s.ReplacementAction;
            }

            if (macro.Options.SkipQualityIfMet && step.Quality >= (craft.IsCosmic ? craft.CraftQualityMax : craft.CraftQualityMin3) && MacroSolver.ActionIsQuality(action))
            {
                results.Add(new(StepKind.Skipped, action, null, ""));
                continue;
            }

            if (macro.Options.SkipObservesIfNotPoor && action is Skills.Observe or Skills.CarefulObservation)
            {
                results.Add(new(StepKind.Skipped, action, null, ""));
                continue;
            }

            if (action is not (Skills.None or Skills.TouchCombo or Skills.TouchComboRefined)
                && P.Config.SkipMacroStepIfUnable && !Simulator.CanUseAction(craft, step, action))
            {
                results.Add(new(StepKind.Skipped, action, null, ""));
                continue;
            }

            if (action == Skills.TouchCombo)
                action = Simulator.NextTouchCombo(step, craft);
            if (action == Skills.TouchComboRefined)
                action = Simulator.NextTouchComboRefined(step, craft);

            if (action == Skills.None)
            {
                // Whatever the fallback solver would pick here depends on state we don't model
                unknown = true;
                results.Add(new(StepKind.Unknown, action, null, ""));
                continue;
            }

            if (Simulator.CannotUseAction(craft, step, action, out var reason))
            {
                results.Add(new(StepKind.CantUse, action, null, reason));
                continue;
            }

            // Rolls of 0 make the action succeed; the condition is then put back to Normal
            var (outcome, next) = Simulator.Execute(craft, step, action, 0f, 0f);
            if (outcome == Simulator.ExecuteResult.CantUse)
            {
                results.Add(new(StepKind.CantUse, action, null, ""));
                continue;
            }

            next.Condition = Condition.Normal;
            results.Add(new(StepKind.Used, action, next, "", step, DescribeEvents(craft, step, next, action)));
            step = next;
        }

        return new MacroSimulation
        {
            RecipeId = recipeId,
            Craft = craft,
            Steps = results,
            Final = step,
            Status = Simulator.Status(craft, step),
            Incomplete = unknown,
        };
    }

    /// <summary>
    ///     What stands out about a step, worked out by comparing the state before and after it: combos
    ///     that paid off, buffs gained, used or wasted, and the craft reaching an end.
    /// </summary>
    internal static List<SimEvent> DescribeEvents(CraftState craft, StepState before, StepState after, Skills action)
    {
        var events = new List<SimEvent>();
        void Add(string text, EventTone tone = EventTone.Neutral) => events.Add(new(text, tone));

        var progressed = after.Progress != before.Progress;
        var improved = after.Quality != before.Quality;

        // Combos
        if (action == Skills.StandardTouch && before.PrevComboAction == Skills.BasicTouch
            || action == Skills.AdvancedTouch && before.PrevComboAction is Skills.StandardTouch or Skills.Observe)
            Add(string.Format(MacrosStrings.EvComboCp, Simulator.GetBaseCPCost(action, before.PrevComboAction)), EventTone.Good);
        if (action == Skills.RefinedTouch && before.PrevComboAction == Skills.BasicTouch)
            Add(string.Format(MacrosStrings.EvComboStack, Buffs.InnerQuiet.NameOfBuff()), EventTone.Good);

        if (action == Skills.Groundwork && before.Durability < Simulator.GetDurabilityCost(before, action))
            Add(MacrosStrings.EvHalfEfficiency, EventTone.Warning);

        if (after.IQStacks != before.IQStacks)
            Add($"{Buffs.InnerQuiet.NameOfBuff()}: {before.IQStacks} \u2192 {after.IQStacks}");

        // Timed buffs: gained by their own action; otherwise, when they end, either spent or wasted
        void Timed(ushort buff, bool applied, int left, int leftBefore, bool? spent = null)
        {
            var name = buff.NameOfBuff();
            if (applied)
                Add(string.Format(MacrosStrings.EvApplied, name, left));
            else if (leftBefore > 0 && left == 0)
            {
                if (spent == true)
                    Add(string.Format(MacrosStrings.EvUsedUp, name), EventTone.Good);
                else
                    Add(string.Format(MacrosStrings.EvWoreOff, name), spent == false ? EventTone.Warning : EventTone.Neutral);
            }
        }

        Timed(Buffs.Veneration, action == Skills.Veneration, after.VenerationLeft, before.VenerationLeft);
        Timed(Buffs.Innovation, action is Skills.Innovation or Skills.QuickInnovation, after.InnovationLeft, before.InnovationLeft);
        Timed(action == Skills.WasteNot2 ? Buffs.WasteNot2 : Buffs.WasteNot, action is Skills.WasteNot or Skills.WasteNot2, after.WasteNotLeft, before.WasteNotLeft);
        Timed(Buffs.Manipulation, action == Skills.Manipulation, after.ManipulationLeft, before.ManipulationLeft);
        Timed(Buffs.GreatStrides, action == Skills.GreatStrides, after.GreatStridesLeft, before.GreatStridesLeft, improved);
        Timed(Buffs.MuscleMemory, action == Skills.MuscleMemory, after.MuscleMemoryLeft, before.MuscleMemoryLeft, progressed);

        // Final Appraisal ends either by doing its job or by running out
        if (action == Skills.FinalAppraisal)
            Add(string.Format(MacrosStrings.EvApplied, Buffs.FinalAppraisal.NameOfBuff(), after.FinalAppraisalLeft));
        else if (before.FinalAppraisalLeft > 0 && after.FinalAppraisalLeft == 0)
        {
            if (progressed && after.Progress == craft.CraftProgress - 1)
                Add(string.Format(MacrosStrings.EvStoppedShort, Buffs.FinalAppraisal.NameOfBuff()), EventTone.Good);
            else
                Add(string.Format(MacrosStrings.EvWoreOff, Buffs.FinalAppraisal.NameOfBuff()), EventTone.Warning);
        }

        // One-shot states
        void Toggle(ushort buff, bool was, bool now)
        {
            if (!was && now)
                Add(string.Format(MacrosStrings.EvActive, buff.NameOfBuff()));
            else if (was && !now)
                Add(string.Format(MacrosStrings.EvUsedUp, buff.NameOfBuff()), EventTone.Good);
        }

        Toggle(Buffs.HeartAndSoul, before.HeartAndSoulActive, after.HeartAndSoulActive);
        Toggle(Buffs.TrainedPerfection, before.TrainedPerfectionActive, after.TrainedPerfectionActive);
        if (before.ExpedienceLeft == 0 && after.ExpedienceLeft > 0)
            Add(string.Format(MacrosStrings.EvActive, Buffs.Expedience.NameOfBuff()));

        // Milestones
        if (before.Quality < craft.CraftQualityMax && after.Quality >= craft.CraftQualityMax)
            Add(MacrosStrings.EvQualityMax, EventTone.Good);
        if (after.Progress >= craft.CraftProgress)
            Add(MacrosStrings.EvCraftComplete, EventTone.Good);
        else if (after.Durability <= 0)
            Add(SimulatorStrings.FailureDueToDurabilityRunningOut, EventTone.Warning);

        return events;
    }

    /// <summary>A value that changes whenever something the simulation depends on in the macro changes.</summary>
    public static int Fingerprint(MacroSolverSettings.Macro macro, uint recipeId)
    {
        var hash = new HashCode();
        hash.Add(recipeId);
        hash.Add(P.Config.SkipMacroStepIfUnable);
        hash.Add(macro.Options.SkipQualityIfMet);
        hash.Add(macro.Options.SkipObservesIfNotPoor);
        foreach (var s in macro.Steps)
        {
            hash.Add(s.Action);
            hash.Add(s.ExcludeNormal);
            hash.Add(s.ReplaceOnExclude);
            hash.Add(s.ReplacementAction);
        }
        return hash.ToHashCode();
    }

    /// <summary>
    ///     Recipes worth offering for this macro: the one selected in the crafting log, then every recipe
    ///     the macro is assigned to.
    /// </summary>
    public static List<uint> CandidateRecipes(MacroSolverSettings.Macro macro)
    {
        var result = new List<uint>();
        if (Autocraft.Endurance.RecipeID != 0 && LuminaSheets.RecipeSheet?.ContainsKey(Autocraft.Endurance.RecipeID) == true)
            result.Add(Autocraft.Endurance.RecipeID);

        var macroSolver = typeof(MacroSolverDefinition).FullName;
        foreach (var id in P.Config.RecipeConfigs
                     .Where(kv => kv.Value.SolverType == macroSolver && kv.Value.SolverFlavour == macro.ID)
                     .Select(kv => kv.Key)
                     .Where(id => LuminaSheets.RecipeSheet?.ContainsKey(id) == true)
                     .Take(60))
        {
            if (!result.Contains(id))
                result.Add(id);
        }

        return result;
    }

    /// <summary>
    ///     Carries per-step settings across a rewrite of the step list. Steps are paired by the longest
    ///     run of actions the old and new lists have in common, in order; a paired step keeps its old
    ///     settings, and anything else is new.
    /// </summary>
    public static List<MacroSolverSettings.MacroStep> KeepSettings(List<MacroSolverSettings.MacroStep> old, List<MacroSolverSettings.MacroStep> parsed)
    {
        int n = old.Count, m = parsed.Count;
        var length = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        for (var j = m - 1; j >= 0; j--)
            length[i, j] = old[i].Action == parsed[j].Action
                ? length[i + 1, j + 1] + 1
                : Math.Max(length[i + 1, j], length[i, j + 1]);

        var result = new List<MacroSolverSettings.MacroStep>(m);
        int a = 0, b = 0;
        while (b < m)
        {
            if (a < n && old[a].Action == parsed[b].Action)
            {
                result.Add(old[a]);
                a++;
                b++;
            }
            else if (a < n && length[a + 1, b] >= length[a, b + 1])
            {
                a++; // an old step that was removed
            }
            else
            {
                result.Add(parsed[b]); // a line that was added
                b++;
            }
        }

        return result;
    }
}
