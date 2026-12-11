using Artisan.RawInformation;
using Artisan.GameInterop;
using ECommons.DalamudServices;
using Artisan.GameInterop.CSExt;
using Artisan.RawInformation.Character;
using Artisan.UI;
using Dalamud.Interface.Colors;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.CraftingLogic;

public static class Simulator
{
    public enum CraftStatus
    {
        [Description("Craft in progress")]
        InProgress,
        [Description("Craft failed due to durability")]
        FailedDurability,
        [Description("Craft failed due to minimum quality not being met")]
        FailedMinQuality,
        [Description($"Craft has completed 1st quality breakpoint")]
        SucceededQ1,
        [Description($"Craft has completed 2nd quality breakpoint")]
        SucceededQ2,
        [Description($"Craft has completed 3rd quality breakpoint")]
        SucceededQ3,
        [Description($"Craft has completed with max quality")]
        SucceededMaxQuality,
        [Description($"Craft has completed without max quality")]
        SucceededSomeQuality,
        [Description($"Craft has completed, no quality required")]
        SucceededNoQualityReq,
        [Description($"Craft has completed, quality required met")]
        SucceededMetQualityReq,

        Count
    }

    public static string ToOutputString(this CraftStatus status)
    {
        return status.GetAttribute<DescriptionAttribute>().Description;
    }

    public enum ExecuteResult
    {
        CantUse,
        Failed,
        Succeeded
    }

    public static StepState CreateInitial(CraftState craft, int startingQuality)
        => new()
        {
            Index = 1,
            Durability = craft.CraftDurability,
            Quality = startingQuality,
            RemainingCP = craft.StatCP,
            CarefulObservationLeft = craft.Specialist ? 3 : 0,
            HeartAndSoulAvailable = craft.Specialist,
            QuickInnoLeft = craft.Specialist ? 1 : 0,
            TrainedPerfectionAvailable = craft.StatLevel >= MinLevel(Skills.TrainedPerfection),
            Condition = Condition.Normal,
            MaterialMiracleCharges = (uint)(craft.MissionHasMaterialMiracle ? 1 : 0),
            SteadyHandCharges = craft.MissionHasSteadyHand ? 2 : 0,
        };

    public static CraftStatus Status(CraftState craft, StepState step)
    {
        if (step.Progress < craft.CraftProgress)
        {
            if (step.Durability > 0)
                return CraftStatus.InProgress;
            else
                return CraftStatus.FailedDurability;
        }

        if (craft.CraftCollectible || craft.CraftExpert)
        {
            if (craft.CraftRequiredQuality > 0 && step.Quality >= craft.CraftRequiredQuality)
                return CraftStatus.SucceededMetQualityReq;

            if ((craft.IshgardExpert || craft.IsCosmic) && step.Quality >= craft.CraftQualityMax)
                return CraftStatus.SucceededMaxQuality;

            if (step.Quality >= craft.CraftQualityMin3)
                return CraftStatus.SucceededQ3;

            if (step.Quality >= craft.CraftQualityMin2)
                return CraftStatus.SucceededQ2;

            if (step.Quality >= craft.CraftQualityMin1)
                return CraftStatus.SucceededQ1;

            if (step.Quality < craft.CraftRequiredQuality || step.Quality < craft.CraftQualityMin1)
                return CraftStatus.FailedMinQuality;

        }

        if (craft.CraftHQ && !craft.CraftCollectible)
        {
            if (step.Quality >= craft.CraftQualityMax)
                return CraftStatus.SucceededMaxQuality;
            else
                return CraftStatus.SucceededSomeQuality;

        }
        else
        {
            if (craft.CraftRequiredQuality > 0)
            {
                if (step.Quality < craft.CraftRequiredQuality)
                return CraftStatus.FailedMinQuality;

                return CraftStatus.SucceededMetQualityReq;
            }

            return CraftStatus.SucceededNoQualityReq;
        }
    }

    /// <summary>What a recipe's simulated result depends on, so it can be kept instead of worked out every frame.</summary>
    private readonly record struct ResultKey(uint RecipeId, int StartingQuality, ISolverDefinition.Desc Solver, CraftState Craft, int Settings);

    /// <summary>
    ///     A recipe's simulated result: the line to show, its colour before the theme adjusts it (null for plain
    ///     text), when it was worked out, and the simulation working it out afresh, if one is running.
    /// </summary>
    private sealed class ResultEntry
    {
        public string? Hint;
        public Vector4? Colour;
        public long Tick;
        public long CostMs; // how long the last simulation took
        public Task<(string Hint, Vector4? Colour)>? Pending;
    }

