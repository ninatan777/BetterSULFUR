using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.UI.Inventory;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BetterSulfur;

[HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.SetState))]
internal static class QuickStash
{
    private static readonly ConditionalWeakTable<ItemGrid, TextMeshProUGUI> Labels = new();

    private static ItemGrid? OpenStash(InventoryUI ui)
    {
        var station = ui.CurrentServiceStation;
        var grid = station != null && station.PlayerCanFreelyMoveItems ? station.Grid : null;
        return ui.IsOpened && grid != null && grid.IsPlayerStash && grid.isActiveAndEnabled ? grid : null;
    }

    private static void Postfix(InventoryUI __instance, GameObject ___LegendKeyboard)
    {
        var backpack = __instance.PlayerBackpackGrid;
        if (backpack == null)
        {
            return;
        }
        if (OpenStash(__instance) == null)
        {
            if (Labels.TryGetValue(backpack, out var existing))
            {
                existing.transform.parent.gameObject.SetActive(false);
            }
            return;
        }

        var label = Labels.GetValue(backpack, grid => CreateButton(__instance, grid, ___LegendKeyboard));
        label.text = Plugin.Text("Stash All", "一键存放");
        label.transform.parent.gameObject.SetActive(true);
    }

    private static TextMeshProUGUI CreateButton(InventoryUI ui, ItemGrid backpack, GameObject legend)
    {
        var root = new GameObject("Better SULFUR Stash All", typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = (RectTransform)root.transform;
        rect.SetParent(backpack.RectTransform, false);
        rect.anchorMin = rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(backpack.tileSize.x * 1.65f, backpack.tileSize.y * 0.60f);
        rect.anchoredPosition = new Vector2(-1f, backpack.tileSize.y * 0.08f);

        var background = root.GetComponent<Image>();
        background.color = new Color(0.33f, 0.24f, 0.08f, 0.9f);
        var button = root.GetComponent<Button>();
        button.targetGraphic = background;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        var colors = button.colors;
        colors.colorMultiplier = 1.25f;
        colors.pressedColor = new Color(0.72f, 0.72f, 0.72f);
        button.colors = colors;
        button.onClick.AddListener(() => StashAll(ui, backpack));

        var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        var textRect = label.rectTransform;
        textRect.SetParent(rect, false);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(4f, 1f);
        textRect.offsetMax = new Vector2(-4f, -1f);
        var original = legend.GetComponentInChildren<TextMeshProUGUI>(true);
        if (original != null)
        {
            label.font = original.font;
            label.fontSharedMaterial = original.fontSharedMaterial;
        }
        label.color = original != null ? original.color : new Color(1f, 0.81f, 0.1f);
        var fontSize = original != null ? original.fontSize : backpack.tileSize.y * 0.26f;
        label.enableAutoSizing = true;
        label.fontSizeMin = fontSize * 0.6f;
        label.fontSizeMax = fontSize;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        return label;
    }

    private static void StashAll(InventoryUI ui, ItemGrid backpack)
    {
        var stash = OpenStash(ui);
        if (stash == null || ui.PlayerBackpackGrid != backpack || ui.draggingItem != null)
        {
            return;
        }

        // Grid coordinates start at the bottom-left.
        var items = backpack.AllItemsInGridOnly()
            .OrderByDescending(item => item.gridPosition.y + item.InventorySize.y)
            .ThenBy(item => item.gridPosition.x)
            .ToArray();
        InventoryItem? lastMoved = null;
        foreach (var item in items)
        {
            var size = item.InventorySize;
            var position = stash.GetPossibleSpace(size);
            var rotate = position.x < 0 && size.x != size.y;
            if (rotate)
            {
                position = stash.GetPossibleSpace(new Vector2Int(size.y, size.x));
            }
            if (position.x < 0)
            {
                continue;
            }

            // Release the old footprint before changing the item's orientation.
            item.UnregisterAtItemGrid();
            if (rotate)
            {
                item.SetRotated(!item.IsRotated);
            }
            item.SetContainingGrid(stash);
            item.SetToNewGridPosition(position);
            lastMoved = item;
        }

        if (lastMoved != null)
        {
            ui.ItemDragEnd(lastMoved);
            ui.UpdateNavigationItemHovered();
            lastMoved.PlayInventorySoundDown();
        }
    }
}
