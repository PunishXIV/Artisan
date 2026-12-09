using Artisan.GameInterop;
using Artisan.RawInformation;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Controllers;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;
using System;
using System.Linq;
using System.Numerics;

namespace Artisan.UI.KTK
{
    /// <summary>
    ///     A box around each crystal in the crafting log that there aren't enough of for the selected recipe,
    ///     so running out of crystals is as plain to see as running out of anything else. It's part of the
    ///     game's own window, drawn over the crystal's slot, and pulses gently.
    /// </summary>
    internal unsafe class NativeCrystalHighlight : IDisposable
    {
        private const string AddonName = "RecipeNote";

        /// <summary>The crafting log's two crystal slots, as the window sets them up: buttons 82 and 83, in the recipe's order.</summary>
        private static readonly uint[] SlotIds = [82, 83];

        private const uint MaxCrystalItemId = 19;

        /// <summary>Inside each slot: the crystal's icon, and the two numbers (needed, and held).</summary>
        private const uint IconNodeId = 5;
        private static readonly uint[] NumberNodeIds = [2, 3];

        /// <summary>How far the box reaches outside the slot, in the window's units: a hair of clearance, the ring, then the glow.</summary>
        private const float Clearance = 1f, Ring = 2.5f, Glow = 5f, Pad = Clearance + Ring + Glow;
        private const float CornerRadius = 5f;
        /// <summary>Texture pixels per window unit, so the box stays crisp on a scaled-up window.</summary>
        private const int Detail = 2;
        private const float BeatSeconds = 1.6f;

        private AddonController? controller;
        private readonly ImGuiImageNode?[] boxes = new ImGuiImageNode?[2];
        /// <summary>The size each box's texture was painted for; a slot of another size repaints it.</summary>
        private readonly Vector2[] paintedFor = new Vector2[2];
        /// <summary>Set if the native side throws, after which nothing more is attempted this session.</summary>
        private bool broken;

        public NativeCrystalHighlight()
        {
            controller = new AddonController
            {
                AddonName = AddonName,
                OnUpdate = OnUpdate,
                OnFinalize = _ => DisposeBoxes(),
            };
            controller.Enable();
        }

        private void OnUpdate(AtkUnitBase* addon)
        {
            if (broken)
                return;

            try
            {
                var short_ = P.Config.HighlightMissingCrystals ? ShortCrystals() : [false, false];
                for (var i = 0; i < SlotIds.Length; i++)
                    Update(addon, i, short_[i]);
            }
            catch (Exception e)
            {
                broken = true;
                Svc.Log.Error(e, "[Artisan] The crafting log crystal highlight failed and has been switched off until the plugin is reloaded.");
                try { DisposeBoxes(); } catch { }
            }
        }

        /// <summary>For each of the selected recipe's crystals, in order, whether there are fewer held than it needs.</summary>
        private static bool[] ShortCrystals()
        {
            var result = new bool[2];
            var entry = Operations.GetSelectedRecipeEntry();
            if (entry is null || LuminaSheets.RecipeSheet is not { } sheet || !sheet.TryGetValue(entry->RecipeId, out var recipe))
                return result;

            var inventory = InventoryManager.Instance();
            var slot = 0;
            foreach (var ingredient in recipe.Ingredients())
            {
                var id = ingredient.Item.RowId;
                if (id is < 2 or > MaxCrystalItemId || ingredient.Amount <= 0)
                    continue;
                if (slot >= result.Length)
                    break;
                var held = inventory->GetInventoryItemCount(id) + inventory->GetInventoryItemCount(id, true);
                result[slot++] = held < ingredient.Amount;
            }
            return result;
        }

        private void Update(AtkUnitBase* addon, int index, bool show)
        {
            var box = boxes[index];
            var slot = addon->GetNodeById(SlotIds[index]);
            if (!show || slot == null || !slot->IsVisible() || !addon->IsVisible)
            {
                if (box is not null && box.IsVisible)
                    box.IsVisible = false;
                return;
            }

            // Just around the icon and the numbers, not the whole slot (which runs on past them)
            if (!ContentBounds(slot, out var contentPosition, out var size))
                return;

            if (box is null)
            {
                box = new ImGuiImageNode { FitTexture = true, IsVisible = false };
                // Just after the slot, so it's drawn over it
                box.AttachNode(slot, NodePosition.AfterTarget);
                boxes[index] = box;
            }

            if (paintedFor[index] != size)
            {
                Paint(box, size);
                paintedFor[index] = size;
            }

            var position = contentPosition - new Vector2(Pad);
            var boxSize = size + new Vector2(Pad * 2f);
            if (box.Position != position) box.Position = position;
            if (box.Size != boxSize) box.Size = boxSize;

            var since = Environment.TickCount64 / 1000f;
            var beat = 0.5f - 0.5f * MathF.Cos(since * MathF.Tau / BeatSeconds);
            box.Alpha = 0.65f + 0.35f * beat;
            box.AddColor = new Vector3(0.15f * beat);
            box.IsVisible = true;
        }

