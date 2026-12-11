using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Kind = Artisan.RawInformation.OtherSources.Kind;

namespace Artisan.UI
{
    /// <summary>
    ///     "How to get": the ways to get an item from <see cref="OtherSources"/> (gardening, quests, duties,
    ///     voyages, coffers, reduction, ventures, FATEs, Diadem inspection), grouped by kind.
    ///     Ways that take an item (a seed, a coffer, something to reduce or inspect) say how many are held;
    ///     ways that happen somewhere (a quest giver, a FATE) can be flagged on the map and teleported to.
    /// </summary>
    internal class SourcesWindow : Window
    {
        /// <summary>One way to get the item, as shown.</summary>
        /// <param name="Item">The item it takes, or 0.</param>
        /// <param name="Spot">Where it happens, when that's one place.</param>
        private sealed record Listing(Kind Kind, string Name, string Detail, uint Item, uint Icon, Vendors.Spot? Spot, uint Aetheryte)
        {
            public int Inventory;
            public int Retainers;
        }

        private static SourcesWindow? instance;

        private uint itemId;
        private List<Listing> listings = new();
        private long countedAt;
        private int languageSeen;

        public SourcesWindow() : base("###ArtisanSources", ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
            Size = new Vector2(480f, 420f);
            SizeCondition = ImGuiCond.Appearing;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(340f, 200f),
                MaximumSize = new Vector2(1000f, 1200f),
            };
        }

        /// <summary>True when there's something to show for the item.</summary>
        public static bool Has(uint itemId) => OtherSources.For(itemId).Length > 0;

