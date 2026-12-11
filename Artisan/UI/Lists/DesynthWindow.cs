using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     "Desynthesised from": every item whose desynthesis can give an ingredient, with the class that
    ///     desynthesises it, its item level, and how many the player already has to break down.
    /// </summary>
    internal class DesynthWindow : Window
    {
        /// <summary>One item to desynthesise, as shown, with how many are held (refreshed now and then, not every frame).</summary>
        private sealed record Listing(Item Item, string ClassJob, uint ItemLevel)
        {
            public int Inventory;
            public int Retainers;
        }

        private static DesynthWindow? instance;

        private uint itemId;
        private List<Listing> listings = new();
        private long countedAt;
        private int languageSeen;

        public DesynthWindow() : base("###ArtisanDesynth", ImGuiWindowFlags.NoCollapse)
        {
            instance = this;
            IsOpen = false;
            RespectCloseHotkey = true;
            Size = new Vector2(460f, 400f);
            SizeCondition = ImGuiCond.Appearing;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(340f, 200f),
                MaximumSize = new Vector2(1000f, 1200f),
            };
        }

        /// <summary>Shows what can be desynthesised for the item, by the mouse.</summary>
        public static void Open(uint itemId)
        {
            if (instance is null)
                return;

            instance.itemId = itemId;
            instance.BuildListings();
            instance.Position = BellPromptWindow.NearMouse(new Vector2(Theme.Px(460f), Theme.Px(400f)));
            instance.PositionCondition = ImGuiCond.Appearing;
            instance.IsOpen = true;
            instance.BringToFront();
        }

        private void BuildListings()
        {
            languageSeen = Localization.Revision;
            var classJobs = LuminaSheets.Sheet<ClassJob>();
            listings = Desynthesis.SourcesOf(itemId)
                .Select(id => LuminaSheets.ItemSheet!.TryGetValue(id, out var item) ? item : (Item?)null)
                .OfType<Item>()
                .Where(item => item.Name.ToString().Length > 0)
                .Select(item => new Listing(item,
                    classJobs.TryGetRow(item.ClassJobRepair.RowId, out var job) ? job.Name.ToString() : string.Empty,
                    item.LevelItem.RowId))
                .ToList();
            Count();
        }

        /// <summary>Recounts what's held, and puts what can be desynthesised now at the top.</summary>
        private unsafe void Count()
        {
            countedAt = Environment.TickCount64;
            var inventory = InventoryManager.Instance();
            var retainers = RetainerInfo.ATools;
            foreach (var listing in listings)
            {
                var id = listing.Item.RowId;
                listing.Inventory = inventory == null ? 0 : inventory->GetInventoryItemCount(id) + inventory->GetInventoryItemCount(id, true);
                listing.Retainers = retainers ? RetainerInfo.GetRetainerItemCount(id) : 0;
            }

            listings = listings
                .OrderByDescending(l => l.Inventory > 0)
                .ThenByDescending(l => l.Retainers > 0)
                .ThenBy(l => l.ItemLevel)
                .ThenBy(l => l.Item.Name.ToString(), StringComparer.CurrentCulture)
                .ToList();
        }

        public override void PreDraw()
        {
            WindowName = $"{ListsStrings.DesynthesisedFrom}###ArtisanDesynth";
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

            // Counts change as things are bought, desynthesised and fetched, but not so fast they need reading every frame
            if (Environment.TickCount64 - countedAt > 2000)
                Count();

            if (Localization.Changed(ref languageSeen))
                BuildListings();

            Travel.ItemHeading(item);

            if (listings.Count == 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextWrapped(ListsStrings.DesynthSourcesUnknown);
                return;
            }

            using var table = ImRaii.Table("###desynth", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.PadOuterX);
            if (!table)
                return;

            ImGui.TableSetupColumn("###item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("###held", ImGuiTableColumnFlags.WidthFixed);

            for (var i = 0; i < listings.Count; i++)
                DrawListing(i, listings[i]);
        }

        private static void DrawListing(int index, Listing listing)
        {
            using var id = ImRaii.PushId(index);
            ImGui.TableNextRow();

            // The item, and who breaks it down
            ImGui.TableNextColumn();
            var lineHeight = ImGui.GetTextLineHeight();
            var iconSize = lineHeight * 2f + Theme.Px(2f);
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            if (P.Icons.TryLoadIconAsync(listing.Item.Icon) is { IsCompletedSuccessfully: true } icon)
                ImGui.Image(icon.Result.Handle, new Vector2(iconSize));
            else
                ImGui.Dummy(new Vector2(iconSize));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            using (ImRaii.Group())
            {
                ImGui.TextUnformatted(listing.Item.Name.ToString());
                var detail = string.Format(ListsStrings.ItemLevelX, listing.ItemLevel);
                if (listing.ClassJob.Length > 0)
                    detail = $"{char.ToUpper(listing.ClassJob[0])}{listing.ClassJob[1..]} · {detail}";
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextUnformatted(detail);
            }
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));

            // How many are held: bag, then retainers
            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Theme.Px(2f) + (iconSize - lineHeight) / 2f);
            HeldCount(FontAwesomeIcon.ShoppingBag, listing.Inventory, CommonStrings.Inventory, Theme.Success);
            if (RetainerInfo.ATools)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Md));
                HeldCount(FontAwesomeIcon.ConciergeBell, listing.Retainers, CommonStrings.Retainers, Theme.Warning);
            }
        }

        /// <summary>An icon and count, muted when none are held, with where they are on hover.</summary>
        internal static void HeldCount(FontAwesomeIcon icon, int count, string where, Vector4 colour)
        {
            var tone = count > 0 ? colour : Theme.TextMuted;
            using (ImRaii.Group())
            {
                using (ImRaii.PushColor(ImGuiCol.Text, tone))
                {
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                        ImGui.TextUnformatted(icon.ToIconString());
                    ImGui.SameLine(0, Theme.Px(3f));
                    ImGui.TextUnformatted(count.ToString("N0"));
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{where}: {count:N0}");
        }
    }
}