    private static readonly Dictionary<ResultKey, ResultEntry> ResultCache = new();

    /// <summary>The last result shown for each recipe, to keep on screen while a changed setting is simulated again.</summary>
    private static readonly Dictionary<uint, (string Hint, Vector4? Colour)> LastResult = new();

    /// <summary>
    ///     How long a kept result stays good. Solver settings and recipe stats are part of the key, so most changes
    ///     show at once; this catches the rest (an edited macro, a Raphael solution arriving).
    /// </summary>
    private const long ResultLifetimeMs = 2000;

    /// <summary>A result is kept at least this many times as long as it took to simulate: a 100 ms simulation stays for 5 s.</summary>
    private const long ResultCostMultiple = 50;

    /// <summary>The settings the standard solver and the time estimate read.</summary>
    private static int ResultSettingsKey() => HashCode.Combine(
        HashCode.Combine(P.Config.MaxPercentage, P.Config.SolverCollectibleMode, P.Config.StandardOpener, P.Config.UseTricksGood, P.Config.UseTricksExcellent, P.Config.UseSpecialist, P.Config.MaxIQPrepTouch),
        HashCode.Combine(P.Config.StandardMMUses, P.Config.StandardMMSteps, P.Config.StandardSolverLookahead, P.Config.ExpertSolverLookahead),
        HashCode.Combine(P.Config.AutoDelay, P.Config.DelayRecommendation, P.Config.RecommendationDelay, P.Config.ReplicateMacroDelay));

    /// <summary>
    ///     The one-line simulated result shown under a recipe. Recipe windows draw this every frame, and the standard
    ///     solver plans a craft out before its first action, which can take a good part of a second the first time a
    ///     recipe is seen. So the craft is played out off the game thread; until it's done the last result for the
    ///     recipe stays up (or "Simulating…" the first time), and results are kept for a short while after.
    /// </summary>
    public unsafe static string SimulatorResult(Recipe recipe, RecipeConfig config, CraftState craft, out Vector4 hintColor, bool assumeMaxStartingQuality = false)
    {
        var desc = CraftingProcessor.GetSolverForRecipe(config, craft);
        var startingQuality = GetStartingQuality(recipe, assumeMaxStartingQuality, craft.StatLevel);
        // The condition odds and sheet rows don't change the playout (it assumes Normal conditions) and would make every frame's craft look new
        var key = new ResultKey(recipe.RowId, startingQuality, desc, craft with { CraftConditionProbabilities = Array.Empty<float>(), Recipe = default, LevelTable = default }, ResultSettingsKey());
        var now = Environment.TickCount64;

        if (!ResultCache.TryGetValue(key, out var entry))
        {
            if (ResultCache.Count > 64)
                ResultCache.Clear();
            ResultCache[key] = entry = new();
        }

        if (entry.Pending is { IsCompleted: true } done)
        {
            entry.Pending = null;
            entry.Tick = now;
            if (done.IsCompletedSuccessfully)
            {
                (entry.Hint, entry.Colour) = done.Result;
                LastResult[recipe.RowId] = done.Result;
            }
            else
            {
                Svc.Log.Error(done.Exception, "Simulating a recipe failed");
                entry.Hint ??= SimulatorStrings.ResultShouldNotSee;
            }
        }

        // A result is simulated again now and then, but a costly one (a solver that looks ahead) rarely, as each
        // run takes CPU from the game while the recipe window is up
        if (entry.Pending == null && (entry.Hint == null || now - entry.Tick >= Math.Max(ResultLifetimeMs, entry.CostMs * ResultCostMultiple)))
        {
            // Solvers are made here, on the game thread, as some read game state; only the playout moves off it
            var solver = desc.CreateSolver(craft);
            if (solver == null)
            {
                (entry.Hint, entry.Colour, entry.Tick) = (SimulatorStrings.ResultNoValidSolver, null, now);
            }
            else
            {
                var simCraft = craft;
                var started = now;
                var simEntry = entry;
                entry.Pending = SolverThreads.Run(() =>
                {
                    var result = SimulateHint(solver, simCraft, startingQuality);
                    simEntry.CostMs = Environment.TickCount64 - started;
                    return result;
                });
            }
        }

        var shown = entry.Hint != null ? (entry.Hint, entry.Colour)
            : LastResult.TryGetValue(recipe.RowId, out var last) ? last
            : (SimulatorStrings.ResultSimulating, null);
        hintColor = shown.Item2 is { } colour ? Theme.Readable(colour) : Theme.Text;
        return shown.Item1;
    }

