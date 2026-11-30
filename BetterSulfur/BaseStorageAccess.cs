/*
 * ============================================================================
 * 【模块导读】教堂基地 & 探索地图容器快速访问（对应版本：v0.16 / v0.161）
 * ============================================================================
 * 负责功能：
 *   平时按 Tab 打开背包时，如果当前地图（教堂基地或有箱子的探索地图）存在已启用且已解锁的玩家容器，
 *   就在右侧面板左边展示一排容器图标标签（由 StorageTabBar 绘制），让你不用跑到实体箱子旁边
 *   就能直接切换各个容器存取物品、拖拽或双向快捷转移；点最顶部的任务图标可切回原版任务页。
 *   同一张地图内会记住你上次打开的容器标签，切换地图后自动重置回原版任务页；
 *   如果正在和实体箱子或 NPC 商店/工坊交互，则退让给原版界面，互不干扰。
 *
 * 切入的游戏原版点位：
 *   - InventoryUI.SetState（Prefix + Postfix）：监听背包开关与状态变化，刷新或隐藏标签栏、恢复上次标签
 *   - InventoryUI.CleanUpInventory（Prefix）：换图清理背包时把“上次选中的标签”重置为 null（任务页）
 *   - InventoryUI.get_InStashUI（Postfix）：远程开箱时告诉原版“我现在处于仓库 UI 中”，从而启用原版快捷存取键
 *   - InventoryUI.SetCurrentServiceStation（Prefix + Postfix）：切离远程容器前主动写回仓库与背包数据并触发 onExit
 *   - PlayerStash.Exit（Prefix）：拦截远程关闭流程，防止原版尝试去播放“实体木箱合盖动画”导致异常
 *
 * 【常见可调参数】
 *   本文件负责状态机与补丁联动；标签栏宽度、颜色、图标清单请看 BetterSulfur/StorageTabBar.cs。
 * ============================================================================
 */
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
    // 每个 InventoryUI 实例绑定的状态会话：保存标签栏控件、当前远程打开的容器、以及本图上次选中的标签 ID。
    private sealed class Session
    {
        internal readonly StorageTabBar Tabs;
        internal PlayerStash? RemoteStash; // 当前通过标签栏远程打开的容器（null 表示停留在原版任务页）
        internal string? LastTabId;        // 同一地图内上次选中的容器 ID（null 表示任务页）

        internal Session(InventoryUI ui)
        {
            Tabs = new StorageTabBar(ui, id => SelectTab(ui, this, id));
        }
    }

    // 用弱引用表绑定到 InventoryUI，场景重建销毁旧 UI 时自动释放，不泄漏内存。
    private static readonly ConditionalWeakTable<InventoryUI, Session> Sessions = new();

    // 判断此刻是否允许显示和使用快捷容器标签栏：
    // 必须是“按 Tab 自己开的背包”（interactableThatOpenedStash == null），
    // 且右侧没有被商店、工作台、实体箱子等其他 ServiceStation 占着（CurrentServiceStation == remote）。
    private static bool CanUseTabs(InventoryUI ui, PlayerStash? remote)
    {
        var game = Plugin.Game;
        return ui.IsOpened && ui.PlayerBackpackGrid != null
            && game != null && game.PlayerUnit != null && game.gameState != GameState.Loading
            && ui.interactableThatOpenedStash == null
            && ui.CurrentServiceStation == remote;
    }

    // 扫描当前场景中“所有真实存在、已启用、已解锁、未被消耗”的玩家容器，返回「容器 ID -> 主 PlayerStash」字典。
    // 该方法也被 QuestItemRetrieval.cs（v0.18 任务自动提取）复用，确保两个功能的可用容器判定口径 100% 一致！
    internal static Dictionary<string, PlayerStash> AvailableStashes(InventoryUI ui)
    {
        var available = new Dictionary<string, PlayerStash>();
        foreach (var stash in Object.FindObjectsByType<PlayerStash>(FindObjectsSortMode.None))
        {
            // 第一步：过滤掉未激活、没挂实体箱组件 StashChest、或已被一次性消耗掉的探索容器
            if (!stash.isActiveAndEnabled || !stash.TryGetComponent<StashChest>(out var chest)
                || !chest.isActiveAndEnabled || chest.interactionConsumed)
            {
                continue;
            }
            // 第二步：检查该容器是否需要带回特定解锁道具到教堂（UnlockableStorage）；未解锁的绝不提前暴露
            var unlock = stash.GetComponentInParent<UnlockableStorage>();
            if (unlock != null && unlock.itemBroughtToChurch != null
                && PlayerProgress.GetCheckpointReached("ItemBroughtToChurch_" + unlock.itemBroughtToChurch.name) != unlock.value)
            {
                continue;
            }

            // 第三步：核对原版共享库存归属。
            // 防坑要点：探索地图和教堂里的多个实体箱可能共享同一个 StashIdentifier（同一张网格），
            // 真正掌管该网格 UI 生命周期的是注册在 ui.Stashes[id] 里的主站点 owner。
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

    // 点击左侧某个标签时的切换流程（id == null 表示切回最顶部的原版任务页）。
    private static void SelectTab(InventoryUI ui, Session session, string? id)
    {
        // 防坑：鼠标正拖着物品时禁止切换容器标签，防止拖拽中的物品失去原网格归属；点当前已选标签直接忽略。
        if (!CanUseTabs(ui, session.RemoteStash) || ui.draggingItem != null
            || id == session.RemoteStash?.StashIdentifier)
        {
            return;
        }
        PlayerStash? target = null;
        if (id != null && !AvailableStashes(ui).TryGetValue(id, out target))
        {
            // 万一该容器刚刚失效，刷新标签栏把它隐藏掉
            Refresh(ui);
            return;
        }

        // 第一步：先清理原版背包 UI 的焦点、悬浮提示框与悬停状态，避免残留旧容器物品的悬浮卡片。
        ui.NavigateToBackpackGrid();
        ui.SetLockItemDescription(false);
        if (ui.showingItemDescriptionFor != null)
        {
            ui.HideInfoOnItem(ui.showingItemDescriptionFor);
        }
        ui.SetHoveredOrNavigatedInventoryItem(null);
        ui.SetHoveredItemGrid(null);

        // 第二步：如果之前正开着另一个远程容器，先置空 CurrentServiceStation（这会触发下方 SaveOnSwitch 自动保存旧容器）。
        if (session.RemoteStash != null)
        {
            ui.SetCurrentServiceStation(null);
        }
        session.LastTabId = id;

        // 第三步：切换到目标页——任务页就恢复原版 Shown 状态，容器页就调用 OpenStash 展示该容器网格。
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
        // 标记为“远程打开”，再直接调用原版 stash.Enter() 打开网格界面，跳过世界里实体箱子的交互和开盖动画。
        session.RemoteStash = stash;
        stash.Enter();
    }

    // 刷新标签栏显示与选中高亮；reopening == true 表示玩家刚刚把关闭着的背包重新打开。
    private static void Refresh(InventoryUI ui, bool reopening = false)
    {
        Sessions.TryGetValue(ui, out var session);
        if (!CanUseTabs(ui, session?.RemoteStash) || ui.InventoryPanelRight == null)
        {
            session?.Tabs.Hide();
            return;
        }
        var available = AvailableStashes(ui);
        // 探索地图如果一个可用玩家容器都没有，就完全不显示标签栏，100% 沿用原版背包界面
        if (available.Count == 0 && session?.RemoteStash == null && !Plugin.Game.IsPlayerAtChurch)
        {
            session?.Tabs.Hide();
            return;
        }
        session ??= Sessions.GetValue(ui, inventory => new Session(inventory));

        // 同一地图内重新按 Tab 打开背包时，如果上次停留在某个可用容器标签上，自动恢复到该容器。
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

    // Harmony 前置 + 后置补丁：监听 InventoryUI.SetState。
    // Prefix 先用 __state 记下“调用前是不是从关闭变成打开（reopening）”，Postfix 再刷新标签栏或恢复上次标签。
    [HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.SetState))]
    private static class RefreshTabs
    {
        private static void Prefix(InventoryUI __instance, UIState state, out bool __state)
            => __state = state == UIState.Shown && !__instance.IsOpened;

        private static void Postfix(InventoryUI __instance, bool __state) => Refresh(__instance, __state);
    }

    // Harmony 前置补丁：换图时原版会调用 CleanUpInventory，我们趁机清掉 LastTabId，
    // 这样进入新地图或从洞穴回到教堂后，第一次按 Tab 总是干净地从任务页开始。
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

    // Harmony 后置补丁：修改只读属性 InventoryUI.InStashUI 的返回值。
    // 为什么需要它：原版只有在“通过实体箱子打开仓库”时 InStashUI 才返回 true，才允许 Shift/Ctrl+点击双向快速转移；
    // 我们远程打开容器时顺手把 __result 改成 true，原版的所有快捷存取、音效、排序逻辑就自动全部生效！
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

    // Harmony 前置 + 后置补丁：监听当前右侧服务站切换（InventoryUI.SetCurrentServiceStation）。
    // - Prefix：离开当前远程容器前，模拟原版 PlayerStash.Exit 做的全部落盘工作（保存仓库与背包、清 ID、触发 onExit）。
    // - Postfix：如果切进了 NPC 商店/工作台等非远程容器服务站，立刻把标签栏隐藏，避免挡住商店 UI。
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

            // 与原版退出实体箱子保持完全一致的持久化流程，确保刚刚放进去的物品立刻写入存档状态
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

    // Harmony 前置拦截补丁：拦截原版 PlayerStash.Exit()。
    // 为什么返回 false：当玩家按 Tab/ESC 关闭我们远程打开的容器时，外面已经在走 SetState(Hidden) 关闭背包了，
    // 而且我们根本没打开世界里的实体箱子；如果放行原版 Exit()，它会试图操作实体箱子并重复关 UI。
    // 我们只需置空 ServiceStation（触发上面的 SaveOnSwitch 保存数据）然后返回 false 即可安全退出。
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

            ui.SetCurrentServiceStation(null);
            return false;
        }
    }
}
