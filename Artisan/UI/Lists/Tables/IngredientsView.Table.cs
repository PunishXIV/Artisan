using Artisan.CraftingLists;
using Artisan.IPC;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Artisan.UI.Tables
{
    /// <summary>
    ///     The classic ingredients table: one row per ingredient, with sortable, hideable, reorderable
    ///     columns and a filter in every header. An alternative to the grouped cards, chosen by the
    ///     "Table view" switch.
    /// </summary>
    internal partial class IngredientsView
    {
        /// <summary>Room left at the right of a header for the sort arrow.</summary>
        private const float SortArrowWidth = 10f;

        private sealed class TableColumn
        {
            public required string Label;
            public required Action<Ingredient> Draw;

            /// <summary>Unscaled width; 0 sizes the column to its contents.</summary>
            public float BaseWidth;
            public ImGuiTableColumnFlags Flags;
            public Comparison<Ingredient>? Compare;

            /// <summary>Text columns are filtered by what is typed into their header.</summary>
            public Func<Ingredient, string>? Text;
            public string Filter = string.Empty;
            public Regex? FilterRegex;

            /// <summary>Flag columns are filtered by ticking options in their header.</summary>
            public (ItemFilter Flag, string Name)[] Options = [];
            public Func<Ingredient, bool>? Passes;

            public ItemFilter AllFlags => Options.Aggregate(ItemFilter.NoItems, (all, option) => all | option.Flag);

            public bool Shows(Ingredient item)
            {
                if (Passes is not null)
                    return Passes(item);
                if (Text is null || Filter.Length == 0)
                    return true;

                var text = Text(item);
                return FilterRegex?.IsMatch(text) ?? text.Contains(Filter, StringComparison.OrdinalIgnoreCase);
            }

            public int Order(Ingredient lhs, Ingredient rhs)
                => Compare is not null ? Compare(lhs, rhs)
                    : Text is not null ? string.Compare(Text(lhs), Text(rhs), StringComparison.InvariantCulture)
                    : 0;
        }

        private TableColumn[]? tableColumns;
        private List<Ingredient> tableRows = new();
        private bool tableDirty = true;
        private bool tableSortDirty = true;
        private HashSet<uint>? tableFocus;
        private bool tableHq;
        private float tableFooterHeight = -1f;

        private static bool Showing(ItemFilter flag) => P.Config.ShowItemsV1.HasFlag(flag);

        private static Cover CoverOf(Ingredient item, int have, int retainer, int craftable)
        {
            var saved = item.OriginList.SkipIfEnough && item.OriginList.SkipLiteral ? 0 : item.AmountUsedForSubcrafts;
            return have >= item.Required - saved ? Cover.Inventory
                : retainer + have >= item.Required ? Cover.Retainers
                : item.CanBeCrafted && retainer + have + craftable >= item.Required ? Cover.Craftable
                : Cover.Missing;
        }

        // ---------------------------------------------------------------- columns

        private TableColumn[] BuildTableColumns()
        {
            static ImGuiTableColumnFlags Hidden(bool hide) => hide ? ImGuiTableColumnFlags.DefaultHide : ImGuiTableColumnFlags.None;

            var columns = new List<TableColumn>
            {
                new()
                {
                    Label = ListsStrings.ItemName,
                    Flags = ImGuiTableColumnFlags.NoHide,
                    Text = item => item.Data.Name.ToString(),
                    Draw = DrawNameCell,
                },
                new()
                {
                    Label = ListsStrings.Required,
                    BaseWidth = 80,
                    Text = item => item.Required.ToString(),
                    Compare = (l, r) => l.Required.CompareTo(r.Required),
                    Draw = item => CenterText(item.Required.ToString()),
                },
                new()
                {
                    Label = CommonStrings.Inventory,
                    BaseWidth = 80,
                    Flags = Hidden(P.Config.DefaultHideInventoryColumn),
                    Text = item => InventoryCount(item).ToString(),
                    Compare = (l, r) => l.Inventory.CompareTo(r.Inventory),
                    Draw = item => CenterText(InventoryCount(item).ToString()),
                },
            };

            if (RetainerInfo.ATools)
            {
                columns.Add(new()
                {
                    Label = CommonStrings.Retainers,
                    BaseWidth = 80,
                    Flags = Hidden(P.Config.DefaultHideRetainerColumn),
                    Text = item => RetainerCount(item).ToString(),
                    Compare = (l, r) => l.RetainerCount.CompareTo(r.RetainerCount),
                    Draw = item => CenterText(RetainerCount(item).ToString()),
                });
            }

            columns.AddRange(
            [
                new()
                {
                    Label = ListsStrings.RemainingNeeded,
                    BaseWidth = 100,
                    Flags = Hidden(P.Config.DefaultHideRemainingColumn),
                    Options = [(ItemFilter.MissingItems, ListsStrings.FilterMissingItems), (ItemFilter.NoMissingItems, ListsStrings.FilterNoMissingItems)],
                    Passes = item => Showing(item.Remaining == 0 ? ItemFilter.NoMissingItems : ItemFilter.MissingItems),
                    Compare = (l, r) => l.Remaining.CompareTo(r.Remaining),
                    Draw = DrawRemainingCell,
                },
                new()
                {
                    Label = ListsStrings.Sources,
                    BaseWidth = 100,
                    Flags = Hidden(P.Config.DefaultHideCraftableColumn),
                    Options =
                    [
                        (ItemFilter.Crafted, ListsStrings.Crafted), (ItemFilter.Gathered, ListsStrings.Gathered), (ItemFilter.Fishing, ListsStrings.SourceFishing),
                        (ItemFilter.Vendor, ListsStrings.SourceVendor), (ItemFilter.MonsterDrop, ListsStrings.SourceMonsterDrop),
                        (ItemFilter.Desynthesis, ListsStrings.SourceDesynthesis), (ItemFilter.Gardening, ListsStrings.SourceGardening),
                        (ItemFilter.OtherSources, ListsStrings.SourceOther), (ItemFilter.SpecialContent, ListsStrings.SourceSpecialContent),
                        (ItemFilter.Unknown, ListsStrings.SourceUnknown),
                    ],
                    Passes = item => (item.Sources.Contains(1) && Showing(ItemFilter.Crafted))
                        || (item.Sources.Contains(2) && Showing(ItemFilter.Gathered))
                        || (item.Sources.Contains(3) && Showing(ItemFilter.Fishing))
                        || (item.Sources.Contains(4) && Showing(ItemFilter.Vendor))
                        || (item.Sources.Contains(5) && Showing(ItemFilter.MonsterDrop))
                        || (item.Sources.Contains(6) && Showing(ItemFilter.Desynthesis))
                        || (item.Sources.Contains(7) && Showing(ItemFilter.Gardening))
                        || (item.Sources.Contains(8) && Showing(ItemFilter.OtherSources))
                        || (item.Sources.Contains(9) && Showing(ItemFilter.SpecialContent))
                        || (item.Sources.Contains(-1) && Showing(ItemFilter.Unknown)),
                    Compare = (l, r) => string.Compare(string.Join(", ", l.Sources), string.Join(", ", r.Sources), StringComparison.InvariantCulture),
                    Draw = item => ImGui.TextUnformatted(SourcesText(item)),
                },
                new()
                {
                    Label = ListsStrings.NumberCraftable,
                    BaseWidth = 100,
                    Flags = Hidden(P.Config.DefaultHideCraftableCountColumn),
                    Text = CraftableText,
                    Compare = (l, r) => l.TotalCraftable.CompareTo(r.TotalCraftable),
                    Draw = item => CenterText(CraftableText(item)),
                },
                new()
                {
                    Label = ListsStrings.UsedToCraft,
                    BaseWidth = 300,
                    Flags = Hidden(P.Config.DefaultHideCraftItemsColumn),
                    Text = UsedInText,
                    Compare = (l, r) => l.UsedInCrafts.FirstOrDefault().CompareTo(r.UsedInCrafts.FirstOrDefault()),
                    Draw = DrawUsedInCell,
                },
                new()
                {
                    Label = ListsStrings.Category,
                    Flags = Hidden(P.Config.DefaultHideCategoryColumn),
                    Options = [(ItemFilter.NonCrystals, ListsStrings.FilterNonCrystals), (ItemFilter.Crystals, ListsStrings.FilterCrystals)],
                    Passes = item => Showing(item.Category == 58 ? ItemFilter.Crystals : ItemFilter.NonCrystals),
                    Compare = (l, r) => l.Category.CompareTo(r.Category),
                    Draw = item => ImGui.TextUnformatted(LuminaSheets.Sheet<ItemSearchCategory>().GetRow(item.Category).Name.ToString()),
                },
                new()
                {
                    Label = ListsStrings.GatheredZone,
                    Flags = Hidden(P.Config.DefaultHideGatherLocationColumn),
                    Options =
                    [
                        (ItemFilter.GatherZone, ListsStrings.FilterGatherZone), (ItemFilter.NoGatherZone, ListsStrings.FilterNoGatherZone),
                        (ItemFilter.TimedNode, ListsStrings.FilterTimedNode), (ItemFilter.NonTimedNode, ListsStrings.FilterNonTimedNode),
                    ],
                    Passes = item => Showing(item.GatherZone.RowId == 1 ? ItemFilter.NoGatherZone : ItemFilter.GatherZone)
                        && Showing(item.TimedNode ? ItemFilter.TimedNode : ItemFilter.NonTimedNode),
                    Compare = (l, r) => string.Compare(ZoneName(l), ZoneName(r), StringComparison.InvariantCulture),
                    Draw = item => ImGui.TextUnformatted(ZoneName(item)),
                },
            ]);

            if (P.Config.UseUniversalis)
            {
                columns.Add(new()
                {
                    Label = ListsStrings.OptimalWorldForBuying,
                    BaseWidth = 100,
                    Text = CheapestText,
                    Compare = (l, r) => l.MarketboardData?.LowestWorld is { } lw && r.MarketboardData?.LowestWorld is { } rw ? string.Compare(lw, rw, StringComparison.InvariantCulture) : 0,
                    Draw = DrawCheapestCell,
                });
                columns.Add(new()
                {
                    Label = ListsStrings.QuantityForSaleAllWorlds,
                    BaseWidth = 100,
                    Text = ForSaleText,
                    Compare = (l, r) => l.MarketboardData?.TotalQuantityOfUnits is { } lq && r.MarketboardData?.TotalQuantityOfUnits is { } rq ? lq.CompareTo(rq) : 0,
                    Draw = item => ImGui.TextUnformatted(ForSaleText(item)),
                });
            }

            columns.Add(new()
            {
                Label = ListsStrings.ID,
                BaseWidth = 80,
                Flags = Hidden(P.Config.DefaultHideIdColumn),
                Text = item => item.Data.RowId.ToString(),
                Compare = (l, r) => l.Data.RowId.CompareTo(r.Data.RowId),
                Draw = item => ImGui.TextUnformatted(item.Data.RowId.ToString()),
            });

            return columns.ToArray();
        }

        private int InventoryCount(Ingredient item) => tableHq && item.CanBeCrafted ? item.InventoryHQ : item.Inventory;

        private int RetainerCount(Ingredient item) => tableHq && item.CanBeCrafted ? item.ReainterCountHQ : item.RetainerCount;

        private static string CraftableText(Ingredient item) => item.Sources.Contains(1) ? item.TotalCraftable.ToString() : "N/A";

        private static string UsedInText(Ingredient item) => string.Join(", ", item.UsedInCrafts.Select(x => x.NameOfRecipe()));

        private static string ZoneName(Ingredient item) => item.GatherZone.PlaceName.Localized().Name.ToString();

        private string CheapestText(Ingredient item)
        {
            if (item.Remaining == 0)
                return ListsStrings.NoNeedToBuy;
            if (item.MarketboardData is null)
                return string.Empty;

            return Cheapest(item) is { } best
                ? string.Format(ListsStrings.CheapestWorldCostQty, best.World, best.Cost.ToString("N0"), best.Qty)
                : ListsStrings.NoListingsFound;
        }

        private static string ForSaleText(Ingredient item)
            => item.MarketboardData is { } market
                ? string.Format(ListsStrings.XListingsYTotalItems, $"{market.TotalNumberOfListings:N0}", $"{market.TotalQuantityOfUnits:N0}")
                : string.Empty;

        // ---------------------------------------------------------------- drawing

        private void DrawTable(ref bool hqOnly)
        {
            tableHq = hqOnly;
            tableColumns ??= BuildTableColumns();

            // The footer wraps with the window, so its height is whatever it measured last frame
            if (tableFooterHeight < 0f)
                tableFooterHeight = ImGui.GetFrameHeightWithSpacing() * 2f;
            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(avail.X, MathF.Max(Theme.Px(120f), avail.Y - tableFooterHeight));

            if (!ReferenceEquals(tableFocus, focus))
            {
                tableFocus = focus;
                tableDirty = true;
            }

            RefreshTableRows();

            // Same id as the table this replaces, so column layouts saved for that one still apply
            using (ImRaii.PushId("IngredientTableV2"))
                DrawTableBody(size);

            var footerTop = ImGui.GetCursorPosY();
            DrawTableFooter(ref hqOnly);
            tableFooterHeight = ImGui.GetCursorPosY() - footerTop;
        }

        private void RefreshTableRows()
        {
            if (!tableDirty)
                return;

            tableDirty = false;
            tableSortDirty = true;
            tableRows = ListItems
                .Where(item => (focus is null || focus.Contains(item.Data.RowId)) && tableColumns!.All(column => column.Shows(item)))
                .ToList();
        }

        private void DrawTableBody(Vector2 size)
        {
            const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Sortable | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerV
                | ImGuiTableFlags.NoBordersInBodyUntilResize | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX | ImGuiTableFlags.PreciseWidths
                | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Hideable | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Resizable;

            var columns = tableColumns!;
            using var table = ImRaii.Table("Table", columns.Length, flags, size);
            if (!table)
                return;

            ImGui.TableSetupScrollFreeze(1, 1);

            var style = ImGui.GetStyle();
            var headerPadding = style.FramePadding.X * 2f + style.ItemSpacing.X + SortArrowWidth * ImGuiHelpers.GlobalScale;
            foreach (var column in columns)
            {
                // A fixed width never goes below what its own header needs
                var width = column.BaseWidth <= 0f ? 0f : MathF.Max(column.BaseWidth * ImGuiHelpers.GlobalScale, ImGui.CalcTextSize(column.Label).X + headerPadding);
                ImGui.TableSetupColumn(column.Label, column.Flags, width);
            }

            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (var i = 0; i < columns.Length; i++)
            {
                if (!ImGui.TableSetColumnIndex(i))
                    continue;

                using var id = ImRaii.PushId(i);
                using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
                {
                    ImGui.TableHeader(string.Empty);
                    ImGui.SameLine();
                }

                if (DrawColumnFilter(columns[i]))
                    tableDirty = true;
            }

            SortTableRows(columns);

            var showColour = P.Config.DefaultColourValidation;
            ImGuiClip.ClippedDraw(tableRows, item =>
            {
                using var id = ImRaii.PushId((int)item.Data.RowId);
                ImGui.TableNextRow();

                if (showColour)
                {
                    var cover = CoverOf(item, InventoryCount(item), RetainerCount(item), item.CanBeCrafted ? item.TotalCraftable : 0);
                    if (cover != Cover.Missing)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Theme.U32(CoverColour(cover) with { W = 0.4f }));
                }

                foreach (var column in columns)
                {
                    if (ImGui.TableNextColumn())
                        column.Draw(item);
                }
            }, ImGui.GetTextLineHeight() + 2f * style.CellPadding.Y);
        }

        private void SortTableRows(TableColumn[] columns)
        {
            var specs = ImGui.TableGetSortSpecs();
            if (!specs.SpecsDirty && !tableSortDirty)
                return;

            tableSortDirty = false;
            specs.SpecsDirty = false;
            if (specs.SpecsCount == 0)
                return;

            var column = columns[Math.Clamp((int)specs.Specs.ColumnIndex, 0, columns.Length - 1)];
            var direction = specs.Specs.SortDirection;
            if (direction == ImGuiSortDirection.None)
                return;

            // OrderBy keeps equal rows in the order they already had
            var comparer = direction == ImGuiSortDirection.Ascending
                ? Comparer<Ingredient>.Create(column.Order)
                : Comparer<Ingredient>.Create((l, r) => column.Order(r, l));
            tableRows = tableRows.OrderBy(item => item, comparer).ToList();
        }

        /// <summary>The header of a column is its filter: a text box, or a dropdown of options to tick.</summary>
        private static bool DrawColumnFilter(TableColumn column)
        {
            using var rounding = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 0f);
            ImGui.SetNextItemWidth(-SortArrowWidth * ImGuiHelpers.GlobalScale);

            if (column.Passes is null)
            {
                var typed = column.Filter;
                if (!ImGui.InputTextWithHint("##filter", column.Label, ref typed, 256) || typed == column.Filter)
                    return false;

                column.Filter = typed;
                try
                {
                    column.FilterRegex = new Regex(typed, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                }
                catch
                {
                    // Not a valid pattern (yet): it is matched as plain text instead
                    column.FilterRegex = null;
                }

                return true;
            }

            var all = Showing(column.AllFlags);
            using var colour = ImRaii.PushColor(ImGuiCol.FrameBg, Theme.Danger with { W = 0.5f }, !all);
            using var combo = ImRaii.Combo("##filter", column.Label, ImGuiComboFlags.NoArrowButton);

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                SetFilter(column.AllFlags, true);
                return true;
            }

            if (!all && ImGui.IsItemHovered())
                ImGuiEx.Tooltip(ListsStrings.RightClickToClearFilters);

            if (!combo)
                return false;

            colour.Pop();

            var changed = false;
            if (ImGui.Checkbox(ListsStrings.FilterEnableAll, ref all))
            {
                SetFilter(column.AllFlags, all);
                changed = true;
            }

            using var indent = ImRaii.PushIndent(10f);
            foreach (var (flag, name) in column.Options)
            {
                var on = Showing(flag);
                if (!ImGui.Checkbox(name, ref on))
                    continue;

                SetFilter(flag, on);
                changed = true;
            }

            return changed;
        }

        private static void SetFilter(ItemFilter flags, bool on)
        {
            var value = on ? P.Config.ShowItemsV1 | flags : P.Config.ShowItemsV1 & ~flags;
            if (value == P.Config.ShowItemsV1)
                return;

            P.Config.ShowItemsV1 = value;
            P.Config.Save();
        }

        // ---------------------------------------------------------------- cells

        private static void CenterText(string text)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X) / 2f);
            ImGui.TextUnformatted(text);
        }

        /// <summary>Icon and name. Left click copies the name; right click opens the same menu the cards have.</summary>
        private void DrawNameCell(Ingredient item)
        {
            const string popupId = "###ingredientMenu";

            if (item.Icon is { } icon)
            {
                var iconSize = new Vector2(ImGui.GetTextLineHeight());
                ImGui.Image(icon.Handle, iconSize);
                if (ImGui.IsItemHovered() && icon.Width > iconSize.X)
                {
                    using var tt = ImRaii.Tooltip();
                    ImGui.Image(icon.Handle, new Vector2(icon.Width, icon.Height));
                }
            }
            ImGui.SameLine();

            var name = item.Data.Name.ToString();
            if (ImGui.Selectable(name))
            {
                ImGui.SetClipboardText(name);
                Notify.Success(ListsStrings.NameCopiedToClipboard);
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ImGui.OpenPopup(popupId);

            if (ImGui.IsItemHovered())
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

                using var tt = ImRaii.Tooltip();
                ImGui.TextUnformatted(string.Format(ListsStrings.UsedInX, sb.ToString().TrimEnd()));
            }

            DrawMenu(popupId, item);
        }

        /// <summary>What is still needed, with why it is less than the list asks for on hover.</summary>
        private void DrawRemainingCell(Ingredient item)
        {
            CenterText(item.Remaining.ToString());

            if ((item.OriginList.SkipIfEnough && item.OriginList.SkipLiteral) || !ImGui.IsItemHovered())
                return;

            var sb = new StringBuilder();
            foreach (var used in item.UsedInMaterialsListCount.Where(x => x.Value > 0))
            {
                if (ListItems.TryGetFirst(x => x.CraftedRecipe.RowId == used.Key, out var crafted))
                    sb.AppendLine(string.Format(ListsStrings.LessRequiredDueToHaving, used.Value, OwnedText(used.Key, crafted), used.Key.NameOfRecipe()));
            }

            foreach (var sub in item.SubSubMaterials)
            {
                if (item.UsedInMaterialsListCount.ContainsKey(sub.Key))
                    continue;

                sb.AppendLine(string.Format(ListsStrings.LessRequiredFor, sub.Value.Sum(x => x.Item2), sub.Key.NameOfRecipe()));
                foreach (var material in sub.Value)
                {
                    if (ListItems.TryGetFirst(x => x.CraftedRecipe.RowId == material.Item1, out var crafted))
                        sb.AppendLine(string.Format(ListsStrings.LessRequiredSubcraft, material.Item1.NameOfRecipe(), sub.Key.NameOfRecipe(), OwnedText(material.Item1, crafted), material.Item2, item.Data.Name));
                }
            }

            var text = sb.ToString().Trim();
            if (text.Length == 0)
                return;

            using var tt = ImRaii.Tooltip();
            ImGui.TextUnformatted(text);
        }

        /// <summary>How many of a recipe's result are owned, capped at how many the list wants.</summary>
        private static string OwnedText(uint recipeId, Ingredient crafted)
        {
            var result = LuminaSheets.RecipeSheet![recipeId].ItemResult.RowId;
            var owned = RetainerInfo.GetRetainerItemCount(result) + CraftingListUI.NumberOfIngredient(result);
            var counted = Math.Min(crafted.Required, owned).ToString();
            return owned > crafted.Required ? string.Format(ListsStrings.AtLeastX, counted) : counted;
        }

        private static void DrawUsedInCell(Ingredient item)
        {
            var text = UsedInText(item);
            var truncated = ImGui.CalcTextSize(text).X > ImGui.GetContentRegionAvail().X;
            ImGui.TextUnformatted(text);

            if (!truncated || !ImGui.IsItemHovered())
                return;

            using var tt = ImRaii.Tooltip();
            foreach (var craft in item.UsedInCrafts)
                ImGui.TextUnformatted(craft.NameOfRecipe());
        }

        private void DrawCheapestCell(Ingredient item)
        {
            if (item.MarketboardData is not null)
            {
                ImGui.TextUnformatted(CheapestText(item));
                if (!Lifestream || item.Remaining == 0 || Cheapest(item) is not { } best)
                    return;

                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(string.Format(ListsStrings.ClickToTravelToX, best.World));
                if (ImGui.IsItemClicked())
                    Chat.SendMessage($"/li {best.World} mb");
                return;
            }

            if (!P.Config.UniversalisOnDemand)
                return;

            if (item.Remaining == 0)
            {
                ImGui.TextUnformatted(ListsStrings.NoNeedToBuy);
                return;
            }

            using var compact = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0f));
            if (ImGui.Button(ListsStrings.FetchPrices))
            {
                P.UniversalsisClient.PlayerWorld = Svc.Objects.LocalPlayer?.CurrentWorld.RowId;
                Task.Run(() => P.UniversalsisClient.GetRegionData(item.Data.RowId, ref item.MarketboardData));
            }
        }

        // ---------------------------------------------------------------- footer

        /// <summary>Puts the next item on the same line if it fits there, and on a new one if not.</summary>
        private static void Inline(float width)
        {
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < width)
                ImGui.NewLine();
        }

        private static float ToggleWidth(string label) => ImGui.CalcTextSize(label).X + Theme.Px(56f);

        private void DrawTableFooter(ref bool hqOnly)
        {
            if (Widgets.ToggleSwitchLabeled(ListsStrings.TableView, ref P.Config.IngredientsTableView))
                P.Config.Save();

            Inline(ToggleWidth(ListsStrings.OnlyShowHQCrafts) + ImGui.GetFrameHeight());
            Widgets.ToggleSwitchLabeled(ListsStrings.OnlyShowHQCrafts, ref hqOnly);
            ImGuiComponents.HelpMarker(RetainerInfo.ATools ? ListsStrings.HQCountsInventoryAndRetainerHelp : ListsStrings.HQCountsInventoryOnlyHelp);

            Inline(ToggleWidth(ListsStrings.EnableColourValidation));
            if (Widgets.ToggleSwitchLabeled(ListsStrings.EnableColourValidation, ref P.Config.DefaultColourValidation))
                P.Config.Save();

            // Hold shift to export everything the list needs, rather than only what is still missing
            if (ImGui.GetIO().KeyShift)
            {
                Inline(ImGuiHelpers.GetButtonSize(ListsStrings.ExportRequiredIngredientsAsPlainText).X);
                if (ImGui.Button(ListsStrings.ExportRequiredIngredientsAsPlainText))
                    Export(ListItems.Where(x => x.Required > 0).Select(x => (x.Required, x)), ListsStrings.RequiredItemsCopiedToClipboard, ListsStrings.NoItemsRequiredToBeCopied);
            }
            else
            {
                Inline(ImGuiHelpers.GetButtonSize(ListsStrings.ExportRemainingIngredientsAsPlainText).X);
                if (ImGui.Button(ListsStrings.ExportRemainingIngredientsAsPlainText))
                    Export(ListItems.Where(x => x.Remaining > 0).Select(x => (x.Remaining, x)), ListsStrings.RemainingItemsCopiedToClipboard, ListsStrings.NoItemsRemainingToBeCopied);
                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(ListsStrings.HoldShiftToChangeFromRemainingTo);
            }

            if (GatherChill.IsEnabled())
            {
                Inline(ImGuiHelpers.GetButtonSize(ListsStrings.SendRemainingToGatherChill).X);
                if (ImGui.Button(ListsStrings.SendRemainingToGatherChill))
                    SendToGatherChill();
                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(ListsStrings.ReplacesGatherChillsGatherListWithAll);
            }

            if (Feesh.IsEnabled())
            {
                Inline(ImGuiHelpers.GetButtonSize(ListsStrings.SendRemainingToFeesh).X);
                if (ImGui.Button(ListsStrings.SendRemainingToFeesh))
                    SendToFeesh();
                if (ImGui.IsItemHovered())
                    ImGuiEx.Tooltip(ListsStrings.HasFeeshCatchAllRemainingFishThey);
            }

            Inline(ImGuiHelpers.GetButtonSize(ListsStrings.NeedHelp).X);
            if (ImGui.Button(ListsStrings.NeedHelp))
                ImGui.OpenPopup("HelpPopup");
            DrawTableHelp();

            if (!P.Config.DefaultColourValidation)
                return;

            LegendRow(CoverColour(Cover.Inventory), list.SkipIfEnough && list.SkipLiteral ? ListsStrings.LegendInventoryHasAllRequiredItems : ListsStrings.LegendInventoryHasAllOrNotRequired);
            if (RetainerInfo.ATools)
                LegendRow(CoverColour(Cover.Retainers), ListsStrings.CombinationOfRetainerInventoryHasAllRequired);
            LegendRow(CoverColour(Cover.Craftable), ListsStrings.CombinationOfInventoryCraftableHasAllRequired);
        }

        private static void LegendRow(Vector4 colour, string text)
        {
            var size = new Vector2(ImGui.GetTextLineHeight());
            var pos = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(pos, pos + size, Theme.U32(colour with { W = 0.4f }), Theme.Px(Theme.Radius.Sm));
            ImGui.Dummy(size);
            ImGui.SameLine();
            ImGui.TextUnformatted(text);
        }

        private static void DrawTableHelp()
        {
            var windowSize = new Vector2(1024 * ImGuiHelpers.GlobalScale, ImGui.GetTextLineHeightWithSpacing() * 13 + 2 * ImGui.GetFrameHeightWithSpacing());
            ImGui.SetNextWindowSize(windowSize);
            ImGui.SetNextWindowPos((ImGui.GetIO().DisplaySize - windowSize) / 2);

            using var popup = ImRaii.Popup("HelpPopup", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.Modal);
            if (!popup)
                return;

            ImGui.TextWrapped(ListsStrings.ThisIngredientsTableShowsYouEverythingNeeded);
            ImGui.Dummy(new Vector2(0));
            ImGui.BulletText(ListsStrings.YouCanClickOnTheColumnHeaders);
            ImGui.BulletText(ListsStrings.RightClickingOnAHeaderWillAllow);
            ImGui.BulletText(ListsStrings.RightClickingOnAnIngredientNameOpens);
            ImGui.BulletText(ListsStrings.ClickingAndDraggingOnTheSpaceOn);
            ImGui.BulletText(ListsStrings.DontSeeAnyItemsCheckTheTable);
            ImGui.BulletText(ListsStrings.YouCanExtendTheFunctionalityOfThe);
            ImGui.BulletText(ListsStrings.TipFilterOnRemainingNeededAndSources);

            ImGui.SetCursorPosY(windowSize.Y - ImGui.GetFrameHeight() - ImGui.GetStyle().WindowPadding.Y);
            if (ImGui.Button(ListsStrings.CloseHelp, -Vector2.UnitX))
                ImGui.CloseCurrentPopup();
        }
    }
}