    /// <summary>Plays a craft out with <paramref name="solver"/> and describes how it ends. Safe off the game thread.</summary>
    private static (string Hint, Vector4? Colour) SimulateHint(Solver solver, CraftState craft, int startingQuality)
    {
        var time = SolverUtils.EstimateCraftTime(solver, craft, startingQuality);
        var result = SolverUtils.SimulateSolverExecution(solver, craft, startingQuality);
        var status = result != null ? Status(craft, result) : CraftStatus.InProgress;
        var hq = result != null ? Calculations.GetHQChance(result.Quality * 100.0 / craft.CraftQualityMax) : 0;

        string Percent(int value, int max) => ((float)value / max * 100).ToString("f0");
        var seconds = time.TotalSeconds.ToString("f0");

        string solverHint = status switch
        {
            CraftStatus.InProgress => SimulatorStrings.ResultDidNotFinish,
            CraftStatus.FailedDurability => string.Format(SimulatorStrings.ResultFailedDurability, Percent(result!.Progress, craft.CraftProgress), Percent(result.Quality, craft.CraftQualityMax)),
            CraftStatus.FailedMinQuality => string.Format(SimulatorStrings.ResultFailedMinQuality, Percent(result!.Progress, craft.CraftProgress), Percent(result.Quality, craft.CraftQualityMax)),
            CraftStatus.SucceededQ1 => string.Format(SimulatorStrings.ResultThreshold1, seconds),
            CraftStatus.SucceededQ2 => string.Format(SimulatorStrings.ResultThreshold2, seconds),
            CraftStatus.SucceededQ3 => string.Format(SimulatorStrings.ResultThreshold3, seconds),
            CraftStatus.SucceededMaxQuality => string.Format(SimulatorStrings.ResultFullQuality, seconds),
            CraftStatus.SucceededSomeQuality => string.Format(SimulatorStrings.ResultSomeQuality, hq, seconds),
            CraftStatus.SucceededNoQualityReq => string.Format(SimulatorStrings.ResultNoQualityRequired, seconds),
            CraftStatus.SucceededMetQualityReq => string.Format(SimulatorStrings.ResultMetQualityRequired, seconds),
            CraftStatus.Count => SimulatorStrings.ResultShouldNotSee,
            _ => SimulatorStrings.ResultShouldNotSee,
        };

        // The theme adjusts these when they're drawn, so a theme switch shows straight away
        Vector4? colour = status switch
        {
            CraftStatus.FailedDurability => ImGuiColors.DalamudRed,
            CraftStatus.FailedMinQuality => ImGuiColors.DalamudRed,
            CraftStatus.SucceededQ1 => new Vector4(0.7f, 0.5f, 0.5f, 1f),
            CraftStatus.SucceededQ2 => new Vector4(0.5f, 0.5f, 0.7f, 1f),
            CraftStatus.SucceededQ3 => new Vector4(0.5f, 1f, 0.5f, 1f),
            CraftStatus.SucceededMaxQuality => ImGuiColors.ParsedGreen,
            CraftStatus.SucceededSomeQuality => new Vector4(1 - (hq / 100f), 0 + (hq / 100f), 1 - (hq / 100f), 255),
            CraftStatus.SucceededNoQualityReq => ImGuiColors.ParsedGreen,
            CraftStatus.SucceededMetQualityReq => ImGuiColors.ParsedGreen,
            _ => null,
        };

        return (solverHint, colour);
    }

    public unsafe static int GetStartingQuality(Recipe recipe, bool assumeMaxStartingQuality, int characterLevel)
    {
        var rd = RecipeNoteRecipeData.Ptr();
        var re = rd != null ? rd->FindRecipeById(recipe.RowId) : null;
        var shqf = (float)recipe.MaterialQualityFactor / 100;
        var lt = recipe.Number == 0 && characterLevel < 100 ? (LuminaSheets.Sheet<RecipeLevelTable>().Where(x => x.ClassJobLevel == characterLevel).Cast<RecipeLevelTable?>().FirstOrDefault() ?? recipe.RecipeLevelTable.Value) : recipe.RecipeLevelTable.Value;
        var startingQuality = assumeMaxStartingQuality ? (int)(Calculations.RecipeMaxQuality(recipe, lt) * shqf) : re != null ? Calculations.GetStartingQuality(recipe, re->GetAssignedHQIngredients(), lt) : 0;
        return startingQuality;
    }

