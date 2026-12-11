using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Condition = Artisan.CraftingLogic.CraftData.Condition;
using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
///     Plans a whole craft ahead for the standard solver, in the spirit of Raphael (github.com/KonaeAkira/raphael-rs)
///     but fast enough to run between two actions.
/// </summary>
/// <remarks>
///     <para>
///     Raphael proves its rotation is the best there is: a best-first search that prunes with exact tables of how much
///     quality and progress a craft can still reach. That takes seconds. This keeps Raphael's ideas but gives up the
///     proof:
///     </para>
///     <list type="bullet">
///     <item>A small simulator on a value-type state, so millions of actions can be tried quickly.</item>
///     <item>
///         An optimistic table of the most quality a budget can still buy. As in Raphael, durability is turned into
///         CP at the cheapest rate the crafter can repair it, which leaves one number to index by.
///     </item>
///     <item>A table of the least CP (with durability counted the same way) the remaining progress needs.</item>
///     <item>
///         Two more of the fewest steps the remaining progress and quality need, which, as in Raphael, puts the
///         quicker of two equally good crafts first.
///     </item>
///     <item>
///         A beam search: step by step, only the most promising thousand or so crafts carry on, ranked by those
///         tables, after dropping any another craft beats outright (Raphael's Pareto fronts, in small). Raphael
///         expands everything its bounds can't rule out; a beam can miss the best rotation, but its cost is fixed.
///     </item>
///     </list>
///     <para>
///     Like Raphael's default mode, the plan assumes Normal conditions after the current step and leaves out actions
///     that can fail. The current step's real condition is used, so Good and Excellent are spent well. Tables and
///     plans depend only on the craft and the state they start from, so they're kept and shared: simulating the
///     same craft again, in the recipe window or the simulator, costs almost nothing.
///     </para>
/// </remarks>
internal static class StandardSolverPlanner
{
    /// <summary>Off leaves the lookahead to its one-step tries. For measuring what the planner adds (offline benchmarks set it).</summary>
    internal static bool Enabled = true;

    /// <summary>
    ///     How many crafts in progress each step keeps. Wider finds better plans, slower; with dominated crafts
    ///     dropped, 1024 came within a few percent of Raphael's best on every craft tested (Normal conditions), in
    ///     roughly 30-150 ms for a whole craft. Plans are kept, so a recipe's first plan is only made once.
    /// </summary>
    internal static int BeamWidth = 1024;

    /// <summary>Width for planning again mid-craft. The plan being followed is still there to fall back on, so this can be cheap.</summary>
    internal static int ReplanWidth = 256;

    /// <summary>No real craft gets near this many steps.</summary>
    private const int MaxDepth = 60;

    /// <summary>The actions plans are made of. Actions that can fail, openers and specialist actions are left out.</summary>
    private static readonly Skills[] Actions =
    [
        Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.Groundwork, Skills.PrudentSynthesis, Skills.DelicateSynthesis, Skills.IntensiveSynthesis,
        Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.Observe, Skills.PreparatoryTouch, Skills.PrudentTouch, Skills.RefinedTouch,
        Skills.TrainedFinesse, Skills.ByregotsBlessing, Skills.PreciseTouch,
        Skills.Innovation, Skills.GreatStrides, Skills.Veneration, Skills.WasteNot, Skills.WasteNot2, Skills.Manipulation,
        Skills.MastersMend, Skills.ImmaculateMend, Skills.TrainedPerfection, Skills.TricksOfTrade,
    ];

    // Combo states: what the previous action means for the next one's cost or effect
    private const byte ComboNone = 0, ComboBasic = 1, ComboStandard = 2, ComboObserve = 3;
    private const int Combos = 4;

    private const byte CondNormal = 0, CondGood = 1, CondExcellent = 2, CondPoor = 3;

    /// <summary>A craft as the planner sees it: just what changes what an action does.</summary>
    private struct PState : IEquatable<PState>
    {
        public int Progress, Quality;
        public short Durability, CP;
        public byte IQ, WasteNot, Manipulation, GreatStrides, Innovation, Veneration, MuscleMemory, Combo, Cond;
        public bool TPAvailable, TPActive;

