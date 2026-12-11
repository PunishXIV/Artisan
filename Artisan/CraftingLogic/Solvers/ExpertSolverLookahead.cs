using Artisan.RawInformation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static Artisan.CraftingLogic.Solvers.ExpertSolverProfiles;
using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
///     Lets the expert solver think ahead. On an expert recipe the conditions that turn up decide most of how a craft
///     goes, so rather than one plan this plays the rest of the craft out many times over, with conditions rolled the
///     way the recipe rolls them and the expert rules choosing every later action. It does that for the rules' own
///     choice and for each sensible alternative, and swaps the rules' choice out only when an alternative comes out
///     clearly ahead on average.
/// </summary>
/// <remarks>
///     Every action is tried against the same rolls (the same conditions turning up, the same chancy actions landing),
///     so the comparison is down to the actions rather than luck. The rolls are seeded from the craft as it stands, so
///     the same step always gets the same answer. "Clearly ahead" means by more than a small margin and by several times
///     the spread of the difference between them, since with many alternatives one will look a little better by chance.
///     Everything here is local, so playouts can run on any thread, as the simulator's mass runs do.
/// </remarks>
internal static class ExpertSolverLookahead
{
    /// <summary>Actions worth trying in place of the rules' choice. Openers and specialist actions stay the rules' call, since the player sets those up.</summary>
    private static readonly Skills[] Candidates =
    [
        Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.Groundwork, Skills.IntensiveSynthesis, Skills.PrudentSynthesis, Skills.RapidSynthesis,
        Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.PreparatoryTouch, Skills.PreciseTouch, Skills.PrudentTouch, Skills.RefinedTouch,
        Skills.TrainedFinesse, Skills.ByregotsBlessing, Skills.HastyTouch, Skills.DaringTouch,
        Skills.Veneration, Skills.Innovation, Skills.GreatStrides, Skills.WasteNot, Skills.WasteNot2, Skills.Manipulation,
        Skills.MastersMend, Skills.ImmaculateMend, Skills.Observe, Skills.FinalAppraisal, Skills.TrainedPerfection, Skills.TricksOfTrade,
    ];

    /// <summary>Playouts per action. More means steadier answers and a slower step.</summary>
    internal static int Samples = 32;

    /// <summary>How many alternatives, of those that look best over the first few playouts, get the full set.</summary>
    internal static int Finalists = 4;

    /// <summary>How many spreads (standard errors) ahead an alternative has to be to replace the rules' choice.</summary>
    internal static double Confidence = 2.5;

