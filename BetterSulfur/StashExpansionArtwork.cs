/*
 * ============================================================================
 * 【模块导读】仓库扩容商品图标合成器（对应版本：v0.11）
 * ============================================================================
 * 负责功能：
 *   为 StashExpansion.cs 中拉尔菲出售的 11 种容器扩容商品动态生成专属图标：
 *   把对应容器的贴图（如储藏箱、衣柜、冰箱、武器架）等比居中画在一张 128×128 画布上，
 *   再在右下角叠加一个 48×48 的蓝色扩容箭头角标（morespace.png），让玩家一眼分清买的是哪个容器！
 *
 * 切入的游戏原版点位：
 *   本文件不使用 Harmony 补丁，纯 CPU 像素混合工具类，按容器名缓存合成后的 Sprite。
 *
 * 【常见可调参数】
 *   - IconSize = 128（输出图标边长，单位：像素）
 *   - BadgeSize = 48（右下角蓝色扩容箭头角标尺寸，单位：像素）
 *   - Padding = 4（图标与角标距离画布边缘的留白，单位：像素）
 * ============================================================================
 */
using System.Collections.Generic;
using UnityEngine;

namespace BetterSulfur;

internal static class StashExpansionArtwork
{
    private const int IconSize = 128;   // 合成后商品图标的分辨率（128x128 像素）
    private const int BadgeSize = 48;   // 右下角扩容角标的边长（48x48 像素）
    private const int Padding = 4;      // 四周留白边距（4 像素）
    private static readonly Dictionary<string, Sprite> Icons = new();
    private static Texture2D? badge;    // 复用已加载的可读扩容角标贴图（morespace.png）

    // 获取指定容器（如 "Stash"、"Fridge"、"Weapon Rack"）的合成商品 Sprite，首次合成后永久缓存。
    internal static Sprite? Get(string container)
    {
        if (Icons.TryGetValue(container, out var sprite))
        {
            return sprite;
        }

        // 注意 markNonReadable 必须为 false，因为下面 Paint 需要用 CPU 调用 GetPixelBilinear 采样源贴图像素
        badge ??= StorageTabBar.LoadIconTexture("BetterSulfur.StashExpansion.png", markNonReadable: false);
        var artwork = StorageTabBar.LoadIconTexture($"BetterSulfur.StorageTabs.{container}.png", markNonReadable: false);
        if (artwork == null)
        {
            return null;
        }

        // 第一步：准备透明 128x128 像素数组，按长边等比缩放并居中绘制容器主体图，画完立刻销毁临时源贴图
        var pixels = new Color[IconSize * IconSize];
        var artworkScale = (IconSize - 2f * Padding) / Mathf.Max(artwork.width, artwork.height);
        var width = Mathf.Max(1, Mathf.RoundToInt(artwork.width * artworkScale));
        var height = Mathf.Max(1, Mathf.RoundToInt(artwork.height * artworkScale));
        Paint(pixels, artwork, (IconSize - width) / 2, (IconSize - height) / 2, width, height);
        Object.Destroy(artwork);

        // 第二步：把蓝色扩容箭头角标叠画到右下角（Unity 贴图坐标系 y=0 在底部，所以 bottom = Padding 就是靠下）
        if (badge != null)
        {
            Paint(pixels, badge, IconSize - BadgeSize - Padding, Padding, BadgeSize, BadgeSize);
        }

        // 第三步：上传到 GPU 贴图并设为不可读（释放 CPU 副本内存），包装成 Sprite 缓存返回
        var texture = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false) { name = $"Expand {container}" };
        texture.SetPixels(pixels);
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        sprite = Sprite.Create(texture, new Rect(0, 0, IconSize, IconSize), new Vector2(0.5f, 0.5f));
        Icons.Add(container, sprite);
        return sprite;
    }

    // 使用双线性采样（GetPixelBilinear）+ 标准 Alpha 叠加公式（Porter-Duff Over）把源贴图绘制到像素缓冲指定区域。
    private static void Paint(Color[] pixels, Texture2D source, int left, int bottom, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // +0.5f 取每个目标像素的中心点采样，缩放边缘更平滑不锯齿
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
