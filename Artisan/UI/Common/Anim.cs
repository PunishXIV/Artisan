using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;

namespace Artisan.UI;

/// <summary>
///     Tiny immediate-mode animation helper: eases a 0..1 value toward a target each
///     frame, keyed by an ImGui ID. Used for hover, selected and focus transitions.
/// </summary>
internal static class Anim {
    private static readonly Dictionary<uint, float> Values = [];

    /// <summary>Default speed: about 95% of the way after ~170ms.</summary>
    public const float DefaultRate = 18f;

    /// <summary>
    ///     Moves the value for <paramref name="key"/> toward <paramref name="target"/> and
    ///     returns it. Frame-rate independent. A key seen for the first time starts at the
    ///     target, so something already hovered or selected doesn't animate in.
    /// </summary>
    public static float Ease(uint key, float target, float rate = DefaultRate) {
        if (!Values.TryGetValue(key, out var value)) {
            Values[key] = target;
            return target;
        }

        value += (target - value) * Step(rate);
        if (MathF.Abs(target - value) < 0.005f)
            value = target;

        Values[key] = value;
        return value;
    }

    public const int Hover = 1, Selected = 2, Focus = 3;

    /// <summary>
    ///     Eases a flag for the item just submitted, keyed by its ImGui id and a channel.
    ///     Call it straight after the widget's InvisibleButton.
    /// </summary>
    public static float ForItem(int channel, bool on, float rate = DefaultRate) =>
        Ease(unchecked(ImGuiP.GetItemID() * 31u + (uint)channel), on ? 1f : 0f, rate);

    /// <summary>The fraction of the remaining distance to cover this frame.</summary>
    public static float Step(float rate) =>
        1f - MathF.Exp(-rate * Math.Min(ImGui.GetIO().DeltaTime, 0.1f));
}
