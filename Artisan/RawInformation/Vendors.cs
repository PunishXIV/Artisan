using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Artisan.RawInformation
{
    /// <summary>
    ///     Who sells what, worked out from the game's own sheets: gil shops, currency exchanges (scrips,
    ///     tomestones, gemstones and the like, including the tabbed scrip exchanges), collectables exchanged for items, and the Grand Company seal shops, along with where each NPC
    ///     stands. Everything is kept as ids, so names follow whatever language they are shown in.
    ///
    ///     Built once in the background when the plugin loads. Anything that asks before then waits for it.
    /// </summary>
    internal static class Vendors
    {
        /// <summary>One cost of an offer: an amount of a currency, which is an item (gil is item 1).</summary>
        public readonly record struct Price(uint Currency, uint Amount);

        /// <summary>An NPC selling <paramref name="Count"/> of an item for <paramref name="Prices"/>, all of them together.</summary>
        /// <param name="Festival">The seasonal event the shop belongs to, or 0. Its NPC is only there while the event runs.</param>
        /// <param name="FestivalPhase">The part of the event the shop needs, or 0 for any.</param>
        public sealed record Offer(uint NpcId, uint Count, Price[] Prices, uint Festival = 0, uint FestivalPhase = 0);

        /// <summary>Where an NPC stands: the zone and map they're on, and their position in the world.</summary>
        public readonly record struct Spot(uint Territory, uint Map, Vector3 Position);

        public const uint Gil = 1;

        private static readonly Lazy<Dictionary<uint, List<Offer>>> offers = new(BuildOffers);
        private static readonly Lazy<Dictionary<uint, Spot>> spots = new(BuildSpots);

        /// <summary>Starts building the tables in the background, so they're ready by the time anything asks.</summary>
        public static void Warm() => Task.Run(() =>
        {
            _ = offers.Value;
            _ = spots.Value;
        });

        /// <summary>True when some NPC sells the item right now: seasonal vendors only count while their event runs.</summary>
        public static bool Sells(uint itemId)
        {
            if (!offers.Value.TryGetValue(itemId, out var list))
                return false;
            var active = ActiveFestivals();
            return list.Any(o => IsAvailable(o, active));
        }

        /// <summary>Every offer for the item that can be taken up right now, or none.</summary>
        public static IReadOnlyList<Offer> OffersFor(uint itemId)
        {
            if (!offers.Value.TryGetValue(itemId, out var list))
                return [];
            var active = ActiveFestivals();
            return list.Where(o => IsAvailable(o, active)).ToList();
        }

        private static bool IsAvailable(Offer offer, List<(uint Id, uint Phase)> active) =>
            offer.Festival == 0 || active.Any(f => f.Id == offer.Festival && (offer.FestivalPhase == 0 || f.Phase == offer.FestivalPhase));

        /// <summary>The seasonal events running now, as the game client has them. None before logging in.</summary>
        private static unsafe List<(uint Id, uint Phase)> ActiveFestivals()
        {
            var result = new List<(uint, uint)>(4);
            var game = GameMain.Instance();
            if (game == null)
                return result;
            foreach (var festival in game->ActiveFestivals)
                if (festival.Id != 0)
                    result.Add((festival.Id, festival.Phase));
            return result;
        }

        /// <summary>Where the NPC stands, when the game says.</summary>
        public static bool TryGetSpot(uint npcId, out Spot spot) => spots.Value.TryGetValue(npcId, out spot);

        // ---------------------------------------------------------------- building

        // The top 16 bits of an NPC's event data say what kind of thing it opens
        private const uint GilShopType = 0x04;
        private const uint CustomTalkType = 0x0B;
        private const uint GcShopType = 0x16;
        private const uint SpecialShopType = 0x1B;
        private const uint TopicSelectType = 0x32;
        private const uint PreHandlerType = 0x36;
        private const uint InclusionShopType = 0x3A;
        private const uint CollectablesShopType = 0x3B;

        /// <summary>
        ///     In shops that use scrip-type currencies, costs below 8 are slots rather than items. These are the
        ///     items each slot stands for (poetics, then the current crafters' and gatherers' scrips). Needs
        ///     updating when an expansion brings new scrips.
        /// </summary>
        private static readonly Dictionary<uint, uint> ScripSlots = new()
        {
            { 1, 28 },     // Allagan tomestone of poetics
            { 2, 33913 },  // purple crafters' scrip
            { 4, 33914 },  // purple gatherers' scrip
            { 6, 41784 },  // orange crafters' scrip
            { 7, 41785 },  // orange gatherers' scrip
        };

        /// <summary>
        ///     Shops no sheet links to an NPC: the NPC's script picks them in code, so walking the sheets can't
        ///     find them. Taken from Teamcraft's shop data (shops.json) by looking for shops it has NPCs for that
        ///     no sheet mentions. Needs checking when a patch adds vendors like these.
        /// </summary>
        private static readonly (uint Npc, uint Shop)[] ScriptedShops =
        [
            (1025763, 262919),   // junkmonger, the Doman Enclave
            (1027998, 1769957),  // Gramsol, the Crystarium
            (1027538, 1769958),  // Pedronille, Eulmore
            (1027385, 1769959),  // Siulmet, Lakeland
            (1027497, 1769960),  // Zumutt, Kholusia
            (1027892, 1769961),  // Halden, Amh Araeng
            (1027665, 1769962),  // Sul Lad, Il Mheg
            (1027709, 1769963),  // Nacille, the Rak'tika Greatwood
            (1027766, 1769964),  // Goushs Ooan, the Tempest
            (1043463, 1770601),  // horrendous hoarder, Island Sanctuary
            (1043463, 1770602),
            (1043463, 1770604),
            (1043463, 1770643),
            (1043463, 1770659),
            (1043463, 1770660),
            (1043463, 1770662),
            (1043463, 1770709),
        ];

        private static Dictionary<uint, List<Offer>> BuildOffers()
        {
            var result = new Dictionary<uint, List<Offer>>();
            try
            {
                new OfferBuilder(result).Run();
                Svc.Log.Debug($"Vendors: {result.Count} items sold by NPCs");
            }
            catch (Exception ex)
            {
                // Better to know of no vendors than to stop ingredients from loading
                ex.Log("Couldn't work out which NPCs sell what");
            }
            return result;
        }

        private static Dictionary<uint, Spot> BuildSpots()
        {
            var result = new Dictionary<uint, Spot>();
            try
            {
                // Level rows of type 8 place an NPC; the first one found for each NPC is used
                foreach (var level in Svc.Data.GetExcelSheet<Level>())
                {
                    if (level.Type != 8 || level.Object.RowId == 0 || level.Territory.RowId == 0 || level.Map.RowId == 0)
                        continue;
                    result.TryAdd(level.Object.RowId, new Spot(level.Territory.RowId, level.Map.RowId, new Vector3(level.X, level.Y, level.Z)));
                }
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't work out where NPCs stand");
            }
            return result;
        }

        /// <summary>Walks every NPC's event data down to the shops it opens, adding what each shop sells.</summary>
        private sealed class OfferBuilder(Dictionary<uint, List<Offer>> result)
        {
            private readonly Lumina.Excel.ExcelSheet<Item> items = Svc.Data.GetExcelSheet<Item>();
            private readonly Lumina.Excel.ExcelSheet<GilShop> gilShops = Svc.Data.GetExcelSheet<GilShop>();
            private readonly Lumina.Excel.SubrowExcelSheet<GilShopItem> gilShopItems = Svc.Data.GetSubrowExcelSheet<GilShopItem>();
            private readonly Lumina.Excel.ExcelSheet<SpecialShop> specialShops = Svc.Data.GetExcelSheet<SpecialShop>();
            private readonly Lumina.Excel.ExcelSheet<GCShop> gcShops = Svc.Data.GetExcelSheet<GCShop>();
            private readonly Lumina.Excel.ExcelSheet<TopicSelect> topicSelects = Svc.Data.GetExcelSheet<TopicSelect>();
            private readonly Lumina.Excel.ExcelSheet<PreHandler> preHandlers = Svc.Data.GetExcelSheet<PreHandler>();
            private readonly Lumina.Excel.ExcelSheet<CustomTalk> customTalks = Svc.Data.GetExcelSheet<CustomTalk>();
            private readonly Lumina.Excel.SubrowExcelSheet<CustomTalkNestHandlers> nestHandlers = Svc.Data.GetSubrowExcelSheet<CustomTalkNestHandlers>();
            private readonly Lumina.Excel.ExcelSheet<FateShop> fateShops = Svc.Data.GetExcelSheet<FateShop>();
            private readonly Lumina.Excel.ExcelSheet<InclusionShop> inclusionShops = Svc.Data.GetExcelSheet<InclusionShop>();
            private readonly Lumina.Excel.SubrowExcelSheet<InclusionShopSeries> inclusionSeries = Svc.Data.GetSubrowExcelSheet<InclusionShopSeries>();
            private readonly Lumina.Excel.ExcelSheet<CollectablesShop> collectablesShops = Svc.Data.GetExcelSheet<CollectablesShop>();
            private readonly Lumina.Excel.SubrowExcelSheet<CollectablesShopItem> collectablesShopItems = Svc.Data.GetSubrowExcelSheet<CollectablesShopItem>();
            private readonly Lumina.Excel.ExcelSheet<CollectablesShopRewardItem> collectableRewards = Svc.Data.GetExcelSheet<CollectablesShopRewardItem>();

            /// <summary>Each Grand Company's seal shop stock, by company.</summary>
            private readonly Dictionary<uint, List<(uint Item, uint Seals)>> gcStock = new();

            /// <summary>Tomestone slot to the tomestone item it stands for.</summary>
            private readonly Dictionary<uint, uint> tomestones = new();

            /// <summary>The offers already made by each NPC, so one reached through two menus isn't listed twice.</summary>
            private readonly HashSet<(uint Npc, uint Item, string Prices)> added = new();

            private uint npc;
            private readonly HashSet<uint> visited = new();

            public void Run()
            {
                foreach (var row in Svc.Data.GetExcelSheet<TomestonesItem>())
                    if (row.Tomestones.RowId != 0 && row.Item.RowId != 0)
                        tomestones.TryAdd(row.Tomestones.RowId, row.Item.RowId);

                var categories = Svc.Data.GetExcelSheet<GCScripShopCategory>();
                foreach (var category in Svc.Data.GetSubrowExcelSheet<GCScripShopItem>())
                {
                    if (!categories.TryGetRow(category.RowId, out var cat) || cat.GrandCompany.RowId == 0)
                        continue;
                    if (!gcStock.TryGetValue(cat.GrandCompany.RowId, out var stock))
                        gcStock[cat.GrandCompany.RowId] = stock = new();
                    foreach (var entry in category)
                        if (entry.Item.RowId != 0)
                            stock.Add((entry.Item.RowId, entry.CostGCSeals));
                }

                foreach (var npcBase in Svc.Data.GetExcelSheet<ENpcBase>())
                {
                    npc = npcBase.RowId;
                    visited.Clear();

                    // FATE gemstone traders hold one exchange per shared FATE rank
                    if (fateShops.TryGetRow(npc, out var fateShop))
                        foreach (var shop in fateShop.SpecialShop)
                            Visit(shop.RowId, 0);

                    foreach (var data in npcBase.ENpcData)
                        Visit(data.RowId, 0);
                }

                foreach (var (scriptedNpc, shop) in ScriptedShops)
                {
                    npc = scriptedNpc;
                    visited.Clear();
                    Visit(shop, 0);
                }
            }

            /// <param name="shopsOnly">For ids pulled out of scripts, where only a direct shop is trusted to be one.</param>
            private void Visit(uint id, int depth, bool shopsOnly = false)
            {
                var type = id >> 16;
                if (id == 0 || depth > 4 || (shopsOnly && type is not (GilShopType or SpecialShopType or InclusionShopType or CollectablesShopType)) || !visited.Add(id))
                    return;

                switch (type)
                {
                    case GilShopType:
                        AddGilShop(id);
                        break;
                    case SpecialShopType:
                        AddSpecialShop(id);
                        break;
                    case InclusionShopType:
                        // The tabbed exchanges (scrips and the like): each tab is a series of special shops
                        if (!inclusionShops.TryGetRow(id, out var inclusion))
                            break;
                        foreach (var category in inclusion.Category)
                        {
                            if (category.RowId == 0 || !category.IsValid)
                                continue;
                            var series = category.Value.InclusionShopSeries.RowId;
                            if (series != 0 && inclusionSeries.TryGetRow(series, out var shops))
                                foreach (var shop in shops)
                                    if (shop.SpecialShop.RowId != 0 && visited.Add(shop.SpecialShop.RowId))
                                        AddSpecialShop(shop.SpecialShop.RowId);
                        }
                        break;
                    case CollectablesShopType:
                        AddCollectablesShop(id);
                        break;
                    case GcShopType:
                        if (gcShops.TryGetRow(id, out var gcShop) && gcStock.TryGetValue(gcShop.GrandCompany.RowId, out var stock))
                        {
                            // Storm, Serpent and Flame seals are items 20, 21 and 22, in company order
                            var seal = 19 + gcShop.GrandCompany.RowId;
                            foreach (var (item, seals) in stock)
                                Add(item, 1, [new Price(seal, seals)]);
                        }
                        break;
                    case TopicSelectType:
                        if (topicSelects.TryGetRow(id, out var topic))
                            foreach (var shop in topic.Shop)
                                Visit(shop.RowId, depth + 1);
                        break;
                    case PreHandlerType:
                        if (preHandlers.TryGetRow(id, out var pre))
                            Visit(pre.Target.RowId, depth + 1);
                        break;
                    case CustomTalkType:
                        if (!customTalks.TryGetRow(id, out var talk))
                            break;
                        foreach (var script in talk.Script)
                            Visit(script.ScriptArg, depth + 1, shopsOnly: true);
                        if (talk.SpecialLinks.RowId != 0 && nestHandlers.TryGetRow(talk.SpecialLinks.RowId, out var links))
                            foreach (var link in links)
                                Visit(link.NestHandler.RowId, depth + 1, shopsOnly: true);
                        break;
                }
            }

            private void AddGilShop(uint id)
            {
                if (!gilShopItems.TryGetRow(id, out var stock))
                    return;
                var shop = gilShops.TryGetRow(id, out var row) ? row : default;
                foreach (var entry in stock)
                {
                    var itemId = entry.Item.RowId;
                    if (itemId == 0 || !items.TryGetRow(itemId, out var item) || item.PriceMid == 0)
                        continue;
                    Add(itemId, 1, [new Price(Gil, item.PriceMid)], shop.FestivalId, shop.FestivalPhase);
                }
            }

            private void AddSpecialShop(uint id)
            {
                if (!specialShops.TryGetRow(id, out var shop))
                    return;

                foreach (var entry in shop.Item)
                {
                    var prices = entry.ItemCosts
                        .Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0)
                        .Select(c => new Price(Currency(c.ItemCost.RowId, shop), c.CurrencyCost))
                        .Where(p => p.Currency != 0)
                        .ToArray();
                    if (prices.Length == 0)
                        continue;

                    foreach (var receive in entry.ReceiveItems)
                        if (receive.Item.RowId != 0 && receive.ReceiveCount > 0)
                            Add(receive.Item.RowId, receive.ReceiveCount, prices, shop.RequiredFestival.RowId, shop.RequiredFestivalPhase);
                }
            }

            /// <summary>
            ///     Exchanges that take a collectable and give an item for it (most give scrips, which aren't
            ///     ingredients). The price is the collectable; the count is what the lowest accepted quality gives.
            /// </summary>
            private void AddCollectablesShop(uint id)
            {
                // Reward type 2 is items; the others are scrips and experience
                if (!collectablesShops.TryGetRow(id, out var shop) || shop.RewardType != 2)
                    return;

                foreach (var group in shop.ShopItems)
                {
                    if (group.RowId == 0 || !collectablesShopItems.TryGetRow(group.RowId, out var entries))
                        continue;
                    foreach (var entry in entries)
                    {
                        if (entry.Item.RowId == 0 || !collectableRewards.TryGetRow(entry.CollectablesShopRewardScrip.RowId, out var reward))
                            continue;
                        if (reward.Item.RowId != 0 && reward.RewardLow > 0)
                            Add(reward.Item.RowId, reward.RewardLow, [new Price(entry.Item.RowId, 1)]);
                    }
                }
            }

            /// <summary>The item a special shop's cost is paid in. Small ids are currency slots, read by the shop's currency type.</summary>
            private uint Currency(uint id, SpecialShop shop)
            {
                if (id >= 8)
                    return id;

                // Two of Quinnana's exchanges (the select lumber ones) use scrip slots without saying so
                var currencyType = shop.RowId is 1770637 or 1770638 ? (byte)16 : shop.UseCurrencyType;
                return currencyType switch
                {
                    16 => ScripSlots.GetValueOrDefault(id),
                    8 => Gil,
                    4 => tomestones.GetValueOrDefault(id),
                    // Otherwise the cost is the item itself: ids 2 to 7 are the elemental shards
                    _ => id,
                };
            }

            private void Add(uint itemId, uint count, Price[] prices, uint festival = 0, uint festivalPhase = 0)
            {
                if (!added.Add((npc, itemId, string.Join(';', prices.Select(p => $"{p.Currency}x{p.Amount}")) + $"/{count}/{festival}")))
                    return;
                if (!result.TryGetValue(itemId, out var list))
                    result[itemId] = list = new();
                list.Add(new Offer(npc, count, prices, festival, festivalPhase));
            }
        }
    }
}
