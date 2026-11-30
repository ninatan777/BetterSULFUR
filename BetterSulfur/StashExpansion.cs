/*
 * ============================================================================
 * 【模块导读】13 容器网格独立扩容 & 滚轮裁剪视口（对应版本：v0.11）
 * ============================================================================
 * 负责功能：
 *   1. 在教堂修理工拉尔菲的商店货架上，自动上架 11 种容器共 13 个独立网格的扩容商品
 *      （3 个武器架各占一个独立商品），图标由 StashExpansionArtwork 合成（容器图 + 蓝色扩容角标）。
 *   2. 每次右键购买花费 3000 金币，为对应容器网格向下增加 2 行（每网格最多买 100 次），
 *      各网格独立把购买次数保存在原版存档的 CHECKPOINTS 中（主储藏箱沿用旧键，保证老存档兼容）。
 *   3. 扩容后网格高度超过原版可见框时，自动套上一层可滚轮滚动的裁剪视口（StashViewport），
 *      鼠标悬停在网格上滚轮每格滚动 1 行；拉尔菲商店货架放不下 13 个商品时也会自动拉高并可滚轮浏览。
 *   4. 全程事务化防丢档：写盘失败时完整回滚检查点、容器坐标、存档数据与金币；
 *      序列化时自动过滤掉虚拟扩容商品，绝不污染原版商店存档。
 *
 * 切入的游戏原版点位：
 *   - GameManager.LoadStashData（Prefix）：加载仓库物品前先按已购次数把网格撑大（兼容旧版向上扩容存档迁移）
 *   - ServiceStation.PositionUI（Prefix + Postfix）：定位 UI 时先假装恢复原版高度排版，排完再套上 StashViewport 裁剪框
 *   - ItemGrid.GetGridPosition（Prefix）：鼠标落在裁剪视口外面时返回 (-1,-1)，防止点到被遮住的隐藏行
 *   - ShopKeeper.Enter（Postfix）：进入拉尔菲商店时动态上架未买满的扩容商品（货架不够自动扩容商店）
 *   - ShopKeeper.AddItemsFromData（Prefix）：读取商店普通商品前，先确保拉尔菲货架高度够放额外行里的普通货
 *   - InventoryItem.Use（Prefix）：右键购买扩容商品时直接拦截执行 Purchase()，不进背包
 *   - InventoryItem.OnBeginDrag / OnNavigateBeginDrag（Prefix）：禁止把扩容商品拖走
 *   - InventoryItem.get_PriceBuy（Postfix）：把扩容商品的显示买价锁定为固定 Price（不受商店折扣/加价影响）
 *   - ItemDescription.Setup（Postfix）：在扩容商品悬停卡片里追加“为 XX 增加两行”与“剩余购买次数”
 *   - InventoryItem.GetSerialized + ItemGrid.GetSerializedContents（Postfix）：打标记并在存盘时剔除虚拟商品
 *
 * 【常见可调参数】
 *   1. Price = 3000（第 53 行，单位：金币）：每次购买扩容的价格，想便宜点直接改这个数字！
 *   2. RowsPerPurchase = 2（第 54 行，单位：行数）：每次购买向下增加几行（注：下方提示文案写着“两行”，
 *      如果你改成 4 行，顺手把第 212 行和第 451 行的文案也一起改掉会更贴切）。
 *   3. MaxPurchases = 100（第 55 行，单位：次数）：单个容器网格最多可购买扩容的次数上限。
 * ============================================================================
 */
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
    private const int Price = 3000;            // 单次扩容售价（单位：金币）
    private const int RowsPerPurchase = 2;     // 每次扩容给对应容器增加的行数（单位：行）
    private const int MaxPurchases = 100;      // 单个容器网格最多可扩容次数

    // 写入原版 save.CHECKPOINTS 的持久化键前缀：
    // - 主储藏箱（id == ""）沿用旧键 `local.sulfur.betterexperience.stash-purchases=N` 兼容老存档
    // - 其余 12 个容器使用 `local.sulfur.betterexperience.stash-purchases:<id>=N` 彼此独立计数
    private const string SaveKey = "local.sulfur.betterexperience.stash-purchases";
    private const string DownwardLayout = "local.sulfur.betterexperience.stash-grows-downward";
    private const string OfferMarker = "local.sulfur.betterexperience.stash-offer";

    // 运行期生成的 13 个虚拟扩容商品定义缓存（正反两张查表，O(1) 判定某件商品对应哪个容器 ID）
    private static readonly Dictionary<string, ItemDefinition> Offers = new();
    private static readonly Dictionary<ItemDefinition, string> OfferTargets = new();
    // 弱引用缓存每个网格挂上的滚轮视口和“未扩容前的原始行数”（视口高度永远保持原版行数，超出部分靠滚轮卷动）
    private static readonly ConditionalWeakTable<ItemGrid, StashViewport> Viewports = new();
    private static readonly ConditionalWeakTable<ItemGrid, BaseSize> BaseSizes = new();

    // 绑定原版 ItemGrid / ServiceStation 私有成员，避免频繁反射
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

    // 拼接 13 个网格各自的独立扩容次数存档键（空 id 沿用旧版主储藏箱键）
    private static string PurchaseKey(string id) => id.Length == 0 ? SaveKey + "=" : SaveKey + ":" + id + "=";
    private static string StashKey(string id) => id.Length == 0 ? "Stash" : "Stash_" + id;
    private static string RemainingText(int remaining) =>
        Plugin.Text($"Purchases remaining: {remaining}", $"剩余购买次数：{remaining}");

    // 从存档的 CHECKPOINTS 字符串集合里解析指定容器网格已购买的扩容次数。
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

    // 核心购买事务：校验资格 -> 坐标平移准备 -> 扣钱 & 写检查点 -> 写盘（失败则全量回滚）-> 内存撑大网格 & 刷新界面。
    private static void Purchase(InventoryItem item, string id)
    {
        // 第一步：防误触校验，确保玩家正在拉尔菲商店里、未达上限且金币足够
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

        // 第二步：准备容器存档数据的“向下扩容”坐标平移。
        // 为什么要平移已有物品的 Y 坐标：
        //   游戏原版网格的 Row 0 在最底行！如果想让新增的 2 行出现在**最下方**（不把玩家整理好的顶部物品挤下去），
        //   就必须把现有所有物品的 Y 坐标统一加 +2，腾出底部的 Row 0 和 Row 1 作为新行！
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

        // 第三步：先扣金币并更新 CHECKPOINTS 里的购买次数记录，然后尝试落盘。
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
            // 事务失败全量回滚：撤回检查点、撤回布局标记、把容器存档坐标移回原位、退还全部金币，做到零脏数据！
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

        // 第四步：写盘成功后，立刻把内存中已经加载的该容器网格撑大 2 行（并把现有物品同步上移 2 行），再更新 UI 与提示。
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

    // 把序列化物品列表里所有未装备物品的纵坐标整体移动 delta 行。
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

    // 真正拉高一个 ItemGrid 的底层二维格子数组（slots）与 RectTransform 高度。
    // 参数 bottomRows > 0 时表示“在底部插入新行”：需要释放旧格视觉、重建全数组、把原物品整体向上搬移 bottomRows 行。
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
            // 原版第 0 行在最底下：所有旧物品坐标 y += bottomRows，视觉位置同步上移对应像素，保持它们视觉上纹丝不动。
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

    // Harmony 前置补丁：在原版 GameManager.LoadStashData 把存档物品摆进网格之前，
    // 先记录网格的原版基础行数，再按存档中已购次数提前把网格撑大，防止高行号物品加载越界丢失。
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
            // 平滑升级兼容：极早期版本的主储藏箱是“向上扩容”的；如果检测到旧存档还没打 DownwardLayout 标记、
            // 且所有旧物品都在原本基础行数内，就把它们整体平移到上方，完成无损迁移到向下扩容布局。
            if (stashIdentifier.Length == 0 && extraRows > 0 && !save.CHECKPOINTS.Contains(DownwardLayout))
            {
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

    // Harmony 前置 + 后置补丁：接管 ServiceStation.PositionUI（仓库或商店面板排版）。
    // 巧妙做法：
    //   - Prefix：先把网格临时缩回原版高度并拆下旧视口，让原版 PositionUI 按原版设计完美居中定位；
    //   - Postfix：原版排完位置后，再给超高的网格套上一层 StashViewport（RectMask2D 裁剪 + 滚轮卷动），
    //     使屏幕上看框体位置与原版一模一样，多出来的行藏在视口下方可丝滑滚动！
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
                root.GetComponent<Image>().color = Color.clear; // 透明 Image 用来接收滚轮事件（RaycastTarget）
                var behavior = root.AddComponent<StashViewport>();
                behavior.Grid = value;
                return behavior;
            });
            viewport.Attach(__state);
        }
    }

    // Harmony 前置拦截补丁：拦截 ItemGrid.GetGridPosition。
    // 为什么需要它：RectMask2D 只在视觉上裁掉视口外的格子，但原版鼠标坐标换算仍会算到被遮住的行！
    // 鼠标一旦超出视口框外，直接返回 (-1,-1) 并返回 false，杜绝“隔着边框盲点到隐藏物品”的穿模 bug。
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

    // Harmony 后置补丁：玩家每次打开拉尔菲的商店（ShopKeeper.Enter）后，
    // 检查哪几个容器还没买满上限且货架上尚未上架，自动把它们摆上货架（空位不够就临时拉高商店货架）。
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
            // 计算货架空格；如果拉尔菲满货架放不下这批扩容商品，自动向上取整增加所需行数并挂上滚轮视口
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

        // 克隆一个原版普通 ItemDefinition 作为模板，改造成 1x1、带专属合成图标、固定价格的扩容商品定义。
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
            // 每次刷新商店时按当前游戏语言更新商品名和描述，实现即时切换中英文
            offer.displayName = Plugin.Text($"{english} Expansion", $"{chinese}扩容");
            offer.description = Plugin.Text($"Adds two rows to {english}.", $"为{chinese}增加两行。");
            return offer;
        }
    }

    // Harmony 前置补丁：如果玩家往拉尔菲商店的额外扩展行里卖了普通装备，下次读回商店库存前先按最高行号撑大商店货架。
    [HarmonyPatch(typeof(ShopKeeper), "AddItemsFromData")]
    private static class GrowBeforeLoadingShopStock
    {
        private static void Prefix(ShopKeeper __instance, List<InventoryData> cachedList)
        {
            if (!RalphServices.IsRalph(__instance.Npc) || __instance.Grid == null)
            {
                return;
            }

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

    // Harmony 前置拦截补丁：右键点击使用/购买扩容商品时，不走原版“买进背包”流程，而是直接触发扩容购买并拦截原版。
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

    // Harmony 前置拦截补丁：鼠标与手柄都禁止拖拽扩容商品（只能右键直接买，不能拖到玩家背包里占格子）。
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

    // Harmony 后置补丁：强制把扩容商品的商店购买价锁定为 Price，不受商店浮动倍率或魅力饰品影响。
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

    // Harmony 后置补丁：定制扩容商品的悬浮说明卡片，展示标题、扩容行数说明及该容器独立的“剩余购买次数”。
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

        // 玩家连续右键购买扩容时，实时把悬浮卡片里“剩余购买次数”那一行减 1，不用移开鼠标重看。
        internal static void RefreshRemaining(ItemDescription description, int remaining)
        {
            if (RemainingRows.TryGetValue(description, out var row) && row != null && row.gameObject.activeInHierarchy)
            {
                row.textComp.text = RemainingText(remaining);
                LayoutRebuilder.MarkLayoutForRebuild(description.RectTransform);
            }
        }
    }

    // Harmony 后置补丁组合（防存档污染双保险）：
    // 扩容商品是我们运行期伪造的 ItemDefinition，原版数据库里根本没有它的 ID；
    // 序列化时先打上 OfferMarker 标记，然后从网格序列化列表中全部剔除，保证原版商店存档干干净净！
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

// 挂载在超长仓库/商店网格外层的裁剪滚动视口组件（实现 Unity 的 IScrollHandler 接口接收鼠标滚轮）。
public sealed class StashViewport : MonoBehaviour, IScrollHandler
{
    internal ItemGrid Grid = null!;
    private RectTransform Rect => (RectTransform)transform;
    private int shownRows; // 视口一次能看到的原版行数
    private float offset;  // 当前向下滚动的像素偏移量（0 = 最顶部）
    private bool attached;

    // 暂时把网格从视口里拆回原父节点，让原版 PositionUI 可以无干扰地重新排版。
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

    // 把裁剪视口摆在原版网格的位置与尺寸上，再把撑高后的真实网格塞进视口里作为子节点。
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

    // 供 RestrictPointerToViewport 查询：鼠标屏幕坐标是否落在可见视口矩形内。
    internal bool Contains(Vector2 screenPosition) => !attached
        || RectTransformUtility.RectangleContainsScreenPoint(Rect, screenPosition, null);

    // 鼠标放在网格上滚动滚轮：每滚动 1 格（tick），内容上下平滑移动 1 个网格行高（Grid.tileSize.y）。
    public void OnScroll(PointerEventData eventData)
    {
        var ticks = eventData.currentInputModule.ConvertPointerEventScrollDeltaToTicks(eventData.scrollDelta);
        offset -= ticks.y * Grid.tileSize.y;
        PositionContent();
        eventData.Use();
    }

    // 把 offset 钳制在 [0, 多出来的总像素高度] 之间并更新真实网格的垂直偏移。
    private void PositionContent()
    {
        var extra = (Grid.GridHeight - shownRows) * Grid.tileSize.y;
        offset = Mathf.Clamp(offset, 0, extra);
        Grid.RectTransform.anchoredPosition = new Vector2(0, -extra * (1f - Rect.pivot.y) + offset);
    }
}
