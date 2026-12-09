using ECommons.DalamudServices;
using System;
using System.IO;
using System.Net.Http;

namespace Artisan.RawInformation
{
    /// <summary>
    ///     Data the game's files don't hold (monster drops, desynthesis results), from Teamcraft's
    ///     community-gathered JSON files (MIT licensed). Each file is kept on disk in Artisan's config folder and
    ///     fetched again once a week; without a connection, the last copy on disk is used.
    /// </summary>
    internal static class TeamcraftData
    {
        private const string Source = "https://raw.githubusercontent.com/ffxiv-teamcraft/ffxiv-teamcraft/master/libs/data/src/lib/json/";
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

        /// <summary>The file's text: from disk while the copy there is under a week old, otherwise downloaded (falling back to the old copy). Null if there's neither.</summary>
        public static string? Fetch(string file)
        {
            var path = Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, "Teamcraft", file);
            var cached = File.Exists(path) ? new FileInfo(path) : null;
            if (cached is not null && DateTime.UtcNow - cached.LastWriteTimeUtc < MaxAge)
                return File.ReadAllText(path);

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                var text = client.GetStringAsync(Source + file).Result;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                return text;
            }
            catch (Exception ex)
            {
                Svc.Log.Warning($"Couldn't download {file} from Teamcraft{(cached is null ? string.Empty : ", using the copy on disk")}: {ex.Message}");
                return cached is null ? null : File.ReadAllText(path);
            }
        }
    }
}
