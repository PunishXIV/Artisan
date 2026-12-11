using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.GameInterop;

/// <summary>
///     How long quick synthesis takes, learnt from watching it. The client has no timing of its own for it: the
///     server sends each result when it's ready, so the only way to know is to measure.
///
///     A batch goes through four steps, each timed on its own:
///     <list type="number">
///         <item>Between: from the game being free (the last batch closing, or a craft finishing) to the next start
///         being asked for, within a list or Repeat Crafting run: Artisan's own pause before carrying on. A
///         run's first batch has none, and nor does one the player starts themselves.</item>
///         <item>First: from the start being asked for to the first result. Not the same as the rest: the game
///         opens the window and the first comes sooner than the spacing after it.</item>
///         <item>Item: each result after the first.</item>
///         <item>Tail: from the last result to the window having closed.</item>
///     </list>
///     The median of recent timings is used, so one slow result doesn't throw the rest. They're saved as they're
///     learnt, and used from the start of the next session.
/// </summary>
internal static class QuickSynthTiming
{
    /// <summary>How many recent timings each figure is taken from.</summary>
    private const int Keep = 10;

    /// <summary>How long the game can have been free for and still count as between batches, rather than stopped.</summary>
    private const long RecentMs = 30_000;

    private static readonly List<double> betweens = new(), firsts = new(), items = new(), tails = new();

    /// <summary>When the game last went free (a craft finished, a quick synthesis window closed), when a start was last asked for, and when the current run began.</summary>
    private static long idleSince, waitStartAt, runStartedAt;
    /// <summary>The wait before the last start, kept until it's known to have been a quick synthesis.</summary>
    private static double? pendingBetween;
    /// <summary>The last result seen, and when.</summary>
    private static int lastCur, lastMax;
    private static long lastAt;

    public static TimeSpan Between => Median(betweens, P.Config.QuickSynthGapSeconds, 3.0);
    public static TimeSpan First => Median(firsts, P.Config.QuickSynthFirstSeconds, 2.5);
    public static TimeSpan Item => Median(items, P.Config.QuickSynthItemSeconds, 3.0);
    public static TimeSpan Tail => Median(tails, P.Config.QuickSynthTailSeconds, 1.0);

    /// <summary>What a batch costs on top of one <see cref="Item"/> per synthesis.</summary>
    public static TimeSpan Batch => Between + (First - Item) + Tail;

    /// <summary>The most one batch can be: quick synthesis takes up to 99 at once.</summary>
    public const int MaxPerBatch = 99;

    /// <summary>How many batches it takes to quick synth <paramref name="count"/> in one go.</summary>
    public static int BatchesFor(int count) => count <= 0 ? 0 : (count + MaxPerBatch - 1) / MaxPerBatch;

    /// <summary>A list or Repeat Crafting run has begun. Its first batch doesn't wait between, as nothing came before it.</summary>
    public static void RunStarted() => runStartedAt = Environment.TickCount64;

    private static bool InRun => Endurance.Enable || CraftingListUI.Processing;

    /// <summary>
    ///     Whether the game went free part way through the run going on now, so the next start is Artisan
    ///     carrying on after a pause. Not when the run is new, or there is none (the player starting it), or the
    ///     game has been free long enough that something else is going on.
    /// </summary>
    private static bool BetweenInRun(long now) =>
        InRun && idleSince != 0 && idleSince >= runStartedAt && now - idleSince < RecentMs;

