using System.Collections.Generic;
using UnityEngine;

namespace BetterSulfur;

internal static class StashExpansionArtwork
{
    private const int IconSize = 128;
    private const int BadgeSize = 48;
    private const int Padding = 4;
    private static readonly Dictionary<string, Sprite> Icons = new();
    private static Texture2D? badge;

    internal static Sprite? Get(string container)
    {
        if (Icons.TryGetValue(container, out var sprite))
        {
            return sprite;
        }

        badge ??= StorageTabBar.LoadIconTexture("BetterSulfur.StashExpansion.png", markNonReadable: false);
        var artwork = StorageTabBar.LoadIconTexture($"BetterSulfur.StorageTabs.{container}.png", markNonReadable: false);
        if (artwork == null)
        {
            return null;
        }

        var pixels = new Color[IconSize * IconSize];
        var artworkScale = (IconSize - 2f * Padding) / Mathf.Max(artwork.width, artwork.height);
        var width = Mathf.Max(1, Mathf.RoundToInt(artwork.width * artworkScale));
        var height = Mathf.Max(1, Mathf.RoundToInt(artwork.height * artworkScale));
        Paint(pixels, artwork, (IconSize - width) / 2, (IconSize - height) / 2, width, height);
        Object.Destroy(artwork);

        if (badge != null)
        {
            Paint(pixels, badge, IconSize - BadgeSize - Padding, Padding, BadgeSize, BadgeSize);
        }
        var texture = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false) { name = $"Expand {container}" };
        texture.SetPixels(pixels);
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        sprite = Sprite.Create(texture, new Rect(0, 0, IconSize, IconSize), new Vector2(0.5f, 0.5f));
        Icons.Add(container, sprite);
        return sprite;
    }

    private static void Paint(Color[] pixels, Texture2D source, int left, int bottom, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var foreground = source.GetPixelBilinear((x + 0.5f) / width, (y + 0.5f) / height);
                if (foreground.a <= 0f)
                {
                    continue;
                }
                var i = (bottom + y) * IconSize + left + x;
                var background = pixels[i];
                var backgroundAlpha = background.a * (1f - foreground.a);
                var alpha = foreground.a + backgroundAlpha;
                var color = (foreground * foreground.a + background * backgroundAlpha) / alpha;
                color.a = alpha;
                pixels[i] = color;
            }
        }
    }
}