        public readonly bool Equals(PState o) => Progress == o.Progress && Quality == o.Quality && Durability == o.Durability && CP == o.CP && IQ == o.IQ
            && WasteNot == o.WasteNot && Manipulation == o.Manipulation && GreatStrides == o.GreatStrides && Innovation == o.Innovation
            && Veneration == o.Veneration && MuscleMemory == o.MuscleMemory && Combo == o.Combo && Cond == o.Cond && TPAvailable == o.TPAvailable && TPActive == o.TPActive;

        public override readonly bool Equals(object? obj) => obj is PState o && Equals(o);

        public override readonly int GetHashCode() => HashCode.Combine(Progress, Quality, Durability | CP << 16,
            IQ | WasteNot << 4 | Manipulation << 8 | GreatStrides << 12 | Innovation << 16 | Veneration << 20 | MuscleMemory << 24,
            Combo | Cond << 2 | (TPAvailable ? 16 : 0) | (TPActive ? 32 : 0));
    }

    /// <summary>Everything a plan depends on besides the state it starts from.</summary>
    private readonly record struct CraftKey(int Level, int BaseProgress, int BaseQuality, int MaxCP, int MaxProgress, int MaxQuality, int MaxDurability,
        bool Manipulation, bool SplendorCosmic, int Target, int MaxIQPrepTouch);

    /// <summary>The bound tables and settings for one craft. Built once, then read from any thread.</summary>
    private sealed class Model
    {
        public readonly CraftKey Key;
        public readonly bool[] Allowed = new bool[Actions.Length];
        /// <summary>CP per 5 durability at the cheapest way this crafter has to restore or save it.</summary>
        public readonly double DuraCost;
        /// <summary>Most quality reachable with a CP budget, from IQ/Innovation/Great Strides/combo. Indexed by <see cref="QIndex"/>.</summary>
        public readonly int[] QualityBound;
        public readonly int MaxBudget;
        /// <summary>Least CP needed for the remaining progress, by Veneration and Muscle Memory left. Indexed by <see cref="PIndex"/>.</summary>
        public readonly double[] ProgressCost;
        /// <summary>Most quality reachable in a number of steps, CP and durability no object. Indexed by <see cref="QIndex"/> with steps for budget.</summary>
        public readonly int[] StepQuality;
        /// <summary>Fewest steps the remaining progress needs, CP and durability no object. Indexed by <see cref="PIndex"/>.</summary>
        public readonly byte[] ProgressSteps;
        public const int MaxStepBound = 40;

        public Model(CraftKey key)
        {
            Key = key;
            for (var i = 0; i < Actions.Length; i++)
                Allowed[i] = key.Level >= Simulator.MinLevel(Actions[i]) && (Actions[i] != Skills.Manipulation || key.Manipulation);

            var cost = double.MaxValue;
            if (IsAllowed(Skills.MastersMend)) cost = Math.Min(cost, 88 / 6.0);
            if (IsAllowed(Skills.Manipulation)) cost = Math.Min(cost, 96 / 8.0);
            if (IsAllowed(Skills.ImmaculateMend)) cost = Math.Min(cost, 112.0 / Math.Max(1, key.MaxDurability / 5));
            if (IsAllowed(Skills.WasteNot)) cost = Math.Min(cost, 56 / 4.0);
            if (IsAllowed(Skills.WasteNot2)) cost = Math.Min(cost, 98 / 8.0);
            DuraCost = cost == double.MaxValue ? 1000 : cost;

            MaxBudget = (int)Math.Min(4000, key.MaxCP + 20 + DuraCost * (key.MaxDurability / 5 + 1 + 8 + 8 + 4));
            QualityBound = BuildQualityBound(false);
            StepQuality = BuildQualityBound(true);
            ProgressCost = new double[PIndex(key.MaxProgress + 1, 0, 0)];
            BuildProgressCost(ProgressCost, false);
            ProgressSteps = new byte[ProgressCost.Length];
            var steps = ArrayPool<double>.Shared.Rent(ProgressCost.Length);
            BuildProgressCost(steps, true);
            for (var i = 0; i < ProgressSteps.Length; i++)
                ProgressSteps[i] = (byte)Math.Min(255, steps[i]);
            ArrayPool<double>.Shared.Return(steps);
        }

        public bool IsAllowed(Skills a) => Allowed[Array.IndexOf(Actions, a)];

        public static int QIndex(int budget, int iq, int inno, int gs, int combo) => (((budget * 11 + iq) * 5 + inno) * 4 + gs) * Combos + combo;
        public int PIndex(int remaining, int vene, int mume) => (remaining * 5 + vene) * 6 + mume;

