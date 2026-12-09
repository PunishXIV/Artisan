using Artisan.RawInformation.Character;
using System;

namespace Artisan.CraftingLogic;

public static class SolverUtils
{
    public static StepState? SimulateSolverExecution(Solver csolver, CraftState craft, int startingQuality)
    {
        var solver = csolver.Clone();
        var step = Simulator.CreateInitial(craft, startingQuality);
        while (Simulator.Status(craft, step) == Simulator.CraftStatus.InProgress)
        {
            var rec = solver.Solve(craft, step);
            var action = rec.Action;
            if (action == Skills.None)
                return null;

            var (res, next) = Simulator.Execute(craft, step, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                return null;

            step = next;
        }
        return step;
    }

    public static TimeSpan EstimateCraftTime(Solver csolver, CraftState craft, int startingQuality)
        => TimeToFinish(csolver.Clone(), craft, Simulator.CreateInitial(craft, startingQuality)).Time;

    /// <summary>
    ///     How long the rest of a craft should take from where it actually is. The solver has already been
    ///     asked about <paramref name="step"/> and answered <paramref name="nextAction"/>, so that action is
    ///     counted and the solver carries on from the step after it.
    /// </summary>
    public static TimeSpan EstimateRemainingTime(Solver csolver, CraftState craft, StepState step, Skills nextAction)
        => PlayOut(csolver, craft, step, nextAction).Time;

    /// <summary>
    ///     Plays the rest of a craft out the way <see cref="EstimateRemainingTime"/> does, giving both how long it should
    ///     take and the step it should end on. The end is null when the solver gives up or picks something it can't use
    ///     before the craft is over, so where it would end isn't known.
    /// </summary>
    public static (TimeSpan Time, StepState? Final) PlayOut(Solver csolver, CraftState craft, StepState step, Skills nextAction)
    {
        if (nextAction == Skills.None)
            return (TimeSpan.Zero, null);

        var (res, next) = Simulator.Execute(craft, step, nextAction, 0, 1);
        if (res == Simulator.ExecuteResult.CantUse)
            return (ActionDuration(nextAction), null);

        var (time, final) = TimeToFinish(csolver.Clone(), craft, next);
        return (ActionDuration(nextAction) + time, final);
    }

    /// <summary>How long one action is expected to take: its animation, plus whatever delay is configured before it.</summary>
    public static TimeSpan ActionDuration(Skills action)
    {
        var delay = P.Config.ReplicateMacroDelay ? 0 : (double)P.Config.AutoDelay + (P.Config.DelayRecommendation ? P.Config.RecommendationDelay : 0);
        bool length = action.ActionIsLengthyAnimation();
        var seconds = (length ? 2.5 : 1.25) + delay / 1000;
        if (P.Config.ReplicateMacroDelay)
            seconds += length ? 0.5 : 0.75;
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    ///     Plays the solver forward from <paramref name="step"/>, adding up the time its actions take, and gives the step
    ///     the craft ends on (null if it doesn't get to the end). The solver passed in is advanced.
    /// </summary>
    private static (TimeSpan Time, StepState? Final) TimeToFinish(Solver solver, CraftState craft, StepState step)
    {
        var duration = TimeSpan.Zero;
        while (Simulator.Status(craft, step) == Simulator.CraftStatus.InProgress)
        {
            var action = solver.Solve(craft, step).Action;
            if (action == Skills.None)
                return (duration, null);

            duration += ActionDuration(action);

            var (res, next) = Simulator.Execute(craft, step, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                return (duration, null);
            step = next;
        }
        return (duration, step);
    }
}
