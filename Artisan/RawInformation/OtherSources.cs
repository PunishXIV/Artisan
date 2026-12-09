using ECommons;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Artisan.RawInformation
{
    /// <summary>
    ///     Ways to get an item that aren't crafting, gathering, buying, monsters or desynthesis: growing it, quests,
    ///     duties, voyages, coffers and treasure maps, aetherial reduction, ventures, FATEs, and the content that
    ///     makes its own materials (Diadem inspection).
    ///
    ///     Most of this isn't in the game's files, so it comes from Teamcraft's community-gathered data (MIT
    ///     licensed), kept on disk by <see cref="TeamcraftData"/>. Diadem inspection and spearfishing are read
    ///     from the game itself. Loaded in the background when the plugin starts.
    /// </summary>
    internal static class OtherSources
    {
        public enum Kind
        {
            Gardening,
            Crossbreed,
            Quest,
            Duty,
            Airship,
            Submersible,
            Treasure,
            Reduction,
            Venture,
            Fate,
            Inspection,
        }

        /// <summary>One way to get an item.</summary>
        /// <param name="Id">
        ///     What it comes from, by kind: the seed (an item), one of the two seeds to cross, the quest, the duty (ContentFinderCondition), the
        ///     airship sector, the submersible sector, the coffer or map (an item), the item to reduce, the venture
        ///     (RetainerTask), the FATE, or the item to inspect.
        /// </param>
        /// <param name="Amount">For inspection, how many to hand in at once.</param>
        /// <param name="Partner">For crossbreeding, the seed planted next to <paramref name="Id"/>.</param>
        public readonly record struct Source(Kind Kind, uint Id, uint Amount = 0, uint Partner = 0);

        private static Task<Dictionary<uint, Source[]>>? sources;
        private static readonly object gate = new();

        private static Task<Dictionary<uint, Source[]>> Sources
        {
            get { lock (gate) return sources ??= Task.Run(Load); }
        }

        /// <summary>Starts loading in the background, so it's ready by the time ingredients are read.</summary>
        public static void Warm() => _ = Sources;

        /// <summary>Every known way to get the item. Waits for the data if it's still loading.</summary>
        public static Source[] For(uint itemId) => Sources.Result.TryGetValue(itemId, out var list) ? list : [];

        public static bool IsGrown(uint itemId) => For(itemId).Any(s => s.Kind is Kind.Gardening or Kind.Crossbreed);

        public static bool IsOther(uint itemId) => For(itemId).Any(s => s.Kind is >= Kind.Quest and <= Kind.Fate);

        public static bool IsSpecialContent(uint itemId) => For(itemId).Any(s => s.Kind == Kind.Inspection);

        private static Dictionary<uint, Source[]> Load()
        {
            var found = new Dictionary<uint, List<Source>>();
            void Add(uint item, Source source)
            {
                if (item == 0)
                    return;
                if (!found.TryGetValue(item, out var list))
                    found[item] = list = new();
                if (!list.Contains(source))
                    list.Add(source);
            }

            // Teamcraft's files that map an item to a list of ids
            foreach (var (file, kind) in new[]
            {
                ("gardening-sources.json", Kind.Gardening),
                ("quest-sources.json", Kind.Quest),
                ("instance-sources.json", Kind.Duty),
                ("loot-sources.json", Kind.Treasure),
                ("reduction.json", Kind.Reduction),
                ("venture-sources.json", Kind.Venture),
                ("fate-sources.json", Kind.Fate),
            })
            {
                Read(file, (item, value) =>
                {
                    // Teamcraft gives its own negative ids to things the game has no row for (some duties); those can't be named, so are skipped
                    if (value is JArray ids)
                        foreach (var id in ids)
                            if (id.Type == JTokenType.Integer && (long)id is > 0 and <= uint.MaxValue)
                                Add(item, new Source(kind, (uint)(long)id));
                });
            }

            // Crops, keyed by what's grown: the seed that grows it, and the pairs of seeds that, planted next to
            // each other, can give that seed when crossbred
            Read("seeds.json", (item, value) =>
            {
                if ((long?)value?["seedItemId"] is not { } seed || seed is <= 0 or > uint.MaxValue)
                    return;
                Add(item, new Source(Kind.Gardening, (uint)seed));
                if (value?["crossBreeds"] is JArray pairs)
                    foreach (var pair in pairs)
                        if ((long?)pair["baseSeed"] is { } first and > 0 and <= uint.MaxValue
                            && (long?)pair["adjacentSeed"] is { } second and > 0 and <= uint.MaxValue)
                            Add((uint)seed, new Source(Kind.Crossbreed, (uint)first, Partner: (uint)second));
            });

            // Voyages: type 0 is an airship sector, 1 a submersible one
            Read("voyage-sources.json", (item, value) =>
            {
                if (value is JArray voyages)
                    foreach (var voyage in voyages)
                        if ((long?)voyage["id"] is { } id and > 0 and <= uint.MaxValue)
                            Add(item, new Source((long?)voyage["type"] == 1 ? Kind.Submersible : Kind.Airship, (uint)id));
            });

            try
            {
                FromGame(Add);
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't read the Diadem inspection items");
            }

            return found.ToDictionary(e => e.Key, e => e.Value.ToArray());
        }

        /// <summary>Reads a Teamcraft file whose keys are item ids, passing each entry on. Nothing happens if it can't be had.</summary>
        private static void Read(string file, Action<uint, JToken?> entry)
        {
            try
            {
                if (TeamcraftData.Fetch(file) is not { } json)
                    return;
                foreach (var (key, value) in JObject.Parse(json))
                    if (uint.TryParse(key, out var item))
                        entry(item, value);
            }
            catch (Exception ex)
            {
                ex.Log($"Couldn't read {file}");
            }
        }

        private static void FromGame(Action<uint, Source> add)
        {
            // The Diadem: approved materials are what the inspector hands back for a stack of what was gathered there
            var gatheringItems = Svc.Data.GetExcelSheet<GatheringItem>();
            var fishParameters = Svc.Data.GetExcelSheet<FishParameter>();
            foreach (var row in Svc.Data.GetExcelSheet<HWDGathererInspection>())
            {
                foreach (var inspection in row.HWDGathererInspectionData)
                {
                    var received = inspection.ItemReceived.RowId;
                    if (received == 0)
                        continue;
                    // What's handed in is a fish or a gathered item
                    var handedIn = inspection.FishParameter.RowId != 0
                        ? fishParameters.TryGetRow(inspection.FishParameter.RowId, out var fish) ? fish.Item.RowId : 0
                        : gatheringItems.TryGetRow(inspection.RequiredItem.RowId, out var gathered) ? gathered.Item.RowId : 0;
                    if (handedIn != 0)
                        add(received, new Source(Kind.Inspection, handedIn, inspection.AmountRequired));
                }
            }
        }
    }
}