    public static (ExecuteResult, StepState) Execute(CraftState craft, StepState step, Skills action, float actionSuccessRoll, float nextStateRoll)
    {
        if (Status(craft, step) != CraftStatus.InProgress)
            return (ExecuteResult.CantUse, step); // can't execute action on craft that is not in progress

        var success = actionSuccessRoll < GetSuccessRate(step, action);

        if (!CanUseAction(craft, step, action))
            return (ExecuteResult.CantUse, step); // can't use action because of level, insufficient cp or special conditions

        var next = new StepState();
        next.Index = SkipUpdates(action) ? step.Index : step.Index + 1;
        next.Progress = step.Progress + (success ? CalculateProgress(craft, step, action) : 0);
        next.Quality = step.Quality + (success ? CalculateQuality(craft, step, action) : 0);
        next.IQStacks = step.IQStacks;
        if (success)
        {
            if (next.Quality != step.Quality)
                ++next.IQStacks;
            // Refined Touch only gets its extra stack as a combo, i.e. straight after Basic Touch
            if (action is Skills.PreciseTouch or Skills.PreparatoryTouch or Skills.Reflect
                || (action == Skills.RefinedTouch && step.PrevComboAction == Skills.BasicTouch))
                ++next.IQStacks;
            if (next.IQStacks > 10)
                next.IQStacks = 10;
            if (action == Skills.ByregotsBlessing)
                next.IQStacks = 0;
            if (action == Skills.HastyTouch)
                next.ExpedienceLeft = 1;
            else
                next.ExpedienceLeft = 0;
        }

        next.WasteNotLeft = action switch
        {
            Skills.WasteNot => GetNewBuffDuration(step, 4),
            Skills.WasteNot2 => GetNewBuffDuration(step, 8),
            _ => GetOldBuffDuration(step.WasteNotLeft, action)
        };
        next.ManipulationLeft = action == Skills.Manipulation ? GetNewBuffDuration(step, 8) : GetOldBuffDuration(step.ManipulationLeft, action);
        next.GreatStridesLeft = action == Skills.GreatStrides ? GetNewBuffDuration(step, 3) : GetOldBuffDuration(step.GreatStridesLeft, action, next.Quality != step.Quality);
        next.InnovationLeft = action == Skills.Innovation ? GetNewBuffDuration(step, 4) : action == Skills.QuickInnovation ? GetNewBuffDuration(step, 1) : GetOldBuffDuration(step.InnovationLeft, action);
        next.VenerationLeft = action == Skills.Veneration ? GetNewBuffDuration(step, 4) : GetOldBuffDuration(step.VenerationLeft, action);
        next.MuscleMemoryLeft = action == Skills.MuscleMemory ? GetNewBuffDuration(step, 5) : GetOldBuffDuration(step.MuscleMemoryLeft, action, next.Progress != step.Progress);
        next.FinalAppraisalLeft = action == Skills.FinalAppraisal ? GetNewBuffDuration(step, 5) : GetOldBuffDuration(step.FinalAppraisalLeft, action, next.Progress >= craft.CraftProgress);
        next.CarefulObservationLeft = step.CarefulObservationLeft - (action == Skills.CarefulObservation ? 1 : 0);
        next.HeartAndSoulActive = action == Skills.HeartAndSoul || step.HeartAndSoulActive && (step.Condition is Condition.Good or Condition.Excellent || !ConsumeHeartAndSoul(action));
        next.HeartAndSoulAvailable = step.HeartAndSoulAvailable && action != Skills.HeartAndSoul;
        next.QuickInnoLeft = step.QuickInnoLeft - (action == Skills.QuickInnovation ? 1 : 0);
        next.QuickInnoAvailable = step.QuickInnoLeft > 0 && next.InnovationLeft == 0;
        next.PrevActionFailed = !success;
        next.PrevComboAction = action; // note: even stuff like final appraisal and h&s break combos
        next.TrainedPerfectionActive = action == Skills.TrainedPerfection || (step.TrainedPerfectionActive && !HasDurabilityCost(action));
        next.TrainedPerfectionAvailable = step.TrainedPerfectionAvailable && action != Skills.TrainedPerfection;
        next.MaterialMiracleCharges = action == Skills.MaterialMiracle ? step.MaterialMiracleCharges - 1 : step.MaterialMiracleCharges;
        next.MaterialMiracleActive = action == Skills.MaterialMiracle || step.MaterialMiracleSecondsLeft > 0;
        next.MaterialMiraclesUsed = action == Skills.MaterialMiracle ? step.MaterialMiraclesUsed + 1 : step.MaterialMiraclesUsed;
        float newMMLeft = step.MaterialMiracleSecondsLeft > 0 ? step.MaterialMiracleSecondsLeft - (action.ActionIsLengthyAnimation() ? 2.5f : 1.25f) : 0;
        next.MaterialMiracleSecondsLeft = action == Skills.MaterialMiracle ? 45f : newMMLeft;
        next.PrevMaterialMiracleActive = step.MaterialMiracleActive;
        next.ObserveCounter = action == Skills.Observe ? step.ObserveCounter + 1 : 0;
        next.ExpertEmergency = step.ExpertEmergency; // set directly by the expert solver
        next.ExpertMiracleTrigger = step.ExpertMiracleTrigger; // set directly by the expert solver
        next.SteadyHandCharges = action == Skills.SteadyHand ? step.SteadyHandCharges - 1 : step.SteadyHandCharges;
        next.SteadyHandLeft = action == Skills.SteadyHand ? 3 : Math.Max(0, step.SteadyHandLeft - 1);
        next.SteadyHandsUsed = action == Skills.SteadyHand ? step.SteadyHandsUsed + 1 : step.SteadyHandsUsed;

        if (step.FinalAppraisalLeft > 0 && next.Progress >= craft.CraftProgress)
            next.Progress = craft.CraftProgress - 1;

        next.RemainingCP = step.RemainingCP - GetCPCost(step, action);
        if (action == Skills.TricksOfTrade) // can't fail
            next.RemainingCP = Math.Min(craft.StatCP, next.RemainingCP + 20);

        // assume these can't fail
        next.Durability = step.Durability - GetDurabilityCost(step, action);
        if (next.Durability > 0)
        {
            int repair = 0;
            if (action == Skills.MastersMend)
                repair += 30;
            if (action == Skills.ImmaculateMend)
                repair = craft.CraftDurability;
            if (step.ManipulationLeft > 0 && action != Skills.Manipulation && !SkipUpdates(action) && next.Progress < craft.CraftProgress)
                repair += 5;
            next.Durability = Math.Min(craft.CraftDurability, next.Durability + repair);
        }

        next.Condition = action is Skills.FinalAppraisal or Skills.HeartAndSoul ? step.Condition : GetNextCondition(craft, step, nextStateRoll);
        next.PrevCondition = step.Condition;

        return (success ? ExecuteResult.Succeeded : ExecuteResult.Failed, next);
    }

