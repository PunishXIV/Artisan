using Artisan.RawInformation;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using System;
using System.Numerics;

namespace Artisan.UI.KTK
{
    /// <summary>
    ///     The highlight around the hotbar action to press next, drawn as part of the game's own hotbar
    ///     rather than painted over it: a glowing frame in the accent colours, slotted in just beneath the
    ///     slot's keybind text so the keybind always reads on top of it.
    ///
    ///     Callers say each frame which slots they want lit (<see cref="BeginRequest"/> then
    ///     <see cref="Want"/>); the nodes themselves are only touched from the framework update. A slot
    ///     nobody has asked for lately goes dark by itself.
    /// </summary>
    internal unsafe class NativeActionHighlight : IDisposable
    {
        public const int Bars = 10, SlotsPerBar = 12;

        /// <summary>The frame's layout around a 40-unit icon, in hotbar units: a hair of clearance, the ring, then the glow.</summary>
        private const float Clearance = 1f, Ring = 4.6f, Glow = 6f, Pad = Clearance + Ring + Glow;
        private const float IconSize = 40f, CornerRadius = 6f;
        /// <summary>Texture pixels per hotbar unit, so the frame stays crisp on scaled-up hotbars.</summary>
        private const int Detail = 2;

        /// <summary>How long one beat of the animation lasts, and how long the flash when a slot first lights up.</summary>
        private const float BeatSeconds = 1.6f, FlashSeconds = 0.45f;

        /// <summary>The most the animation's intensity can be turned up to; 1 is the standard.</summary>
        public const float MaxIntensity = 4f;

        /// <summary>A request older than this is treated as withdrawn.</summary>
        private const long StaleAfterMs = 150;

        private readonly AddonController?[] controllers = new AddonController?[Bars];
        private readonly ImGuiImageNode?[] nodes = new ImGuiImageNode?[Bars * SlotsPerBar];
        /// <summary>A second copy of each frame, which swells outwards and fades like a ripple.</summary>
        private readonly ImGuiImageNode?[] ripples = new ImGuiImageNode?[Bars * SlotsPerBar];
        /// <summary>When each slot last went from dark to lit, which its animation is timed from.</summary>
        private readonly long[] litAt = new long[Bars * SlotsPerBar];
        private readonly bool[] wanted = new bool[Bars * SlotsPerBar];
        private long requestedAt = long.MinValue / 2;

        /// <summary>The accent the current textures were painted in; a change of accent repaints them.</summary>
        private Vector4 paintedFrom, paintedTo;
        /// <summary>Set if the native side throws, after which nothing more is attempted this session.</summary>
        private bool broken;

        private static string BarName(int bar) => bar == 0 ? "_ActionBar" : $"_ActionBar0{bar}";

        public NativeActionHighlight()
        {
            for (var bar = 0; bar < Bars; bar++)
            {
                var index = bar;
                // The nodes live inside the hotbar, so they have to go before the hotbar does
                controllers[bar] = new AddonController
                {
                    AddonName = BarName(bar),
                    OnFinalize = _ => DisposeBar(index),
                };
                controllers[bar]!.Enable();
            }

            Svc.Framework.Update += Tick;
        }

        /// <summary>Starts this frame's list of slots to light; anything not asked for with <see cref="Want"/> afterwards goes dark.</summary>
        public void BeginRequest()
        {
            Array.Clear(wanted);
            requestedAt = Environment.TickCount64;
        }

        /// <summary>Asks for the highlight on a slot, counted across the bars: bar * 12 + slot.</summary>
        public void Want(int index)
        {
            if (index >= 0 && index < wanted.Length)
                wanted[index] = true;
        }