        /// <summary>Shows how to get the item, by the mouse.</summary>
        public static void Open(uint itemId)
        {
            if (instance is null)
                return;

            instance.itemId = itemId;
            instance.BuildListings();
            instance.Position = BellPromptWindow.NearMouse(new Vector2(Theme.Px(480f), Theme.Px(420f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        private void BuildListings()
        {
            languageSeen = Localization.Revision;
            listings = OtherSources.For(itemId)
                .Select(Describe)
                .OfType<Listing>()
                .DistinctBy(l => (l.Kind, l.Name, l.Detail))
                .OrderBy(l => l.Kind)
                .ToList();
            Count();
        }

        /// <summary>The heading for a kind of source.</summary>
        private static string Heading(Kind kind) => kind switch
        {
            Kind.Gardening => ListsStrings.GrownFrom,
            Kind.Crossbreed => ListsStrings.Crossbreeding,
            Kind.Quest => ListsStrings.Quests,
            Kind.Duty => ListsStrings.Duties,
            Kind.Airship => ListsStrings.AirshipVoyages,
            Kind.Submersible => ListsStrings.SubmersibleVoyages,
            Kind.Treasure => ListsStrings.FoundIn,
            Kind.Reduction => ListsStrings.AetherialReduction,
            Kind.Venture => ListsStrings.RetainerVentures,
            Kind.Fate => ListsStrings.Fates,
            Kind.Inspection => ListsStrings.DiademInspection,
            _ => string.Empty,
        };

        private static FontAwesomeIcon HeadingIcon(Kind kind) => kind switch
        {
            Kind.Gardening => FontAwesomeIcon.Seedling,
            Kind.Crossbreed => FontAwesomeIcon.CodeBranch,
            Kind.Quest => FontAwesomeIcon.Exclamation,
            Kind.Duty => FontAwesomeIcon.Dungeon,
            Kind.Airship => FontAwesomeIcon.Cloud,
            Kind.Submersible => FontAwesomeIcon.Water,
            Kind.Treasure => FontAwesomeIcon.Gem,
            Kind.Reduction => FontAwesomeIcon.Filter,
            Kind.Venture => FontAwesomeIcon.ConciergeBell,
            Kind.Fate => FontAwesomeIcon.Bolt,
            Kind.Inspection => FontAwesomeIcon.Search,
            _ => FontAwesomeIcon.Question,
        };

        /// <summary>A source as a row: its name in the player's language, a detail line, and what it takes or where it is.</summary>
        private static Listing? Describe(OtherSources.Source source)
        {
            switch (source.Kind)
            {
                case Kind.Gardening:
                case Kind.Treasure:
                case Kind.Reduction:
                case Kind.Inspection:
                {
                    if (!LuminaSheets.ItemSheet!.TryGetValue(source.Id, out var item) || item.Name.IsEmpty)
                        return null;
                    var name = item.Name.ToString();
                    if (source.Amount > 1)
                        name = $"{source.Amount}× {name}";
                    return new Listing(source.Kind, name, string.Empty, item.RowId, item.Icon, null, 0);
                }

                case Kind.Crossbreed:
                {
                    // Two seeds planted side by side; either can be the one that gives it
                    if (!LuminaSheets.ItemSheet!.TryGetValue(source.Id, out var first) || first.Name.IsEmpty
                        || !LuminaSheets.ItemSheet!.TryGetValue(source.Partner, out var second) || second.Name.IsEmpty)
                        return null;
                    return new Listing(source.Kind, first.Name.ToString(), string.Format(ListsStrings.NextToX, second.Name), 0, 0, null, 0);
                }

                case Kind.Quest:
                {
                    if (!LuminaSheets.Sheet<Quest>().TryGetRow(source.Id, out var quest))
                        return null;
                    var spot = SpotOf(quest.IssuerLocation.RowId, out var zone, out var aetheryte);
                    var level = quest.ClassJobLevel.Count > 0 ? quest.ClassJobLevel[0] : (ushort)0;
                    return new Listing(source.Kind, Plain(quest.Name.ToString()), Join(Level(level), zone), 0, 0, spot, aetheryte);
                }

                case Kind.Duty:
                {
                    if (!LuminaSheets.Sheet<ContentFinderCondition>().TryGetRow(source.Id, out var duty) || duty.Name.IsEmpty)
                        return null;
                    var name = duty.Name.ToString();
                    name = char.ToUpper(name[0]) + name[1..];
                    return new Listing(source.Kind, name, Level(duty.ClassJobLevelRequired), 0, 0, null, 0);
                }

                case Kind.Airship:
                {
                    if (!LuminaSheets.Sheet<AirshipExplorationPoint>().TryGetRow(source.Id, out var sector) || sector.Name.IsEmpty)
                        return null;
                    return new Listing(source.Kind, sector.Name.ToString(), string.Format(ListsStrings.RankX, sector.RankReq), 0, 0, null, 0);
                }

                case Kind.Submersible:
                {
                    if (!LuminaSheets.Sheet<SubmarineExploration>().TryGetRow(source.Id, out var sector) || sector.Destination.IsEmpty)
                        return null;
                    var name = sector.Destination.ToString();
                    name = char.ToUpper(name[0]) + name[1..];
                    return new Listing(source.Kind, name, string.Format(ListsStrings.RankX, sector.RankReq), 0, 0, null, 0);
                }

                case Kind.Venture:
                {
                    if (!LuminaSheets.Sheet<RetainerTask>().TryGetRow(source.Id, out var task))
                        return null;
                    var classes = task.ClassJobCategory.IsValid ? task.ClassJobCategory.Localized().Name.ToString() : string.Empty;
                    var name = task.IsRandom && LuminaSheets.Sheet<RetainerTaskRandom>().TryGetRow(task.Task.RowId, out var random)
                        ? random.Name.ToString()
                        : classes;
                    if (name.Length == 0)
                        return null;
                    return new Listing(source.Kind, name, Join(task.IsRandom ? classes : string.Empty, Level(task.RetainerLevel)), 0, 0, null, 0);
                }

                case Kind.Fate:
                {
                    if (!LuminaSheets.Sheet<Fate>().TryGetRow(source.Id, out var fate) || fate.Name.IsEmpty)
                        return null;
                    var spot = SpotOf(fate.Location, out var zone, out var aetheryte);
                    return new Listing(source.Kind, Plain(fate.Name.ToString()), Join(Level(fate.ClassJobLevel), zone), 0, 0, spot, aetheryte);
                }
            }
            return null;
        }

        private static string Level(uint level) => level == 0 ? string.Empty : string.Format(ListsStrings.LevelX, level);

        private static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));

        /// <summary>The game puts icons (from its own font) in some names; they'd show as boxes here.</summary>
        private static string Plain(string text) => new string(text.Where(c => c is < '' or > '').ToArray()).Trim();

        /// <summary>Where a Level row places something, with the zone's name and the aetheryte to teleport to.</summary>
        private static Vendors.Spot? SpotOf(uint levelId, out string zone, out uint aetheryte)
        {
            zone = string.Empty;
            aetheryte = 0;
            if (levelId == 0 || !LuminaSheets.Sheet<Level>().TryGetRow(levelId, out var level) || !level.Map.IsValid || level.Territory.RowId == 0)
                return null;
            var map = level.Map.Value;
            var position = new Vector3(level.X, level.Y, level.Z);
            var coords = MapUtil.WorldToMap(new Vector2(level.X, level.Z), map);
            zone = $"{map.PlaceName.Localized().Name} ({coords.X:0.0}, {coords.Y:0.0})";
            aetheryte = Travel.NearestAetheryte(level.Territory.RowId, map, Travel.WorldToPixel(position, map));
            return new Vendors.Spot(level.Territory.RowId, map.RowId, position);
        }

        /// <summary>Recounts the items the sources take, now and then rather than every frame.</summary>
        private unsafe void Count()
        {
            countedAt = Environment.TickCount64;
            var inventory = InventoryManager.Instance();
            var retainers = RetainerInfo.ATools;
            foreach (var listing in listings.Where(l => l.Item != 0))
            {
                listing.Inventory = inventory == null ? 0 : inventory->GetInventoryItemCount(listing.Item) + inventory->GetInventoryItemCount(listing.Item, true);
                listing.Retainers = retainers ? RetainerInfo.GetRetainerItemCount(listing.Item) : 0;
            }
        }

        public override void PreDraw()
        {
            WindowName = $"{ListsStrings.HowToGet}###ArtisanSources";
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

            if (Environment.TickCount64 - countedAt > 2000)
                Count();

            if (Localization.Changed(ref languageSeen))
                BuildListings();

            Travel.ItemHeading(item);

            using var table = ImRaii.Table("###sources", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.PadOuterX);
            if (!table)
                return;

            ImGui.TableSetupColumn("###source", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("###map", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("###teleport", ImGuiTableColumnFlags.WidthFixed);

            Kind? current = null;
            for (var i = 0; i < listings.Count; i++)
            {
                var listing = listings[i];
                if (listing.Kind != current)
                {
                    current = listing.Kind;
                    DrawHeading(listing.Kind);
                }
                DrawListing(i, listing);
            }
        }

        private static void DrawHeading(Kind kind)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
            {
                using (ImRaii.PushFont(UiBuilder.IconFont))
                    ImGui.TextUnformatted(HeadingIcon(kind).ToIconString());
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.TextUnformatted(Heading(kind));
            }
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
        }

        private static void DrawListing(int index, Listing listing)
        {
            using var id = ImRaii.PushId(index);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            if (listing.Item != 0)
            {
                // An item it takes: its icon, name, and how many are held
                var iconSize = ImGui.GetTextLineHeight() * 2f + Theme.Px(2f);
                if (P.Icons.TryLoadIconAsync(listing.Icon) is { IsCompletedSuccessfully: true } icon)
                    ImGui.Image(icon.Result.Handle, new Vector2(iconSize));
                else
                    ImGui.Dummy(new Vector2(iconSize));
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                using (ImRaii.Group())
                {
                    ImGui.TextUnformatted(listing.Name);
                    DesynthWindow.HeldCount(FontAwesomeIcon.ShoppingBag, listing.Inventory, CommonStrings.Inventory, Theme.Success);
                    if (RetainerInfo.ATools)
                    {
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Md));
                        DesynthWindow.HeldCount(FontAwesomeIcon.ConciergeBell, listing.Retainers, CommonStrings.Retainers, Theme.Warning);
                    }
                }
            }
            else
            {
                ImGui.TextUnformatted(listing.Name);
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextUnformatted(listing.Detail);
            }
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));

            // Flag on the map and teleport, for the ones that happen in one place
            ImGui.TableNextColumn();
            if (listing.Spot is not { } spot)
            {
                ImGui.TableNextColumn();
                return;
            }
            Travel.CentreInTwoLineRow();
            Travel.MapButton(() => Svc.GameGui.OpenMapWithMapLink(spot.Territory, spot.Map, spot.Position));

            ImGui.TableNextColumn();
            Travel.CentreInTwoLineRow();
            Travel.TeleportButton(listing.Aetheryte);
        }
    }
}