        private int QualityGain(Skills a, int iq, bool inno, bool gs, byte cond)
        {
            var potency = a switch
            {
                Skills.BasicTouch => 100,
                Skills.StandardTouch => 125,
                Skills.AdvancedTouch => 150,
                Skills.PreparatoryTouch => 200,
                Skills.PreciseTouch => 150,
                Skills.PrudentTouch => 100,
                Skills.TrainedFinesse => 100,
                Skills.ByregotsBlessing => 100 + 20 * iq,
                Skills.DelicateSynthesis => 100,
                Skills.RefinedTouch => 100,
                _ => 0
            };
            if (potency == 0)
                return 0;
            var conditionQuarters = cond switch { CondGood => Key.SplendorCosmic ? 7 : 6, CondExcellent => 16, CondPoor => 2, _ => 4 };
            return Simulator.QualityIncrease(Key.BaseQuality, potency, iq, gs, inno, conditionQuarters);
        }

        public int Quality(in PState s, Skills a) => QualityGain(a, s.IQ, s.Innovation > 0, s.GreatStrides > 0, s.Cond);

        public int Progress(in PState s, Skills a, int duraCost)
        {
            var potency = a switch
            {
                Skills.BasicSynthesis => Key.Level >= 31 ? 120 : 100,
                Skills.CarefulSynthesis => Key.Level >= 82 ? 180 : 150,
                Skills.Groundwork => s.Durability >= duraCost ? Key.Level >= 86 ? 360 : 300 : Key.Level >= 86 ? 180 : 150,
                Skills.IntensiveSynthesis => 400,
                Skills.PrudentSynthesis => 180,
                Skills.DelicateSynthesis => Key.Level >= 94 ? 150 : 100,
                _ => 0
            };
            return potency == 0 ? 0 : ProgressFor(potency, s.MuscleMemory > 0, s.Veneration > 0);
        }

        private int ProgressFor(int potency, bool mume, bool vene) => Simulator.ProgressIncrease(Key.BaseProgress, potency, mume, vene, false);

        /// <summary>
        ///     The most quality each budget can buy, from each IQ/Innovation/Great Strides/combo state, using touches
        ///     alone: no progress, durability paid for in CP. Never below the truth, which makes it safe for ranking.
        /// </summary>
        private int[] BuildQualityBound(bool bySteps)
        {
            Skills[] touches = [Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.Observe, Skills.PreparatoryTouch, Skills.PrudentTouch,
                Skills.RefinedTouch, Skills.TrainedFinesse, Skills.ByregotsBlessing, Skills.Innovation, Skills.GreatStrides];
            var usable = Array.FindAll(touches, IsAllowed);
            var limit = bySteps ? MaxStepBound : MaxBudget;
            const int States = 11 * 5 * 4 * Combos; // QIndex(budget, ...) == budget * States + QIndex(0, ...)

            // Every move from every buff state, worked out once: what it costs, what it gains, where it leads
            var moves = new List<(int Cost, int Gain, int Next)>[States];
            for (var iq = 0; iq <= 10; iq++)
            for (var inno = 0; inno <= 4; inno++)
            for (var gs = 0; gs <= 3; gs++)
            for (var combo = 0; combo < Combos; combo++)
            {
                var list = moves[QIndex(0, iq, inno, gs, combo)] = new();
                foreach (var a in usable)
                {
                    if (a == Skills.TrainedFinesse && iq < 10 || a == Skills.ByregotsBlessing && iq == 0)
                        continue;
                    var cost = bySteps ? 1 : Simulator.GetBaseCPCost(a, ComboSkill((byte)combo)) + (int)(DuraUnits(a) * DuraCost);
                    var gain = QualityGain(a, iq, inno > 0, gs > 0, CondNormal);
                    var nIq = a == Skills.ByregotsBlessing ? 0 : Math.Min(10, iq + (gain > 0 ? 1 : 0) + (a is Skills.PreparatoryTouch || a == Skills.RefinedTouch && combo == ComboBasic ? 1 : 0));
                    var nInno = a == Skills.Innovation ? 4 : Math.Max(0, inno - 1);
                    var nGs = a == Skills.GreatStrides ? 3 : gain > 0 ? 0 : Math.Max(0, gs - 1);
                    list.Add((cost, gain, QIndex(0, nIq, nInno, nGs, NextCombo(a))));
                }
            }
            var flat = Array.ConvertAll(moves, l => l.ToArray());

            var table = new int[(limit + 1) * States];
            for (var c = 0; c <= limit; c++)
            {
                var row = c * States;
                for (var state = 0; state < States; state++)
                {
                    var best = c > 0 ? table[row - States + state] : 0;
                    foreach (var (cost, gain, next) in flat[state])
                    {
                        if (cost > c)
                            continue;
                        var value = gain + table[row - cost * States + next];
                        if (value > best)
                            best = value;
                    }
                    table[row + state] = best;
                }
            }
            return table;
        }

