using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.UI.ItemDescription;
using PerfectRandom.Sulfur.Core.Units;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BetterSulfur;

internal static class StashExpansion
{
    private const int Price = 3000;
    private const int RowsPerPurchase = 2;
    private const int MaxPurchases = 100;
    private const string SaveKey = "local.sulfur.betterexperience.stash-purchases";
    private const string DownwardLayout = "local.sulfur.betterexperience.stash-grows-downward";
    private const string OfferMarker = "local.sulfur.betterexperience.stash-offer";
    private static readonly Dictionary<string, ItemDefinition> Offers = new();
    private static readonly Dictionary<ItemDefinition, string> OfferTargets = new();
    private static readonly ConditionalWeakTable<ItemGrid, StashViewport> Viewports = new();
    private static readonly ConditionalWeakTable<ItemGrid, BaseSize> BaseSizes = new();
    private static readonly AccessTools.FieldRef<ItemGrid, Vector2Int> GridSize =
        AccessTools.FieldRefAccess<ItemGrid, Vector2Int>("<gridSize>k__BackingField");
    private static readonly Action<ItemGrid> AcquireVisuals = AccessTools.MethodDelegate<Action<ItemGrid>>(
        AccessTools.DeclaredMethod(typeof(ItemGrid), "AcquireVisuals"));
    private static readonly Action<ServiceStation> PositionServiceGrid = AccessTools.MethodDelegate<Action<ServiceStation>>(
        AccessTools.DeclaredMethod(typeof(ServiceStation), "PositionUI"));

    private sealed class BaseSize
    {
        internal int Rows { get; }
        internal BaseSize(int rows) => Rows = rows;
    }

    private static string PurchaseKey(string id) => id.Length == 0 ? SaveKey + "=" : SaveKey + ":" + id + "=";
    private static string StashKey(string id) => id.Length == 0 ? "Stash" : "Stash_" + id;
    private static string RemainingText(int remaining) =>
        Plugin.Text($"Purchases remaining: {remaining}", $"剩余购买次数：{remaining}");

    private static int ReadPurchases(SulfurSaveState? save, string id)
    {
        if (save == null)
        {
            return 0;
        }
        var key = PurchaseKey(id);
        foreach (var value in save.CHECKPOINTS.Values)
        {
            if (value.StartsWith(key, StringComparison.Ordinal) && int.TryParse(value.Substring(key.Length), out var count))
            {
                return Mathf.Clamp(count, 0, MaxPurchases);
            }
        }
        return 0;
    }

    private static bool IsOffer(InventoryItem item) => item.itemDefinition != null && OfferTargets.ContainsKey(item.itemDefinition);

