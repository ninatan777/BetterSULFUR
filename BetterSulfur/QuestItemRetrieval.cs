using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Gameplay;
using UnityEngine;

namespace BetterSulfur;

internal static class QuestItemRetrieval
{
    private sealed class Transfer
    {
        internal readonly InventoryItem Item;
        internal readonly string StashId;
        internal readonly ItemGrid Source;
        internal readonly InventoryData Original;
        internal Vector2Int Destination;
        internal bool Rotated;

        internal Transfer(InventoryItem item, string stashId, ItemGrid source)
        {
            Item = item;
            StashId = stashId;
            Source = source;
            Original = item.GetSerialized();
        }
    }

    private sealed class Session
    {
        internal readonly QuestGiver Giver;
        internal readonly SulfurSaveState Save;
        internal readonly List<Transfer> Transfers = new();

        internal Session(QuestGiver giver)
        {
            Giver = giver;
            Save = SulfurSaveState.active;
        }
    }

    private static Session? session;

    private static void Fill(QuestGiver giver, Quest? quest)
    {
        var game = Plugin.Game;
        var ui = giver.inventoryUI;
        var grid = giver.Grid;
        if (!Plugin.Instance.AutoQuestItems.Value || game == null || !game.IsPlayerAtChurch
            || game.gameState == GameState.Loading || SulfurSaveState.active == null
            || ui == null || !ui.IsOpened || ui.CurrentServiceStation != giver || ui.draggingItem != null
            || grid == null || grid.slots == null || quest?.requirements == null || quest.requirements.Count == 0)
        {
            return;
        }
        if (session != null && (!ReferenceEquals(session.Save, SulfurSaveState.active) || session.Giver == null))
        {
            session = null;
        }
        if (session != null && session.Giver != giver)
        {
            return;
        }

        var requirements = quest.requirements;
        // The native validator counts item instances, and cannot satisfy duplicate requirement IDs.
        if (requirements.Any(r => r.quantity <= 0 || r.ItemId == ItemId.None)
            || requirements.Select(r => r.ItemId).Distinct().Count() != requirements.Count)
        {
            return;
        }
        var present = grid.AllItemsInGridOnly();
        if (present.Any(item => !requirements.Any(r => r.ItemId == item.itemDefinition.id)))
        {
            return;
        }
        var candidates = BaseStorageAccess.AvailableStashes(ui)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Where(pair => pair.Value.Grid.IsPlayerStash && pair.Value.Grid.owner == game.PlayerUnit)
            .SelectMany(pair => pair.Value.Grid.AllItemsInGridOnly()
                .Where(item => item.Owner == game.PlayerUnit && !item.isBeingDragged && item.ContainingGrid == pair.Value.Grid)
                .OrderByDescending(item => item.gridPosition.y).ThenBy(item => item.gridPosition.x)
                .Select(item => (Item: item, StashId: pair.Key, Grid: pair.Value.Grid)))
            .ToArray();
        var plan = new List<Transfer>();
        foreach (var requirement in requirements)
        {
            var missing = requirement.quantity - present.Count(item => item.itemDefinition.id == requirement.ItemId);
            if (missing < 0)
            {
                return;
            }
            var matches = candidates.Where(candidate => candidate.Item.itemDefinition.id == requirement.ItemId)
                .Take(missing).ToArray();
            if (matches.Length != missing)
            {
                return;
            }
            plan.AddRange(matches.Select(candidate => new Transfer(candidate.Item, candidate.StashId, candidate.Grid)));
        }
        if (plan.Count == 0 || !PlanPositions(grid, plan))
        {
            return;
        }

        session ??= new Session(giver);
        foreach (var transfer in plan)
        {
            session.Transfers.Add(transfer);
            Move(transfer.Item, grid, transfer.Destination, transfer.Rotated);
        }
        ui.UpdateNavigationItemHovered();
    }

    private static bool PlanPositions(ItemGrid grid, List<Transfer> plan)
    {
        if ((long)grid.gridSize.x * grid.gridSize.y > 64)
        {
            return false;
        }
        ulong occupied = 0;
        var freeCells = 0;
        for (var x = 0; x < grid.gridSize.x; x++)
        {
            for (var y = 0; y < grid.gridSize.y; y++)
            {
                if (grid.GetSlotAt(x, y)?.ItemInSlot != null)
                {
                    occupied |= 1UL << (y * grid.gridSize.x + x);
                }
                else
                {
                    freeCells++;
                }
            }
        }
        if (plan.Sum(transfer => (long)transfer.Item.InventorySize.x * transfer.Item.InventorySize.y) > freeCells)
        {
            return false;
        }
        plan.Sort((a, b) => (b.Item.InventorySize.x * b.Item.InventorySize.y)
            .CompareTo(a.Item.InventorySize.x * a.Item.InventorySize.y));
        var failed = new HashSet<(int Index, ulong Occupied)>();
        var attempts = 0;
        return Place(0, occupied);

        bool Place(int index, ulong used)
        {
            if (index == plan.Count)
            {
                return true;
            }
            // The native grid is 8 x 4. Bound backtracking so an impossible layout cannot stall dialogue.
            if (failed.Contains((index, used)) || ++attempts > 20000)
            {
                return false;
            }
            var transfer = plan[index];
            var size = transfer.Item.InventorySize;
            for (var rotation = 0; rotation < (size.x == size.y ? 1 : 2); rotation++)
            {
                var dimensions = rotation == 0 ? size : new Vector2Int(size.y, size.x);
                for (var y = grid.gridSize.y - dimensions.y; y >= 0; y--)
                {
                    for (var x = 0; x <= grid.gridSize.x - dimensions.x; x++)
                    {
                        ulong footprint = 0;
                        for (var dx = 0; dx < dimensions.x; dx++)
                        {
                            for (var dy = 0; dy < dimensions.y; dy++)
                            {
                                footprint |= 1UL << ((y + dy) * grid.gridSize.x + x + dx);
                            }
                        }
                        if ((used & footprint) != 0 || !Place(index + 1, used | footprint))
                        {
                            continue;
                        }
                        transfer.Destination = new Vector2Int(x, y);
                        transfer.Rotated = rotation == 0 ? transfer.Item.IsRotated : !transfer.Item.IsRotated;
                        return true;
                    }
                }
            }
            failed.Add((index, used));
            return false;
        }
    }

