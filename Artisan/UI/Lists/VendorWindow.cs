using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using ECommons;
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
    ///     "Where to buy": every NPC selling an item, where they stand and what they want for it, with a
    ///     button to flag them on the map. Built from <see cref="Vendors"/>, so it needs no other plugin.
    /// </summary>
    internal class VendorWindow : Window
    {
        /// <summary>One vendor as shown: names already looked up in the current language.</summary>
        /// <param name="Aetheryte">The aetheryte to teleport to for this vendor, or 0 when there's none.</param>
        private sealed record Listing(string Npc, Vendors.Spot? Spot, string Zone, Vector2 Coords, uint Count, Vendors.Price[] Prices, uint Aetheryte = 0);

        private static VendorWindow? instance;

        private uint itemId;
        /// <summary>Whether Item Vendor Location is installed, checked when the window opens (the check is too slow for every frame).</summary>
        private bool itemVendorLocation;
        private List<Listing> listings = new();
        private int languageSeen;

        public VendorWindow() : base("###ArtisanVendors", ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
            Size = new Vector2(520f, 420f);
            SizeCondition = ImGuiCond.Appearing;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(360f, 200f),
                MaximumSize = new Vector2(1000f, 1200f),
            };
        }

        /// <summary>Shows who sells the item, by the mouse.</summary>
        public static void Open(uint itemId)
        {
            if (instance is null)
                return;

            instance.itemId = itemId;
            instance.listings = BuildListings(itemId);
            instance.languageSeen = Localization.Revision;
            instance.itemVendorLocation = DalamudReflector.TryGetDalamudPlugin("ItemVendorLocation", out _, false, true);
            instance.Position = BellPromptWindow.NearMouse(new Vector2(Theme.Px(520f), Theme.Px(420f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        /// <summary>
        ///     The offers, merged so that a vendor standing in many places (a housing ward's supplier, say) is
        ///     listed once per place, and one the game gives no place for is left out when the same vendor,
        ///     at the same price, is listed somewhere that is known.
        /// </summary>
        private static List<Listing> BuildListings(uint itemId)
        {
            var residents = LuminaSheets.Sheet<ENpcResident>();
            var territories = LuminaSheets.Sheet<TerritoryType>();
            var maps = LuminaSheets.Sheet<Map>();

            var all = new List<Listing>();
            foreach (var offer in Vendors.OffersFor(itemId))
            {
                var name = residents.TryGetRow(offer.NpcId, out var resident) ? resident.Singular.ToString() : string.Empty;
                if (name.Length == 0)
                    continue;
                // NPC names are stored in lower case where the game would capitalise them in a sentence
                name = char.ToUpper(name[0]) + name[1..];

                if (Vendors.TryGetSpot(offer.NpcId, out var spot) && territories.TryGetRow(spot.Territory, out var territory) && maps.TryGetRow(spot.Map, out var map))
                {
                    var coords = MapUtil.WorldToMap(new Vector2(spot.Position.X, spot.Position.Z), map);
                    all.Add(new Listing(name, spot, territory.PlaceName.Localized().Name.ToString(), coords, offer.Count, offer.Prices, Travel.NearestAetheryte(spot.Territory, map, Travel.WorldToPixel(spot.Position, map))));
                }
                else
                {
                    all.Add(new Listing(name, null, string.Empty, Vector2.Zero, offer.Count, offer.Prices));
                }
            }

            static string PriceKey(Listing l) => $"{l.Count}/" + string.Join(';', l.Prices.Select(p => $"{p.Currency}x{p.Amount}"));

            var located = all.Where(l => l.Spot is not null)
                .DistinctBy(l => (l.Npc, l.Zone, MathF.Round(l.Coords.X, 1), MathF.Round(l.Coords.Y, 1), PriceKey(l)))
                .ToList();
            var knownAt = located.Select(l => (l.Npc, PriceKey(l))).ToHashSet();
            var unlocated = all.Where(l => l.Spot is null && !knownAt.Contains((l.Npc, PriceKey(l))))
                .DistinctBy(l => (l.Npc, PriceKey(l)));

            // Gil first, then by zone and name; the ones with no place go last
            return located
                .OrderBy(l => l.Prices.Any(p => p.Currency != Vendors.Gil))
                .ThenBy(l => l.Zone, StringComparer.CurrentCulture)
                .ThenBy(l => l.Npc, StringComparer.CurrentCulture)
                .Concat(unlocated.OrderBy(l => l.Npc, StringComparer.CurrentCulture))
                .ToList();
        }

        public override void PreDraw()
        {
            WindowName = $"{ListsStrings.WhereToBuy}###ArtisanVendors";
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
                listings = BuildListings(itemId);

            Travel.ItemHeading(item);

            var ivl = itemVendorLocation;
            var footer = ivl ? ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y : 0f;

            using (var table = ImRaii.Table("###vendors", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.PadOuterX,
                       new Vector2(0, -footer)))
            {
                if (table)
                {
                    ImGui.TableSetupColumn("###vendor", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("###price", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("###map", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("###teleport", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupScrollFreeze(0, 0);

                    for (var i = 0; i < listings.Count; i++)
                        DrawListing(i, listings[i]);
                }
            }

            if (ivl)
            {
                ImGui.Separator();
                if (ImGui.Button(ListsStrings.OpenInItemVendorLocation))
                {
                    try
                    {
                        ItemVendorLocation.OpenContextMenu(itemId);
                    }
                    catch (Exception e)
                    {
                        e.Log();
                    }
                }
            }
        }

        private static void DrawListing(int index, Listing listing)
        {
            using var id = ImRaii.PushId(index);
            ImGui.TableNextRow();

            // Who, and where
            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            ImGui.TextUnformatted(listing.Npc);
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextUnformatted(listing.Spot is null
                    ? ListsStrings.LocationUnknown
                    : $"{listing.Zone} ({listing.Coords.X:0.0}, {listing.Coords.Y:0.0})");
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));

            // What it costs: each currency's icon and amount, and how many you get for it
            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + ImGui.GetTextLineHeight() / 2f + Theme.Px(2f));
            var first = true;
            foreach (var price in listing.Prices)
            {
                if (!first)
                {
                    ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                    ImGui.TextUnformatted("+");
                    ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                }
                first = false;
                DrawPrice(price);
            }
            if (listing.Count > 1)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextUnformatted($"(×{listing.Count})");
            }

            // Flag on the map, and teleport to the nearest aetheryte
            ImGui.TableNextColumn();
            Travel.CentreInTwoLineRow();
            Travel.MapButton(listing.Spot is { } spot ? () => Svc.GameGui.OpenMapWithMapLink(spot.Territory, spot.Map, spot.Position) : null);

            ImGui.TableNextColumn();
            Travel.CentreInTwoLineRow();
            Travel.TeleportButton(listing.Aetheryte);
        }

        /// <summary>An amount with the currency's icon before it, and its name on hover.</summary>
        private static void DrawPrice(Vendors.Price price)
        {
            var size = ImGui.GetTextLineHeight();
            if (LuminaSheets.ItemSheet!.TryGetValue(price.Currency, out var currency))
            {
                if (P.Icons.TryLoadIconAsync(currency.Icon) is { IsCompletedSuccessfully: true } icon)
                    ImGui.Image(icon.Result.Handle, new Vector2(size));
                else
                    ImGui.Dummy(new Vector2(size));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(currency.Name.ToString());
                ImGui.SameLine(0, Theme.Px(3f));
            }
            ImGui.TextUnformatted(price.Amount.ToString("N0"));
        }
    }
}