    private static void Purchase(InventoryItem item, string id)
    {
        var save = SulfurSaveState.active;
        var ui = Plugin.UI?.InventoryUI;
        if (!Plugin.Instance.SellExpansion.Value || save == null || save.slotIndex <= 0 || ui == null
            || !RalphServices.IsRalph(ui.CurrentShopKeeper) || item.OwnedByPlayer
            || item.ContainingGrid != ui.CurrentShopKeeper.Shop.Grid)
        {
            return;
        }
        var count = ReadPurchases(save, id);
        if (count >= MaxPurchases)
        {
            RemoveSoldOutOffer(item);
            Plugin.Instance.Notify(Plugin.Text("Stash expansion limit reached", "已达到扩容上限"));
            return;
        }
        if (!RalphServices.CanAfford(Price))
        {
            Plugin.Instance.Notify(Plugin.Text("Not enough coins", "金币不足"));
            return;
        }

        var stash = ui.GetStashItemGrid(id);
        if (stash != null && !BaseSizes.TryGetValue(stash, out _))
        {
            Plugin.Instance.Notify(Plugin.Text("Unable to identify this container", "无法识别这个容器"));
            return;
        }
        var stashKey = StashKey(id);
        var hadSavedStash = save.STASH.TryGetValue(stashKey, out var savedStash);
        var expandedStash = stash != null
            ? new SerializableList<InventoryData> { list = stash.GetSerializedContents() }
            : savedStash;
        if (expandedStash != null)
        {
            ShiftSavedRows(expandedStash.list, RowsPerPurchase);
            save.STASH[stashKey] = expandedStash;
        }
        var stashCoins = RalphServices.Charge(Price, item);
        var purchaseCount = count + 1;
        var key = PurchaseKey(id);
        var purchaseMarker = key + purchaseCount;
        var previous = save.CHECKPOINTS.Values.Where(value => value.StartsWith(key, StringComparison.Ordinal)).ToArray();
        save.CHECKPOINTS.Values.RemoveAll(value => value.StartsWith(key, StringComparison.Ordinal));
        save.CHECKPOINTS.Add(purchaseMarker);
        var addedLayoutMarker = id.Length == 0 && save.CHECKPOINTS.Add(DownwardLayout);
        try
        {
            RalphServices.SaveInventoryAndCoins();
        }
        catch (Exception error)
        {
            save.CHECKPOINTS.Remove(purchaseMarker);
            save.CHECKPOINTS.Values.AddRange(previous);
            if (addedLayoutMarker)
            {
                save.CHECKPOINTS.Remove(DownwardLayout);
            }
            if (stash == null && expandedStash != null)
            {
                ShiftSavedRows(expandedStash.list, -RowsPerPurchase);
            }
            if (hadSavedStash)
            {
                save.STASH[stashKey] = savedStash;
            }
            else
            {
                save.STASH.Remove(stashKey);
            }
            RalphServices.Refund(Price, stashCoins, item);
            RalphServices.ReportFailedTransaction(error);
            return;
        }
        if (stash != null)
        {
            Grow(stash, stash.GridHeight + RowsPerPurchase, RowsPerPurchase);
        }
        var remaining = MaxPurchases - purchaseCount;
        if (remaining == 0)
        {
            RemoveSoldOutOffer(item);
        }
        else if (ui.showingItemDescriptionFor == item)
        {
            OfferDescription.RefreshRemaining(ui.itemDescription, remaining);
        }
        StaticInstance<SoundBankUI>.Instance.PlayClip(UISounds.UI_Transaction);
        Plugin.Instance.Notify(item.itemDefinition.displayName + "\n"
            + Plugin.Text("Added two rows", "已增加两行") + "\n" + RemainingText(remaining));
    }

    private static void RemoveSoldOutOffer(InventoryItem item)
    {
        var ui = Plugin.UI.InventoryUI;
        if (ui.lockedItemDescriptionFor == item)
        {
            ui.SetLockItemDescription(false);
        }
        item.GetRemovedByExternalFactor("Stash expansion sold out");
    }

    private static void ShiftSavedRows(List<InventoryData> items, int delta)
    {
        foreach (var entry in items)
        {
            if (entry?.position is { Length: >= 2 } && !entry.equipped)
            {
                entry.position[1] += delta;
            }
        }
    }

