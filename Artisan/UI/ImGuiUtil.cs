using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>Small drawing helpers shared by the tables and the list editor.</summary>
    internal static class ImGuiUtil
    {
        /// <summary>Draws text centred in the space available on the current line.</summary>
        public static void Center(string text)
        {
            var offset = (ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X) / 2f;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, offset));
            ImGui.TextUnformatted(text);
        }

        /// <summary>Shows a tooltip while the item just drawn is hovered.</summary>
        public static void HoverTooltip(string tooltip, ImGuiHoveredFlags flags = ImGuiHoveredFlags.None)
        {
            if (tooltip.Length == 0 || !ImGui.IsItemHovered(flags))
                return;

            using var tt = ImRaii.Tooltip();
            ImGui.TextUnformatted(tooltip);
        }

        /// <summary>Draws an icon at <paramref name="iconSize"/>; hovering shows it at full size when that is larger.</summary>
        public static void HoverIcon(IDalamudTextureWrap icon, Vector2 iconSize)
        {
            ImGui.Image(icon.Handle, iconSize);

            var full = new Vector2(icon.Width, icon.Height);
            if (full.X <= iconSize.X && full.Y <= iconSize.Y)
                return;
            if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                return;

            using var tt = ImRaii.Tooltip();
            ImGui.Image(icon.Handle, full);
        }
    }

    /// <summary>A bordered panel with a header bar across the top and its details beneath.</summary>
    internal static class ItemDetailsWindow
    {
        public static void Draw(string label, Action drawHeader, Action drawDetails)
        {
            using var group = ImRaii.Group();
            using var id = ImRaii.PushId(label);
            using var colour = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.Surface).Push(ImGuiCol.Border, Theme.Border);
            using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            using var child = ImRaii.Child("###details", ImGui.GetContentRegionAvail(), true, ImGuiWindowFlags.MenuBar);
            if (!child)
                return;

            padding.Pop();
            colour.Pop(2);

            if (ImGui.BeginMenuBar())
            {
                drawHeader();
                ImGui.EndMenuBar();
            }

            // The child has no padding of its own (so the header bar spans it), so inset the details by hand
            var inset = ImGui.GetStyle().WindowPadding;
            ImGui.Dummy(new Vector2(0, inset.Y));
            ImGui.Dummy(new Vector2(inset.X, 0));
            ImGui.SameLine();
            using var details = ImRaii.Group();
            drawDetails();
        }
    }
}
