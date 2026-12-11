using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Reflection;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;

namespace Artisan.UI.Tables
{
    /// <summary>
    ///     The list editor's Ingredients tab. Answers "what do I still need, and where do I get it?": a
    ///     summary of how much is covered, then the ingredients grouped by how they are obtained, with
    ///     anything already covered folded away at the bottom.
    /// </summary>
    internal partial class IngredientsView : IDisposable
    {
        /// <summary>How well an ingredient is covered by what the player already has.</summary>
        private enum Cover { Missing, Craftable, Retainers, Inventory }

        /// <summary>The groups ingredients are shown in, in display order.</summary>
        private enum Section { NotOnList, Gathered, Fishing, Vendor, MonsterDrop, Desynthesis, Gardening, OtherSources, SpecialContent, Crafted, Unknown, Supplied, Done }

        /// <param name="ListMakes">How many of a crafted ingredient the list's own recipes produce.</param>
        /// <param name="Short">How many of a crafted ingredient the list will run out of: needed, not held, and not made by the list.</param>
        private readonly record struct Row(Ingredient Item, int Have, int Retainer, int Craftable, int Remaining, Cover Cover, Section Section, int ListMakes, int Short);

        private readonly NewCraftingList list;
        private List<(uint ItemId, int Amount)>? pendingAdd;

        public List<Ingredient> ListItems;

        private bool subcraftCountsDirty;
        private List<Row> rows = new();
        private long rowsAt = long.MinValue / 2;
        private bool rowsForHq;

        private string search = string.Empty;
        private Cover? coverFilter;
        private HashSet<uint>? focus;
        private readonly HashSet<Section> collapsed = [Section.Done];
        private readonly Dictionary<uint, (string World, double Qty, double Cost)> cheapestListings = new();

        public IngredientsView(List<Ingredient> ingredients, NewCraftingList list)
        {
            this.list = list;
            ListItems = ingredients;
            foreach (var item in ListItems)
                item.OnRemainingChange += OnRemainingChanged;
        }

        public void Dispose()
        {
            foreach (var item in ListItems)
                item.OnRemainingChange -= OnRemainingChanged;
        }

        private void OnRemainingChanged(object? sender, bool e)
        {
            subcraftCountsDirty = true;
            rowsAt = long.MinValue / 2;
            tableDirty = true;
        }

        /// <summary>Recounts what each ingredient is saved by already owning the things it would have been crafted into.</summary>
        public void UpdateSubcraftCounts()
        {
            if (!subcraftCountsDirty) return;
            subcraftCountsDirty = false;

            var owned = new Dictionary<uint, int>();
            foreach (var item in ListItems)
                item.AmountUsedForSubcrafts = item.GetSubCraftCount(owned);
        }

        // ---------------------------------------------------------------- data

        private static string SectionName(Section section) => section switch
        {
            Section.Gathered => ListsStrings.Gathered,
            Section.Fishing => ListsStrings.SourceFishing,
            Section.Vendor => ListsStrings.SourceVendor,
            Section.MonsterDrop => ListsStrings.SourceMonsterDrop,
            Section.Desynthesis => ListsStrings.SourceDesynthesis,
            Section.Gardening => ListsStrings.SourceGardening,
            Section.OtherSources => ListsStrings.SourceOther,
            Section.SpecialContent => ListsStrings.SourceSpecialContent,
            Section.NotOnList => ListsStrings.SectionNotOnList,
            Section.Supplied => ListsStrings.SectionSupplied,
            Section.Crafted => ListsStrings.SectionCraftedByList,
            Section.Unknown => ListsStrings.SourceUnknown,
            _ => ListsStrings.SectionNothingNeeded,
        };

        private static FontAwesomeIcon SectionIcon(Section section) => section switch
        {
            Section.Gathered => FontAwesomeIcon.Leaf,
            Section.Fishing => FontAwesomeIcon.Fish,
            Section.Vendor => FontAwesomeIcon.Store,
            Section.MonsterDrop => FontAwesomeIcon.Skull,
            Section.Desynthesis => FontAwesomeIcon.Recycle,
            Section.Gardening => FontAwesomeIcon.Seedling,
            Section.OtherSources => FontAwesomeIcon.Route,
            Section.SpecialContent => FontAwesomeIcon.Star,
            Section.NotOnList => FontAwesomeIcon.ExclamationTriangle,
            Section.Supplied => FontAwesomeIcon.HandHolding,
            Section.Crafted => FontAwesomeIcon.Hammer,
            Section.Unknown => FontAwesomeIcon.Question,
            _ => FontAwesomeIcon.Check,
        };

        private static string CoverName(Cover cover) => cover switch
        {
            Cover.Missing => ListsStrings.StateMissing,
            Cover.Craftable => ListsStrings.StateCraftable,
            Cover.Retainers => CommonStrings.Retainers,
            _ => CommonStrings.Inventory,
        };

        private static Vector4 CoverColour(Cover cover) => cover switch
        {
            Cover.Missing => Theme.Danger,
            Cover.Craftable => Theme.Info,
            Cover.Retainers => Theme.Warning,
            _ => Theme.Success,
        };

        /// <summary>Every way the item can be obtained, as text.</summary>
        private static string SourcesText(Ingredient item)
        {
            var names = new List<string>(3);
            if (item.Sources.Contains(1)) names.Add(ListsStrings.Crafted);
            if (item.Sources.Contains(2)) names.Add(ListsStrings.Gathered);
            if (item.Sources.Contains(3)) names.Add(ListsStrings.SourceFishing);
            if (item.Sources.Contains(4)) names.Add(ListsStrings.SourceVendor);
            if (item.Sources.Contains(5)) names.Add(ListsStrings.SourceMonsterDrop);
            if (item.Sources.Contains(6)) names.Add(ListsStrings.SourceDesynthesis);
            if (item.Sources.Contains(7)) names.Add(ListsStrings.SourceGardening);
            if (item.Sources.Contains(8)) names.Add(ListsStrings.SourceOther);
            if (item.Sources.Contains(9)) names.Add(ListsStrings.SourceSpecialContent);
            if (item.Sources.Contains(-1)) names.Add(ListsStrings.SourceUnknown);
            return string.Join(", ", names);
        }