    private static void Grow(ItemGrid grid, int targetHeight, int bottomRows = 0)
    {
        if (targetHeight <= grid.GridHeight)
        {
            return;
        }
        var width = grid.GridWidth;
        var previousHeight = grid.GridHeight;
        var rebase = bottomRows != 0;
        var items = rebase ? grid.AllItems() : null;
        if (rebase)
        {
            grid.SetHoveredSlot(null);
            grid.ReleaseVisualsForDestroy();
        }
        var slots = new GridSlot[width, targetHeight];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < targetHeight; y++)
            {
                slots[x, y] = !rebase && y < previousHeight ? grid.slots[x, y] : new GridSlot(x, y, grid, grid.tileSize);
            }
        }
        if (items != null)
        {
            // The game's row zero is at the bottom. Shift its item anchors without rotating their footprints.
            foreach (var item in items)
            {
                var position = item.gridPosition + new Vector2Int(0, bottomRows);
                var itemSize = item.InventorySize;
                for (var x = 0; x < itemSize.x; x++)
                {
                    for (var y = 0; y < itemSize.y; y++)
                    {
                        slots[position.x + x, position.y + y].SetItem(item, x, y);
                    }
                }
                item.SetGridPosition(position);
                item.transform.localPosition += Vector3.up * (bottomRows * grid.tileSize.y);
            }
            if (grid.LastNavigationPosition.y >= 0)
            {
                grid.LastNavigationPosition += new Vector2Int(0, bottomRows);
            }
        }
        grid.slots = slots;
        GridSize(grid) = new Vector2Int(width, targetHeight);
        grid.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, grid.tileSize.y * targetHeight);
        if (grid.isActiveAndEnabled)
        {
            AcquireVisuals(grid);
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.LoadStashData))]
    private static class GrowBeforeLoad
    {
        private static void Prefix(string stashIdentifier)
        {
            if (!StorageTabBar.Entries.Any(entry => entry.Id == stashIdentifier)
                || Plugin.UI?.InventoryUI.GetStashItemGrid(stashIdentifier) is not ItemGrid grid)
            {
                return;
            }
            var size = BaseSizes.GetValue(grid, value => new BaseSize(value.GridHeight));
            var save = SulfurSaveState.active;
            var extraRows = ReadPurchases(save, stashIdentifier) * RowsPerPurchase;
            if (stashIdentifier.Length == 0 && extraRows > 0 && !save.CHECKPOINTS.Contains(DownwardLayout))
            {
                // Older layouts grew upward. Move the old page intact when its extra rows are empty.
                if (save.STASH.TryGetValue(StashKey(stashIdentifier), out var saved)
                    && saved.list.All(item => item?.position is { Length: >= 2 }
                        && item.position[1] + item.ySize <= size.Rows))
                {
                    ShiftSavedRows(saved.list, extraRows);
                }
                save.CHECKPOINTS.Add(DownwardLayout);
            }
            Grow(grid, size.Rows + extraRows);
        }
    }

    [HarmonyPatch(typeof(ServiceStation), "PositionUI")]
    private static class PositionExpandedGrid
    {
        private static void Prefix(ServiceStation __instance, out int __state)
        {
            __state = 0;
            var grid = __instance.Grid;
            if (grid == null || !BaseSizes.TryGetValue(grid, out var size) || grid.GridHeight <= size.Rows)
            {
                return;
            }
            if (Viewports.TryGetValue(grid, out var existing))
            {
                existing.RestoreParent();
            }
            __state = size.Rows;
            grid.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, grid.tileSize.y * size.Rows);
        }

        private static void Postfix(ServiceStation __instance, int __state)
        {
            if (__state == 0)
            {
                return;
            }
            var grid = __instance.Grid;
            var viewport = Viewports.GetValue(grid, value =>
            {
                var root = new GameObject("Better SULFUR Stash Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
                root.GetComponent<Image>().color = Color.clear;
                var behavior = root.AddComponent<StashViewport>();
                behavior.Grid = value;
                return behavior;
            });
            viewport.Attach(__state);
        }
    }

    [HarmonyPatch(typeof(ItemGrid), nameof(ItemGrid.GetGridPosition))]
    private static class RestrictPointerToViewport
    {
        private static bool Prefix(ItemGrid __instance, Vector2 mousePosition, ref Vector2Int __result)
        {
            if (!Viewports.TryGetValue(__instance, out var viewport) || viewport.Contains(mousePosition))
            {
                return true;
            }
            __result = new Vector2Int(-1, -1);
            return false;
        }
    }

    [HarmonyPatch(typeof(ShopKeeper), nameof(ShopKeeper.Enter))]
    private static class StockOffer
    {
        private static void Postfix(ShopKeeper __instance)
        {
            if (!Plugin.Instance.SellExpansion.Value || !RalphServices.IsRalph(__instance.Npc) || __instance.Grid == null
                || SulfurSaveState.active is not { slotIndex: > 0 } save)
            {
                return;
            }
            var grid = __instance.Grid;
            var existing = grid.AllItems().Where(IsOffer).Select(item => OfferTargets[item.itemDefinition]).ToHashSet();
            var stock = StorageTabBar.Entries.Where(entry => entry.Id != null && !existing.Contains(entry.Id)
                && ReadPurchases(save, entry.Id) < MaxPurchases).ToArray();
            if (stock.Length == 0)
            {
                return;
            }
            var freeSlots = grid.slots.Cast<GridSlot>().Count(slot => slot.ItemInSlot == null);
            if (freeSlots < stock.Length)
            {
                var extraRows = (stock.Length - freeSlots + grid.GridWidth - 1) / grid.GridWidth;
                GrowShop(__instance, grid.GridHeight + extraRows);
            }
            foreach (var (id, icon, english, chinese) in stock)
            {
                var offer = GetOffer(id!, icon, english, chinese);
                if (offer != null)
                {
                    var pos = grid.GetPossibleSpace(Vector2Int.one);
                    if (pos.x >= 0)
                    {
                        grid.AddItemToPosition(offer, pos.x, pos.y);
                    }
                }
            }
        }

        private static ItemDefinition? GetOffer(string id, string icon, string english, string chinese)
        {
            if (!Offers.TryGetValue(id, out var offer))
            {
                var template = StaticInstance<AsyncAssetLoading>.Instance.itemDatabase.GetRawList()
                    .FirstOrDefault(item => item != null && item.GetType() == typeof(ItemDefinition) && item.IsRepairKit);
                var artwork = StashExpansionArtwork.Get(icon);
                if (template == null || artwork == null)
                {
                    return null;
                }
                offer = Object.Instantiate(template);
                offer.name = "BetterSulfurStashExpansion_" + id;
                offer.artwork = artwork;
                offer.inventorySize = Vector2Int.one;
                offer.basePrice = Price;
                offer.automaticConsume = false;
                offer.sellable = false;
                offer.useType = default;
                offer.valueChangeOnItemConsume = new();
                Offers.Add(id, offer);
                OfferTargets.Add(offer, id);
            }
            offer.displayName = Plugin.Text($"{english} Expansion", $"{chinese}扩容");
            offer.description = Plugin.Text($"Adds two rows to {english}.", $"为{chinese}增加两行。");
            return offer;
        }
    }

    [HarmonyPatch(typeof(ShopKeeper), "AddItemsFromData")]
    private static class GrowBeforeLoadingShopStock
    {
        private static void Prefix(ShopKeeper __instance, List<InventoryData> cachedList)
        {
            if (!RalphServices.IsRalph(__instance.Npc) || __instance.Grid == null)
            {
                return;
            }

            // Ordinary merchandise sold into the extra rows still uses native shop serialization.
            var rows = __instance.Grid.GridHeight;
            foreach (var item in cachedList)
            {
                if (item?.position is { Length: >= 2 } && !item.equipped)
                {
                    rows = Math.Max(rows, item.position[1] + item.ySize);
                }
            }
            GrowShop(__instance, rows);
        }
    }

    private static void GrowShop(ShopKeeper shop, int rows)
    {
        var grid = shop.Grid;
        if (rows <= grid.GridHeight)
        {
            return;
        }

        BaseSizes.GetValue(grid, value => new BaseSize(value.GridHeight));
        if (Viewports.TryGetValue(grid, out var viewport))
        {
            viewport.RestoreParent();
        }
        Grow(grid, rows);
        PositionServiceGrid(shop);
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.Use))]
    private static class BuyOffer
    {
        private static bool Prefix(InventoryItem __instance)
        {
            if (__instance.itemDefinition == null || !OfferTargets.TryGetValue(__instance.itemDefinition, out var id))
            {
                return true;
            }
            Purchase(__instance, id);
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.OnBeginDrag))]
    private static class KeepOfferInShop
    {
        private static bool Prefix(InventoryItem __instance) => !IsOffer(__instance);
    }

    [HarmonyPatch(typeof(InventoryItem), "OnNavigateBeginDrag")]
    private static class KeepOfferInShopGamepad
    {
        private static bool Prefix(InventoryItem __instance) => !IsOffer(__instance);
    }

    [HarmonyPatch(typeof(InventoryItem), "get_PriceBuy")]
    private static class FixedPrice
    {
        private static void Postfix(InventoryItem __instance, ref int __result)
        {
            if (IsOffer(__instance))
            {
                __result = Price;
            }
        }
    }

    [HarmonyPatch(typeof(ItemDescription), nameof(ItemDescription.Setup), typeof(InventoryItem))]
    private static class OfferDescription
    {
        private delegate void AddDescriptionText(ItemDescription description, string text, ref int childIndex);
        private static readonly AddDescriptionText AddText = AccessTools.MethodDelegate<AddDescriptionText>(
            AccessTools.DeclaredMethod(typeof(ItemDescription), "AddDescriptionText"));
        private static readonly ConditionalWeakTable<ItemDescription, ItemDescriptionText> RemainingRows = new();

        private static void Postfix(ItemDescription __instance, InventoryItem inventoryItem, TextMeshProUGUI ___titleTextFull,
            List<ItemDescriptionText> ___descriptionTextInUse)
        {
            RemainingRows.Remove(__instance);
            if (inventoryItem.itemDefinition != null && OfferTargets.TryGetValue(inventoryItem.itemDefinition, out var id))
            {
                ___titleTextFull.text = inventoryItem.itemDefinition.displayName;
                var childIndex = ___titleTextFull.transform.GetSiblingIndex() + 1;
                AddText(__instance, inventoryItem.itemDefinition.description, ref childIndex);
                AddText(__instance, RemainingText(MaxPurchases - ReadPurchases(SulfurSaveState.active, id)), ref childIndex);
                RemainingRows.Add(__instance, ___descriptionTextInUse[^1]);
                LayoutRebuilder.MarkLayoutForRebuild(__instance.RectTransform);
            }
        }

        internal static void RefreshRemaining(ItemDescription description, int remaining)
        {
            if (RemainingRows.TryGetValue(description, out var row) && row != null && row.gameObject.activeInHierarchy)
            {
                row.textComp.text = RemainingText(remaining);
                LayoutRebuilder.MarkLayoutForRebuild(description.RectTransform);
            }
        }
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.GetSerialized))]
    private static class MarkOffer
    {
        private static void Postfix(InventoryItem __instance, InventoryData __result)
        {
            if (IsOffer(__instance))
            {
                __result.identifier = OfferMarker;
            }
        }
    }

    [HarmonyPatch(typeof(ItemGrid), nameof(ItemGrid.GetSerializedContents))]
    private static class ExcludeOfferFromSave
    {
        private static void Postfix(List<InventoryData> __result) => __result.RemoveAll(item => item.identifier == OfferMarker);
    }
}

