using Artisan.RawInformation;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Condition = Artisan.CraftingLogic.CraftData.Condition;
using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
///     Lets the standard solver think ahead. The solver's rules pick an action from the craft as it is now. This
///     tries each sensible action instead, plays the rest of the craft out with the rules after it, and picks the
///     action whose craft ends best: finished, with the quality wanted, in the least time.
/// </summary>
/// <remarks>
///     The rules' own action is always tried too, and another one only wins if it ends strictly better, so with the
///     craft playing out as modelled this never does worse than the rules alone. Playouts assume Normal conditions
///     from the next step on, and that actions with a chance to fail (Rapid Synthesis, Hasty Touch) do fail. On a
///     normal recipe, conditions only change quality and Good and Excellent outweigh the Poor that follows
///     Excellent, so real crafts tend to beat the playout rather than fall short of it. The answer is worked out
///     afresh every step, so a lucky condition is used as soon as it shows up.
/// </remarks>
internal static class StandardSolverLookahead
{
    /// <summary>Actions worth trying in place of the rules' choice. Openers and specialist actions stay the rules' call, since the player sets those up.</summary>
    private static readonly Skills[] Candidates =
    [
        Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.Groundwork, Skills.IntensiveSynthesis, Skills.PrudentSynthesis, Skills.RapidSynthesis, Skills.DelicateSynthesis,
        Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.PreparatoryTouch, Skills.PreciseTouch, Skills.PrudentTouch, Skills.RefinedTouch,
        Skills.TrainedFinesse, Skills.ByregotsBlessing, Skills.HastyTouch, Skills.DaringTouch,
        Skills.Veneration, Skills.Innovation, Skills.GreatStrides, Skills.WasteNot, Skills.WasteNot2, Skills.Manipulation,
        Skills.MastersMend, Skills.ImmaculateMend, Skills.Observe, Skills.FinalAppraisal, Skills.TrainedPerfection, Skills.TricksOfTrade,
    ];

    /// <summary>A playout this long has gone wrong somewhere; real crafts are far shorter.</summary>
    private const int MaxPlayoutSteps = 80;

    /// <summary>Success roll under which every action succeeds.</summary>
    private const float Succeeds = 0f;

    /// <summary>Success roll under which actions with less than a 99% chance fail, and sure ones still succeed.</summary>
    private const float ChancyFails = 0.99f;

    /// <summary>Condition roll that gives Normal on a normal recipe (bar the forced Excellent to Poor).</summary>
    private const float NormalNext = 1f;

    // Score bands. A finished craft beats one finished below its minimum quality, which beats an unfinished one.
    private const double FinishedBand = 1_000_000;
    private const double QualityWeight = 1_000_000;
    private const double BelowMinimumBand = 10_000;
    private const double UnfinishedWeight = 1_000;

    /// <summary>Names an action for the recommendation's comment. Offline test runs, which have no game data, swap this out.</summary>
    internal static Func<Skills, string> ActionName = action => action.NameOfAction();

    /// <summary>
    ///     The "Dynamic opener" setting: when the rules open with Muscle Memory or Reflect, works out which of the two
    ///     gives the craft the best chance of reaching the quality wanted (see <see cref="BestOpener"/>) and opens with
    ///     that one.
    /// </summary>
    /// <remarks>
    ///     The openers are compared with conditions rolled at random, not on Normal conditions as plans are. On Normal
    ///     conditions both often get there and the quicker one looks best, but it can be the one with less to spare
    ///     when the real craft is less lucky.
    /// </remarks>
    public static Solver.Recommendation ChooseOpener(StandardSolver solver, CraftState craft, StepState step, Solver.Recommendation rules)
    {
        if (step.Index != 1 || rules.Action is not (Skills.MuscleMemory or Skills.Reflect) || craft.CraftExpert || craft.MissionHasMaterialMiracle)
            return rules;

        var other = rules.Action == Skills.MuscleMemory ? Skills.Reflect : Skills.MuscleMemory;
        if (!Simulator.CanUseAction(craft, step, other))
            return rules; // nothing to choose between

        var key = new OpenerKey(craft with { CraftConditionProbabilities = [], Recipe = default, LevelTable = default }, step with { },
            HashCode.Combine(P.Config.MaxPercentage, P.Config.StandardSolverLookahead, P.Config.UseTricksGood, P.Config.UseTricksExcellent, P.Config.MaxIQPrepTouch, P.Config.UseSpecialist));
        if (!Openers.TryGetValue(key, out var best))
        {
            best = BestOpener(solver, craft, step, rules.Action, other);
            if (Openers.Count > 256)
                Openers.Clear();
            Openers[key] = best;
        }

        other = best == Skills.MuscleMemory ? Skills.Reflect : Skills.MuscleMemory;
        return new(best, SolversStrings.DynamicOpenerComment, () => string.Format(SolversStrings.DynamicOpenerCommentHelp,
            ActionName(best), ActionName(other), SettingsStrings.StandardDynamicOpener, SolversStrings.StandardRecipeSolver, SettingsStrings.StandardOpener));
    }