        /// <summary>
        ///     Where the slot's icon and numbers are drawn, together, in the coordinates of the slot's parent (where
        ///     the box lives). The numbers count only as far as their text reaches, not their whole text box.
        /// </summary>
        private static bool ContentBounds(AtkResNode* slot, out Vector2 position, out Vector2 size)
        {
            position = size = default;
            var parent = slot->ParentNode;
            var component = slot->GetComponent();
            if (parent == null || component == null)
                return false;

            var min = new Vector2(float.MaxValue);
            var max = new Vector2(float.MinValue);
            void Include(Vector2 from, Vector2 to)
            {
                min = Vector2.Min(min, from);
                max = Vector2.Max(max, to);
            }

            var icon = component->GetImageNodeById(IconNodeId);
            if (icon != null && icon->AtkResNode.IsVisible())
            {
                var node = &icon->AtkResNode;
                var from = new Vector2(node->ScreenX, node->ScreenY);
                Include(from, from + new Vector2(node->Width, node->Height) * AtkResNodeFunctions.GetNodeScale(node));
            }

            foreach (var id in NumberNodeIds)
            {
                var text = component->GetTextNodeById(id);
                if (text == null || !text->AtkResNode.IsVisible() || text->NodeText.Length == 0)
                    continue;

                ushort textWidth, textHeight;
                text->GetTextDrawSize(&textWidth, &textHeight);
                var scale = AtkResNodeFunctions.GetNodeScale(&text->AtkResNode);
                var box = new Vector2(text->AtkResNode.Width, text->AtkResNode.Height);
                var drawn = new Vector2(textWidth, textHeight);

                // Where in its box the text sits: the alignment runs left to right, then top to bottom, in threes
                var alignment = (int)text->AlignmentType;
                var offset = new Vector2((alignment % 3) * 0.5f, (alignment / 3) * 0.5f) * (box - drawn);
                offset = Vector2.Max(offset, Vector2.Zero);

                var from = new Vector2(text->AtkResNode.ScreenX, text->AtkResNode.ScreenY) + offset * scale;
                Include(from, from + Vector2.Min(drawn, Vector2.Max(box, drawn)) * scale);
            }

            if (min.X > max.X || min.Y > max.Y)
                return false;

            var parentScale = AtkResNodeFunctions.GetNodeScale(parent);
            if (parentScale.X <= 0f || parentScale.Y <= 0f)
                return false;

            var parentAt = new Vector2(parent->ScreenX, parent->ScreenY);
            position = (min - parentAt) / parentScale;
            size = (max - min) / parentScale;
            return size.X > 0 && size.Y > 0;
        }

        private static void Paint(ImGuiImageNode node, Vector2 slotSize)
        {
            var texture = CreateTexture(slotSize);
            node.LoadTexture(texture);
            node.TextureSize = texture.Size;
        }

        /// <summary>
        ///     Paints the box for a slot of the given size: a rounded ring in the warning colour with a dark edge to
        ///     hold it against the window, and a glow fading away outside it. The middle is left clear.
        /// </summary>
        private static IDalamudTextureWrap CreateTexture(Vector2 slotSize)
        {
            var width = (int)MathF.Ceiling((slotSize.X + Pad * 2f) * Detail);
            var height = (int)MathF.Ceiling((slotSize.Y + Pad * 2f) * Detail);
            var pixels = new byte[width * height * 4];

            var centre = new Vector2(width / 2f, height / 2f);
            var half = slotSize * Detail / 2f;
            var radius = CornerRadius * Detail;
            var ringInner = Clearance * Detail;
            var ringOuter = (Clearance + Ring) * Detail;
            var edge = 1f * Detail;
            var glowReach = Glow * Detail;

            var colour = new Vector3(Theme.Danger.X, Theme.Danger.Y, Theme.Danger.Z);

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    // Distance from the slot's rounded outline: negative inside it, positive outside
                    var p = new Vector2(x + 0.5f, y + 0.5f) - centre;
                    var q = Vector2.Abs(p) - half + new Vector2(radius);
                    var distance = Vector2.Max(q, Vector2.Zero).Length() + MathF.Min(MathF.Max(q.X, q.Y), 0f) - radius;

                    static float Band(float d, float inner, float outer) => Math.Clamp(d - inner + 0.5f, 0f, 1f) * Math.Clamp(outer - d + 0.5f, 0f, 1f);

                    var ring = Band(distance, ringInner, ringOuter);
                    var dark = Band(distance, ringInner - edge, ringOuter + edge) * 0.55f;
                    var glow = distance > ringOuter
                        ? MathF.Exp(-(distance - ringOuter) / (glowReach * 0.4f)) * 0.55f * Math.Clamp((glowReach - (distance - ringOuter)) / (glowReach * 0.35f), 0f, 1f)
                        : 0f;

                    // A sheen: lighter towards the top of the ring
                    var ringRgb = Vector3.Lerp(colour, Vector3.One, 0.25f * (1f - y / (float)(height - 1)));

                    var rgb = colour;
                    var alpha = glow;
                    Over(ref rgb, ref alpha, Vector3.Zero, dark);
                    Over(ref rgb, ref alpha, ringRgb, ring);

                    var i = (y * width + x) * 4;
                    pixels[i] = (byte)(Math.Clamp(rgb.X, 0f, 1f) * 255f);
                    pixels[i + 1] = (byte)(Math.Clamp(rgb.Y, 0f, 1f) * 255f);
                    pixels[i + 2] = (byte)(Math.Clamp(rgb.Z, 0f, 1f) * 255f);
                    pixels[i + 3] = (byte)(Math.Clamp(alpha, 0f, 1f) * 255f);
                }
            }

            return Svc.Texture.CreateFromRaw(RawImageSpecification.Rgba32(width, height), pixels, "ArtisanCrystalHighlight");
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

        private void DisposeBoxes()
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                boxes[i]?.Dispose();
                boxes[i] = null;
                paintedFor[i] = default;
            }
        }

        public void Dispose()
        {
            // The boxes go first, while the crafting log is certainly still there
            DisposeBoxes();
            controller?.Dispose();
            controller = null;
        }
    }
}