        /// <summary>
        ///     Counting what the player has is not free, so every ingredient is re-read twice a second (and
        ///     at once when something reports a change) rather than every frame.
        /// </summary>
        private void RefreshRows(bool hqOnly)
        {
            var now = Environment.TickCount64;
            if (now - rowsAt < 500 && rowsForHq == hqOnly && rows.Count == ListItems.Count)
                return;

            rowsAt = now;
            rowsForHq = hqOnly;

            var fresh = new List<Row>(ListItems.Count);
            // Worked out once for every ingredient, rather than walking the whole list again for each
            var madeByList = ListPlan.MadeByList(list);
            foreach (var item in ListItems)
            {
                var hq = hqOnly && item.CanBeCrafted;
                var have = hq ? item.InventoryHQ : item.Inventory;
                var retainer = hq ? item.ReainterCountHQ : item.RetainerCount;
                var craftable = item.CanBeCrafted ? Math.Max(0, item.TotalCraftable) : 0;
                var remaining = item.Remaining;
                var saved = item.OriginList.SkipIfEnough && item.OriginList.SkipLiteral ? 0 : item.AmountUsedForSubcrafts;
                var cover = CoverOf(item, have, retainer, craftable);

                // A crafted ingredient is only as good as the list's plan for it: what the list makes, plus
                // what is already held, has to cover what the list uses.
                var listMakes = item.CanBeCrafted ? madeByList.GetValueOrDefault(item.Data.RowId) : 0;
                var shortBy = item.CanBeCrafted ? Math.Max(0, item.Required - saved - have - retainer - listMakes) : 0;

                var section = shortBy > 0 && listMakes == 0 ? (list.SuppliedItems.Contains(item.Data.RowId) ? Section.Supplied : Section.NotOnList)
                    : remaining == 0 && shortBy == 0 ? Section.Done
                    : item.Sources.Contains(1) ? Section.Crafted
                    : item.Sources.Contains(2) ? Section.Gathered
                    : item.Sources.Contains(3) ? Section.Fishing
                    : item.Sources.Contains(4) ? Section.Vendor
                    : item.Sources.Contains(5) ? Section.MonsterDrop
                    : item.Sources.Contains(6) ? Section.Desynthesis
                    : item.Sources.Contains(7) ? Section.Gardening
                    : item.Sources.Contains(8) ? Section.OtherSources
                    : item.Sources.Contains(9) ? Section.SpecialContent
                    : Section.Unknown;

                fresh.Add(new Row(item, have, retainer, craftable, remaining, cover, section, listMakes, shortBy));
            }

            rows = fresh;
        }

        private bool Shown(Row row)
        {
            if (focus is not null && !focus.Contains(row.Item.Data.RowId))
                return false;
            if (coverFilter is { } wanted && row.Cover != wanted)
                return false;
            if (search.Length > 0 && !row.Item.Data.Name.ToString().Contains(search, StringComparison.CurrentCultureIgnoreCase))
                return false;
            return true;
        }

        // ---------------------------------------------------------------- drawing

        // Starts out unseen, as the language could have changed while the ingredients were being gathered
        private int languageSeen = -1;

        /// <summary>Ingredients keep the rows their names come from, and the table its headings, so get them again when the language changes.</summary>
        private void RefreshLanguage()
        {
            if (!Localization.Changed(ref languageSeen))
                return;

            foreach (var item in ListItems)
                item.RefreshLanguage();
            tableColumns = null;
            tableDirty = true;
        }

        public void Draw(ref bool hqOnly)
        {
            RefreshLanguage();
            UpdateSubcraftCounts();

            if (P.Config.IngredientsTableView)
            {
                DrawTable(ref hqOnly);
                return;
            }

            RefreshRows(hqOnly);

            DrawSummary();
            DrawToolbar(ref hqOnly);

            using var scroll = ImRaii.Child("###ingredientSections", Vector2.Zero, false);
            if (!scroll)
                return;

            foreach (var section in Enum.GetValues<Section>())
            {
                var inSection = rows.Where(r => r.Section == section && Shown(r)).OrderByDescending(r => r.Remaining).ThenBy(r => r.Item.Data.Name.ToString()).ToList();
                if (inSection.Count > 0)
                    DrawSection(section, inSection);
            }

            // Changing the list rebuilds this view, so it waits until everything has been drawn
            if (pendingAdd is { } wanted)
            {
                pendingAdd = null;
                if (ListPlan.AddCrafts(list, wanted) > 0)
                    Notify.Success(ListsStrings.SubcraftsAddedToList);
            }
        }

        private bool CanEditList => !list.IsPremade && !CraftingListUI.Processing;

