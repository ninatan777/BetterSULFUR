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
    // Repair kits have no weapon rank. The game's save format already round-trips their experience field.
    private static float Stored(InventoryItem kit) => -kit.stats.GetBaseAttribute(ItemAttributes.Experience);

    private static bool Apply(InventoryItem kit, InventoryItem? target)
    {
        if (!kit.IsRepairKit || !kit.OwnedByPlayer || target == null || !target.OwnedByPlayer || !target.IsRepairable)
        {
            return true;
        }
        var spentKit = Stored(kit) > 0f;
        if (!spentKit && !Plugin.Instance.ReuseKits.Value)
        {
            return true;
        }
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
        var before = target.stats.GetAttribute(ItemAttributes.Durability);
        target.ModifyDurability(available);
        var used = target.stats.GetAttribute(ItemAttributes.Durability) - before;
        if (used <= 0f)
        {
            kit.DroppedOnInvalid();
            return false;
        }
        kit.itemDefinition.PlayUseSound();
        var remaining = available - used;
        if (remaining > 0.0001f)
        {
            kit.stats.SetAttributeBaseValue(ItemAttributes.Experience, -remaining);
            kit.DroppedOnInvalid();
        }
        else
        {
            kit.GetRemovedByExternalFactor("Repair kit depleted");
        }
        return false;
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropOnOccupiedItemGridSlot))]
    private static class GridRepair
    {
        private static bool Prefix(InventoryItem __instance, GridSlot slot) => Apply(__instance, slot?.ItemInSlot);
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropOnOccupiedPaperDollSlot))]
    private static class EquippedRepair
    {
        private static bool Prefix(InventoryItem __instance, PaperdollSlot slot) => Apply(__instance, slot?.itemInSlot);
    }

    [HarmonyPatch(typeof(ItemDescription), nameof(ItemDescription.Setup), typeof(InventoryItem))]
    private static class RepairDescription
    {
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

internal static class DroppedItems
{
    private static readonly ConditionalWeakTable<Pickup, object> PlayerDrops = new();
    private static readonly object Marker = new();
    private static int playerDropDepth;

    internal static bool IsPlayerDrop(Pickup pickup) => PlayerDrops.TryGetValue(pickup, out _);

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.DropFromPlayer))]
    private static class PlayerDrop
    {
        private static void Prefix() => playerDropDepth++;
        private static void Finalizer() => playerDropDepth--;
    }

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