public sealed class StashViewport : MonoBehaviour, IScrollHandler
{
    internal ItemGrid Grid = null!;
    private RectTransform Rect => (RectTransform)transform;
    private int shownRows;
    private float offset;
    private bool attached;

    internal void RestoreParent()
    {
        if (!attached)
        {
            return;
        }
        var content = Grid.RectTransform;
        content.SetParent(transform.parent, false);
        content.SetSiblingIndex(transform.GetSiblingIndex());
        content.anchorMin = Rect.anchorMin;
        content.anchorMax = Rect.anchorMax;
        content.sizeDelta = Rect.sizeDelta;
        content.anchoredPosition = Rect.anchoredPosition;
        attached = false;
    }

    internal void Attach(int rows)
    {
        var content = Grid.RectTransform;
        shownRows = rows;
        Rect.SetParent(content.parent, false);
        Rect.SetSiblingIndex(content.GetSiblingIndex());
        Rect.anchorMin = content.anchorMin;
        Rect.anchorMax = content.anchorMax;
        Rect.pivot = content.pivot;
        Rect.sizeDelta = content.sizeDelta;
        Rect.anchoredPosition = content.anchoredPosition;
        var width = content.rect.width;
        content.SetParent(Rect, false);
        content.anchorMin = content.anchorMax = Rect.pivot;
        content.sizeDelta = new Vector2(width, Grid.GridHeight * Grid.tileSize.y);
        attached = true;
        PositionContent();
    }

    internal bool Contains(Vector2 screenPosition) => !attached
        || RectTransformUtility.RectangleContainsScreenPoint(Rect, screenPosition, null);

    public void OnScroll(PointerEventData eventData)
    {
        var ticks = eventData.currentInputModule.ConvertPointerEventScrollDeltaToTicks(eventData.scrollDelta);
        offset -= ticks.y * Grid.tileSize.y;
        PositionContent();
        eventData.Use();
    }

    private void PositionContent()
    {
        var extra = (Grid.GridHeight - shownRows) * Grid.tileSize.y;
        offset = Mathf.Clamp(offset, 0, extra);
        Grid.RectTransform.anchoredPosition = new Vector2(0, -extra * (1f - Rect.pivot.y) + offset);
    }
}