    /// <summary>
    ///     A few cores for the playouts at most, so the game, which runs in the same process, keeps the rest. On a
    ///     small CPU that's one core, and the playouts simply take longer off the game thread.
    /// </summary>
    private static readonly ParallelOptions Threads = new() { TaskScheduler = SolverThreads.Background, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4) };

    /// <summary>A playout this long has gone wrong somewhere; real crafts are far shorter.</summary>
    private const int MaxPlayoutSteps = 60;

    // Score bands, as in the standard lookahead: a finished craft beats one finished below its minimum quality, which
    // beats an unfinished one. Within finished crafts, quality counts, then (barely) time.
    private const double FinishedBand = 1_000_000;
    private const double QualityWeight = 1_000_000;
    private const double BelowMinimumBand = 10_000;
    private const double UnfinishedWeight = 1_000;

    /// <summary>Gains smaller than this (a fifth of a percent of the quality wanted) aren't worth leaving the rules for.</summary>
    private const double MinimumGain = QualityWeight * 0.002;

    public static Solver.Recommendation Improve(ExpertProfile profile, CraftState craft, StepState step, Solver.Recommendation rules)
    {
        // Crafts in the game come without condition odds, which would leave every playout on Normal
        if (craft.CraftConditionProbabilities.Length == 0)
            craft = craft with { CraftConditionProbabilities = craft.ConditionOdds };

        if (!Applies(craft, step, rules.Action))
        {
            return step.Index <= 1 && rules.Action is Skills.MuscleMemory or Skills.Reflect or Skills.QuickInnovation
                ? Opener(rules)
                : rules;
        }

        var target = Target(profile, craft);
        var samples = Math.Max(4, Samples);
        var rolls = Rolls(craft, step, samples);

        var baseline = Evaluate(profile, craft, step, rules.Action, target, rolls, samples);
        if (baseline == null)
            return rules; // the rules want something the simulator can't play; leave them to it

        // A quick look at every alternative over the first few playouts, then the full set of playouts for the few
        // that did best there. The alternatives are played out side by side, as each is a lot of playouts.
        var alternatives = Candidates.Where(a => a != rules.Action && Worth(craft, step, a, target)).ToArray();
        var screen = Math.Clamp(samples / 4, 4, samples);
        var quick = new Outcomes?[alternatives.Length];
        Parallel.For(0, alternatives.Length, Threads, i => quick[i] = Evaluate(profile, craft, step, alternatives[i], target, rolls, screen));
        var finalists = Enumerable.Range(0, alternatives.Length)
            .Where(i => quick[i] != null && Difference(quick[i]!, baseline).Gain > 0)
            .OrderByDescending(i => Difference(quick[i]!, baseline).Gain)
            .Take(Finalists)
            .ToArray();
        var full = new Outcomes?[finalists.Length];
        Parallel.For(0, finalists.Length, Threads, i => full[i] = screen == samples ? quick[finalists[i]] : Evaluate(profile, craft, step, alternatives[finalists[i]], target, rolls, samples));

        Outcomes? best = null;
        var bestAction = rules.Action;
        var bestGain = 0.0;
        for (var i = 0; i < finalists.Length; i++)
        {
            if (full[i] is not { } outcomes)
                continue;
            var (gain, spread) = Difference(outcomes, baseline);
            if (gain > MinimumGain && gain > Confidence * spread && gain > bestGain)
            {
                best = outcomes;
                bestAction = alternatives[finalists[i]];
                bestGain = gain;
            }
        }

        // The plan for the rest of the craft is the chosen action's middle-scoring playout. Conditions will take the
        // craft somewhere else, so it's made again next step, and its length is only an estimate.
        var rulesAction = rules.Action;
        var chosenAction = best == null ? rulesAction : bestAction;
        var chosen = best ?? baseline;
        var rest = TypicalRest(profile, craft, step, chosenAction, rolls, chosen);
        var index = step.Index;
        var overridden = best != null;
        return new(chosenAction, string.Format(SolversStrings.ExpertPlannedComment, index, index + rest.Count), () =>
        {
            var text = string.Format(SolversStrings.ExpertPlanHelp, samples);
            if (overridden)
                text += "\n\n" + string.Format(SolversStrings.ExpertPlanRulesSaid, StandardSolverLookahead.ActionName(rulesAction));
            return text + "\n\n" + string.Format(SolversStrings.ExpertPlanFootnote, SettingsStrings.ExpertSolverLookahead, SolversStrings.ExpertRecipeSolver);
        });
    }

    /// <summary>The opener comes from the expert settings rather than the lookahead. It still says so, and that the plan takes over after it.</summary>
    private static Solver.Recommendation Opener(Solver.Recommendation rules)
    {
        var opener = rules.Action;
        return new(opener, SolversStrings.OpenerComment,
            () => string.Format(SolversStrings.ExpertOpenerCommentHelp, StandardSolverLookahead.ActionName(opener), SettingsStrings.ExpertSolverLookahead, SolversStrings.ExpertRecipeSolver));
    }

    private static bool Applies(CraftState craft, StepState step, Skills rulesAction)
    {
        // The opener comes from the player's settings; Material Miracle rolls its conditions in a way that can't be
        // replayed, so playouts under it would disagree with each other
        if (step.Index <= 1 || step.MaterialMiracleActive)
            return false;

        // Specialist and stellar actions are opted into and limited; the rules decide when they're spent
        return rulesAction is not (Skills.None or Skills.MuscleMemory or Skills.Reflect or Skills.TrainedEye or Skills.CarefulObservation
            or Skills.HeartAndSoul or Skills.QuickInnovation or Skills.MaterialMiracle or Skills.SteadyHand);
    }

    /// <summary>The quality the rules aim for, or the recipe's maximum if that's nothing.</summary>
    private static int Target(ExpertProfile profile, CraftState craft)
    {
        var target = ExpertSolver.QualityTarget(profile.Settings, craft);
        return target > 0 ? target : craft.CraftQualityMax;
    }

    /// <summary>Skips actions that can't be used, or can't help: quality once there is enough, buffs that are still running, a repair with little to repair.</summary>
    private static bool Worth(CraftState craft, StepState step, Skills action, int target)
    {
        if (!Simulator.CanUseAction(craft, step, action))
            return false;

        var wantQuality = step.Quality < target;
        var missingDurability = craft.CraftDurability - step.Durability;
        return action switch
        {
            Skills.BasicTouch or Skills.StandardTouch or Skills.AdvancedTouch or Skills.PreparatoryTouch or Skills.PreciseTouch or Skills.PrudentTouch
                or Skills.RefinedTouch or Skills.TrainedFinesse or Skills.ByregotsBlessing or Skills.HastyTouch or Skills.DaringTouch => wantQuality,
            Skills.Innovation => wantQuality && step.InnovationLeft <= 1,
            Skills.GreatStrides => wantQuality && step.GreatStridesLeft == 0,
            Skills.Veneration => step.VenerationLeft <= 1,
            Skills.WasteNot or Skills.WasteNot2 => step.WasteNotLeft <= 1,
            Skills.Manipulation => step.ManipulationLeft <= 1,
            Skills.MastersMend => missingDurability >= 25,
            Skills.ImmaculateMend => missingDurability >= 40,
            Skills.FinalAppraisal => step.FinalAppraisalLeft == 0,
            _ => true,
        };
    }

    /// <summary>
    ///     Two rolls per step of every playout: whether the action lands, and which condition comes next. Seeded from
    ///     the craft as it stands, so the same step always plays out the same way.
    /// </summary>
    private static float[] Rolls(CraftState craft, StepState step, int samples)
    {
        var seed = HashCode.Combine(
            HashCode.Combine(step.Index, step.Progress, step.Quality, step.Durability, step.RemainingCP, step.Condition, step.IQStacks),
            HashCode.Combine(craft.CraftProgress, craft.CraftQualityMax, craft.CraftDurability, craft.StatCP));
        var rng = new Random(seed);
        var rolls = new float[samples * RollsPerSample];
        for (var i = 0; i < rolls.Length; i++)
            rolls[i] = rng.NextSingle();
        return rolls;
    }

    private const int RollsPerSample = 2 * (MaxPlayoutSteps + 1);

    /// <summary>How the craft ends, over every playout, if <paramref name="action"/> is used now; null if it can't be.</summary>
    private static Outcomes? Evaluate(ExpertProfile profile, CraftState craft, StepState step, Skills action, int target, float[] rolls, int samples)
    {
        var result = new Outcomes(samples);
        for (var k = 0; k < samples; k++)
        {
            if (PlayOut(profile, craft, step, action, rolls, k, null) is not var (final, seconds))
                return null;
            result.Scores[k] = Score(craft, final, seconds, target);
        }
        return result;
    }

    /// <summary>
    ///     One playout: <paramref name="action"/> now, then the rules, on the <paramref name="k"/>th set of rolls. The
    ///     actions after the first go in <paramref name="actions"/> if given. Null if <paramref name="action"/> can't be used.
    /// </summary>
    private static (StepState Final, double Seconds)? PlayOut(ExpertProfile profile, CraftState craft, StepState step, Skills action, float[] rolls, int k, List<Skills>? actions)
    {
        var at = k * RollsPerSample;
        var (res, next) = Simulator.Execute(craft, step, action, rolls[at], rolls[at + 1]);
        if (res == Simulator.ExecuteResult.CantUse)
            return null;

        var seconds = Seconds(action);
        for (var i = 1; i <= MaxPlayoutSteps && Simulator.Status(craft, next) == Simulator.CraftStatus.InProgress; i++)
        {
            var nextAction = ExpertSolver.SolveNextStep(profile, craft, next).Action;
            if (nextAction == Skills.None)
                break;

            var (r, after) = Simulator.Execute(craft, next, nextAction, rolls[at + 2 * i], rolls[at + 2 * i + 1]);
            if (r == Simulator.ExecuteResult.CantUse)
                break;

            actions?.Add(nextAction);
            seconds += Seconds(nextAction);
            next = after;
        }
        return (next, seconds);
    }

    /// <summary>
    ///     The actions after <paramref name="action"/> in its middle-scoring playout: one way the rest of the craft could
    ///     go, neither its luckiest nor its unluckiest, which is what the plan shows. Played again rather than kept from
    ///     the playouts, since keeping every playout's actions would cost far more than one more playout.
    /// </summary>
    private static List<Skills> TypicalRest(ExpertProfile profile, CraftState craft, StepState step, Skills action, float[] rolls, Outcomes outcomes)
    {
        var order = Enumerable.Range(0, outcomes.Scores.Length).OrderBy(k => outcomes.Scores[k]).ToArray();
        var actions = new List<Skills>();
        PlayOut(profile, craft, step, action, rolls, order[order.Length / 2], actions);
        return actions;
    }

    private static double Score(CraftState craft, StepState final, double seconds, int target)
    {
        if (final.Progress < craft.CraftProgress)
            return UnfinishedWeight * final.Progress / Math.Max(1, craft.CraftProgress);

        if (Simulator.Status(craft, final) == Simulator.CraftStatus.FailedMinQuality)
        {
            var minimum = Math.Max(1, Math.Max(craft.CraftRequiredQuality, craft.CraftQualityMin1));
            return BelowMinimumBand + UnfinishedWeight * final.Quality / minimum;
        }

        return FinishedBand + QualityWeight * QualityValue(craft, final.Quality, target) - seconds;
    }

    /// <summary>
    ///     What the quality reached is worth, from 0 to 1. Collectable tiers are what pays, so reaching each tier up to
    ///     the target counts for most of it; the rest goes up with the quality itself, so getting closer still counts.
    /// </summary>
    private static double QualityValue(CraftState craft, int quality, int target)
    {
        var smooth = target > 0 ? Math.Min(quality, target) / (double)target : 0;
        int tiers = 0, reached = 0;
        foreach (var tier in (ReadOnlySpan<int>)[craft.CraftQualityMin1, craft.CraftQualityMin2, craft.CraftQualityMin3])
        {
            if (tier <= 0 || tier > target)
                continue;
            tiers++;
            if (quality >= tier)
                reached++;
        }
        return tiers == 0 ? smooth : 0.8 * reached / tiers + 0.2 * smooth;
    }

    /// <summary>
    ///     How much better <paramref name="a"/> does than <paramref name="b"/> on average over the same rolls, and the
    ///     standard error of that. Over <paramref name="a"/>'s playouts, which can be the first few of <paramref name="b"/>'s.
    /// </summary>
    private static (double Gain, double Spread) Difference(Outcomes a, Outcomes b)
    {
        var n = Math.Min(a.Scores.Length, b.Scores.Length);
        double sum = 0, sumSquares = 0;
        for (var k = 0; k < n; k++)
        {
            var d = a.Scores[k] - b.Scores[k];
            sum += d;
            sumSquares += d * d;
        }
        var mean = sum / n;
        var variance = Math.Max(0, (sumSquares - n * mean * mean) / Math.Max(1, n - 1));
        return (mean, Math.Sqrt(variance / n));
    }

    /// <summary>Animation time. Any configured delay comes on top of every action.</summary>
    private static double Seconds(Skills action) => action.ActionIsLengthyAnimation() ? 2.5 : 1.25;

    /// <summary>Every playout's score for one action, in the order of the rolls.</summary>
    private sealed class Outcomes(int samples)
    {
        public readonly double[] Scores = new double[samples];
    }
}