        private void Tick(IFramework framework)
        {
            if (broken)
                return;

            try
            {
                var live = Environment.TickCount64 - requestedAt <= StaleAfterMs;

                // A new accent colour means new paint on every frame already made
                var repaint = paintedFrom != Theme.AccentFrom || paintedTo != Theme.AccentTo;
                if (repaint)
                    (paintedFrom, paintedTo) = (Theme.AccentFrom, Theme.AccentTo);

                var now = Environment.TickCount64;
                // How hard the animation hits: 0 leaves a still frame, 1 is the standard, and it scales up from there
                var intensity = Math.Clamp(P.Config.HighlightIntensity, 0f, MaxIntensity);

                for (var index = 0; index < nodes.Length; index++)
                {
                    var node = nodes[index];
                    var ripple = ripples[index];
                    if (!live || !wanted[index] || !Place(index, ref node, ref ripple))
                    {
                        if (node is not null && node.IsVisible) node.IsVisible = false;
                        if (ripple is not null && ripple.IsVisible) ripple.IsVisible = false;
                        continue;
                    }

                    if (repaint)
                    {
                        Paint(node!);
                        Paint(ripple!);
                    }

                    // Everything is timed from the moment the slot lit up, so a new recommendation always
                    // opens the same way: a flash and a kick outwards, then a steady beat
                    if (!node!.IsVisible)
                        litAt[index] = now;
                    var since = (now - litAt[index]) / 1000f;

                    var flash = MathF.Max(0f, 1f - since / FlashSeconds);
                    flash *= flash;
                    var beat = 0.5f - 0.5f * MathF.Cos(since * MathF.Tau / BeatSeconds);

                    node.Alpha = MathF.Max(0.3f, 1f - 0.34f * intensity * (1f - beat));
                    node.AddColor = new Vector3(MathF.Min(1f, 0.10f + (0.38f * beat + 0.60f * flash) * intensity));
                    node.Scale = new Vector2(1f + (0.07f * beat + 0.15f * flash) * intensity);
                    node.IsVisible = true;

                    // The ripple: once a beat, a copy of the frame swells out past the slot and fades away
                    var phase = since % BeatSeconds / BeatSeconds;
                    var spread = 1f - MathF.Pow(1f - phase, 3f);
                    ripple!.Scale = new Vector2(1f + 0.6f * intensity * spread);
                    ripple.Alpha = MathF.Min(1f, 0.95f * intensity) * (1f - phase) * (1f - phase);
                    ripple.AddColor = new Vector3(0.32f);
                    ripple.IsVisible = intensity > 0.01f;
                }
            }
            catch (Exception e)
            {
                broken = true;
                Svc.Log.Error(e, "[Artisan] The native hotbar highlight failed and has been switched off until the plugin is reloaded.");
                try { DisposeAll(); } catch { }
            }
        }

        /// <summary>
        ///     Makes sure a slot has its frame, and fits the frame around the slot's icon. False if the slot
        ///     can't be lit just now: its bar is hidden, or the slot has no icon or keybind node to work from.
        /// </summary>
        private bool Place(int index, ref ImGuiImageNode? node, ref ImGuiImageNode? ripple)
        {
            var bar = (AddonActionBarBase*)Svc.GameGui.GetAddonByName(BarName(index / SlotsPerBar), 1).Address;
            if (bar == null || !bar->IsVisible)
                return false;

            var slotIndex = index % SlotsPerBar;
            if (slotIndex >= bar->ActionBarSlotVector.Count)
                return false;

            var slot = bar->ActionBarSlotVector[slotIndex];
            var hint = slot.ControlHintTextNode;
            var dragDrop = slot.ComponentDragDrop;
            if (hint == null || dragDrop == null || dragDrop->AtkComponentIcon == null || dragDrop->AtkComponentIcon->IconImage == null)
                return false;

            var parent = hint->AtkResNode.ParentNode;
            if (parent == null)
                return false;

            if (node is null)
            {
                node = new ImGuiImageNode { FitTexture = true, IsVisible = false };
                Paint(node);
                // Directly beneath the keybind text: over the icon, under the keybind
                node.AttachNode(hint, NodePosition.BeforeTarget);
                nodes[index] = node;
            }

            if (ripple is null)
            {
                ripple = new ImGuiImageNode { FitTexture = true, IsVisible = false };
                Paint(ripple);
                ripple.AttachNode(hint, NodePosition.BeforeTarget);
                ripples[index] = ripple;
            }

            // Where the icon is, in the coordinates the keybind text (and so the frame) lives in
            var icon = &dragDrop->AtkComponentIcon->IconImage->AtkResNode;
            var parentScale = AtkResNodeFunctions.GetNodeScale(parent);
            if (parentScale.X <= 0f || parentScale.Y <= 0f)
                return false;

            var iconPosition = (new Vector2(icon->ScreenX, icon->ScreenY) - new Vector2(parent->ScreenX, parent->ScreenY)) / parentScale;
            var iconSize = new Vector2(icon->Width, icon->Height) * AtkResNodeFunctions.GetNodeScale(icon) / parentScale;
            if (iconSize.X <= 0f || iconSize.Y <= 0f)
                return false;

            // The texture is drawn for a 40-unit icon; the margin scales with whatever size the icon really is
            var margin = iconSize * (Pad / IconSize);
            var position = iconPosition - margin;
            var size = iconSize + margin * 2f;
            // Both grow and shrink about their middle
            foreach (var frame in new[] { node, ripple })
            {
                if (frame.Position != position) frame.Position = position;
                if (frame.Size != size) frame.Size = size;
                if (frame.Origin != size / 2f) frame.Origin = size / 2f;
            }
            return true;
        }