    private static void Move(InventoryItem item, ItemGrid destination, Vector2Int position, bool rotated)
    {
        item.UnregisterAtItemGrid();
        item.SetRotated(rotated);
        item.SetContainingGrid(destination);
        item.SetToNewGridPosition(position);
    }

    private static void ReturnPending(QuestGiver giver)
    {
        if (session == null || session.Giver != giver || !ReferenceEquals(session.Save, SulfurSaveState.active))
        {
            return;
        }
        var pending = new HashSet<InventoryItem>(giver.Grid.AllItemsInGridOnly());
        foreach (var transfer in session.Transfers)
        {
            if (transfer.Item == null || transfer.Source == null || !pending.Contains(transfer.Item))
            {
                continue;
            }
            var original = transfer.Original;
            var position = new Vector2Int(original.position[0], original.position[1]);
            var size = new Vector2Int(original.xSize, original.ySize);
            if (!transfer.Source.HasRoomFor(position, size))
            {
                position = transfer.Source.GetPossibleSpace(size);
            }
            if (position.x >= 0)
            {
                Move(transfer.Item, transfer.Source, position, original.rotated);
            }
        }
    }

    [HarmonyPatch(typeof(QuestGiver), nameof(QuestGiver.Enter), new Type[0])]
    private static class OnEnter
    {
        private static void Postfix(QuestGiver __instance, Quest? ___currentQuest) => Fill(__instance, ___currentQuest);
    }

    [HarmonyPatch(typeof(QuestGiver), nameof(QuestGiver.RefreshQuest))]
    private static class OnRefresh
    {
        private static void Postfix(QuestGiver __instance, Quest? ___currentQuest) => Fill(__instance, ___currentQuest);
    }

    [HarmonyPatch(typeof(QuestGiver), nameof(QuestGiver.Exit))]
    private static class OnExit
    {
        private static void Prefix(QuestGiver __instance) => ReturnPending(__instance);

        private static void Postfix(QuestGiver __instance)
        {
            if (session?.Giver == __instance)
            {
                session = null;
            }
        }
    }

    [HarmonyPatch(typeof(SulfurSaveState), nameof(SulfurSaveState.WriteActiveToDisk))]
    private static class SaveTransfers
    {
        private static void Prefix()
        {
            var active = session;
            var game = Plugin.Game;
            if (active == null || !ReferenceEquals(active.Save, SulfurSaveState.active)
                || active.Giver == null || game == null || game.PlayerUnit == null)
            {
                return;
            }
            var ui = active.Giver.inventoryUI;
            if (ui == null || active.Giver.Grid == null || ui.PlayerBackpackGrid == null)
            {
                return;
            }
            var pending = new HashSet<InventoryItem>(active.Giver.Grid.AllItemsInGridOnly());
            foreach (var group in active.Transfers.GroupBy(transfer => transfer.StashId))
            {
                if (group.First().Source == null || ui.GetStashItemGrid(group.Key) != group.First().Source)
                {
                    continue;
                }
                game.SaveStashData(group.Key);
                var key = "Stash" + (group.Key.Length == 0 ? "" : "_" + group.Key);
                foreach (var transfer in group)
                {
                    // An unconfirmed item remains recoverable in its source if the game stops in this UI.
                    if (transfer.Item != null && (pending.Contains(transfer.Item) || ui.draggingItem == transfer.Item))
                    {
                        var data = transfer.Item.GetSerialized();
                        data.position = (int[])transfer.Original.position.Clone();
                        data.xSize = transfer.Original.xSize;
                        data.ySize = transfer.Original.ySize;
                        data.rotated = transfer.Original.rotated;
                        active.Save.STASH[key].list.Add(data);
                    }
                }
            }
            var inventory = ui.PlayerBackpackGrid.GetSerializedContents();
            inventory.AddRange(Plugin.UI.Paperdoll.GetSerializedContents());
            active.Save.INVENTORY = inventory;
            active.Save.WORLD_RESOURCES = game.PlayerUnit.Stats.SerializedWorldResourceData();
        }
    }
}
