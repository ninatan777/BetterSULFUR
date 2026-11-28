using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.DataStorage;
using PerfectRandom.Sulfur.Core.UI;
using PerfectRandom.Sulfur.Core.UI.Inventory;
using PerfectRandom.Sulfur.Core.World;
using UnityEngine;

namespace BetterSulfur;

internal static class BaseStorageAccess
{
    private sealed class Session
    {
        internal readonly StorageTabBar Tabs;
        internal PlayerStash? RemoteStash;
        internal string? LastTabId;

        internal Session(InventoryUI ui)
        {
            Tabs = new StorageTabBar(ui, id => SelectTab(ui, this, id));
        }
    }

    private static readonly ConditionalWeakTable<InventoryUI, Session> Sessions = new();

    private static bool CanUseTabs(InventoryUI ui, PlayerStash? remote)
    {
        var game = Plugin.Game;
        return ui.IsOpened && ui.PlayerBackpackGrid != null
            && game != null && game.PlayerUnit != null && game.gameState != GameState.Loading
            && ui.interactableThatOpenedStash == null
            && ui.CurrentServiceStation == remote;
    }

    internal static Dictionary<string, PlayerStash> AvailableStashes(InventoryUI ui)
    {
        var available = new Dictionary<string, PlayerStash>();
        foreach (var stash in Object.FindObjectsByType<PlayerStash>(FindObjectsSortMode.None))
        {
            if (!stash.isActiveAndEnabled || !stash.TryGetComponent<StashChest>(out var chest)
                || !chest.isActiveAndEnabled || chest.interactionConsumed)
            {
                continue;
            }
            var unlock = stash.GetComponentInParent<UnlockableStorage>();
            if (unlock != null && unlock.itemBroughtToChurch != null
                && PlayerProgress.GetCheckpointReached("ItemBroughtToChurch_" + unlock.itemBroughtToChurch.name) != unlock.value)
            {
                continue;
            }

            // Several physical chests can share one grid. The registered station owns its UI.
            var id = stash.StashIdentifier;
            var grid = ui.GetStashItemGrid(id);
            if (grid != null && grid.IsPlayerStash && stash.Grid == grid
                && ui.Stashes.TryGetValue(id, out var station) && station is PlayerStash owner && owner != null
                && owner.Grid == grid)
            {
                available.TryAdd(id, owner);
            }
        }
        return available;
    }

    private static void SelectTab(InventoryUI ui, Session session, string? id)
    {
        if (!CanUseTabs(ui, session.RemoteStash) || ui.draggingItem != null
            || id == session.RemoteStash?.StashIdentifier)
        {
            return;
        }
        PlayerStash? target = null;
        if (id != null && !AvailableStashes(ui).TryGetValue(id, out target))
        {
            Refresh(ui);
            return;
        }

        ui.NavigateToBackpackGrid();
        ui.SetLockItemDescription(false);
        if (ui.showingItemDescriptionFor != null)
        {
            ui.HideInfoOnItem(ui.showingItemDescriptionFor);
        }
        ui.SetHoveredOrNavigatedInventoryItem(null);
        ui.SetHoveredItemGrid(null);
        if (session.RemoteStash != null)
        {
            ui.SetCurrentServiceStation(null);
        }
        session.LastTabId = id;
        if (target == null)
        {
            ui.SetState(UIState.Shown);
        }
        else
        {
            OpenStash(session, target);
        }
    }

    private static void OpenStash(Session session, PlayerStash stash)
    {
        // Use the native inventory page without triggering the world chest or its animation.
        session.RemoteStash = stash;
        stash.Enter();
    }

    private static void Refresh(InventoryUI ui, bool reopening = false)
    {
        Sessions.TryGetValue(ui, out var session);
        if (!CanUseTabs(ui, session?.RemoteStash) || ui.InventoryPanelRight == null)
        {
            session?.Tabs.Hide();
            return;
        }
        var available = AvailableStashes(ui);
        if (available.Count == 0 && session?.RemoteStash == null && !Plugin.Game.IsPlayerAtChurch)
        {
            session?.Tabs.Hide();
            return;
        }
        session ??= Sessions.GetValue(ui, inventory => new Session(inventory));
        if (reopening && session.RemoteStash == null && session.LastTabId is { } id)
        {
            if (available.TryGetValue(id, out var stash))
            {
                OpenStash(session, stash);
                return;
            }
            session.LastTabId = null;
        }
        session.Tabs.Show(available, session.RemoteStash?.StashIdentifier);
    }

    [HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.SetState))]
    private static class RefreshTabs
    {
        private static void Prefix(InventoryUI __instance, UIState state, out bool __state)
            => __state = state == UIState.Shown && !__instance.IsOpened;

        private static void Postfix(InventoryUI __instance, bool __state) => Refresh(__instance, __state);
    }

    [HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.CleanUpInventory))]
    private static class ResetTabForLevelChange
    {
        private static void Prefix(InventoryUI __instance)
        {
            if (Sessions.TryGetValue(__instance, out var session))
            {
                session.LastTabId = null;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryUI), "get_InStashUI")]
    private static class EnableNativeTransfers
    {
        private static void Postfix(InventoryUI __instance, ref bool __result)
        {
            if (!__result && Sessions.TryGetValue(__instance, out var session) && session.RemoteStash != null
                && __instance.CurrentServiceStation == session.RemoteStash)
            {
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.SetCurrentServiceStation))]
    private static class SaveOnSwitch
    {
        private static void Prefix(InventoryUI __instance, ServiceStation? serviceStation)
        {
            if (!Sessions.TryGetValue(__instance, out var session) || session.RemoteStash is not { } stash
                || stash == null || __instance.CurrentServiceStation != stash || serviceStation == stash)
            {
                return;
            }

            // Match PlayerStash.Exit persistence and callbacks when leaving a remote page.
            Plugin.Game.SaveStashData(stash.StashIdentifier);
            Plugin.Game.SaveInventoryData();
            if (__instance.CurrentStashIdentifier == stash.StashIdentifier)
            {
                __instance.CurrentStashIdentifier = "";
            }
            session.RemoteStash = null;
            stash.onExit?.Invoke();
        }

        private static void Postfix(InventoryUI __instance, ServiceStation? serviceStation)
        {
            if (serviceStation != null && Sessions.TryGetValue(__instance, out var session)
                && serviceStation != session.RemoteStash)
            {
                session.Tabs.Hide();
            }
        }
    }

    [HarmonyPatch(typeof(PlayerStash), nameof(PlayerStash.Exit))]
    private static class CloseRemotePage
    {
        private static bool Prefix(PlayerStash __instance)
        {
            var ui = __instance.inventoryUI;
            if (ui == null || !Sessions.TryGetValue(ui, out var session) || session.RemoteStash != __instance)
            {
                return true;
            }

            // The enclosing SetState(Hidden) handles the inventory close. There is no physical chest to close.
            ui.SetCurrentServiceStation(null);
            return false;
        }
    }
}