        /// <summary>How much of the list is covered, and by what. The chips double as filters.</summary>
        private void DrawSummary()
        {
            using var card = Widgets.Card("ingredientSummary");

            var total = rows.Count;
            var missing = rows.Count(r => r.Cover == Cover.Missing);
            var covered = total - missing;

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(string.Format(ListsStrings.XOfYCovered, covered, total));

            // One bar, split by how each ingredient is covered
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(8f));
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Input), size.Y / 2f);
            if (total > 0)
            {
                draw.PushClipRect(pos, pos + size, true);
                var x = pos.X;
                foreach (var cover in new[] { Cover.Inventory, Cover.Retainers, Cover.Craftable })
                {
                    var width = size.X * rows.Count(r => r.Cover == cover) / total;
                    if (width <= 0f) continue;
                    draw.AddRectFilled(new Vector2(x, pos.Y), new Vector2(x + width, pos.Y + size.Y), Theme.U32(CoverColour(cover)));
                    x += width;
                }
                draw.PopClipRect();
            }
            ImGui.Dummy(size);
            ImGui.Spacing();

            var gap = Theme.Px(Theme.Space.Xs);
            var first = true;
            foreach (var cover in new[] { Cover.Missing, Cover.Inventory, Cover.Retainers, Cover.Craftable })
            {
                if (cover == Cover.Retainers && !RetainerInfo.ATools)
                    continue;

                var count = rows.Count(r => r.Cover == cover);
                var label = $"{CoverName(cover)}: {count}";
                if (!first)
                {
                    ImGui.SameLine(0, gap);
                    if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(label).X + Theme.Px(Theme.Space.Md) * 2f)
                        ImGui.NewLine();
                }
                first = false;

                if (Widgets.Chip($"###cover{cover}", label, coverFilter == cover))
                    coverFilter = coverFilter == cover ? null : cover;
            }

            if (focus is not null)
            {
                ImGui.SameLine(0, gap);
                if (Widgets.Chip("###clearFocus", ListsStrings.ClearFilters, true))
                    focus = null;
            }
        }

        private void DrawToolbar(ref bool hqOnly)
        {
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var sends = SendActions(null);
            var buttons = ImGuiHelpers.GetButtonSize(ListsStrings.ExportMenu).X + gap;
            if (sends.Count > 0)
                buttons += ImGuiHelpers.GetButtonSize(ListsStrings.SendTo).X + gap;
            var avail = ImGui.GetContentRegionAvail().X;
            var inline = avail - buttons >= Theme.Px(160f);

            Widgets.SearchBox("###ingredientSearch", CommonStrings.Search, ref search, inline ? avail - buttons : avail, 100);
            if (inline) ImGui.SameLine(0, gap);

            DrawActionMenu(ListsStrings.ExportMenu, "export", ExportActions());
            if (sends.Count > 0)
            {
                ImGui.SameLine(0, gap);
                DrawActionMenu(ListsStrings.SendTo, "sendAll", sends);
            }

            Widgets.ToggleSwitchLabeled(ListsStrings.OnlyShowHQCrafts, ref hqOnly);
            ImGuiComponents.HelpMarker(RetainerInfo.ATools ? ListsStrings.HQCountsInventoryAndRetainerHelp : ListsStrings.HQCountsInventoryOnlyHelp);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Lg));
            if (Widgets.ToggleSwitchLabeled(ListsStrings.TableView, ref P.Config.IngredientsTableView))
                P.Config.Save();
            ImGui.SameLine(0, Theme.Px(Theme.Space.Lg));
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(ListsStrings.NeedHelp);
            ImGui.PopStyleColor();
            ImGuiComponents.HelpMarker(ListsStrings.YouCanExtendTheFunctionalityOfThe);

            ImGui.Spacing();
        }

        private static void Export(IEnumerable<(int Amount, Ingredient Item)> lines, string done, string nothing)
        {
            var sb = new StringBuilder();
            foreach (var (amount, item) in lines)
                sb.AppendLine($"{amount}x {item.Data.Name}");

            if (sb.Length == 0)
            {
                Notify.Error(nothing);
                return;
            }

            ImGui.SetClipboardText(sb.ToString());
            Notify.Success(done);
        }

        private static void DrawActionMenu(string label, string id, List<(string Label, string Help, Action Run)> actions)
        {
            var popupId = $"###{id}Menu";
            if (ImGui.Button($"{label}###{id}"))
                ImGui.OpenPopup(popupId);

            using var popup = ImRaii.Popup(popupId);
            if (!popup)
                return;

            foreach (var action in actions)
            {
                if (ImGui.Selectable(action.Label))
                    action.Run();
                if (action.Help.Length > 0 && ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(action.Help);
            }
        }

        private List<(string Label, string Help, Action Run)> ExportActions() =>
        [
            (ListsStrings.ExportRemainingIngredientsAsPlainText, string.Empty, () => Export(ListItems.Where(x => x.Remaining > 0).Select(x => (x.Remaining, x)),
                ListsStrings.RemainingItemsCopiedToClipboard, ListsStrings.NoItemsRemainingToBeCopied)),
            (ListsStrings.ExportRequiredIngredientsAsPlainText, string.Empty, () => Export(ListItems.Where(x => x.Required > 0).Select(x => (x.Required, x)),
                ListsStrings.RequiredItemsCopiedToClipboard, ListsStrings.NoItemsRequiredToBeCopied)),
        ];

        /// <param name="section">Null for the whole list.</param>
        private List<(string Label, string Help, Action Run)> SendActions(Section? section)
        {
            var actions = new List<(string Label, string Help, Action Run)>(2);
            if (section is (null or Section.Gathered) && GatherChill.IsEnabled())
                actions.Add((ListsStrings.SendRemainingToGatherChill, ListsStrings.ReplacesGatherChillsGatherListWithAll, SendToGatherChill));
            if (section is (null or Section.Fishing) && Feesh.IsEnabled())
                actions.Add((ListsStrings.SendRemainingToFeesh, ListsStrings.HasFeeshCatchAllRemainingFishThey, SendToFeesh));
            if (Knightshopper.CanImport && KnightshopperItems(section).Any())
                actions.Add((ListsStrings.AddAllToKnightshopperList, section is null ? ListsStrings.AddEverythingToKnightshopperListHelp : ListsStrings.AddAllToKnightshopperListHelp,
                    () => Knightshopper.OpenImportPreview(list.Name ?? string.Empty, KnightshopperItems(section).ToArray())));
            return actions;
        }

        // Whole list leaves out crafted items, as their ingredients are already included
        private IEnumerable<(uint ItemId, uint Amount)> KnightshopperItems(Section? section)
            => rows.Where(r => (section is null ? r.Section != Section.Crafted : r.Section == section) && r.Item.Sources.Contains(4))
                .Select(r => (r.Item.Data.RowId, Amount: r.Section is Section.NotOnList or Section.Supplied ? r.Short : r.Remaining))
                .Where(x => x.Amount > 0)
                .Select(x => (x.RowId, (uint)x.Amount));

        /// <summary>A collapsible group of ingredients, with the bulk action for that kind of ingredient in its header.</summary>
        private void DrawSection(Section section, List<Row> inSection)
        {
            var open = !collapsed.Contains(section);

            // The bulk action sits at the right of the header, so work out its width first
            // Gathered ingredients and fish can be grouped by zone, from a chip beside the bulk action
            var sortable = section is Section.Gathered or Section.Fishing;
            var sortWidth = sortable ? ImGui.CalcTextSize(ListsStrings.SortByLocation).X + Theme.Px(Theme.Space.Md) * 2f + ImGui.GetStyle().ItemSpacing.X : 0f;

            string? action = section == Section.NotOnList && CanEditList ? ListsStrings.AddAllAsSubcrafts : null;
            var actionWidth = action is null ? 0f : ImGuiHelpers.GetButtonSize(action).X + ImGui.GetStyle().ItemSpacing.X;
            var sends = SendActions(section);
            var sendWidth = sends.Count == 0 ? 0f : ImGuiHelpers.GetButtonSize(ListsStrings.SendTo).X + ImGui.GetStyle().ItemSpacing.X;

            var size = new Vector2(ImGui.GetContentRegionAvail().X - actionWidth - sendWidth - sortWidth, ImGui.GetFrameHeight());
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"###section{section}", size))
            {
                if (open) collapsed.Add(section); else collapsed.Remove(section);
                open = !open;
            }
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);

            var draw = ImGui.GetWindowDrawList();
            var slot = Theme.Px(22f);
            var x = pos.X;
            var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            var done = section == Section.Done;

            void Glyph(FontAwesomeIcon icon, Vector4 colour)
            {
                var glyph = icon.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(glyph);
                    draw.AddText(new Vector2(x + (slot - g.X) / 2f, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(colour), glyph);
                }
                x += slot;
            }

            Glyph(open ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight, Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT));
            var tone = done ? Theme.Success : section == Section.NotOnList ? Theme.Warning : Theme.Accent;
            Glyph(SectionIcon(section), tone);
            x += Theme.Px(Theme.Space.Xs);

            var title = SectionName(section);
            draw.AddText(new Vector2(x, textY), Theme.U32(done ? Theme.TextMuted : Theme.Text), title);
            x += ImGui.CalcTextSize(title).X + Theme.Px(Theme.Space.Sm);

            // Count pill
            {
                var text = inSection.Count.ToString();
                var padX = Theme.Px(Theme.Space.Sm);
                var padY = Theme.Px(2f);
                var ts = ImGui.CalcTextSize(text);
                var bs = new Vector2(ts.X + padX * 2f, ts.Y + padY * 2f);
                var bp = new Vector2(x, pos.Y + (size.Y - bs.Y) / 2f);
                var colour = tone;
                draw.AddRectFilled(bp, bp + bs, Theme.U32(colour with { W = 0.16f }), bs.Y / 2f);
                draw.AddText(bp + new Vector2(padX, padY), Theme.U32(colour), text);
                x += bs.X + Theme.Px(Theme.Space.Sm);
            }

            // A hairline running off to the right of the title
            var lineY = pos.Y + size.Y / 2f;
            if (pos.X + size.X > x)
                draw.AddRectFilledMultiColor(new Vector2(x, lineY), new Vector2(pos.X + size.X, lineY + 1f),
                    Theme.U32(Theme.BorderStrong), Theme.U32(Theme.BorderStrong with { W = 0f }), Theme.U32(Theme.BorderStrong with { W = 0f }), Theme.U32(Theme.BorderStrong));

            if (sortable)
            {
                ImGui.SameLine();
                if (Widgets.Chip($"###sortByLocation{section}", ListsStrings.SortByLocation, ByLocation(section)))
                {
                    if (section == Section.Fishing)
                        P.Config.IngredientsFishByLocation = !P.Config.IngredientsFishByLocation;
                    else
                        P.Config.IngredientsGatheredByLocation = !P.Config.IngredientsGatheredByLocation;
                    P.Config.Save();
                }
                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(section == Section.Fishing ? ListsStrings.SortFishByLocationHelp : ListsStrings.SortByLocationHelp);
            }

            if (action is not null)
            {
                ImGui.SameLine();
                if (ImGui.Button($"{action}###sectionAction{section}"))
                    pendingAdd = inSection.Where(r => r.Short > 0).Select(r => (r.Item.Data.RowId, r.Short)).ToList();
                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(ListsStrings.NotOnListHelp);
            }

            if (sends.Count > 0)
            {
                ImGui.SameLine();
                DrawActionMenu(ListsStrings.SendTo, $"sectionSend{section}", sends);
            }

            if (!open)
                return;

            if (section is Section.NotOnList or Section.Supplied)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextWrapped(section == Section.NotOnList ? ListsStrings.NotOnListHelp : ListsStrings.SuppliedHelp);

                // The other answer to "nothing makes these": that is on purpose
                if (section == Section.NotOnList && ImGui.Button(ListsStrings.SupplyTheseMyself))
                    SetSupplied(inSection.Select(r => r.Item.Data.RowId), true);
                ImGui.Spacing();
            }

            // Whole pixels: ImGui truncates the cursor after every item, so a fractional row height at an
            // odd UI scale would drift away from what the clipper expects, a little more with each row.
            var rowHeight = MathF.Floor(Theme.TwoLineRow(52f, 5f));
            var gap = MathF.Floor(Theme.Px(Theme.Space.Xs));
            if (ByLocation(section))
            {
                // One run of rows per zone, each under its own heading; the rows keep their order within it
                foreach (var zone in inSection.GroupBy(r => r.Item.GatherZone.RowId).OrderBy(g => ZoneOrder(g.First().Item)))
                {
                    var zoneRows = zone.ToList();
                    DrawZoneHeading(zoneRows[0].Item, zoneRows.Count);
                    using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, gap)))
                        ImGuiClip.ClippedDraw(zoneRows, row => DrawRow(row, rowHeight), rowHeight + gap);
                }
            }
            else
            {
                using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, gap)))
                    ImGuiClip.ClippedDraw(inSection, row => DrawRow(row, rowHeight), rowHeight + gap);
            }

            ImGui.Spacing();
        }

        /// <summary>True when the section is set to group its rows by zone.</summary>
        private static bool ByLocation(Section section) => section switch
        {
            Section.Gathered => P.Config.IngredientsGatheredByLocation,
            Section.Fishing => P.Config.IngredientsFishByLocation,
            _ => false,
        };

        /// <summary>True when the ingredient's gathering or fishing zone is known (row 1 is the placeholder for none).</summary>
        private static bool HasZone(Ingredient item) => item.GatherZone.RowId != 1;

        /// <summary>
        ///     Zones in the order the game introduced them: by expansion, then region, then name. Zones that
        ///     aren't known go last.
        /// </summary>
        private static (bool, uint, string, string) ZoneOrder(Ingredient item)
        {
            if (!HasZone(item))
                return (true, 0, string.Empty, string.Empty);
            var zone = item.GatherZone;
            return (false, zone.ExVersion.RowId, zone.PlaceNameRegion.IsValid ? zone.PlaceNameRegion.Localized().Name.ToString() : string.Empty, zone.PlaceName.Localized().Name.ToString());
        }

        /// <summary>A small heading over one zone's gathered ingredients: a map pin, the zone, its region, and a count.</summary>
        private static void DrawZoneHeading(Ingredient item, int count)
        {
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            var muted = Theme.TextMuted;
            using (ImRaii.PushColor(ImGuiCol.Text, HasZone(item) ? Theme.Accent : muted))
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted((HasZone(item) ? FontAwesomeIcon.MapMarkerAlt : FontAwesomeIcon.Question).ToIconString());
            }
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            ImGui.TextUnformatted(HasZone(item) ? item.GatherZone.PlaceName.Localized().Name.ToString() : ListsStrings.LocationUnknown);

            var region = HasZone(item) && item.GatherZone.PlaceNameRegion.IsValid ? item.GatherZone.PlaceNameRegion.Localized().Name.ToString() : string.Empty;
            var suffix = region.Length > 0 ? $"{region} · {count}" : count.ToString();
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            using (ImRaii.PushColor(ImGuiCol.Text, muted))
                ImGui.TextUnformatted(suffix);
        }

        private void SendToGatherChill()
        {
            var items = ListItems
                .Where(x => x.Remaining > 0 && !x.Sources.Contains(1) && !Feesh.IsFish(x.Data.RowId) && GatherChill.CanGather(x.Data.RowId))
                .Select(x => (x.Data.RowId, x.Remaining))
                .ToArray();

            if (items.Length == 0)
            {
                Notify.Error(ListsStrings.NoRemainingItemsThatGatherChillCan);
                return;
            }

            var added = GatherChill.OverwriteGatherList(items);
            Notify.Success(string.Format(ListsStrings.SentXItemsToGatherChill, added));
            if (added > 0)
                GatherChill.OpenWindow();
        }

        private void SendToFeesh()
        {
            var items = ListItems
                .Where(x => x.Remaining > 0 && !x.Sources.Contains(1) && Feesh.CanFish(x.Data.RowId))
                .Select(x => (x.Data.RowId, x.Remaining))
                .ToArray();

            if (items.Length == 0)
                Notify.Error(ListsStrings.NoRemainingFishThatFeeshCanCatch);
            else if (Feesh.CatchList(items))
                Notify.Success(string.Format(ListsStrings.FeeshIsCatchingXFish, items.Length));
            else
                Notify.Error(ListsStrings.FeeshCouldNotStartCatchingItsLog);
        }

        /// <summary>
        ///     One ingredient. Left: icon, name, then where it comes from and what it is used for. Right: how
        ///     many you have against how many are needed, with a bar, and a menu button for everything that
        ///     can be done with it. Left click copies the name; right click opens the same menu.
        /// </summary>
        private void DrawRow(Row row, float height)
        {
            var item = row.Item;
            using var id = ImRaii.PushId((int)item.Data.RowId);

            var size = new Vector2(ImGui.GetContentRegionAvail().X, height);
            var pos = ImGui.GetCursorScreenPos();
            var menuButton = Theme.LineRow(28f);
            var popupId = "###ingredientMenu";
            // Rows the list will run short of get a button to add the crafts, beside the menu button
            var canAdd = row.Short > 0 && row.Section != Section.Supplied && CanEditList;
            var buttonsWidth = canAdd ? menuButton * 2f : menuButton;

            var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(pos, pos + size);
            var hoverT = Anim.Ease(ImGui.GetID("###hover"), hovered ? 1f : 0f);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            var colour = CoverColour(row.Cover);
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT)), rounding);
            draw.AddRect(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Border, Theme.BorderStrong, hoverT)), rounding, ImDrawFlags.None, 1f);
            // A strip in the cover colour down the left edge
            draw.AddRectFilled(pos + new Vector2(0, rounding), pos + new Vector2(Theme.Px(3f), size.Y - rounding), Theme.U32(colour));

            if (ImGui.InvisibleButton("###row", new Vector2(size.X - buttonsWidth - Theme.Px(Theme.Space.Sm), size.Y)))
            {
                ImGui.SetClipboardText(item.Data.Name.ToString());
                Notify.Success(ListsStrings.NameCopiedToClipboard);
            }
            var rowHovered = ImGui.IsItemHovered();
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ImGui.OpenPopup(popupId);

            var pad = Theme.Px(Theme.Space.Md);
            var lineHeight = ImGui.GetTextLineHeight();
            var lineGap = Theme.Px(5f);
            var top = pos.Y + (size.Y - lineHeight * 2f - lineGap) / 2f;
            var bottom = top + lineHeight + lineGap;

            // Icon
            var iconSize = MathF.Min(Theme.Row(34f), size.Y - Theme.Px(4f));
            var x = pos.X + pad;
            if (item.Icon is not null)
                draw.AddImageRounded(item.Icon.Handle, new Vector2(x, pos.Y + (size.Y - iconSize) / 2f), new Vector2(x + iconSize, pos.Y + (size.Y + iconSize) / 2f),
                    Vector2.Zero, Vector2.One, 0xFFFFFFFF, Theme.Px(Theme.Radius.Sm));
            x += iconSize + Theme.Px(Theme.Space.Md);

            // Right block: have / need over a bar, with what retainers and crafting could add beside it
            var right = pos.X + size.X - buttonsWidth - Theme.Px(Theme.Space.Sm) - pad;
            var barWidth = Theme.Px(96f);
            var needed = Math.Max(0, item.Required);
            var counts = $"{row.Have} / {needed}";
            var countsWidth = ImGui.CalcTextSize(counts).X;
            draw.AddText(new Vector2(right - countsWidth, top), Theme.U32(row.Remaining > 0 ? Theme.Text : Theme.Success), counts);

            var barPos = new Vector2(right - barWidth, bottom + (lineHeight - Theme.Px(6f)) / 2f);
            var barSize = new Vector2(barWidth, Theme.Px(6f));
            draw.AddRectFilled(barPos, barPos + barSize, Theme.U32(Theme.Input), barSize.Y / 2f);
            if (needed > 0)
            {
                // Inventory first, then what retainers hold, then what could be crafted
                draw.PushClipRect(barPos, barPos + barSize, true);
                var bx = barPos.X;
                void Segment(int amount, Vector4 c)
                {
                    var w = barSize.X * Math.Clamp(amount / (float)needed, 0f, 1f);
                    if (w <= 0f) return;
                    draw.AddRectFilled(new Vector2(bx, barPos.Y), new Vector2(MathF.Min(bx + w, barPos.X + barSize.X), barPos.Y + barSize.Y), Theme.U32(c));
                    bx += w;
                }
                Segment(row.Have, Theme.Success);
                Segment(row.Retainer, Theme.Warning);
                Segment(row.Craftable, Theme.Info);
                draw.PopClipRect();
            }

            var extrasRight = right - MathF.Max(barWidth, countsWidth) - Theme.Px(Theme.Space.Md);
            void Extra(FontAwesomeIcon icon, int amount, Vector4 c)
            {
                if (amount <= 0) return;
                var text = $"+{amount}";
                var tw = ImGui.CalcTextSize(text).X;
                extrasRight -= tw;
                draw.AddText(new Vector2(extrasRight, top), Theme.U32(c), text);
                var glyph = icon.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(glyph);
                    extrasRight -= g.X + Theme.Px(3f);
                    draw.AddText(new Vector2(extrasRight, top + (lineHeight - g.Y) / 2f), Theme.U32(c), glyph);
                }
                extrasRight -= Theme.Px(Theme.Space.Md);
            }
            Extra(FontAwesomeIcon.Hammer, row.Craftable, Theme.Info);
            if (RetainerInfo.ATools)
                Extra(FontAwesomeIcon.ConciergeBell, row.Retainer, Theme.Warning);

            // Bottom-right, left of the bar: the best world to buy on
            var market = MarketText(item);
            var marketLeft = right - barWidth - Theme.Px(Theme.Space.Md);
            if (market.Length > 0)
            {
                marketLeft -= ImGui.CalcTextSize(market).X;
                draw.AddText(new Vector2(marketLeft, bottom), Theme.U32(Theme.TextMuted), market);
                marketLeft -= Theme.Px(Theme.Space.Md);
            }

            // Left text, clipped so it can't run under the right block
            draw.PushClipRect(new Vector2(x, pos.Y), new Vector2(extrasRight, pos.Y + size.Y / 2f + lineGap / 2f), true);
            draw.AddText(new Vector2(x, top), Theme.U32(Theme.Text), item.Data.Name.ToString());
            draw.PopClipRect();

            var detail = SourcesText(item);
            if (row.ListMakes > 0)
                detail = $"{string.Format(ListsStrings.ListCraftsX, row.ListMakes)} · {detail}";
            if (item.GatherZone.RowId != 1)
                detail += $" · {item.GatherZone.PlaceName.Localized().Name}";
            if (item.UsedInCrafts.Count > 0)
                detail += $" · {ListsStrings.UsedToCraft}: {string.Join(", ", item.UsedInCrafts.Select(u => u.NameOfRecipe()))}";

            draw.PushClipRect(new Vector2(x, pos.Y + size.Y / 2f), new Vector2(marketLeft, pos.Y + size.Y), true);
            var dx = x;
            if (item.TimedNode)
            {
                var clock = FontAwesomeIcon.Clock.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(clock);
                    draw.AddText(new Vector2(dx, bottom + (lineHeight - g.Y) / 2f), Theme.U32(Theme.Warning), clock);
                    dx += g.X + Theme.Px(Theme.Space.Xs);
                }
            }
            if (row.Short > 0)
            {
                var shortText = string.Format(ListsStrings.ShortByX, row.Short);
                draw.AddText(new Vector2(dx, bottom), Theme.U32(Theme.Warning), shortText);
                dx += ImGui.CalcTextSize(shortText).X;
                detail = $" · {detail}";
            }
            draw.AddText(new Vector2(dx, bottom), Theme.U32(Theme.TextMuted), detail);
            draw.PopClipRect();

            if (rowHovered)
                DrawRowTooltip(row);

            // Menu button
            ImGui.SameLine(0, 0);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + size.X - menuButton - Theme.Px(Theme.Space.Xs), pos.Y + (size.Y - menuButton) / 2f));
            var menuPos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("###menu", new Vector2(menuButton)))
                ImGui.OpenPopup(popupId);
            var menuHovered = ImGui.IsItemHovered();
            var menuT = Anim.ForItem(Anim.Hover, menuHovered);
            if (menuHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (menuT > 0.01f)
                draw.AddRectFilled(menuPos, menuPos + new Vector2(menuButton), Theme.U32(Theme.SurfaceActive with { W = menuT }), Theme.Px(Theme.Radius.Sm));
            var dots = FontAwesomeIcon.EllipsisV.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(dots);
                draw.AddText(menuPos + (new Vector2(menuButton) - g) / 2f, Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, MathF.Max(hoverT * 0.6f, menuT))), dots);
            }

            DrawMenu(popupId, item);

            if (canAdd)
            {
                var addPos = new Vector2(menuPos.X - menuButton, menuPos.Y);
                ImGui.SetCursorScreenPos(addPos);
                if (ImGui.InvisibleButton("###addCraft", new Vector2(menuButton)))
                    pendingAdd = [(item.Data.RowId, row.Short)];
                var addHovered = ImGui.IsItemHovered();
                var addT = Anim.ForItem(Anim.Hover, addHovered);
                if (addHovered)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    using var tt = ImRaii.Tooltip();
                    using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f);
                    ImGui.TextUnformatted(row.ListMakes > 0 ? ListsStrings.AddMissingCrafts : ListsStrings.AddAsSubcraft);
                    var uses = ListPlan.MaterialsFor(list, item.Data.RowId, row.Short);
                    if (uses.Length > 0)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                        ImGui.TextUnformatted(string.Format(ListsStrings.AlsoNeedsX, uses));
                        ImGui.PopStyleColor();
                    }
                }
                draw.AddRectFilled(addPos, addPos + new Vector2(menuButton), Theme.U32(Theme.Warning with { W = 0.14f + 0.18f * addT }), Theme.Px(Theme.Radius.Sm));
                var plus = FontAwesomeIcon.Plus.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(plus);
                    draw.AddText(addPos + (new Vector2(menuButton) - g) / 2f, Theme.U32(Theme.Warning), plus);
                }
            }

            // Leave the cursor under the row, whatever the menu button did to it. The dummy adds the item
            // spacing itself, so the row takes exactly height + spacing: the clipper in DrawSection is told
            // that figure, and any more here pushes the rows past where it puts the next section.
            ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + size.Y));
            ImGui.Dummy(Vector2.Zero);
        }

        /// <summary>Everything the row abbreviates: the counts in words, and what each craft uses of it.</summary>
        private static void DrawRowTooltip(Row row)
        {
            var item = row.Item;
            using var tt = ImRaii.Tooltip();
            using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 32f);

            ImGui.TextUnformatted(item.Data.Name.ToString());
            ImGui.PushStyleColor(ImGuiCol.Text, CoverColour(row.Cover));
            ImGui.TextUnformatted(CoverName(row.Cover));
            ImGui.PopStyleColor();
            ImGui.Separator();

            ImGui.TextUnformatted($"{ListsStrings.Required}: {item.Required}");
            ImGui.TextUnformatted($"{CommonStrings.Inventory}: {row.Have}");
            if (RetainerInfo.ATools)
                ImGui.TextUnformatted($"{CommonStrings.Retainers}: {row.Retainer}");
            if (item.CanBeCrafted)
                ImGui.TextUnformatted($"{ListsStrings.NumberCraftable}: {row.Craftable}");
            ImGui.TextUnformatted($"{ListsStrings.RemainingNeeded}: {row.Remaining}");

            if (item.MarketboardData is { } market)
                ImGui.TextUnformatted($"{ListsStrings.QuantityForSaleAllWorlds}: {market.TotalQuantityOfUnits:N0} ({market.TotalNumberOfListings:N0})");

            if (item.UsedInCrafts.Count > 0)
            {
                var sb = new StringBuilder();
                foreach (var usedIn in item.UsedInCrafts)
                {
                    var recipe = LuminaSheets.RecipeSheet![usedIn];
                    var onList = item.OriginList.Recipes.FirstOrDefault(x => x.ID == recipe.RowId);
                    if (onList is null) continue;
                    var amount = recipe.Ingredients().FirstOrDefault(x => x.Item.RowId == item.Data.RowId).Amount * onList.Quantity;
                    sb.Append($"{usedIn.NameOfRecipe()} - {amount}\n");
                }

                ImGui.Separator();
                ImGui.TextUnformatted(string.Format(ListsStrings.UsedInX, sb.ToString().TrimEnd()));
            }
        }

        // ---------------------------------------------------------------- market

        /// <summary>The cheapest world that can cover what is still needed, worked out once per item.</summary>
        private (string World, double Qty, double Cost)? Cheapest(Ingredient item)
        {
            if (cheapestListings.TryGetValue(item.Data.RowId, out var known))
                return known;
            if (item.MarketboardData is not { } data)
                return null;

            double bestCost = 0, bestQty = 0;
            var bestWorld = string.Empty;
            foreach (var world in data.AllListings.Select(x => x.World).Distinct())
            {
                double cost = 0, qty = 0;
                foreach (var listing in data.AllListings.Where(x => x.World == world).OrderBy(x => x.TotalPrice))
                {
                    if (qty >= item.Remaining) break;
                    qty += listing.Quantity;
                    cost += listing.TotalPrice;
                }

                if ((cost < bestCost && qty >= item.Remaining) || bestCost == 0 || (qty > bestQty && qty < item.Remaining))
                {
                    bestCost = cost;
                    bestWorld = world;
                    bestQty = qty;
                }
            }

            if (bestQty <= 0)
                return null;

            data.LowestWorld = bestWorld;
            return cheapestListings[item.Data.RowId] = (bestWorld, bestQty, bestCost);
        }

        private string MarketText(Ingredient item)
        {
            if (!P.Config.UseUniversalis || item.Remaining == 0)
                return string.Empty;

            return Cheapest(item) is { } best ? $"{best.World}: {best.Cost:N0}" : string.Empty;
        }

        // ---------------------------------------------------------------- menu

        private static bool GatherBuddy => DalamudReflector.TryGetDalamudPlugin("GatherBuddy", out var _, false, true);

        private static bool ItemVendor => DalamudReflector.TryGetDalamudPlugin("ItemVendorLocation", out var _, false, true);

        private static bool MonsterLookup => DalamudReflector.TryGetDalamudPlugin("MonsterLootHunter", out var _, false, true);

        private static bool Marketboard => DalamudReflector.TryGetDalamudPlugin("MarketBoardPlugin", out var _, false, true);

        private static bool Lifestream => DalamudReflector.TryGetDalamudPlugin("Lifestream", out var _, false, true);

        private static unsafe void SearchItem(uint item) => ItemFinderModule.Instance()->SearchForItem(item);

        private void DrawMenu(string popupId, Ingredient item)
        {
            using var popup = ImRaii.Popup(popupId);
            if (!popup)
                return;

            DrawGatherChill(item);
            DrawGatherItem(item);
            DrawFeesh(item);
            DrawKnightshopper(item);
            DrawSearchItem(item);
            DrawItemVendorLookup(item);
            DrawMonsterLootLookup(item);
            DrawDesynthLookup(item);
            DrawHowToGet(item);
            DrawMarketBoardLookup(item);
            DrawMarketActions(item);
            DrawFocus(item);
            DrawRestockFromRetainer(item);
            DrawSupply(item);
        }

        /// <summary>Marks crafted ingredients as ones the player will get themselves (or takes the mark off again).</summary>
        private void SetSupplied(IEnumerable<uint> itemIds, bool supplied)
        {
            foreach (var itemId in itemIds.ToList())
            {
                if (supplied) list.SuppliedItems.Add(itemId);
                else list.SuppliedItems.Remove(itemId);
            }

            P.Config.Save();
            rowsAt = long.MinValue / 2;
        }

        private void DrawSupply(Ingredient item)
        {
            var itemId = item.Data.RowId;
            if (list.SuppliedItems.Contains(itemId))
            {
                if (ImGui.Selectable(ListsStrings.StopSupplyingMyself))
                    SetSupplied([itemId], false);
            }
            else if (item.CanBeCrafted && ListPlan.AmountMadeByList(list, itemId) == 0)
            {
                if (ImGui.Selectable(ListsStrings.SupplyMyself))
                    SetSupplied([itemId], true);
            }
        }

        /// <summary>Fetching prices on demand, and travelling to the cheapest world.</summary>
        private void DrawMarketActions(Ingredient item)
        {
            if (!P.Config.UseUniversalis || item.Remaining == 0)
                return;

            if (item.MarketboardData is null)
            {
                if (P.Config.UniversalisOnDemand && ImGui.Selectable(ListsStrings.FetchPrices))
                {
                    P.UniversalsisClient.PlayerWorld = Svc.Objects.LocalPlayer?.CurrentWorld.RowId;
                    Task.Run(() => P.UniversalsisClient.GetRegionData(item.Data.RowId, ref item.MarketboardData));
                }
                return;
            }

            if (Lifestream && Cheapest(item) is { } best && ImGui.Selectable(string.Format(ListsStrings.ClickToTravelToX, best.World)))
                Chat.SendMessage($"/li {best.World} mb");
        }

        /// <summary>Narrows the view to a crafted ingredient and the things it is made from.</summary>
        private void DrawFocus(Ingredient item)
        {
            if (item.Sources.Contains(1) && item.RecipeOnList && CraftingListHelpers.GetIngredientRecipe(item.Data.RowId) is { } recipe)
            {
                if (ImGui.Selectable(ListsStrings.ShowIngredientsUsedForThis))
                {
                    focus = [item.Data.RowId];
                    foreach (var ingredient in recipe.Ingredients().Where(x => x.Amount > 0))
                        focus.Add(ingredient.Item.RowId);
                    collapsed.Remove(Section.Done);
                }
            }

            if (focus is not null && ImGui.Selectable(ListsStrings.ClearFilters))
                focus = null;
        }

        private void DrawMarketBoardLookup(Ingredient item)
        {

            if (item.Data.RowId == 0)
                return;

            if (Marketboard)
            {
                if (ImGui.Selectable(ListsStrings.MarketBoardLookup))
                {
                    Chat.SendMessage($"/pmb {item.Data.Name.ToDalamudString()}");
                }
            }
        }

        private void DrawRestockFromRetainer(Ingredient item)
        {
            if (item.Data.RowId == 0 || item.RetainerCount == 0 || item.Required <= item.Inventory)
                return;

            if (!BellPromptWindow.BellAvailable)
            {
                ImGui.TextDisabled(ListsStrings.FetchFromRetainerPleaseStandByA);
            }
            else
            {
                if (RetainerInfo.TM.IsBusy)
                {
                    ImGui.TextDisabled(ListsStrings.CurrentlyFetchingPleaseWait);
                    return;
                }

                if (!ImGui.Selectable(ListsStrings.FetchFromRetainer))
                    return;

                var howManyToGet = item.Required - item.Inventory;
                if (howManyToGet > 0)
                {
                    BellPromptWindow.Restock(() => RetainerInfo.RestockFromRetainers(item.Data.RowId, howManyToGet));
                }
            }
        }

        private static void DrawDesynthLookup(Ingredient item)
        {
            if (item.Data.RowId != 0 && item.Sources.Contains(6) && ImGui.Selectable(ListsStrings.DesynthesisedFrom))
                DesynthWindow.Open(item.Data.RowId);
        }

        private static void DrawHowToGet(Ingredient item)
        {
            if (item.Data.RowId != 0 && SourcesWindow.Has(item.Data.RowId) && ImGui.Selectable(ListsStrings.HowToGet))
                SourcesWindow.Open(item.Data.RowId);
        }

        private static void DrawMonsterLootLookup(Ingredient item)
        {
            if (item.Data.RowId == 0)
                return;

            // Artisan's own list of monsters; Monster Loot Hunter's is offered as well when it's installed
            if (MonsterDrops.HasDrop(item.Data.RowId) && ImGui.Selectable(ListsStrings.DroppedBy))
                MonsterWindow.Open(item.Data.RowId);

            if (MonsterLookup && item.Sources.Contains(5) && ImGui.Selectable(ListsStrings.OpenInMonsterLootHunter))
                MonsterWindow.OpenInMonsterLootHunter(item.Data.Name.ToString());
        }

        private static void DrawItemVendorLookup(Ingredient item)
        {
            if (item.Data.RowId == 0)
                return;

            // Artisan's own list of vendors; Item Vendor Location's is offered as well when it's installed
            if (Vendors.Sells(item.Data.RowId) && ImGui.Selectable(ListsStrings.WhereToBuy))
                VendorWindow.Open(item.Data.RowId);

            if (ItemVendor && ItemVendorLocation.ItemHasVendor(item.Data.RowId) && ImGui.Selectable(ListsStrings.OpenInItemVendorLocation))
            {
                try
                {
                    ItemVendorLocation.OpenContextMenu(item.Data.RowId);
                }
                catch (Exception e)
                {
                    e.Log();
                }
            }
        }

        private static void DrawSearchItem(Ingredient item)
        {
            if (item.Data.RowId == 0)
                return;

            if (!ImGui.Selectable(ListsStrings.SearchForItem))
                return;

            try
            {
                SearchItem(item.Data.RowId);
            }
            catch (Exception e)
            {
                e.Log();
            }

        }

        private static void DrawGatherChill(Ingredient item)
        {
            if (item.Data.RowId == 0 || item.Sources.Contains(1))
                return;

            if (Feesh.IsFish(item.Data.RowId) || !GatherChill.IsEnabled() || !GatherChill.CanGather(item.Data.RowId))
                return;

            // Gather & Chill gathers until the inventory holds the amount asked for, so ask for what is
            // already there plus what is still missing
            var amount = Math.Max(1, item.Remaining);
            var target = item.Inventory + amount;

            if (GatherChill.IsBusy())
            {
                if (ImGui.Selectable(ListsStrings.StopGatherChill))
                {
                    try
                    {
                        GatherChill.Stop();
                    }
                    catch (Exception e)
                    {
                        e.Log();
                    }
                }
            }
            else if (ImGui.Selectable(ListsStrings.GatherWithGatherChill))
            {
                try
                {
                    if (GatherChill.GatherItem(item.Data.RowId, target))
                    {
                        Notify.Success(string.Format(ListsStrings.GatheringXXXWithGatherChill, amount, item.Data.Name));
                        GatherChill.OpenOverlay();
                    }
                    else
                        Notify.Error(string.Format(ListsStrings.GatherChillCouldNotStartGatheringX, item.Data.Name));
                }
                catch (Exception e)
                {
                    e.Log();
                }
            }

            if (!ImGui.Selectable(ListsStrings.AddToGatherChillList))
                return;

            try
            {
                if (GatherChill.AddToGatherList([(item.Data.RowId, target)]) > 0)
                {
                    Notify.Success(string.Format(ListsStrings.AddedXXXToGatherChill, amount, item.Data.Name));
                    GatherChill.OpenWindow();
                }
                else
                    Notify.Error(string.Format(ListsStrings.GatherChillCouldNotAddX, item.Data.Name));
            }
            catch (Exception e)
            {
                e.Log();
            }
        }

        private static void DrawGatherItem(Ingredient item)
        {
            if (item.Data.RowId == 0 || !(item.Sources.Contains(2) || item.Sources.Contains(3)))
                return;

            if (GatherBuddy)
            {
                if (!ImGui.Selectable(ListsStrings.GatherWithGatherbuddy))
                    return;

                try
                {
                    if (LuminaSheets.GatheringItemSheet!.Any(x => x.Value.Item.RowId == item.Data.RowId))
                        Chat.SendMessage($"/gather {item.Data.Name.ToString()}");
                    else
                        Chat.SendMessage($"/gatherfish {item.Data.Name.ToString()}");
                }
                catch (Exception e)
                {
                    e.Log();
                }
            }
            else
            {
                ImGui.TextDisabled(ListsStrings.GatherWithGatherbuddyPleaseInstallGatherbuddy);
            }
        }

        private void DrawKnightshopper(Ingredient item)
        {
            if (Knightshopper.IsBuying)
            {
                if (ImGui.Selectable(ListsStrings.StopKnightshopper))
                    Knightshopper.Cancel();
            }
            else if (Knightshopper.CanBuy && item.Remaining > 0 && Vendors.Sells(item.Data.RowId) && !CraftingListUI.Processing && !Endurance.Enable)
            {
                foreach (var (currency, name) in Knightshopper.CurrenciesFor(item.Data.RowId))
                    if (ImGui.Selectable(string.Format(ListsStrings.BuyWithKnightshopper, name)))
                        Knightshopper.Buy(currency, item.Data.RowId, (uint)(item.Inventory + item.Remaining), item.Remaining);
            }

            if (Knightshopper.CanImport && item.Remaining > 0 && Vendors.Sells(item.Data.RowId) && ImGui.Selectable(ListsStrings.AddToKnightshopperList))
                Knightshopper.OpenImportPreview(list.Name ?? string.Empty, [(item.Data.RowId, (uint)item.Remaining)]);
        }

        private static void DrawFeesh(Ingredient item)
        {
            if (item.Data.RowId == 0 || item.Sources.Contains(1))
                return;

            if (!Feesh.CanFish(item.Data.RowId))
                return;

            if (Feesh.IsBusy())
            {
                if (!ImGui.Selectable(ListsStrings.StopFeesh))
                    return;

                try
                {
                    if (!Feesh.CancelCatch())
                        Feesh.Stop();
                }
                catch (Exception e)
                {
                    e.Log();
                }

                return;
            }

            if (!ImGui.Selectable(ListsStrings.CatchWithFeesh))
                return;

            var amount = Math.Max(1, item.Remaining);

            try
            {
                if (Feesh.Catch(item.Data.RowId, amount))
                    Notify.Success(string.Format(ListsStrings.CatchingXXXWithFeesh, amount, item.Data.Name));
                else
                    Notify.Error(string.Format(ListsStrings.FeeshCouldNotStartCatchingXIts, item.Data.Name));
            }
            catch (Exception e)
            {
                e.Log();
            }
        }
    }

    [Flags]
    public enum ItemFilter
    {
        NoItems = 0,
        MissingItems = 1,
        NoMissingItems = 2,

        Crafted = 4,
        Gathered = 8,
        Fishing = 16,
        Vendor = 32,
        MonsterDrop = 64,
        Unknown = 128,
        Desynthesis = 1024,
        Gardening = 65536,
        OtherSources = 131072,
        SpecialContent = 262144,

        NonCrystals = 256,
        Crystals = 512,

        GatherZone = 4096,
        NoGatherZone = 8192,
        TimedNode = 16384,
        NonTimedNode = 32768,

        All = MissingItems + NoMissingItems +
                Crafted + Gathered + Fishing + Vendor + MonsterDrop + Desynthesis + Gardening + OtherSources + SpecialContent + Unknown +
                NonCrystals + Crystals +
                GatherZone + NoGatherZone + TimedNode + NonTimedNode,
    }
}