    private static TimeSpan Clamp(long ms, TimeSpan max) => TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, (long)max.TotalMilliseconds));

    /// <summary>
    ///     How far into getting the next batch to its first result: the wait between, then the start. Each
    ///     counts only as long as it usually takes (past that, something else is holding it up). With no wait
    ///     between (a run's first batch, or one the player started), it counts as done.
    /// </summary>
    public static TimeSpan IntoBatchStart
    {
        get
        {
            var now = Environment.TickCount64;
            var idle = BetweenInRun(now);
            var started = Crafting.CurState is Crafting.State.WaitStart or Crafting.State.QuickCraft
                && waitStartAt != 0 && (!idle || waitStartAt >= idleSince);
            if (started)
                return Between + Clamp(now - waitStartAt, First);
            return idle ? Clamp(now - idleSince, Between) : Between;
        }
    }

    /// <summary>
    ///     Time left on the batch under way, <paramref name="cur"/> of <paramref name="max"/> done. Counts down
    ///     through each step in turn, and carries on from one to the next without jumping as each finishes
    ///     when expected.
    /// </summary>
    public static TimeSpan BatchLeft(int cur, int max)
    {
        // Quit part way: only the synthesis already going is still to come, then the window closes
        max = EffectiveMax(cur, max);
        TimeSpan left;
        if (cur <= 0)
        {
            left = Between + First + Math.Max(0, max - 1) * Item + Tail - IntoBatchStart;
        }
        else
        {
            var since = lastAt != 0 ? Environment.TickCount64 - lastAt : 0;
            left = cur >= max
                ? Tail - Clamp(since, Tail)
                : (max - cur) * Item + Tail - Clamp(since, Item);
        }
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    ///     How many the batch under way will really make: all it was started with, or if it's been told to quit,
    ///     just up to the one already going.
    /// </summary>
    public static int EffectiveMax(int cur, int max) => quitAt >= 0 ? Math.Min(max, quitAt + 1) : max;

    /// <summary>
    ///     How many were done when the batch under way was told to quit, or -1 if it hasn't been. Kept until the
    ///     window closes: the game finishes the synthesis already going, and the count going up when it does
    ///     doesn't mean another is coming.
    /// </summary>
    private static int quitAt = -1;

    /// <summary>
    ///     Repeat Crafting was stopped and that quit the batch under way. Only then: a quit from the window
    ///     itself isn't followed, and the timer carries on as if the whole batch were still coming.
    /// </summary>
    public static void StoppedRepeating()
    {
        var (cur, max) = Crafting.QuickSynthState;
        if (quitAt < 0 && cur < max)
            quitAt = cur;
    }

    public static void Setup()
    {
        Crafting.StateChanged += OnStateChanged;
        Crafting.QuickSynthProgress += OnProgress;
        Crafting.CraftFinished += OnCraftFinished;
    }

    public static void Dispose()
    {
        Crafting.StateChanged -= OnStateChanged;
        Crafting.QuickSynthProgress -= OnProgress;
        Crafting.CraftFinished -= OnCraftFinished;
    }

    private static void OnStateChanged(Crafting.State state)
    {
        if (state != Crafting.State.WaitStart)
            return;
        var now = Environment.TickCount64;
        waitStartAt = now;
        // Only a quick synthesis's wait is kept, and whether it is one isn't known until its first result
        pendingBetween = BetweenInRun(now) ? now - idleSince : null;
    }

    private static void OnCraftFinished(Lumina.Excel.Sheets.Recipe? recipe, CraftState craft, StepState finalStep, bool cancelled)
    {
        idleSince = cancelled ? 0 : Environment.TickCount64;
    }

    private static void OnProgress(int cur, int max)
    {
        var now = Environment.TickCount64;
        if (max == 0)
        {
            quitAt = -1;
            // The window has closed. Only a batch that ran to the end says how long closing takes.
            if (lastMax > 0 && lastCur == lastMax && lastAt != 0)
                Add(tails, now - lastAt, 0, 10);
            idleSince = now;
            Save();
            (lastCur, lastMax, lastAt) = (0, 0, 0);
            return;
        }

        if (cur == 1 && lastCur == 0)
        {
            if (waitStartAt != 0)
                Add(firsts, now - waitStartAt, 0.5, 15);
            if (pendingBetween is { } between)
                Add(betweens, between, 0, RecentMs / 1000.0);
            pendingBetween = null;
        }
        else if (cur == lastCur + 1 && lastCur >= 1 && lastAt != 0)
        {
            Add(items, now - lastAt, 1, 15);
        }

        (lastCur, lastMax, lastAt) = (cur, max, now);
    }

    /// <summary>Keeps a timing, if it's in the range that one could take; outside that something else held it up.</summary>
    private static void Add(List<double> list, double ms, double minSeconds, double maxSeconds)
    {
        var seconds = ms / 1000.0;
        if (seconds < minSeconds || seconds > maxSeconds)
            return;
        list.Add(seconds);
        if (list.Count > Keep)
            list.RemoveAt(0);
    }

    private static TimeSpan Median(List<double> list, double saved, double guess)
    {
        if (list.Count == 0)
            return TimeSpan.FromSeconds(saved > 0 ? saved : guess);
        var sorted = list.OrderBy(x => x).ToArray();
        var mid = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        return TimeSpan.FromSeconds(median);
    }

    /// <summary>Keeps what's been learnt for next time. Once per batch, so not on every result.</summary>
    private static void Save()
    {
        if (betweens.Count == 0 && firsts.Count == 0 && items.Count == 0 && tails.Count == 0)
            return;
        P.Config.QuickSynthGapSeconds = Between.TotalSeconds;
        P.Config.QuickSynthFirstSeconds = First.TotalSeconds;
        P.Config.QuickSynthItemSeconds = Item.TotalSeconds;
        P.Config.QuickSynthTailSeconds = Tail.TotalSeconds;
        P.Config.SaveLater();
    }
}