    private static bool HasDurabilityCost(Skills action)
    {
        var cost = action switch
        {
            Skills.BasicSynthesis or Skills.CarefulSynthesis or Skills.RapidSynthesis or Skills.IntensiveSynthesis or Skills.MuscleMemory => 10,
            Skills.BasicTouch or Skills.StandardTouch or Skills.AdvancedTouch or Skills.HastyTouch or Skills.PreciseTouch or Skills.Reflect or Skills.RefinedTouch => 10,
            Skills.ByregotsBlessing or Skills.DelicateSynthesis => 10,
            Skills.Groundwork or Skills.PreparatoryTouch => 20,
            Skills.PrudentSynthesis or Skills.PrudentTouch => 5,
            _ => 0
        };

        return cost > 0;
    }

    public static int BaseProgress(CraftState craft)
    {
        float res = craft.StatCraftsmanship * 10.0f / craft.CraftProgressDivider + 2;
        if (craft.StatLevel <= craft.CraftLevel) // TODO: verify this condition, teamcraft uses 'rlvl' here
            res = res * craft.CraftProgressModifier / 100;
        return (int)res;
    }

    public static int BaseQuality(CraftState craft)
    {
        float res = craft.StatControl * 10.0f / craft.CraftQualityDivider + 35;
        if (craft.StatLevel <= craft.CraftLevel) // TODO: verify this condition, teamcraft uses 'rlvl' here
            res = res * craft.CraftQualityModifier / 100;
        return (int)res;
    }

    public static int MinLevel(Skills action) => action.Level();

