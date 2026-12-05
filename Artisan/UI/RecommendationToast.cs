using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using System;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     Artisan's own "use this next" toast, in place of the game's quest toast: the action's icon and
    ///     name on a themed card. It slides in, holds for a couple of seconds and fades. A new
    ///     recommendation arriving while one is showing swaps in place with a flash of the accent colour
    ///     rather than starting over. Where it sits is the player's choice: see <see cref="DrawPositioning"/>.
    /// </summary>
    internal static class RecommendationToast
    {
        private const float SlideIn = 0.18f, FadeOut = 0.45f, Flash = 0.6f;

        /// <summary>The shortest and longest a toast may be set to stay up, in seconds.</summary>
        public const float MinHold = 0.5f, MaxHold = 10f;

        /// <summary>How long the toast stays fully shown, between sliding in and fading out.</summary>
        private static float Hold => Math.Clamp(P.Config.ToastDuration, MinHold, MaxHold);

        /// <summary>Where the toast sits unless moved: centred, a little under a fifth of the way down the screen.</summary>
        public static readonly Vector2 DefaultAnchor = new(0.5f, 0.18f);

        /// <summary>Whether the toast is being shown in place so that it can be dragged somewhere else.</summary>
        public static bool Positioning;

        private static string name = string.Empty;
        private static IDalamudTextureWrap? icon;
        private static long shownAt = long.MinValue / 2;
        private static long flashedAt = long.MinValue / 2;

        private static IDalamudTextureWrap? IconOf(Skills action)
        {
            try
            {
                var id = action.IconOfAction(CharacterInfo.JobID);
                return id == 0 ? null : P.Icons.TryLoadIconAsync(id).Result;
            }
            catch
            {
                return null;
            }
        }

        public static void Show(Skills action)
        {
            if (action == Skills.None)
                return;

            name = action.NameOfAction();
            icon = IconOf(action);

            var now = Environment.TickCount64;
            var age = (now - shownAt) / 1000f;
            // Already on screen: stay put and start the hold again, without sliding in a second time
            shownAt = age < SlideIn + Hold + FadeOut ? now - (long)(SlideIn * 1000f) : now;
            flashedAt = now;
        }

        /// <summary>Draws the toast if one is showing. Call once a frame, from inside a themed window.</summary>
        public static void Draw()
        {
            // While it is being positioned, the preview stands in for it
            if (Positioning)
                return;

            var now = Environment.TickCount64;
            var age = (now - shownAt) / 1000f;
            if (age < 0f || age > SlideIn + Hold + FadeOut || name.Length == 0)
                return;

            var appear = EaseOut(age / SlideIn);
            var leaving = age > SlideIn + Hold ? 1f - EaseOut((age - SlideIn - Hold) / FadeOut) : 1f;
            var flash = 1f - Math.Clamp((now - flashedAt) / 1000f / Flash, 0f, 1f);

            var size = CardSize(name);
            DrawCard(CardMin(size) - new Vector2(0f, (1f - appear) * Theme.Px(14f)), size, name, icon, MathF.Min(appear, leaving), flash);
        }

        /// <summary>
        ///     While <see cref="Positioning"/>, shows the toast where it will appear and lets it be dragged
        ///     with the mouse. Call once a frame from the settings that offer it. The new place is kept in
        ///     the configuration as a fraction of the screen, so it holds across resolutions.
        /// </summary>
        public static void DrawPositioning()
        {
            if (!Positioning)
                return;

            var sample = Skills.BasicSynthesis;
            var sampleName = sample.NameOfAction();
            var size = CardSize(sampleName);
            var min = CardMin(size);
            var viewport = ImGuiHelpers.MainViewport;

            // A window of its own, the size of the card, so the mouse lands on it and not on what is behind
            ImGui.SetNextWindowPos(min);
            ImGui.SetNextWindowSize(size);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            var open = ImGui.Begin("###artisanToastPositioning",
                ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav);
            if (open)
            {
                ImGui.InvisibleButton("###toastDrag", size);
                var dragging = ImGui.IsItemActive();
                if (ImGui.IsItemHovered() || dragging)
                    ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);

                if (dragging && viewport.Size.X > 0f && viewport.Size.Y > 0f)
                {
                    var moved = ImGui.GetIO().MouseDelta / viewport.Size;
                    if (moved != Vector2.Zero)
                    {
                        var anchor = P.Config.ToastAnchor + moved;
                        // Never further than half off the sides, nor off the top or bottom
                        P.Config.ToastAnchor = new Vector2(Math.Clamp(anchor.X, 0f, 1f), Math.Clamp(anchor.Y, 0f, 1f - size.Y / viewport.Size.Y));
                    }
                }

                // Saved once, when the mouse lets go
                if (ImGui.IsItemDeactivated())
                    P.Config.Save();
            }
            ImGui.End();
            ImGui.PopStyleVar(3);

            DrawCard(min, size, sampleName, IconOf(sample), 1f, 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3f));

            // What to do with it, just underneath
            var hint = SettingsStrings.DragToMoveToast;
            var hintSize = ImGui.CalcTextSize(hint);
            var hintPos = new Vector2(min.X + (size.X - hintSize.X) / 2f, min.Y + size.Y + Theme.Px(Theme.Space.Sm));
            var draw = ImGui.GetForegroundDrawList(viewport);
            var padding = Theme.Px(Theme.Space.Sm, 3f);
            draw.AddRectFilled(hintPos - padding, hintPos + hintSize + padding, Theme.U32(Theme.Bg with { W = 0.85f }), Theme.Px(Theme.Radius.Sm));
            draw.AddText(hintPos, Theme.U32(Theme.Text), hint);
        }

        private static float EaseOut(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);

        private static Vector2 CardSize(string actionName)
        {
            var pad = Theme.Px(Theme.Space.Md);
            var textWidth = MathF.Max(ImGui.CalcTextSize(SimulatorStrings.NextAction).X, ImGui.CalcTextSize(actionName).X);
            return new Vector2(pad + Theme.Px(40f) + Theme.Px(Theme.Space.Md) + textWidth + pad + Theme.Px(Theme.Space.Xs), Theme.Px(40f) + pad * 2f);
        }

        /// <summary>The card's top-left corner: the anchor is the middle of its top edge, as a fraction of the screen.</summary>
        private static Vector2 CardMin(Vector2 size)
        {
            var viewport = ImGuiHelpers.MainViewport;
            var anchor = P.Config.ToastAnchor;
            return new Vector2(
                MathF.Round(viewport.Pos.X + viewport.Size.X * anchor.X - size.X / 2f),
                MathF.Round(viewport.Pos.Y + viewport.Size.Y * anchor.Y));
        }

        private static void DrawCard(Vector2 min, Vector2 size, string actionName, IDalamudTextureWrap? actionIcon, float alpha, float flash)
        {
            if (alpha <= 0.01f)
                return;

            Vector4 A(Vector4 colour, float strength = 1f) => colour with { W = colour.W * alpha * strength };

            var label = SimulatorStrings.NextAction;
            var labelSize = ImGui.CalcTextSize(label);
            var nameSize = ImGui.CalcTextSize(actionName);

            var pad = Theme.Px(Theme.Space.Md);
            var iconSize = Theme.Px(40f);
            var gap = Theme.Px(Theme.Space.Md);
            var lineGap = Theme.Px(3f);

            var max = min + size;
            var rounding = Theme.Px(Theme.Radius.Lg);
            var draw = ImGui.GetForegroundDrawList(ImGuiHelpers.MainViewport);

            // Shadow
            for (var i = 5; i >= 1; i--)
            {
                var spread = Theme.Px(2f) * i;
                draw.AddRectFilled(min + new Vector2(-spread, Theme.Px(3f) - spread), max + new Vector2(spread, Theme.Px(3f) + spread),
                    Theme.U32(new Vector4(0f, 0f, 0f, 0.05f * alpha)), rounding + spread);
            }

            draw.AddRectFilled(min, max, Theme.U32(A(Theme.Surface, 0.97f)), rounding);
            // The border lights up in the accent colour when a recommendation lands, then settles
            draw.AddRect(min, max, Theme.U32(A(Theme.Lerp(Theme.BorderStrong, Theme.Accent, flash))), rounding, ImDrawFlags.None, 1f + flash);

            // The accent gradient along the bottom edge, kept inside the rounded corners
            var barHeight = Theme.Px(2f);
            draw.AddRectFilledMultiColor(
                new Vector2(min.X + rounding, max.Y - barHeight - 1f), new Vector2(max.X - rounding, max.Y - 1f),
                Theme.U32(A(Theme.AccentFrom)), Theme.U32(A(Theme.AccentTo)), Theme.U32(A(Theme.AccentTo)), Theme.U32(A(Theme.AccentFrom)));

            var iconMin = min + new Vector2(pad);
            if (actionIcon is not null)
                draw.AddImageRounded(actionIcon.Handle, iconMin, iconMin + new Vector2(iconSize), Vector2.Zero, Vector2.One,
                    Theme.U32(new Vector4(1f, 1f, 1f, alpha)), Theme.Px(Theme.Radius.Sm));
            else
                draw.AddRectFilled(iconMin, iconMin + new Vector2(iconSize), Theme.U32(A(Theme.Input)), Theme.Px(Theme.Radius.Sm));

            var textX = iconMin.X + iconSize + gap;
            var textY = min.Y + (size.Y - labelSize.Y - lineGap - nameSize.Y) / 2f;
            draw.AddText(new Vector2(textX, textY), Theme.U32(A(Theme.Lerp(Theme.TextMuted, Theme.Accent, flash))), label);
            draw.AddText(new Vector2(textX, textY + labelSize.Y + lineGap), Theme.U32(A(Theme.Text)), actionName);
        }
    }
}
