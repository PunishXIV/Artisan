using ECommons;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Artisan.RawInformation
{
    /// <summary>
    ///     Which items desynthesis can give, and what to desynthesise for them. Desynthesis results aren't in the
    ///     game's files, so this is Teamcraft's community-gathered <c>desynth.json</c> (result item to the items
    ///     that give it), kept on disk by <see cref="TeamcraftData"/>. Small, so it's loaded when the plugin starts.
    /// </summary>
    internal static class Desynthesis
    {
        private static Task<Dictionary<uint, uint[]>>? results;
        private static readonly object gate = new();

        private static Task<Dictionary<uint, uint[]>> Results
        {
            get { lock (gate) return results ??= Task.Run(Load); }
        }

        /// <summary>Starts loading in the background, so it's ready by the time ingredients are read.</summary>
        public static void Warm() => _ = Results;

        /// <summary>
        ///     Items known to come from desynthesis that Teamcraft's data has no entry for, so there's no list of what
        ///     gives them. Still counted as desynthesis results.
        /// </summary>
        private static readonly HashSet<uint> KnownWithoutSources =
        [
            8149, // Fieldcraft Demimateria II
        ];

        /// <summary>True when desynthesising something can give the item. Waits for the data if it's still loading.</summary>
        public static bool Gives(uint itemId) => Results.Result.ContainsKey(itemId) || KnownWithoutSources.Contains(itemId);

        /// <summary>The items whose desynthesis can give the item.</summary>
        public static uint[] SourcesOf(uint itemId) => Results.Result.TryGetValue(itemId, out var sources) ? sources : [];

        private static Dictionary<uint, uint[]> Load()
        {
            var result = new Dictionary<uint, uint[]>();
            try
            {
                if (TeamcraftData.Fetch("desynth.json") is not { } json)
                    return result;
                foreach (var (item, sources) in JObject.Parse(json))
                    if (uint.TryParse(item, out var itemId) && sources is JArray list)
                        result[itemId] = list.Select(s => (uint)s).Where(s => s != 0).Distinct().ToArray();
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't read the desynthesis list");
            }
            return result;
        }
    }
}