    public static bool CanUseAction(CraftState craft, StepState step, Skills action) => action switch
    {
        Skills.IntensiveSynthesis or Skills.PreciseTouch or Skills.TricksOfTrade => step.Condition is Condition.Good or Condition.Excellent || step.HeartAndSoulActive,
        Skills.PrudentSynthesis or Skills.PrudentTouch => step.WasteNotLeft == 0,
        Skills.MuscleMemory or Skills.Reflect => step.Index == 1,
        Skills.TrainedFinesse => step.IQStacks == 10,
        Skills.ByregotsBlessing => step.IQStacks > 0,
        Skills.TrainedEye => !craft.CraftExpert && craft.StatLevel >= craft.CraftLevel + 10 && step.Index == 1,
        Skills.Manipulation => craft.UnlockedManipulation,
        Skills.CarefulObservation => step.CarefulObservationLeft > 0,
        Skills.HeartAndSoul => step.HeartAndSoulAvailable,
        Skills.TrainedPerfection => step.TrainedPerfectionAvailable,
        Skills.DaringTouch => step.ExpedienceLeft > 0,
        Skills.QuickInnovation => step.QuickInnoLeft > 0 && step.InnovationLeft == 0,
        Skills.MaterialMiracle => step.MaterialMiracleCharges > 0 && !step.MaterialMiracleActive,
        Skills.SteadyHand => step.SteadyHandCharges > 0,
        _ => true
    } && craft.StatLevel >= MinLevel(action) && step.RemainingCP >= GetCPCost(step, action);

    public static bool CannotUseAction(CraftState craft, StepState step, Skills action, out string reason)
    {
        if (!CanUseAction(craft, step, action))
        {
            reason = action switch
            {
                Skills.IntensiveSynthesis or Skills.PreciseTouch or Skills.TricksOfTrade => "Condition is not Good/Excellent or Heart and Soul is not active",
                Skills.PrudentSynthesis or Skills.PrudentTouch => "You have a Waste Not buff",
                Skills.MuscleMemory or Skills.Reflect => "You are not on the first step of the craft",
                Skills.TrainedFinesse => "You have less than 10 Inner Quiet stacks",
                Skills.ByregotsBlessing => "You have 0 Inner Quiet stacks",
                Skills.TrainedEye => craft.CraftExpert ? "Craft is expert" : step.Index != 1 ? "You are not on the first step of the craft" : "Craft is not 10 or more levels lower than your current level",
                Skills.Manipulation => "You haven't unlocked Manipulation",
                Skills.CarefulObservation => craft.Specialist ? Crafting.DelineationCount() == 0 ? "You have run out of Delineations." : $"You already used Careful Observation 3 times" : "You are not a specialist",
                Skills.HeartAndSoul => craft.Specialist ? Crafting.DelineationCount() == 0 ? "You have run out of Delineations." : "You don't have Heart & Soul available anymore for this craft" : "You are not a specialist",
                Skills.TrainedPerfection => "You have already used Trained Perfection",
                Skills.DaringTouch => "Hasty Touch did not succeed",
                Skills.QuickInnovation => !craft.Specialist ? "You are not a specialist" : Crafting.DelineationCount() == 0 ? "You have run out of Delineations." : step.QuickInnoLeft == 0 ? "You don't have Quick Innovation available anymore for this craft" : step.InnovationLeft > 0 ? "You have an Innovation buff" : "",
                Skills.MaterialMiracle => !craft.MissionHasMaterialMiracle ? "This craft cannot use Material Miracle" : step.MaterialMiracleActive ? "You already have Material Miracle active" : step.MaterialMiracleCharges == 0 ? "You have no more Material Miracle charges" : "",
                Skills.SteadyHand => !craft.MissionHasSteadyHand ? "This craft cannot use Steady Hand" : step.SteadyHandCharges == 0 ? "You have no more Steady Hand charges" : "",
                // Anything else can only be unusable for lack of CP or level; the CP case is named below
                _ => "",
            };

            if (step.RemainingCP < GetCPCost(step, action))
                reason = "You have not enough CP.";

            return true;
        }
        reason = "";
        return false;
    }

    public static bool SkipUpdates(Skills action) => action is Skills.CarefulObservation or Skills.FinalAppraisal or Skills.HeartAndSoul or Skills.MaterialMiracle or Skills.QuickInnovation;
    public static bool ConsumeHeartAndSoul(Skills action) => action is Skills.IntensiveSynthesis or Skills.PreciseTouch or Skills.TricksOfTrade;