        /// <summary>The least CP (durability counted as CP) that gets the remaining progress done, with Veneration used as well as it can be.</summary>
        private void BuildProgressCost(double[] table, bool bySteps)
        {
            Skills[] synths = [Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.Groundwork, Skills.PrudentSynthesis, Skills.DelicateSynthesis];
            var usable = Array.FindAll(synths, IsAllowed);
            var veneration = IsAllowed(Skills.Veneration);
            Array.Clear(table, 0, PIndex(1, 0, 0)); // a rented array isn't empty
            for (var r = 1; r <= Key.MaxProgress; r++)
            for (var vene = 4; vene >= 0; vene--)
            for (var mume = 0; mume <= 5; mume++)
            {
                var best = double.MaxValue;
                foreach (var a in usable)
                {
                    var potency = a switch
                    {
                        Skills.BasicSynthesis => Key.Level >= 31 ? 120 : 100,
                        Skills.CarefulSynthesis => Key.Level >= 82 ? 180 : 150,
                        Skills.Groundwork => Key.Level >= 86 ? 360 : 300,
                        Skills.PrudentSynthesis => 180,
                        _ => Key.Level >= 94 ? 150 : 100,
                    };
                    var gained = ProgressFor(potency, mume > 0, vene > 0);
                    if (gained <= 0)
                        continue;
                    var cost = (bySteps ? 1 : Simulator.GetBaseCPCost(a, Skills.None) + DuraUnits(a) * DuraCost)
                        + table[PIndex(Math.Max(0, r - gained), Math.Max(0, vene - 1), 0)];
                    best = Math.Min(best, cost);
                }
                if (veneration && vene <= 1)
                    best = Math.Min(best, (bySteps ? 1 : 18) + table[PIndex(r, 4, Math.Max(0, mume - 1))]);
                table[PIndex(r, vene, mume)] = best;
            }
        }
    }

    private static int DuraUnits(Skills a) => a switch
    {
        Skills.Groundwork or Skills.PreparatoryTouch => 4,
        Skills.PrudentSynthesis or Skills.PrudentTouch => 1,
        Skills.BasicSynthesis or Skills.CarefulSynthesis or Skills.IntensiveSynthesis or Skills.DelicateSynthesis or Skills.BasicTouch or Skills.StandardTouch
            or Skills.AdvancedTouch or Skills.PreciseTouch or Skills.RefinedTouch or Skills.ByregotsBlessing => 2,
        _ => 0
    };

    private static Skills ComboSkill(byte combo) => combo switch
    {
        ComboBasic => Skills.BasicTouch,
        ComboStandard => Skills.StandardTouch,
        ComboObserve => Skills.Observe,
        _ => Skills.None
    };

    private static byte NextCombo(Skills a) => a switch
    {
        Skills.BasicTouch => ComboBasic,
        Skills.StandardTouch => ComboStandard,
        Skills.Observe => ComboObserve,
        _ => ComboNone
    };

    private static readonly ConcurrentDictionary<CraftKey, Lazy<Model>> Models = new();
    private static readonly ConcurrentDictionary<(CraftKey, PState, int Width), Skills[]?> Plans = new();