        private static void Paint(ImGuiImageNode node)
        {
            var texture = CreateTexture();
            node.LoadTexture(texture);
            node.TextureSize = texture.Size;
        }

        /// <summary>
        ///     Paints the frame: a rounded ring in the accent gradient with a dark edge to hold it against
        ///     bright icons, a sheen across its top, and a glow fading away outside it. The middle is left clear.
        /// </summary>
        private static IDalamudTextureWrap CreateTexture()
        {
            var side = (int)((IconSize + Pad * 2f) * Detail);
            var pixels = new byte[side * side * 4];

            var centre = new Vector2(side / 2f);
            var half = new Vector2(IconSize * Detail / 2f);
            var radius = CornerRadius * Detail;
            var ringInner = Clearance * Detail;
            var ringOuter = (Clearance + Ring) * Detail;
            var edge = 1.25f * Detail;
            var glowReach = Glow * Detail;

            var from = Theme.AccentFrom;
            var to = Theme.AccentTo;

            for (var y = 0; y < side; y++)
            {
                for (var x = 0; x < side; x++)
                {
                    // Distance from the icon's rounded outline: negative inside it, positive outside
                    var p = new Vector2(x + 0.5f, y + 0.5f) - centre;
                    var q = Vector2.Abs(p) - half + new Vector2(radius);
                    var distance = Vector2.Max(q, Vector2.Zero).Length() + MathF.Min(MathF.Max(q.X, q.Y), 0f) - radius;

                    static float Band(float d, float inner, float outer) => Math.Clamp(d - inner + 0.5f, 0f, 1f) * Math.Clamp(outer - d + 0.5f, 0f, 1f);

                    var ring = Band(distance, ringInner, ringOuter);
                    var dark = Band(distance, ringInner - edge, ringOuter + edge) * 0.6f;
                    var glow = distance > ringOuter
                        ? MathF.Exp(-(distance - ringOuter) / (glowReach * 0.4f)) * 0.6f * Math.Clamp((glowReach - (distance - ringOuter)) / (glowReach * 0.35f), 0f, 1f)
                        : distance < ringInner ? MathF.Exp(-(ringInner - distance) / (1.5f * Detail)) * 0.3f : 0f;

                    var accent = Vector4.Lerp(from, to, x / (float)(side - 1));
                    var accentRgb = new Vector3(accent.X, accent.Y, accent.Z);
                    // A sheen: lighter towards the top of the ring
                    var ringRgb = Vector3.Lerp(accentRgb, Vector3.One, 0.30f * (1f - y / (float)(side - 1)));

                    // Glow at the bottom, the dark edge over it, the ring on top
                    var rgb = accentRgb;
                    var alpha = glow;
                    Over(ref rgb, ref alpha, Vector3.Zero, dark);
                    Over(ref rgb, ref alpha, ringRgb, ring);

                    var i = (y * side + x) * 4;
                    pixels[i] = (byte)(Math.Clamp(rgb.X, 0f, 1f) * 255f);
                    pixels[i + 1] = (byte)(Math.Clamp(rgb.Y, 0f, 1f) * 255f);
                    pixels[i + 2] = (byte)(Math.Clamp(rgb.Z, 0f, 1f) * 255f);
                    pixels[i + 3] = (byte)(Math.Clamp(alpha, 0f, 1f) * 255f);
                }
            }

            return Svc.Texture.CreateFromRaw(RawImageSpecification.Rgba32(side, side), pixels, "ArtisanActionHighlight");
        }

        /// <summary>Lays one colour over another, both with ordinary (not premultiplied) alpha.</summary>
        private static void Over(ref Vector3 rgb, ref float alpha, Vector3 topRgb, float topAlpha)
        {
            var outAlpha = topAlpha + alpha * (1f - topAlpha);
            if (outAlpha <= 0f)
                return;

            rgb = (topRgb * topAlpha + rgb * alpha * (1f - topAlpha)) / outAlpha;
            alpha = outAlpha;
        }

        private void DisposeBar(int bar)
        {
            for (var slot = 0; slot < SlotsPerBar; slot++)
            {
                var index = bar * SlotsPerBar + slot;
                nodes[index]?.Dispose();
                nodes[index] = null;
                ripples[index]?.Dispose();
                ripples[index] = null;
            }
        }

        private void DisposeAll()
        {
            for (var bar = 0; bar < Bars; bar++)
                DisposeBar(bar);
        }

        public void Dispose()
        {
            Svc.Framework.Update -= Tick;

            // The frames go first, while their hotbars are certainly still there; the controllers would
            // otherwise do the same through OnFinalize
            DisposeAll();

            for (var bar = 0; bar < Bars; bar++)
            {
                controllers[bar]?.Dispose();
                controllers[bar] = null;
            }
        }
    }
}
