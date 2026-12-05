using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Numerics;

namespace Artisan.UI
{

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