    /// <summary>Playouts per opener. Both openers get the same rolls, so it's the opener that differs and not the luck.</summary>
    internal static int OpenerSamples = 24;

    private readonly record struct OpenerKey(CraftState Craft, StepState Start, int Settings);

    /// <summary>
    ///     Openers already picked. Every craft of a recipe starts the same way, so a run of them only pays for the
    ///     playouts once.
    /// </summary>
    private static readonly ConcurrentDictionary<OpenerKey, Skills> Openers = new();

    private static readonly ParallelOptions OpenerThreads = new() { TaskScheduler = SolverThreads.Background, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4) };

    /// <summary>
    ///     Plays the craft out <see cref="OpenerSamples"/> times after each opener, with conditions rolled the way the
    ///     recipe rolls them and the solver itself (plans, replans and all) choosing every action after, and returns
    ///     the opener that does better on average. The rules' own opener keeps a tie.
    /// </summary>
    private static Skills BestOpener(StandardSolver solver, CraftState craft, StepState step, Skills rulesOpener, Skills other)
    {
        var target = QualityTarget(craft);
        var samples = Math.Max(4, OpenerSamples);
        // Conditions are rolled with the recipe's odds, but the solver sees the craft as it really is, so its plans
        // and their caches are the same ones the craft itself will use
        var rolling = craft.CraftConditionProbabilities.Length > 0 ? craft : craft with { CraftConditionProbabilities = craft.ConditionOdds };
        var rng = new Random(HashCode.Combine(craft.CraftProgress, craft.CraftQualityMax, craft.CraftDurability, craft.StatCP, craft.StatControl, craft.StatCraftsmanship));
        var rolls = new float[samples * 2 * (MaxPlayoutSteps + 1)];
        for (var i = 0; i < rolls.Length; i++)
            rolls[i] = rng.NextSingle();

        Skills[] openers = [rulesOpener, other];
        var scores = new double[openers.Length * samples];
        Parallel.For(0, scores.Length, OpenerThreads, i =>
        {
            var opener = openers[i / samples];
            var at = i % samples * 2 * (MaxPlayoutSteps + 1);
            var (result, next) = Simulator.Execute(rolling, step, opener, rolls[at], rolls[at + 1]);
            if (result == Simulator.ExecuteResult.CantUse)
            {
                scores[i] = double.NaN;
                return;
            }

            var player = (StandardSolver)solver.Clone();
            var seconds = Seconds(opener);
            for (var s = 1; s <= MaxPlayoutSteps && Simulator.Status(craft, next) == Simulator.CraftStatus.InProgress; s++)
            {
                var action = player.Solve(craft, next).Action;
                if (action == Skills.None)
                    break;
                var (res, after) = Simulator.Execute(rolling, next, action, rolls[at + 2 * s], rolls[at + 2 * s + 1]);
                if (res == Simulator.ExecuteResult.CantUse)
                    break;
                seconds += Seconds(action);
                next = after;
            }
            scores[i] = Score(craft, next, seconds, target);
        });

        double Average(int o) => scores.Skip(o * samples).Take(samples).Average();
        var mine = Average(0);
        var theirs = Average(1);
        return double.IsNaN(mine) || theirs > mine + 1e-6 ? other : rulesOpener;
    }

    public static Solver.Recommendation Improve(StandardSolver solver, CraftState craft, StepState step, Solver.Recommendation rules)
    {
        if (!Applies(craft, step, rules.Action))
        {
            solver.ClearPlan();
            // An opener the dynamic opener picked already says why
            return rules.Action is Skills.MuscleMemory or Skills.Reflect && rules.Explain == null ? Opener(craft, step, rules) : rules;
        }

        // Still on the plan made earlier, and the craft went as it expected: carry on with it
        if (solver.NextPlanned(step) is var (planned, index, length))
            return Planned(planned, index, length);

        var target = QualityTarget(craft);
        var bestScore = Evaluate(solver, craft, step, rules.Action, target);
        if (double.IsNaN(bestScore))
        {
            solver.ClearPlan();
            return rules; // the rules want something the simulator can't play; leave them to it
        }

        var best = rules.Action;
        foreach (var action in Candidates)
        {
            if (action == rules.Action || !Worth(craft, step, action, target))
                continue;

            var score = Evaluate(solver, craft, step, action, target);
            if (score > bestScore + 1e-6)
            {
                bestScore = score;
                best = action;
            }
        }

        // A whole plan for the rest of the craft, against carrying on with the plan already being followed (the craft
        // has strayed from it, usually by a condition). Either is only taken if, played out the same way, it ends
        // better than the one-step choice above.
        if (step.Quality < target)
        {
            var remainder = solver.PlanRemainder();
            var replan = remainder.Length > 0;
            Skills[]? chosen = null;
            StepState[]? chosenExpected = null;
            foreach (var plan in new[] { remainder, StandardSolverPlanner.Plan(craft, step, target, replan) ?? [] })
            {
                if (plan.Length == 0)
                    continue;
                var (planScore, expected) = Replay(craft, step, plan, target);
                if (!(planScore > bestScore + 1e-6))
                    continue; // also false for NaN: a plan the simulator can't play out
                bestScore = planScore;
                chosen = plan;
                chosenExpected = expected;
            }
            if (chosen != null)
            {
                solver.SetPlan(chosen, chosenExpected!);
                return Planned(chosen[0], 0, chosen.Length);
            }
        }

        solver.ClearPlan();
        if (best == rules.Action)
            return rules;
        var rulesAction = rules.Action;
        return new(best, string.Format(SolversStrings.LookaheadComment, ActionName(rulesAction)),
            () => string.Format(SolversStrings.LookaheadCommentHelp, ActionName(rulesAction), SettingsStrings.StandardSolverLookahead, SolversStrings.StandardRecipeSolver));
    }

    /// <summary>
    ///     The opener, which comes from the player's opener setting rather than the plan. It still says so, and that
    ///     the plan takes over after it, so the craft's first step isn't left blank.
    /// </summary>
    private static Solver.Recommendation Opener(CraftState craft, StepState step, Solver.Recommendation rules)
    {
        // Only where planning would otherwise run: not expert recipes or Material Miracle
        if (!Applies(craft, step, Skills.BasicSynthesis))
            return rules;

        var opener = rules.Action;
        return new(opener, string.Format(SolversStrings.OpenerComment, ActionName(opener)),
            () => string.Format(SolversStrings.OpenerCommentHelp, ActionName(opener), SettingsStrings.StandardSolverLookahead, SolversStrings.StandardRecipeSolver));
    }

    /// <summary>A step of the plan, with an explanation for players: what a plan is, and when it gets remade.</summary>
    private static Solver.Recommendation Planned(Skills action, int index, int length)
    {
        return new(action, string.Format(SolversStrings.PlannedComment, index + 1, length),
            () => string.Format(SolversStrings.PlannedCommentHelp, index + 1, length, SettingsStrings.StandardSolverLookahead, SolversStrings.StandardRecipeSolver));
    }

    /// <summary>
    ///     Plays a plan out in the real simulator the way playouts are played, and scores how it ends. Also gives the
    ///     state expected before each action, so the solver can tell whether the craft is still going to plan.
    /// </summary>
    private static (double Score, StepState[] Expected) Replay(CraftState craft, StepState step, Skills[] plan, int target)
    {
        var expected = new StepState[plan.Length];
        var seconds = 0.0;
        for (var i = 0; i < plan.Length; i++)
        {
            expected[i] = step;
            if (Simulator.Status(craft, step) != Simulator.CraftStatus.InProgress)
                return (double.NaN, expected); // finished or failed before the plan ran out: the planner's model disagrees
            var (result, next) = Simulator.Execute(craft, step, plan[i], ChancyFails, NormalNext);
            if (result != Simulator.ExecuteResult.Succeeded)
                return (double.NaN, expected);
            seconds += Seconds(plan[i]);
            step = next;
        }
        return (Score(craft, step, seconds, target), expected);
    }

    private static bool Applies(CraftState craft, StepState step, Skills rulesAction)
    {
        // Expert conditions change durability, CP and progress too, so a Normal playout says little about them.
        // Material Miracle hands the craft to the expert solver and rolls its conditions at random.
        if (craft.CraftExpert || craft.MissionHasMaterialMiracle || step.MaterialMiracleActive)
            return false;

        // Openers follow the player's opener setting; specialist actions are opted into and use up delineations
        if (rulesAction is Skills.None or Skills.MuscleMemory or Skills.Reflect or Skills.TrainedEye
            or Skills.CarefulObservation or Skills.HeartAndSoul or Skills.QuickInnovation or Skills.MaterialMiracle or Skills.SteadyHand)
            return false;

        // The player has asked for Tricks of the Trade on this condition, whatever else could be done
        if (rulesAction == Skills.TricksOfTrade
            && (step.Condition == Condition.Good && P.Config.UseTricksGood || step.Condition == Condition.Excellent && P.Config.UseTricksExcellent))
            return false;

        return true;
    }

    /// <summary>The quality past which more is worth nothing: the HQ chance or collectable tier the solver is set to aim for, or the recipe's minimum.</summary>
    internal static int QualityTarget(CraftState craft)
    {
        int target;
        if (craft.CraftQualityMin1 != 0)
        {
            StandardSolver.GoingForQuality(craft, Simulator.CreateInitial(craft, 0), out target);
        }
        else if (!craft.CraftHQ || craft.CraftQualityMax <= 0 || P.Config.MaxPercentage <= 0)
        {
            target = 0;
        }
        else
        {
            // The least quality whose HQ chance reaches the configured percentage, measured the way the rules measure it
            var max = craft.CraftQualityMax;
            var wanted = Math.Min(P.Config.MaxPercentage, 100);
            var percent = 0;
            while (percent < 100 && Calculations.GetHQChance(percent) < wanted)
                percent++;
            target = (int)Math.Ceiling(percent * max / 100.0);
            while (target < max && Calculations.GetHQChance(target * 100.0 / max) < wanted)
                target++;
        }
        return Math.Max(target, craft.CraftRequiredQuality);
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
            Skills.BasicTouch or Skills.StandardTouch or Skills.AdvancedTouch or Skills.PreciseTouch or Skills.PrudentTouch or Skills.RefinedTouch
                or Skills.TrainedFinesse or Skills.ByregotsBlessing or Skills.HastyTouch or Skills.DaringTouch or Skills.Observe => wantQuality,
            Skills.PreparatoryTouch => wantQuality && step.IQStacks < P.Config.MaxIQPrepTouch,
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

    /// <summary>How well the craft ends if <paramref name="action"/> is used now and the rules play the rest; NaN if it can't be used.</summary>
    private static double Evaluate(StandardSolver solver, CraftState craft, StepState step, Skills action, int target)
    {
        if (!Simulator.CanUseAction(craft, step, action))
            return double.NaN;

        var chance = Math.Clamp(Simulator.GetSuccessRate(step, action), 0, 1);
        var score = chance * PlayOut(solver, craft, step, action, Succeeds, target);
        if (chance < 1)
            score += (1 - chance) * PlayOut(solver, craft, step, action, ChancyFails, target);
        return score;
    }

    private static double PlayOut(StandardSolver solver, CraftState craft, StepState step, Skills action, float successRoll, int target)
    {
        var (result, next) = Simulator.Execute(craft, step, action, successRoll, NormalNext);
        if (result == Simulator.ExecuteResult.CantUse)
            return double.NaN;

        var seconds = Seconds(action);
        var rules = solver.CloneForPlayout();
        for (var i = 0; i < MaxPlayoutSteps && Simulator.Status(craft, next) == Simulator.CraftStatus.InProgress; i++)
        {
            var nextAction = rules.SolveByRules(craft, next).Action;
            if (nextAction == Skills.None)
                break;

            var (res, after) = Simulator.Execute(craft, next, nextAction, ChancyFails, NormalNext);
            if (res == Simulator.ExecuteResult.CantUse)
                break;

            seconds += Seconds(nextAction);
            next = after;
        }
        return Score(craft, next, seconds, target);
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

        var quality = target > 0 ? QualityWeight * Math.Min(final.Quality, target) / target : 0;
        return FinishedBand + quality - seconds;
    }

    /// <summary>Animation time. Any configured delay comes on top of every action, so it only favours plans with fewer steps more strongly than this.</summary>
    private static double Seconds(Skills action) => action.ActionIsLengthyAnimation() ? 2.5 : 1.25;
}
