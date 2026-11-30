/*
 * ============================================================================
 * 【模块导读】维修工具剩余点数复用 & 玩家丢弃物标记（对应版本：基础功能）
 * ============================================================================
 * 负责功能：
 *   本文件包含两个与背包物品交互相关的辅助系统：
 *   1. RepairKits（维修工具复用）：
 *      原版维修工具不管装备只差 10 点还是 100 点耐久，用一次就会整个消耗掉。
 *      本模块允许按实际修补掉的耐久扣除点数，把没用完的维修点数保存在工具自身里，
 *      直到点数扣光才真正消耗掉，并在鼠标悬停的物品说明里实时显示剩余可修点数。
 *   2. DroppedItems（玩家丢弃物追踪）：
 *      记录哪些地面掉落物是“玩家自己刚从背包丢出来的”，供 CombatAndPickup.cs 的自动拾取判断
 *      ——这样没开“自动拾取自己丢弃的物品”时，你刚扔掉的垃圾不会被自动拾取瞬间又吸回包里！
 *
 * 切入的游戏原版点位：
 *   - InventoryItem.DropOnOccupiedItemGridSlot（前置拦截 Prefix）：把维修工具拖到背包内装备上
 *   - InventoryItem.DropOnOccupiedPaperDollSlot（前置拦截 Prefix）：把维修工具拖到已穿戴装备槽上
 *   - ItemDescription.Setup(InventoryItem)（后置补丁 Postfix）：改写维修工具悬浮说明里的可修点数
 *   - InventoryItem.DropFromPlayer（Prefix + Finalizer）：标记“当前正处于玩家主动丢弃流程中”
 *   - InteractionManager.SpawnPickup（后置补丁 Postfix）：把该流程中生成的地面拾取物记进弱引用表
 *
 * 【常见可调参数】
 *   本文件属于机制补丁，无常规手调数值；是否开启维修工具复用和拾取自己丢弃物，
 *   均可在游戏内「Mod 配置」直接开关。
 * ============================================================================
 */
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.UI.Inventory;
using PerfectRandom.Sulfur.Core.UI.ItemDescription;
using UnityEngine;

namespace BetterSulfur;

internal static class RepairKits
{
    // 巧妙的数据存储方案：维修工具本身没有武器等级，所以它的 Experience（经验值）属性永远用不上，
    // 但游戏原版存档格式会自动持久化每个物品的 Experience 字段！
    // 我们把剩余可修点数存成“负数”放进 Experience，既能跨重启自动存档，又不会和正数经验混淆。
    private static float Stored(InventoryItem kit) => -kit.stats.GetBaseAttribute(ItemAttributes.Experience);

    // 核心复用维修逻辑：返回 true = 放行给原版消耗整套工具；返回 false = 我们接管了本次维修，跳过原版逻辑。
    private static bool Apply(InventoryItem kit, InventoryItem? target)
    {
        // 第一步：只处理玩家自己拥有的维修工具拖到自己可维修装备上的情况。
        if (!kit.IsRepairKit || !kit.OwnedByPlayer || target == null || !target.OwnedByPlayer || !target.IsRepairable)
        {
            return true;
        }
        // 即使玩家后来关掉了“维修工具复用”开关，如果这个工具之前已经用过一半（spentKit），
        // 仍要按它的剩余点数来修，防止半残工具突然又变回满点数刷耐久。
        var spentKit = Stored(kit) > 0f;
        if (!spentKit && !Plugin.Instance.ReuseKits.Value)
        {
            return true;
        }
        // 只接管纯加耐久的维修工具；若某种特殊道具附带其他消耗效果，则交给原版处理以防遗漏副作用。
        var effects = kit.itemDefinition.valueChangeOnItemConsume;
        if (effects.Any(effect => effect.attribute != ItemAttributes.Durability || effect.value <= 0f))
        {
            return true;
        }
        var available = spentKit ? Stored(kit) : effects.Sum(effect => effect.value);
        if (available <= 0f)
        {
            return true;
        }

        // 第二步：先记录目标装备维修前的耐久，再尝试补满，用差值反推出“实际用掉了多少点”。
        var before = target.stats.GetAttribute(ItemAttributes.Durability);
        target.ModifyDurability(available);
        var used = target.stats.GetAttribute(ItemAttributes.Durability) - before;
        if (used <= 0f)
        {
            // 装备本来就是满耐久：把工具弹回原格子，不消耗任何点数，并拦截原版逻辑。
            kit.DroppedOnInvalid();
            return false;
        }

        // 第三步：播放维修音效并结算剩余点数。
        kit.itemDefinition.PlayUseSound();
        var remaining = available - used;
        // 留 0.0001f 浮点误差阈值，避免因为小数精度残留一个“剩 0.000001 点”的空壳维修包。
        if (remaining > 0.0001f)
        {
            kit.stats.SetAttributeBaseValue(ItemAttributes.Experience, -remaining);
            kit.DroppedOnInvalid(); // 还没用完，把维修工具放回拖拽前的原位
        }
        else
        {
            kit.GetRemovedByExternalFactor("Repair kit depleted"); // 点数耗尽，销毁该维修工具
        }
        return false;
    }