    /// <summary>
    ///     A plan from <paramref name="step"/> to the end of the craft, or null if the planner can't make one.
    ///     The plan is only a proposal; the caller checks it in the real simulator before following it.
    /// </summary>
    public static Skills[]? Plan(CraftState craft, StepState step, int target, bool replan)
    {
        if (!Enabled || craft.CraftProgress <= 0 || craft.CraftProgress > 100_000 || step.Condition is not (Condition.Normal or Condition.Good or Condition.Excellent or Condition.Poor))
            return null;

        var key = new CraftKey(craft.StatLevel, Simulator.BaseProgress(craft), Simulator.BaseQuality(craft), craft.StatCP, craft.CraftProgress, craft.CraftQualityMax,
            craft.CraftDurability, craft.UnlockedManipulation, craft.SplendorCosmic, target, P.Config.MaxIQPrepTouch);

        var start = FromStep(step);
        var width = replan ? ReplanWidth : BeamWidth;
        // Looked up before the tables, so a plan already made doesn't rebuild them
        if (Plans.TryGetValue((key, start, width), out var made))
            return made;

        // A craft's tables run to a few MB; a handful covers a crafting list's worth of recipes
        if (Models.Count > 4)
            Models.Clear();
        var model = Models.GetOrAdd(key, k => new Lazy<Model>(() => new Model(k))).Value;
        if (Plans.Count > 50_000)
            Plans.Clear();
        return Plans.GetOrAdd((key, start, width), _ => Search(model, start, width));
    }

    private static PState FromStep(StepState step) => new()
    {
        Progress = step.Progress,
        Quality = step.Quality,
        Durability = (short)step.Durability,
        CP = (short)step.RemainingCP,
        IQ = (byte)step.IQStacks,
        WasteNot = (byte)step.WasteNotLeft,
        Manipulation = (byte)step.ManipulationLeft,
        GreatStrides = (byte)step.GreatStridesLeft,
        Innovation = (byte)step.InnovationLeft,
        Veneration = (byte)step.VenerationLeft,
        MuscleMemory = (byte)step.MuscleMemoryLeft,
        Combo = NextCombo(step.PrevComboAction),
        Cond = step.Condition switch { Condition.Good => CondGood, Condition.Excellent => CondExcellent, Condition.Poor => CondPoor, _ => CondNormal },
        TPAvailable = step.TrainedPerfectionAvailable,
        TPActive = step.TrainedPerfectionActive,
    };

    private record struct Node
    {
        public PState State;
        public int Parent;
        public Skills Action;
        public float Seconds;
        public int Rank;
        public double Slack;
        public int Steps;
    }

    // A search's working memory, kept between searches: megabytes of garbage per plan would stall the game when collected
    private sealed class Scratch
    {
        public readonly List<Node> Children = new();
        public readonly Dictionary<PState, int> Seen = new();
        public readonly List<int> Front = new();
        public Node[] Layer = [];
        public long[] Keys = [];
        public int[] Order = [];
        public (long Group, int Quality, int Durability, int CP, int Index)[] Groups = [];
        public bool[] Alive = [];

        public static T[] Room<T>(ref T[] array, int size)
        {
            if (array.Length < size)
                array = new T[Math.Max(size, array.Length * 2)];
            return array;
        }
    }

    private const int ScratchKept = 4;
    private static readonly ConcurrentBag<Scratch> Scratches = new();

    private static Skills[]? Search(Model m, PState start, int width)
    {
        if (!Scratches.TryTake(out var scratch))
            scratch = new();
        try
        {
            return Search(m, start, width, scratch);
        }
        finally
        {
            if (Scratches.Count < ScratchKept)
                Scratches.Add(scratch);
        }
    }

