using System;

namespace Artisan.GameInterop;

/// <summary>
///     How crafts with a solver really go, against what's predicted: how long actions take compared with their
///     predicted time, and how long the game takes between one craft and the next. Learnt as crafts are made and
///     saved, so estimates in later sessions (and of lists not yet started) start from them rather than a guess.
///     Quick synthesis has its own, in <see cref="QuickSynthTiming"/>.
/// </summary>
internal static class CraftTiming
{
    /// <summary>How far a saved figure has to move before it's worth writing the config again.</summary>
    private const double SaveThreshold = 0.02;

    private static double pace = P.Config.CraftPace > 0 ? P.Config.CraftPace : 1;
    private static double gapSeconds = P.Config.CraftGapSeconds > 0 ? P.Config.CraftGapSeconds : 3;

    /// <summary>Measured time per action over predicted time per action.</summary>
    public static double Pace => pace;

    /// <summary>Measured time from one craft finishing to the next starting.</summary>
    public static TimeSpan Gap => TimeSpan.FromSeconds(gapSeconds);

    /// <summary>Learns from how long one action took against its prediction.</summary>
    public static void LearnPace(double measuredOverPredicted)
    {
        // One odd step (a hitch, a frame the window wasn't drawn) shouldn't swing it
        var sample = Math.Clamp(measuredOverPredicted, 0.5, 2.5);
        pace += (sample - pace) * 0.2;
    }

    /// <summary>Learns from how long the game took from one craft finishing to the next starting.</summary>
    public static void LearnGap(long ms)
    {
        // Longer than this and something else was going on: repairs, food, a retainer trip
        if (ms is <= 0 or >= 30_000)
            return;
        gapSeconds += (ms / 1000.0 - gapSeconds) * 0.5;
    }

    /// <summary>Keeps what's been learnt, once a craft is over, if it's moved enough to matter.</summary>
    public static void Save()
    {
        static bool Moved(double saved, double now) => saved <= 0 || Math.Abs(now - saved) / saved > SaveThreshold;
        if (!Moved(P.Config.CraftPace, pace) && !Moved(P.Config.CraftGapSeconds, gapSeconds))
            return;
        P.Config.CraftPace = pace;
        P.Config.CraftGapSeconds = gapSeconds;
        P.Config.Save();
    }
}
