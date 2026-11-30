/*
 * ============================================================================
 * 【模块导读】容器快捷访问左侧标签栏 UI & 13 容器目录清单（对应版本：v0.16）
 * ============================================================================
 * 负责功能：
 *   1. 为 BaseStorageAccess.cs 构建并管理右侧背包面板左缘的竖向滚动图标栏（ScrollRect）：
 *      顶部固定为「任务」图标（testing.png），下方依次排列当前地图可用的玩家容器图标；
 *      所有图标等宽、按素材原图纵横比自动计算高度，鼠标悬停在图标右侧弹出中/英文名称气泡。
 *   2. 维护全项目的“容器权威清单” `Entries`（1 个任务页 + 13 个玩家容器网格，含 3 个独立武器架），
 *      被 StashExpansion.cs（仓库扩容）直接复用，用来生成 13 种容器扩容商品。
 *   3. 提供通用内嵌贴图加载方法 `LoadIconTexture`，被 StashExpansionArtwork.cs 复用。
 *
 * 切入的游戏原版点位：
 *   本文件不使用 Harmony 补丁，纯 Unity UGUI 代码构建，挂载在 `ui.InventoryPanelRight` 下。
 *
 * 【常见可调参数】
 *   1. TabWidth = 52f（单位：像素）：标签栏和每个图标按钮的宽度。
 *   2. IconPadding = 4f（单位：像素）：图标四周的内边距。
 *   3. Inactive / Selected / Gold（第 38~40 行）：未选中底色、选中底色和金色高亮描边/文字色（RGBA 0~1）。
 *   4. scroll.scrollSensitivity = 30f（第 103 行）：鼠标滚轮滚动标签栏的灵敏度。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.UI.Inventory;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BetterSulfur;

internal sealed class StorageTabBar
{
    private const float TabWidth = 52f;                                        // 单个标签按钮宽度（像素）
    private const float IconPadding = 4f;                                      // 图标相对按钮边缘的内边距（像素）
    private static readonly Color Inactive = new(0.13f, 0.095f, 0.055f, 0.96f);// 未选中标签的深棕底色
    private static readonly Color Selected = new(0.46f, 0.28f, 0.08f);         // 当前选中标签的暖棕高亮底色
    private static readonly Color Gold = new(1f, 0.72f, 0.28f);                // 选中边框与悬停提示文字的金黄色

    // 全部标签与 13 个玩家容器网格的统一注册表（同时决定标签栏的展示顺序和拉尔菲商店的扩容商品列表）：
    // - Id：原版 StashIdentifier（null 代表原版任务页；"" 空字符串代表默认主储藏箱）
    // - Icon：对应 BetterSulfur/images/<Icon>.png（编译为内嵌资源 BetterSulfur.StorageTabs.<Icon>.png）
    // - English / Chinese：中英文显示名称
    internal static readonly (string? Id, string Icon, string English, string Chinese)[] Entries =
    {
        (null, "testing", "Quests", "任务"),
        ("", "Stash", "Stash", "储藏箱"),
        ("Sideboard", "Chest of Drawers", "Chest of Drawers", "抽屉柜"),
        ("Wardrobe", "Wardrobe", "Wardrobe", "衣柜"),
        ("GunCabinet", "Gun Cabinet", "Gun Cabinet", "武器柜"),
        ("WeaponRack0", "Weapon Rack", "Weapon Rack 1", "武器架 1"),
        ("WeaponRack1", "Weapon Rack", "Weapon Rack 2", "武器架 2"),
        ("WeaponRack2", "Weapon Rack", "Weapon Rack 3", "武器架 3"),
        ("Fridge", "Refrigerator", "Refrigerator", "冰箱"),
        ("Safe", "Safe", "Safe", "保险箱"),
        ("Suitcase", "Suitcase", "Suitcase", "手提箱"),
        ("SnakeBasket", "Snake Basket", "Snake Basket", "蛇篮"),
        ("Toilet", "Toilet", "Toilet", "马桶"),
        ("Coffin", "Coffin", "Coffin", "棺材"),
    };

    // 静态缓存已加载的 Sprite，避免切换场景重建 UI 时重复解码 PNG
    private static readonly Dictionary<string, Sprite> Icons = new();

    private readonly RectTransform root;
    private readonly TextMeshProUGUI tooltip;
    private readonly ScrollRect scroll;
    private readonly (string? Id, Image Face, Outline Border)[] tabs =
        new (string?, Image, Outline)[Entries.Length];

    // 构造函数：纯代码拼装整个 UGUI 层级（ScrollRect -> Viewport(RectMask2D) -> Tabs(VerticalLayoutGroup) -> 各图标按钮 + 悬浮提示气泡）。
    internal StorageTabBar(InventoryUI ui, Action<string?> select)
    {
        // 第一步：把根节点钉在原版右侧背包面板（InventoryPanelRight）的左边缘，上下留出原版标题与底栏空隙
        root = CreateRect("Better SULFUR Storage Tabs", ui.InventoryPanelRight, typeof(ScrollRect));
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.up;
        root.offsetMin = new Vector2(7f, 76f);
        root.offsetMax = new Vector2(7f + TabWidth, -152f);

        // 第二步：搭建裁剪视口和竖排自动布局容器（ContentSizeFitter 让内容高度随可见标签数量自动伸缩）
        var viewport = CreateRect("Viewport", root, typeof(RectMask2D));
        Stretch(viewport);
        var content = CreateRect("Tabs", viewport, typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        content.anchorMin = Vector2.up;
        content.anchorMax = Vector2.one;
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;
        var layout = content.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 5f; // 相邻两个图标按钮之间的竖直间距（像素）
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandHeight = false;
        content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll = root.GetComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 30f; // 鼠标滚轮每格滚动灵敏度

        // 第三步：搭建悬停名称气泡（放在 Viewport 之外、root 之下，这样不会被 Viewport 的 RectMask2D 裁掉）
        var tooltipRect = CreateRect("Tab name", root, typeof(Image));
        tooltipRect.pivot = new Vector2(0f, 0.5f);
        var tooltipBackground = tooltipRect.GetComponent<Image>();
        tooltipBackground.color = new Color(0.08f, 0.06f, 0.035f, 0.98f);
        tooltipBackground.raycastTarget = false;
        tooltip = CreateRect("Label", tooltipRect, typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        Stretch(tooltip.rectTransform, 6f);
        var originalText = ui.InfoTab.GetComponentInChildren<TextMeshProUGUI>(true);
        if (originalText != null)
        {
            tooltip.font = originalText.font; // 复用游戏原版字体以保证中文不缺字
        }
        tooltip.fontSize = 18f;
        tooltip.color = Gold;
        tooltip.alignment = TextAlignmentOptions.MidlineLeft;
        tooltip.raycastTarget = false;
        tooltipRect.gameObject.SetActive(false);

        // 第四步：按 Entries 顺序生成全部 14 个标签按钮（默认后续按场景可用性动态 SetActive 显示/隐藏）
        for (var index = 0; index < Entries.Length; index++)
        {
            var entry = Entries[index];
            var icon = LoadIcon(entry.Icon);
            var tab = CreateRect(entry.English, content, typeof(Image), typeof(Outline), typeof(Button),
                typeof(LayoutElement), typeof(StorageTabHover));
            var face = tab.GetComponent<Image>();
            var border = tab.GetComponent<Outline>();
            border.effectDistance = new Vector2(1f, -1f);

            // 等宽自适应高度：按图标素材的实际高宽比计算按钮高度，避免把高瘦的衣柜/武器柜或扁平的箱子压变形
            var artWidth = TabWidth - 2f * IconPadding;
            var element = tab.GetComponent<LayoutElement>();
            element.preferredHeight = icon == null ? TabWidth : artWidth * icon.rect.height / icon.rect.width + 2f * IconPadding;
            if (icon != null)
            {
                var art = CreateRect("Icon", tab, typeof(Image));
                Stretch(art, IconPadding);
                var image = art.GetComponent<Image>();
                image.sprite = icon;
                image.preserveAspect = true;
                image.raycastTarget = false;
            }

            var button = tab.GetComponent<Button>();
            button.targetGraphic = face;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = button.colors;
            colors.colorMultiplier = 1.35f;
            colors.pressedColor = new Color(0.66f, 0.62f, 0.56f);
            button.colors = colors;
            button.onClick.AddListener(() =>
            {
                tooltipRect.gameObject.SetActive(false);
                select(entry.Id);
            });

            var hover = tab.GetComponent<StorageTabHover>();
            hover.Enter = () => ShowTooltip(tab, Plugin.Text(entry.English, entry.Chinese));
            hover.Exit = () => tooltipRect.gameObject.SetActive(false);
            tabs[index] = (entry.Id, face, border);
        }
        root.gameObject.SetActive(false);
    }

    // 刷新标签栏可见项与高亮样式；如果是刚从隐藏状态打开，还会自动滚动到当前选中的容器位置。
    internal void Show(IReadOnlyDictionary<string, PlayerStash> available, string? selected)
    {
        var opening = !root.gameObject.activeSelf;
        RectTransform? selectedTab = null;
        foreach (var tab in tabs)
        {
            // 任务页（Id == null）始终显示，其余容器只在当前场景可用字典里存在时才显示
            tab.Face.gameObject.SetActive(tab.Id == null || available.ContainsKey(tab.Id));
            var active = tab.Id == selected;
            tab.Face.color = active ? Selected : Inactive;
            tab.Border.effectColor = active ? Gold : new Color(0.66f, 0.43f, 0.16f);
            if (active)
            {
                selectedTab = tab.Face.rectTransform;
            }
        }
        root.gameObject.SetActive(true);
        if (opening)
        {
            // 防坑：必须先强制重建一次 VerticalLayoutGroup 布局，才能立刻读到正确的高度去计算滚动条位置
            LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            scroll.verticalNormalizedPosition = 1f; // 默认先回到最顶部（1 = 顶，0 = 底）
            if (selectedTab != null)
            {
                var scrollableHeight = scroll.content.rect.height - scroll.viewport.rect.height;
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.viewport, selectedTab);
                var overflow = scroll.viewport.rect.yMin - bounds.min.y; // 如果上次选中的容器超出了视口下边缘
                if (scrollableHeight > 0f && overflow > 0f)
                {
                    scroll.verticalNormalizedPosition = Mathf.Clamp01(1f - overflow / scrollableHeight);
                }
            }
        }
    }

    internal void Hide()
    {
        tooltip.transform.parent.gameObject.SetActive(false);
        root.gameObject.SetActive(false);
    }

    // 把气泡定位到鼠标所指图标的正右侧 8 像素处，并根据文字宽度自适应气泡大小。
    private void ShowTooltip(RectTransform tab, string title)
    {
        tooltip.text = title;
        var rect = (RectTransform)tooltip.transform.parent;
        rect.sizeDelta = new Vector2(tooltip.GetPreferredValues(title).x + 16f, 30f);
        rect.position = tab.TransformPoint(new Vector3(tab.rect.xMax + 8f, tab.rect.center.y));
        rect.gameObject.SetActive(true);
    }

    private static RectTransform CreateRect(string name, Transform parent, params Type[] components)
    {
        var node = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)node.transform;
        rect.SetParent(parent, false);
        foreach (var component in components)
        {
            node.AddComponent(component);
        }
        return rect;
    }

    private static void Stretch(RectTransform rect, float padding = 0)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.one * padding;
        rect.offsetMax = Vector2.one * -padding;
    }

    private static Sprite? LoadIcon(string name)
    {
        if (Icons.TryGetValue(name, out var sprite))
        {
            return sprite;
        }
        var texture = LoadIconTexture($"BetterSulfur.StorageTabs.{name}.png", markNonReadable: true);
        if (texture == null)
        {
            return null;
        }
        sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
        Icons.Add(name, sprite);
        return sprite;
    }

    // 通用内嵌 PNG 贴图解码器（markNonReadable = true 可省一半内存；若像 StashExpansionArtwork 那样要 CPU 读像素合成则传 false）。
    internal static Texture2D? LoadIconTexture(string resource, bool markNonReadable)
    {
        using var stream = typeof(StorageTabBar).Assembly.GetManifestResourceStream(resource);
        if (stream == null)
        {
            return null;
        }
        using var bytes = new System.IO.MemoryStream();
        stream.CopyTo(bytes);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(bytes.ToArray(), markNonReadable))
        {
            UnityEngine.Object.Destroy(texture);
            return null;
        }
        return texture;
    }
}

// 极简的悬停事件转发组件，用来在鼠标移入/移出每个容器图标时显示或隐藏名称提示气泡。
internal sealed class StorageTabHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal Action Enter = null!;
    internal Action Exit = null!;

    public void OnPointerEnter(PointerEventData eventData) => Enter();

    public void OnPointerExit(PointerEventData eventData) => Exit();
}