    private static Skills[]? Search(Model m, PState start, int width, Scratch scratch)
    {
        var target = m.Key.Target;
        // How each layer's crafts were reached, to trace the plan back; the crafts themselves are only kept for one layer
        var layers = new List<(int Parent, Skills Action)[]>();
        var layer = Scratch.Room(ref scratch.Layer, Math.Max(1, width));
        layer[0] = new Node { State = start, Parent = -1, Action = Skills.None };
        var layerCount = 1;
        layers.Add([(-1, Skills.None)]);

        // Best finished craft so far: its quality (capped at the target) and time, and where it ends
        var bestQuality = -1;
        var bestSeconds = float.MaxValue;
        (int Layer, int Index, Skills Action) bestEnd = (-1, -1, Skills.None);

        var children = scratch.Children;
        var seen = scratch.Seen;
        for (var depth = 0; depth < MaxDepth && layerCount > 0; depth++)
        {
            children.Clear();
            seen.Clear();
            for (var p = 0; p < layerCount; p++)
            {
                ref readonly var parent = ref layer[p];
                for (var i = 0; i < Actions.Length; i++)
                {
                    if (!m.Allowed[i])
                        continue;
                    var action = Actions[i];
                    if (!Sensible(m, parent.State, action) || !Apply(m, parent.State, action, out var next))
                        continue;

                    var seconds = parent.Seconds + (Calculations.ActionIsLengthyAnimation(action) ? 2.5f : 1.25f);
                    if (next.Progress >= m.Key.MaxProgress)
                    {
                        var quality = Math.Min(next.Quality, target);
                        if (quality > bestQuality || quality == bestQuality && seconds < bestSeconds)
                        {
                            bestQuality = quality;
                            bestSeconds = seconds;
                            bestEnd = (depth, p, action);
                        }
                        continue;
                    }
                    if (next.Durability <= 0)
                        continue;

                    // Reached already this step by another route: keep whichever got here quicker
                    if (seen.TryGetValue(next, out var at))
                    {
                        if (at >= 0 && seconds < children[at].Seconds)
                            children[at] = children[at] with { Parent = p, Action = action, Seconds = seconds };
                        continue;
                    }

                    if (!Estimate(m, next, out var rank, out var slack, out var stepsLeft) // can't finish, even optimistically
                        || bestQuality >= 0 && rank <= bestQuality) // can't beat what's already found: no more quality, and more steps
                    {
                        seen[next] = -1;
                        continue;
                    }

                    seen[next] = children.Count;
                    children.Add(new Node { State = next, Parent = p, Action = action, Seconds = seconds, Rank = rank, Slack = slack, Steps = depth + 1 + stepsLeft });
                }
            }

            if (children.Count > width)
                RemoveDominated(children, scratch);

            if (children.Count > width)
            {
                // As Raphael orders its search: most quality, then fewest steps, then (ours) most to spare.
                // Packed into one number so the sort compares integers rather than calling back for each pair.
                var keys = Scratch.Room(ref scratch.Keys, children.Count);
                var order = Scratch.Room(ref scratch.Order, children.Count);
                for (var i = 0; i < children.Count; i++)
                {
                    var c = children[i];
                    keys[i] = -(((long)c.Rank << 32) | ((long)(255 - Math.Min(c.Steps, 255)) << 22) | (long)Math.Clamp(c.Slack, 0, (1 << 22) - 1));
                    order[i] = i;
                }
                Array.Sort(keys, order, 0, children.Count);
                for (var i = 0; i < width; i++)
                    layer[i] = children[order[i]];
                layerCount = width;
            }
            else
            {
                children.CopyTo(layer);
                layerCount = children.Count;
            }

            var reached = new (int, Skills)[layerCount];
            for (var i = 0; i < layerCount; i++)
                reached[i] = (layer[i].Parent, layer[i].Action);
            layers.Add(reached);
        }

        if (bestEnd.Layer < 0)
            return null;

        var plan = new List<Skills> { bestEnd.Action };
        for (var (d, i) = (bestEnd.Layer, bestEnd.Index); d > 0; i = layers[d][i].Parent, d--)
            plan.Add(layers[d][i].Action);
        plan.Reverse();
        return plan.ToArray();
    }

    /// <summary>
    ///     Drops crafts another craft beats outright: same progress, buffs and combo, and at least as much quality,
    ///     durability and CP. Raphael keeps Pareto fronts for the same reason; here it frees beam slots for crafts
    ///     that are actually different.
    /// </summary>
    private static void RemoveDominated(List<Node> children, Scratch scratch)
    {
        // Group crafts that differ only in quality, durability and CP, best quality first; then a craft is beaten
        // exactly when one already kept from its group has at least its durability and CP.
        var n = children.Count;
        var keys = Scratch.Room(ref scratch.Groups, n);
        for (var i = 0; i < n; i++)
        {
            var s = children[i].State;
            keys[i] = (Structure(s), -s.Quality, -s.Durability, -s.CP, i);
        }
        Array.Sort(keys, 0, n);

        var alive = Scratch.Room(ref scratch.Alive, n);
        Array.Clear(alive, 0, n);
        var front = scratch.Front;
        for (var i = 0; i < n; i++)
        {
            if (i == 0 || keys[i].Group != keys[i - 1].Group)
                front.Clear();
            var s = children[keys[i].Index].State;
            var beaten = false;
            foreach (var f in front)
            {
                var o = children[f].State;
                if (o.Durability >= s.Durability && o.CP >= s.CP && SameStructure(o, s))
                {
                    beaten = true;
                    break;
                }
            }
            if (!beaten)
            {
                front.Add(keys[i].Index);
                alive[keys[i].Index] = true;
            }
        }

        var kept = 0;
        for (var i = 0; i < n; i++)
            if (alive[i])
                children[kept++] = children[i];
        children.RemoveRange(kept, n - kept);
    }