    public static double GetSuccessRate(StepState step, Skills action)
    {
        if (step.SteadyHandLeft > 0)
            return 1.0;

        var rate = action switch
        {
            Skills.RapidSynthesis => 0.5,
            Skills.HastyTouch or Skills.DaringTouch => 0.6,
            _ => 1.0
        };
        if (step.Condition == Condition.Centered)
            rate += 0.25;
        return rate;
    }

    public static int GetBaseCPCost(Skills action, Skills prevAction) => action switch
    {
        Skills.CarefulSynthesis => 7,
        Skills.Groundwork => 18,
        Skills.IntensiveSynthesis => 6,
        Skills.PrudentSynthesis => 18,
        Skills.MuscleMemory => 6,
        Skills.BasicTouch => 18,
        Skills.StandardTouch => prevAction == Skills.BasicTouch ? 18 : 32,
        Skills.AdvancedTouch => prevAction is Skills.StandardTouch or Skills.Observe ? 18 : 46,
        Skills.PreparatoryTouch => 40,
        Skills.PreciseTouch => 18,
        Skills.PrudentTouch => 25,
        Skills.TrainedFinesse => 32,
        Skills.Reflect => 6,
        Skills.ByregotsBlessing => 24,
        Skills.TrainedEye => 250,
        Skills.DelicateSynthesis => 32,
        Skills.Veneration => 18,
        Skills.Innovation => 18,
        Skills.GreatStrides => 32,
        Skills.MastersMend => 88,
        Skills.Manipulation => 96,
        Skills.WasteNot => 56,
        Skills.WasteNot2 => 98,
        Skills.Observe => 7,
        Skills.FinalAppraisal => 1,
        Skills.RefinedTouch => 24,
        Skills.ImmaculateMend => 112,
        _ => 0
    };

    public static int GetCPCost(StepState step, Skills action)
    {
        var cost = GetBaseCPCost(action, step.PrevComboAction);
        if (step.Condition == Condition.Pliant)
            cost -= cost / 2; // round up
        return cost;
    }

    public static int GetDurabilityCost(StepState step, Skills action)
    {
        if (step.TrainedPerfectionActive) return 0;
        var cost = action switch
        {
            Skills.BasicSynthesis or Skills.CarefulSynthesis or Skills.RapidSynthesis or Skills.IntensiveSynthesis or Skills.MuscleMemory => 10,
            Skills.BasicTouch or Skills.StandardTouch or Skills.AdvancedTouch or Skills.HastyTouch or Skills.DaringTouch or Skills.PreciseTouch or Skills.Reflect or Skills.RefinedTouch => 10,
            Skills.ByregotsBlessing or Skills.DelicateSynthesis => 10,
            Skills.Groundwork or Skills.PreparatoryTouch => 20,
            Skills.PrudentSynthesis or Skills.PrudentTouch => 5,
            _ => 0
        };
        if (step.WasteNotLeft > 0)
            cost -= cost / 2; // round up
        if (step.Condition is Condition.Sturdy or Condition.Robust)
            cost -= cost / 2; // round up
        return cost;
    }

    public static int GetNewBuffDuration(StepState step, int baseDuration) => baseDuration + (step.Condition == Condition.Primed ? 2 : 0);
    public static int GetOldBuffDuration(int prevDuration, Skills action, bool consume = false) => consume || prevDuration == 0 ? 0 : SkipUpdates(action) ? prevDuration : prevDuration - 1;

    public static int CalculateProgress(CraftState craft, StepState step, Skills action)
    {
        int potency = action switch
        {
            Skills.BasicSynthesis => craft.StatLevel >= 31 ? 120 : 100,
            Skills.CarefulSynthesis => craft.StatLevel >= 82 ? 180 : 150,
            Skills.RapidSynthesis => craft.StatLevel >= 63 ? 500 : 250,
            Skills.Groundwork => step.Durability >= GetDurabilityCost(step, action) ? craft.StatLevel >= 86 ? 360 : 300 : craft.StatLevel >= 86 ? 180 : 150,
            Skills.IntensiveSynthesis => 400,
            Skills.PrudentSynthesis => 180,
            Skills.MuscleMemory => 300,
            Skills.DelicateSynthesis => craft.StatLevel >= 94 ? 150 : 100,
            _ => 0
        };
        if (potency == 0)
            return 0;

        return ProgressIncrease(BaseProgress(craft), potency, step.MuscleMemoryLeft > 0, step.VenerationLeft > 0, step.Condition == Condition.Malleable);
    }

