using ECommons;
using ECommons.DalamudServices;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Artisan.RawInformation
{
    /// <summary>
    ///     Which monsters drop what, and where they spawn. Drop tables aren't in the game's data, so this comes
    ///     from Teamcraft's community-gathered data (MIT licensed): <c>drop-sources.json</c> (item to monsters)
    ///     and <c>monsters.json</c> (monster to spawn points). Monster ids are BNpcName rows, so their names
    ///     come from the game in whatever language is shown.
    ///
    ///     Both files are kept on disk by <see cref="TeamcraftData"/>. The drop list is small and loaded when
    ///     the plugin starts; the spawn points are a large file, only fetched the first time they're wanted.
    /// </summary>
    internal static class MonsterDrops
    {
        /// <summary>One spawn point: the map, where on it (map coordinates), the monster's level, and the FATE it belongs to (0 if none).</summary>
        public readonly record struct Sighting(uint Map, Vector2 Coords, uint Level, uint Fate);

        private static Task<Dictionary<uint, uint[]>>? drops;
        private static Task<Dictionary<uint, Sighting[]>>? sightings;
        private static readonly object gate = new();

        /// <summary>Starts loading the drop list in the background, so it's ready by the time ingredients are read.</summary>
        public static void Warm() => _ = Drops;

        private static Task<Dictionary<uint, uint[]>> Drops
        {
            get { lock (gate) return drops ??= Task.Run(LoadDrops); }
        }

        /// <summary>True when some monster drops the item. Waits for the drop list if it's still loading.</summary>
        public static bool HasDrop(uint itemId) => Drops.Result.ContainsKey(itemId);

        /// <summary>The monsters (BNpcName ids) that drop the item.</summary>
        public static uint[] MonstersFor(uint itemId) => Drops.Result.TryGetValue(itemId, out var monsters) ? monsters : [];

        /// <summary>
        ///     Every monster's spawn points, once loaded. Asking starts the download; until it finishes (or if it
        ///     fails with nothing on disk) this is false.
        /// </summary>
        public static bool TryGetSightings(out Dictionary<uint, Sighting[]> result)
        {
            Task<Dictionary<uint, Sighting[]>> task;
            lock (gate) task = sightings ??= Task.Run(LoadSightings);
            result = task.IsCompletedSuccessfully ? task.Result : [];
            return task.IsCompleted;
        }

        private static Dictionary<uint, uint[]> LoadDrops()
        {
            var result = new Dictionary<uint, uint[]>();
            try
            {
                if (TeamcraftData.Fetch("drop-sources.json") is not { } json)
                    return result;
                foreach (var (item, monsters) in JObject.Parse(json))
                    if (uint.TryParse(item, out var itemId) && monsters is JArray list)
                        result[itemId] = list.Select(m => (uint)m).Where(m => m != 0).ToArray();
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't read the monster drop list");
            }
            return result;
        }

        private static Dictionary<uint, Sighting[]> LoadSightings()
        {
            var result = new Dictionary<uint, Sighting[]>();
            try
            {
                if (TeamcraftData.Fetch("monsters.json") is not { } json)
                    return result;
                foreach (var (monster, data) in JObject.Parse(json))
                {
                    if (!uint.TryParse(monster, out var id) || data?["positions"] is not JArray positions)
                        continue;
                    result[id] = positions
                        .Select(p => new Sighting(
                            (uint?)p["map"] ?? 0,
                            new Vector2((float?)p["x"] ?? 0f, (float?)p["y"] ?? 0f),
                            (uint?)p["level"] ?? 0,
                            (uint?)p["fate"] ?? 0))
                        .Where(s => s.Map != 0)
                        .ToArray();
                }
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't read monster spawn points");
            }
            return result;
        }

    }
}
