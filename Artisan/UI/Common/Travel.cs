using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Linq;
using System.Numerics;
using Telepo = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo;
using UIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;

namespace Artisan.UI
{
    /// <summary>
    ///     Getting to a place: the map-flag and teleport buttons shared by the "where to buy" and "dropped by"
    ///     windows, and working out which aetheryte is nearest a spot.
    /// </summary>
    internal static class Travel
    {
        /// <summary>A world position as a pixel on the map's 2048×2048 texture, where the map's own pins are placed.</summary>
        public static Vector2 WorldToPixel(Vector3 world, Map map)
        {
            var scale = map.SizeFactor / 100f;
            return new Vector2((world.X + map.OffsetX) * scale + 1024f, (world.Z + map.OffsetY) * scale + 1024f);
        }

        /// <summary>Map coordinates (as shown on the map, from 1) as a pixel on the map's texture.</summary>
        public static Vector2 CoordsToPixel(Vector2 coords, Map map)
        {
            var scale = map.SizeFactor / 100f;
            return (coords - Vector2.One) * scale * 2048f / 41f;
        }

        /// <summary>
        ///     The aetheryte to teleport to for a spot: the one nearest it on the map, or, in a city district
        ///     with only aethernet shards, the city's main aetheryte. 0 where there isn't one (housing, say).
        /// </summary>
        public static uint NearestAetheryte(uint territory, Map map, Vector2 pixel)
        {
            var aetherytes = LuminaSheets.Sheet<Aetheryte>();
            var inZone = aetherytes.Where(a => a.Territory.RowId == territory && !a.Invisible).ToList();
            var main = inZone.Where(a => a.IsAetheryte).ToList();

            if (main.Count == 0)
            {
                var group = inZone.FirstOrDefault(a => a.AethernetGroup != 0).AethernetGroup;
                return group == 0 ? 0 : aetherytes.FirstOrDefault(a => a.IsAetheryte && a.AethernetGroup == group).RowId;
            }
            if (main.Count == 1)
                return main[0].RowId;

            // Several: compare map pins
            if (!Svc.Data.GetSubrowExcelSheet<MapMarker>().TryGetRow(map.MapMarkerRange, out var markers))
                return main[0].RowId;
            return main.MinBy(a =>
            {
                foreach (var marker in markers)
                    if (marker.DataType == 3 && marker.DataKey.RowId == a.RowId)
                        return Vector2.DistanceSquared(pixel, new Vector2(marker.X, marker.Y));
                return float.MaxValue;
            }).RowId;
        }

        /// <summary>The item's icon and name, as a window's heading.</summary>
        public static void ItemHeading(Item item)
        {
            var iconSize = Theme.Px(32f);
            if (P.Icons.TryLoadIconAsync(item.Icon) is { IsCompletedSuccessfully: true } icon)
                ImGui.Image(icon.Result.Handle, new Vector2(iconSize));
            else
                ImGui.Dummy(new Vector2(iconSize));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            using (Fonts.Large.Push())
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetTextLineHeight()) / 2f);
                ImGui.TextUnformatted(item.Name.ToString());
            }
            ImGui.Spacing();
        }

        /// <summary>Lines a button up with the middle of a two-line table row.</summary>
        public static void CentreInTwoLineRow() =>
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetTextLineHeight() * 2f + Theme.Px(4f) - ImGui.GetFrameHeight()) / 2f);

        /// <summary>A button that flags the spot on the map and opens it; disabled when <paramref name="open"/> is null.</summary>
        public static void MapButton(System.Action? open)
        {
            using (ImRaii.Disabled(open is null))
            {
                if (ImGuiComponents.IconButton("###map", FontAwesomeIcon.MapMarkerAlt))
                    open?.Invoke();
            }
            if (open is not null && ImGui.IsItemHovered())
                ImGui.SetTooltip(ListsStrings.ShowOnMap);
        }

        /// <summary>A button that teleports to the aetheryte, once attuned to it. Disabled, with the reason on hover, otherwise.</summary>
        public static unsafe void TeleportButton(uint aetheryteId)
        {
            var name = aetheryteId != 0 && LuminaSheets.Sheet<Aetheryte>().TryGetRow(aetheryteId, out var aetheryte)
                ? aetheryte.PlaceName.Localized().Name.ToString()
                : string.Empty;
            var unlocked = aetheryteId != 0 && UIState.Instance()->IsAetheryteUnlocked(aetheryteId);

            using (ImRaii.Disabled(!unlocked))
            {
                if (ImGuiComponents.IconButton("###teleport", FontAwesomeIcon.StreetView) && unlocked)
                    Telepo.Instance()->Teleport(aetheryteId, 0);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(aetheryteId == 0 ? ListsStrings.NoAetheryteToTeleportTo
                    : unlocked ? string.Format(ListsStrings.TeleportToX, name)
                    : string.Format(ListsStrings.AetheryteNotAttunedX, name));
        }
    }
}