    /// <summary>Everything but quality, durability and CP, packed into one number (progress apart, every field fits its bits).</summary>
    private static long Structure(in PState s)
        => (long)s.Progress << 32 | (long)s.IQ << 28 | (long)s.WasteNot << 24 | (long)s.Manipulation << 20 | (long)s.GreatStrides << 18
        | (long)s.Innovation << 15 | (long)s.Veneration << 12 | (long)s.MuscleMemory << 8 | (long)s.Combo << 4 | (long)s.Cond << 2
        | (s.TPAvailable ? 2L : 0) | (s.TPActive ? 1L : 0);

    private static bool SameStructure(in PState a, in PState b) => Structure(a) == Structure(b);

    /// <summary>
    ///     Ranks a craft in progress: the quality it could still reach (capped at the target), and as a tie-break the
    ///     CP it would have to spare having done so. False if even an optimistic finish is out of reach.
    /// </summary>
    private static bool Estimate(Model m, in PState s, out int rank, out double slack, out int stepsLeft)
    {
        stepsLeft = 0;
        var units = s.Durability / 5 + 1 + s.Manipulation + s.WasteNot + (s.TPAvailable || s.TPActive ? 4 : 0);
        var budget = s.CP + m.DuraCost * units;
        var remaining = Math.Max(0, m.Key.MaxProgress - s.Progress);
        budget -= m.ProgressCost[m.PIndex(remaining, Math.Min((int)s.Veneration, 4), Math.Min((int)s.MuscleMemory, 5))];
        if (budget < 0)
        {
            rank = 0;
            slack = 0;
            return false;
        }

        var c = Math.Min(m.MaxBudget, (int)budget);
        var iq = s.IQ;
        var inno = Math.Min((int)s.Innovation, 4);
        var gs = Math.Min((int)s.GreatStrides, 3);
        var reachable = s.Quality + m.QualityBound[Model.QIndex(c, iq, inno, gs, s.Combo)];
        rank = Math.Min(reachable, m.Key.Target);

        // Fewest steps left: the progress's alone, plus the quality's alone, towards what this craft can still reach
        stepsLeft = m.ProgressSteps[m.PIndex(remaining, Math.Min((int)s.Veneration, 4), Math.Min((int)s.MuscleMemory, 5))];
        var wanted = rank - s.Quality;
        if (wanted > 0)
        {
            // More steps never reach less, so the fewest that reach it can be found by halving
            int lo = 1, hi = Model.MaxStepBound + 1;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (m.StepQuality[Model.QIndex(mid, iq, inno, gs, s.Combo)] >= wanted)
                    hi = mid;
                else
                    lo = mid + 1;
            }
            stepsLeft += lo;
        }

        var need = m.Key.Target - s.Quality;
        if (need <= 0 || reachable < m.Key.Target)
        {
            slack = budget;
            return true;
        }

