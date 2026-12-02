using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace Artisan.UI
{
    /// <summary>
    ///     Game icons as textures. Each icon is loaded once and kept until the plugin unloads, so asking
    ///     for the same icon every frame costs a dictionary lookup rather than a new texture handle.
    /// </summary>
    internal sealed class IconCache(ITextureProvider textureProvider) : IDisposable
    {
        private readonly ConcurrentDictionary<uint, Task<IDalamudTextureWrap>> icons = new();

        public Task<IDalamudTextureWrap> TryLoadIconAsync(uint iconId)
            => icons.GetOrAdd(iconId, id => textureProvider.GetFromGameIcon(new GameIconLookup(id)).RentAsync());

        public void Dispose()
        {
            foreach (var task in icons.Values)
            {
                // A load that failed or hasn't finished has nothing to release
                if (task.IsCompletedSuccessfully)
                    task.Result.Dispose();
            }

            icons.Clear();
        }
    }
}