    // Harmony 前置补丁：拦截“把维修工具拖到背包网格里的装备上”的原版逻辑。
    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropOnOccupiedItemGridSlot))]
    private static class GridRepair
    {
        private static bool Prefix(InventoryItem __instance, GridSlot slot) => Apply(__instance, slot?.ItemInSlot);
    }

    // Harmony 前置补丁：拦截“把维修工具拖到人物装备栏（PaperDoll）已穿戴装备上”的原版逻辑。
    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropOnOccupiedPaperDollSlot))]
    private static class EquippedRepair
    {
        private static bool Prefix(InventoryItem __instance, PaperdollSlot slot) => Apply(__instance, slot?.itemInSlot);
    }

    // Harmony 后置补丁：当原版刚生成完物品悬停说明卡片（ItemDescription）后，
    // 如果这是一份用过一半的维修工具，就把说明里的原版满额维修数字替换成当前实际剩余点数。
    [HarmonyPatch(typeof(ItemDescription), nameof(ItemDescription.Setup), typeof(InventoryItem))]
    private static class RepairDescription
    {
        // 通过反射拿到原版多语言本地化模板（例如中文“修复 VALUE_X 点耐久”），这样中英文界面都能精准匹配替换。
        private static readonly System.Reflection.FieldInfo LocalizedTexts =
            AccessTools.DeclaredField(typeof(ItemDescription), "localizedTextsCache");
        private static readonly System.Reflection.FieldInfo RepairValue =
            AccessTools.Field(LocalizedTexts.FieldType, "DynamicString_RepairValue");

        private static void Postfix(InventoryItem inventoryItem, List<ItemDescriptionText> ___descriptionTextInUse)
        {
            if (!inventoryItem.IsRepairKit || Stored(inventoryItem) <= 0f)
            {
                return;
            }
            var format = RepairValue.GetValue(LocalizedTexts.GetValue(null)) as string;
            if (string.IsNullOrEmpty(format))
            {
                return;
            }
            // 用原版模板拼出“我们想显示的剩余值文案”与“原版生成的满额文案”，找到对应那一行改掉它。
            var remaining = format.Replace("VALUE_X", Stored(inventoryItem).ToString("0.##"));
            var original = new HashSet<string>(inventoryItem.itemDefinition.valueChangeOnItemConsume.Select(effect =>
                format.Replace("VALUE_X", ((int)effect.value).ToString())));
            foreach (var line in ___descriptionTextInUse.Where(line => original.Contains(line.textComp.text)))
            {
                line.textComp.text = remaining;
                break;
            }
        }
    }
}

// 玩家主动丢弃物追踪器：用来告诉 AutoPickup 哪些地上掉落物是玩家自己刚扔出来的。
internal static class DroppedItems
{
    // 弱引用表：当地上掉落物被拾取或换图销毁后，记录会自动被 GC 清理，不需要手动维护过期列表。
    private static readonly ConditionalWeakTable<Pickup, object> PlayerDrops = new();
    private static readonly object Marker = new();
    // 嵌套调用深度计数器（而不是简单的 bool），防止嵌套丢弃调用把标记提前清零。
    private static int playerDropDepth;

    internal static bool IsPlayerDrop(Pickup pickup) => PlayerDrops.TryGetValue(pickup, out _);

    // Harmony 前置 + 终结器补丁：包裹原版 InventoryItem.DropFromPlayer。
    // 为什么用 Finalizer 而不是 Postfix：万一丢弃过程中原版代码抛出异常，Finalizer 依然保证执行，
    // 绝不会让 playerDropDepth 卡在 > 0 导致之后怪物掉的战利品全被误判成“玩家丢的”。
    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropFromPlayer))]
    private static class PlayerDrop
    {
        private static void Prefix() => playerDropDepth++;
        private static void Finalizer() => playerDropDepth--;
    }

    // Harmony 后置补丁：在原版 SpawnPickup 生成好地面拾取物 __result 之后，
    // 如果此刻正处在 DropFromPlayer 调用栈内，就给它打上“玩家丢弃”标记；否则清除旧标记（兼容对象池复用）。
    [HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.SpawnPickup))]
    private static class Spawn
    {
        private static void Postfix(Pickup __result)
        {
            if (__result == null)
            {
                return;
            }
            PlayerDrops.Remove(__result);
            if (playerDropDepth > 0)
            {
                PlayerDrops.Add(__result, Marker);
            }
        }
    }
}