        // The least budget that still reaches the target; what's left over is the margin
        int low = 0, high = c;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (m.QualityBound[Model.QIndex(mid, iq, inno, gs, s.Combo)] >= need)
                high = mid;
            else
                low = mid + 1;
        }
        slack = budget - low;
        return true;
    }

    /// <summary>Cuts moves that can only waste: quality past the target, buffs still running, repairs with little to repair, broken combos.</summary>
    private static bool Sensible(Model m, in PState s, Skills a)
    {
        var wantQuality = s.Quality < m.Key.Target;
        var missing = m.Key.MaxDurability - s.Durability;
        return a switch
        {
            Skills.BasicTouch or Skills.PrudentTouch or Skills.TrainedFinesse or Skills.ByregotsBlessing or Skills.PreciseTouch => wantQuality,
            Skills.StandardTouch => wantQuality && s.Combo == ComboBasic,
            Skills.AdvancedTouch => wantQuality && s.Combo is ComboStandard or ComboObserve,
            Skills.RefinedTouch => wantQuality && s.Combo == ComboBasic,
            Skills.Observe => wantQuality && s.Combo == ComboNone && m.IsAllowed(Skills.AdvancedTouch),
            Skills.PreparatoryTouch => wantQuality && s.IQ < m.Key.MaxIQPrepTouch,
            Skills.Innovation => wantQuality && s.Innovation <= 1,
            Skills.GreatStrides => wantQuality && s.GreatStrides == 0,
            Skills.DelicateSynthesis => wantQuality,
            Skills.Veneration => s.Veneration <= 1,
            Skills.WasteNot or Skills.WasteNot2 => s.WasteNot <= 1,
            Skills.Manipulation => s.Manipulation <= 1,
            Skills.MastersMend => missing >= 25,
            Skills.ImmaculateMend => missing >= 40,
            Skills.TrainedPerfection => true,
            _ => true,
        };
    }

    private static bool HasDurabilityCost(Skills a) => DuraUnits(a) > 0;

    private static int DurabilityCost(in PState s, Skills a)
    {
        if (s.TPActive)
            return 0;
        var cost = DuraUnits(a) * 5;
        if (s.WasteNot > 0)
            cost -= cost / 2;
        return cost;
    }

    private static byte Tick(byte left) => left == 0 ? (byte)0 : (byte)(left - 1);

    /// <summary>One action, as <see cref="Simulator.Execute"/> would play it on a normal recipe when it succeeds.</summary>
    private static bool Apply(Model m, in PState s, Skills a, out PState n)
    {
        n = s;
        var goodish = s.Cond is CondGood or CondExcellent;
        var usable = a switch
        {
            Skills.IntensiveSynthesis or Skills.PreciseTouch or Skills.TricksOfTrade => goodish,
            Skills.PrudentSynthesis or Skills.PrudentTouch => s.WasteNot == 0,
            Skills.TrainedFinesse => s.IQ == 10,
            Skills.ByregotsBlessing => s.IQ > 0,
            Skills.TrainedPerfection => s.TPAvailable,
            _ => true
        };
        var cpCost = Simulator.GetBaseCPCost(a, ComboSkill(s.Combo));
        if (!usable || s.CP < cpCost)
            return false;

        var duraCost = DurabilityCost(s, a);
        var progress = m.Progress(s, a, duraCost);
        var quality = m.Quality(s, a);
        n.Progress = s.Progress + progress;
        n.Quality = s.Quality + quality;

        var iq = s.IQ + (quality > 0 ? 1 : 0) + (a is Skills.PreciseTouch or Skills.PreparatoryTouch || a == Skills.RefinedTouch && s.Combo == ComboBasic ? 1 : 0);
        n.IQ = a == Skills.ByregotsBlessing ? (byte)0 : (byte)Math.Min(10, iq);

        n.WasteNot = a switch { Skills.WasteNot => 4, Skills.WasteNot2 => 8, _ => Tick(s.WasteNot) };
        n.Manipulation = a == Skills.Manipulation ? (byte)8 : Tick(s.Manipulation);
        n.GreatStrides = a == Skills.GreatStrides ? (byte)3 : quality > 0 ? (byte)0 : Tick(s.GreatStrides);
        n.Innovation = a == Skills.Innovation ? (byte)4 : Tick(s.Innovation);
        n.Veneration = a == Skills.Veneration ? (byte)4 : Tick(s.Veneration);
        n.MuscleMemory = progress > 0 ? (byte)0 : Tick(s.MuscleMemory);
        n.TPActive = a == Skills.TrainedPerfection || s.TPActive && !HasDurabilityCost(a);
        n.TPAvailable = s.TPAvailable && a != Skills.TrainedPerfection;
        n.Combo = NextCombo(a);

        var cp = s.CP - cpCost;
        if (a == Skills.TricksOfTrade)
            cp = Math.Min(m.Key.MaxCP, cp + 20);
        n.CP = (short)cp;

        var durability = s.Durability - duraCost;
        if (durability > 0)
        {
            var repair = 0;
            if (a == Skills.MastersMend)
                repair += 30;
            if (a == Skills.ImmaculateMend)
                repair = m.Key.MaxDurability;
            if (s.Manipulation > 0 && a != Skills.Manipulation && n.Progress < m.Key.MaxProgress)
                repair += 5;
            durability = Math.Min(m.Key.MaxDurability, durability + repair);
        }
        n.Durability = (short)durability;

        // Excellent is always followed by Poor; otherwise assume Normal
        n.Cond = s.Cond == CondExcellent ? CondPoor : CondNormal;
        return true;
    }
}