    // Whole numbers throughout: the game rounds down only at the end, and floats can land just under (425 x 4.2 as 1784.99)
    public static int ProgressIncrease(int baseProgress, int potency, bool muscleMemory, bool veneration, bool malleable)
    {
        var halves = 2 + (muscleMemory ? 2 : 0) + (veneration ? 1 : 0);
        return (int)((long)baseProgress * potency * halves * (malleable ? 3 : 2) / 400);
    }

    /// <param name="conditionQuarters">The condition's multiplier, times four.</param>
    public static int QualityIncrease(int baseQuality, int potency, int innerQuiet, bool greatStrides, bool innovation, int conditionQuarters)
    {
        var halves = 2 + (greatStrides ? 2 : 0) + (innovation ? 1 : 0);
        return (int)((long)baseQuality * potency * halves * (10 + innerQuiet) * conditionQuarters / 8000);
    }


    public static int CalculateQuality(CraftState craft, StepState step, Skills action)
    {
        if (action == Skills.TrainedEye)
            return craft.CraftQualityMax;

        int potency = action switch
        {
            Skills.BasicTouch => 100,
            Skills.StandardTouch => 125,
            Skills.AdvancedTouch => 150,
            Skills.HastyTouch => 100,
            Skills.DaringTouch => 150,
            Skills.PreparatoryTouch => 200,
            Skills.PreciseTouch => 150,
            Skills.PrudentTouch => 100,
            Skills.TrainedFinesse => 100,
            Skills.Reflect => 300,
            Skills.ByregotsBlessing => 100 + 20 * step.IQStacks,
            Skills.DelicateSynthesis => 100,
            Skills.RefinedTouch => 100,
            _ => 0
        };
        if (potency == 0)
            return 0;

        var conditionQuarters = step.Condition switch
        {
            Condition.Good => craft.SplendorCosmic ? 7 : 6,
            Condition.Excellent => 16,
            Condition.Poor => 2,
            _ => 4
        };
        return QualityIncrease(BaseQuality(craft), potency, step.IQStacks, step.GreatStridesLeft > 0, step.InnovationLeft > 0, conditionQuarters);
    }

    public static bool WillFinishCraft(CraftState craft, StepState step, Skills action) => step.FinalAppraisalLeft == 0 && step.Progress + CalculateProgress(craft, step, action) >= craft.CraftProgress;

    public static Skills NextTouchCombo(StepState step, CraftState craft)
    {
        if (step.PrevComboAction == Skills.BasicTouch && craft.StatLevel >= MinLevel(Skills.StandardTouch)) return Skills.StandardTouch;
        if (step.PrevComboAction == Skills.StandardTouch && craft.StatLevel >= MinLevel(Skills.AdvancedTouch)) return Skills.AdvancedTouch;
        return Skills.BasicTouch;
    }

    internal static Skills NextTouchComboRefined(StepState step, CraftState craft)
    {
        if (step.PrevComboAction == Skills.BasicTouch && craft.StatLevel >= MinLevel(Skills.RefinedTouch)) return Skills.RefinedTouch;
        return Skills.BasicTouch;
    }

    public static Condition GetNextCondition(CraftState craft, StepState step, float roll) => step.Condition switch
    {
        Condition.Normal => GetTransitionByRoll(craft, step, roll),
        Condition.Good => craft.CraftExpert ? GetTransitionByRoll(craft, step, roll) : Condition.Normal,
        Condition.Excellent => Condition.Poor,
        Condition.Poor => Condition.Normal,
        Condition.GoodOmen => Condition.Good,
        Condition.Robust => Condition.Sturdy,
        _ => GetTransitionByRoll(craft, step, roll)
    };

    public static Condition GetTransitionByRoll(CraftState craft, StepState step, float roll)
    {
        if (step.MaterialMiracleActive)
        {
            // initial testing suggests that all MM conditions have an equal chance
            // Picked by the roll like any other condition, so a replayed step (or a playout's shared rolls) comes out the same
            ReadOnlySpan<Condition> mmConditions = [Condition.Good, Condition.Centered, Condition.Sturdy, Condition.Pliant, Condition.Malleable, Condition.Primed];
            return mmConditions[Math.Clamp((int)(roll * mmConditions.Length), 0, mmConditions.Length - 1)];
        }
        for (int i = 1; i < craft.CraftConditionProbabilities.Length; ++i)
        {
            roll -= craft.CraftConditionProbabilities[i];
            if (roll < 0)
                return (Condition)i;
        }
        return Condition.Normal;
    }

}
