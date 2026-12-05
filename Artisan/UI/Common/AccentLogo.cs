#region

using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using ECommons.DalamudServices;
using System;
using System.Numerics;
using System.Threading.Tasks;

#endregion

namespace Artisan.UI;

/// <summary>
///     The plugin icon in the user's accent colour. The icon is the default
///     accent's gradient (orange at the top to pink at the bottom) on a
///     transparent background; each pixel has that gradient swapped for the
///     chosen accent's, in proportion to its saturation, so transparent and
///     grey pixels stay as they are. Rebuilt in the background when the accent
///     changes; the default accent uses the icon untouched.
/// </summary>
internal static class AccentLogo
{
    // The icon's own gradient ends (the default accent's)
    private static readonly Vector3 IconFrom = new(1f, 0x95 / 255f, 0x43 / 255f);
    private static readonly Vector3 IconTo = new(1f, 0x51 / 255f, 0x6E / 255f);

    /// <summary>The saturation (max - min channel) of the icon's full-strength gradient.</summary>
    private const float GradientChroma = 0.70f;

    private const int DxgiR8G8B8A8 = 28, DxgiB8G8R8A8 = 87;

    private static IDalamudTextureWrap? _tinted;
    private static Vector4 _tintedFor = new(-1f);
    private static IDalamudTextureWrap? _retired;
    private static Task? _building;

    /// <summary>The icon to draw: <paramref name="original" />, recoloured for the current accent.</summary>
    public static IDalamudTextureWrap Get(IDalamudTextureWrap original)
    {
        // The texture replaced last time is no longer drawn: free it
        _retired?.Dispose();
        _retired = null;

        var accent = Theme.Accent;
        if (accent == Theme.DefaultAccent)
            return original;

        if ((_tinted is null || _tintedFor != accent) && _building is not { IsCompleted: false })
            _building = Build(original, accent, Theme.AccentFrom, Theme.AccentTo);

        // (until the first one is ready, the original)
        return _tinted ?? original;
    }

    private static async Task Build(IDalamudTextureWrap original, Vector4 accent, Vector4 from, Vector4 to)
    {
        try
        {
            var (spec, pixels) = await Svc.TextureReadback.GetRawImageAsync(original);
            int r, b;
            switch (spec.DxgiFormat)
            {
                case DxgiR8G8B8A8: (r, b) = (0, 2); break;
                case DxgiB8G8R8A8: (r, b) = (2, 0); break;
                default: return;   // unexpected layout: keep the original
            }

            var newFrom = new Vector3(from.X, from.Y, from.Z);
            var newTo = new Vector3(to.X, to.Y, to.Z);
            for (var y = 0; y < spec.Height; y++)
            for (var x = 0; x < spec.Width; x++)
            {
                var i = y * spec.Pitch + x * 4;
                var colour = new Vector3(pixels[i + r], pixels[i + 1], pixels[i + b]) / 255f;
                var chroma = MathF.Max(colour.X, MathF.Max(colour.Y, colour.Z)) -
                             MathF.Min(colour.X, MathF.Min(colour.Y, colour.Z));
                var amount = Math.Clamp(chroma / GradientChroma, 0f, 1f);
                if (amount <= 0f)
                    continue;

                var across = y / (float)Math.Max(1, spec.Height - 1); // gradient runs top to bottom
                var shift = Vector3.Lerp(newFrom, newTo, across) - Vector3.Lerp(IconFrom, IconTo, across);
                var recoloured = Vector3.Clamp(colour + shift * amount, Vector3.Zero, Vector3.One) * 255f;
                pixels[i + r] = (byte)MathF.Round(recoloured.X);
                pixels[i + 1] = (byte)MathF.Round(recoloured.Y);
                pixels[i + b] = (byte)MathF.Round(recoloured.Z);
            }

            var texture = Svc.Texture.CreateFromRaw(spec, pixels, "Artisan accent logo");
            _retired = _tinted;
            _tinted = texture;
            _tintedFor = accent;
        }
        catch (Exception e)
        {
            Svc.Log.Warning($"[AccentLogo] Couldn't recolour the icon: {e.Message}");
        }
    }

    public static void Dispose()
    {
        _tinted?.Dispose();
        _retired?.Dispose();
        _tinted = _retired = null;
    }
}
