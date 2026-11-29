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
    private const float TabWidth = 52f;
    private const float IconPadding = 4f;
    private static readonly Color Inactive = new(0.13f, 0.095f, 0.055f, 0.96f);
    private static readonly Color Selected = new(0.46f, 0.28f, 0.08f);
    private static readonly Color Gold = new(1f, 0.72f, 0.28f);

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
    private static readonly Dictionary<string, Sprite> Icons = new();

    private readonly RectTransform root;
    private readonly TextMeshProUGUI tooltip;
    private readonly ScrollRect scroll;
    private readonly (string? Id, Image Face, Outline Border)[] tabs =
        new (string?, Image, Outline)[Entries.Length];

    internal StorageTabBar(InventoryUI ui, Action<string?> select)
    {
        root = CreateRect("Better SULFUR Storage Tabs", ui.InventoryPanelRight, typeof(ScrollRect));
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.up;
        root.offsetMin = new Vector2(7f, 76f);
        root.offsetMax = new Vector2(7f + TabWidth, -152f);

        var viewport = CreateRect("Viewport", root, typeof(RectMask2D));
        Stretch(viewport);
        var content = CreateRect("Tabs", viewport, typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        content.anchorMin = Vector2.up;
        content.anchorMax = Vector2.one;
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;
        var layout = content.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 5f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandHeight = false;
        content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll = root.GetComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 30f;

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
            tooltip.font = originalText.font;
        }
        tooltip.fontSize = 18f;
        tooltip.color = Gold;
        tooltip.alignment = TextAlignmentOptions.MidlineLeft;
        tooltip.raycastTarget = false;
        tooltipRect.gameObject.SetActive(false);

        for (var index = 0; index < Entries.Length; index++)
        {
            var entry = Entries[index];
            var icon = LoadIcon(entry.Icon);
            var tab = CreateRect(entry.English, content, typeof(Image), typeof(Outline), typeof(Button),
                typeof(LayoutElement), typeof(StorageTabHover));
            var face = tab.GetComponent<Image>();
            var border = tab.GetComponent<Outline>();
            border.effectDistance = new Vector2(1f, -1f);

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

    internal void Show(IReadOnlyDictionary<string, PlayerStash> available, string? selected)
    {
        var opening = !root.gameObject.activeSelf;
        RectTransform? selectedTab = null;
        foreach (var tab in tabs)
        {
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
            LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            scroll.verticalNormalizedPosition = 1f;
            if (selectedTab != null)
            {
                var scrollableHeight = scroll.content.rect.height - scroll.viewport.rect.height;
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.viewport, selectedTab);
                var overflow = scroll.viewport.rect.yMin - bounds.min.y;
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

internal sealed class StorageTabHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal Action Enter = null!;
    internal Action Exit = null!;

    public void OnPointerEnter(PointerEventData eventData) => Enter();

    public void OnPointerExit(PointerEventData eventData) => Exit();
}
