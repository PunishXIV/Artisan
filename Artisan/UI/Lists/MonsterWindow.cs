using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.Reflection;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     "Dropped by": every monster that drops an item, its level and where it spawns, with buttons to flag
    ///     it on the map and teleport nearby. Built from <see cref="MonsterDrops"/>, so it needs no other plugin.
    /// </summary>
    internal class MonsterWindow : Window
    {
        /// <summary>One monster in one zone, as shown.</summary>
        /// <param name="Coords">The spawn point most central to the rest, so the flag lands among them rather than between two groups.</param>
        /// <param name="FateOnly">Only ever seen as part of a FATE.</param>
        private sealed record Listing(string Monster, uint MinLevel, uint MaxLevel, bool FateOnly,
            uint Territory, uint Map, string Zone, Vector2 Coords, uint Aetheryte);

        private static MonsterWindow? instance;

        private uint itemId;
        /// <summary>Whether Monster Loot Hunter is installed, checked when the window opens (the check is too slow for every frame).</summary>
        private bool monsterLootHunter;
        /// <summary>Null until the spawn points have loaded.</summary>
        private List<Listing>? listings;
        private int languageSeen;

        public MonsterWindow() : base("###ArtisanMonsters", ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
            Size = new Vector2(480f, 400f);
            SizeCondition = ImGuiCond.Appearing;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(340f, 200f),
                MaximumSize = new Vector2(1000f, 1200f),
            };
        }

        /// <summary>Shows which monsters drop the item, by the mouse.</summary>
        public static void Open(uint itemId)
        {
            if (instance is null)
                return;

            instance.itemId = itemId;
            instance.listings = null;
            instance.monsterLootHunter = DalamudReflector.TryGetDalamudPlugin("MonsterLootHunter", out _, false, true);
            instance.Position = BellPromptWindow.NearMouse(new Vector2(Theme.Px(480f), Theme.Px(400f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        private static List<Listing> BuildListings(uint itemId, Dictionary<uint, MonsterDrops.Sighting[]> sightings)
        {
            var names = LuminaSheets.Sheet<BNpcName>();
            var maps = LuminaSheets.Sheet<Map>();
            var located = new List<Listing>();
            var unlocated = new List<Listing>();

            foreach (var monster in MonsterDrops.MonstersFor(itemId))
            {
                var name = names.TryGetRow(monster, out var row) ? row.Singular.ToString() : string.Empty;
                if (name.Length == 0)
                    continue;
                // Monster names are stored in lower case where the game would capitalise them in a sentence
                name = char.ToUpper(name[0]) + name[1..];

                if (!sightings.TryGetValue(monster, out var seen) || seen.Length == 0)
                {
                    unlocated.Add(new Listing(name, 0, 0, false, 0, 0, string.Empty, Vector2.Zero, 0));
                    continue;
                }

                foreach (var onMap in seen.GroupBy(s => s.Map))
                {
                    if (!maps.TryGetRow(onMap.Key, out var map))
                        continue;
                    var points = onMap.ToList();
                    var centre = points.MinBy(p => points.Sum(q => Vector2.Distance(p.Coords, q.Coords))).Coords;
                    var territory = map.TerritoryType.RowId;
                    located.Add(new Listing(name,
                        points.Min(p => p.Level), points.Max(p => p.Level), points.All(p => p.Fate != 0),
                        territory, map.RowId, map.PlaceName.Localized().Name.ToString(), centre,
                        Travel.NearestAetheryte(territory, map, Travel.CoordsToPixel(centre, map))));
                }
            }

            // Lowest level first; ones with no known spawn go last
            return located
                .OrderBy(l => l.MinLevel)
                .ThenBy(l => l.Monster, StringComparer.CurrentCulture)
                .Concat(unlocated.DistinctBy(l => l.Monster).OrderBy(l => l.Monster, StringComparer.CurrentCulture))
                .ToList();
        }

        public override void PreDraw()
        {
            WindowName = $"{ListsStrings.DroppedBy}###ArtisanMonsters";
            Theme.PushForWindow();
        }

        public override void PostDraw() => Theme.PopForWindow();

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            Theme.TitleBarAccent();

            if (!LuminaSheets.ItemSheet!.TryGetValue(itemId, out var item))
            {
                IsOpen = false;
                return;
            }

            if (Localization.Changed(ref languageSeen))
                listings = null;

            Travel.ItemHeading(item);

            // The spawn points are a large download, fetched the first time they're wanted
            if (listings is null)
            {
                if (!MonsterDrops.TryGetSightings(out var sightings))
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                        ImGui.TextUnformatted(ListsStrings.LoadingMonsterLocations);
                    return;
                }
                listings = BuildListings(itemId, sightings);
            }

            var mlh = monsterLootHunter;
            var footer = mlh ? ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y : 0f;

            using (var table = ImRaii.Table("###monsters", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.PadOuterX,
                       new Vector2(0, -footer)))
            {
                if (table)
                {
                    ImGui.TableSetupColumn("###monster", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("###map", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("###teleport", ImGuiTableColumnFlags.WidthFixed);

                    for (var i = 0; i < listings.Count; i++)
                        DrawListing(i, listings[i]);
                }
            }

            if (mlh)
            {
                ImGui.Separator();
                if (ImGui.Button(ListsStrings.OpenInMonsterLootHunter))
                    OpenInMonsterLootHunter(item.Name.ToString());
            }
        }

        /// <summary>Monster Loot Hunter's own search for the item, for players who have it.</summary>
        public static void OpenInMonsterLootHunter(string itemName)
        {
            try
            {
                Chat.SendMessage($"/mloot {itemName}");
            }
            catch (Exception e)
            {
                e.Log();
            }
        }

        private static void DrawListing(int index, Listing listing)
        {
            using var id = ImRaii.PushId(index);
            ImGui.TableNextRow();

            // The monster, its level, and where
            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            ImGui.TextUnformatted(listing.Monster);
            if (listing.MaxLevel > 0)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextUnformatted(string.Format(ListsStrings.LevelX,
                        listing.MinLevel == listing.MaxLevel ? listing.MinLevel.ToString() : $"{listing.MinLevel}–{listing.MaxLevel}"));
            }
            if (listing.FateOnly)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                Widgets.Badge(ListsStrings.Fate, Theme.Warning);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(ListsStrings.FateOnlyHelp);
            }
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextUnformatted(listing.Map == 0
                    ? ListsStrings.LocationUnknown
                    : $"{listing.Zone} ({listing.Coords.X:0.0}, {listing.Coords.Y:0.0})");
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));

            // Flag on the map, and teleport to the nearest aetheryte
            ImGui.TableNextColumn();
            Travel.CentreInTwoLineRow();
            Travel.MapButton(listing.Map == 0 ? null
                : () => Svc.GameGui.OpenMapWithMapLink(new MapLinkPayload(listing.Territory, listing.Map, listing.Coords.X, listing.Coords.Y, 0.05f)));

            ImGui.TableNextColumn();
            Travel.CentreInTwoLineRow();
            Travel.TeleportButton(listing.Aetheryte);
        }
    }
}
