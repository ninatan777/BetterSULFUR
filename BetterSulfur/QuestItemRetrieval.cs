/*
 * ============================================================================
 * 【模块导读】教堂基地自动提取仓库物品提交任务（对应版本：v0.18）
 * ============================================================================
 * 负责功能：
 *   在教堂基地点开 NPC 的「你有任务给我吗？」任务交付界面（QuestGiver）时：
 *   1. 自动扫描当前所有已解锁、归属于玩家的基地容器，跨容器凑齐当前任务所需的精确数量；
 *   2. 使用位图回溯装箱算法，在交付区网格里规划出绝对不重叠的摆放方案（支持自动旋转 90°），
 *      只有数量和交付区空间**全部够用**时才一次性提取并摆进交付区（绝不半途抽一半）；
 *   3. 仍由玩家自己决定要不要点击原版“提交”按钮；
 *   4. 如果玩家中途取消离开交付界面，还在交付区里的自动提取物品会原样归还各自原来的容器，
 *      而玩家顺手拖进自己背包里的物品则尊重玩家选择不抢回来；
 *   5. 如果玩家在没点提交的半路上触发了存盘（例如直接关游戏或切设置），写盘前快照会自动把
 *      仍在交付区或鼠标拖拽中的自动提取物品记回原容器存档，绝对不会丢装备！
 *
 * 切入的游戏原版点位：
 *   - QuestGiver.Enter()（后置补丁 Postfix）：进入任务交付界面后立刻尝试自动提取
 *   - QuestGiver.RefreshQuest()（后置补丁 Postfix）：提交完一个任务切到下一个任务时继续自动提取
 *   - QuestGiver.Exit()（Prefix + Postfix）：退出前把未提交的道具归还原容器，退出后清空本次会话
 *   - SulfurSaveState.WriteActiveToDisk（前置补丁 Prefix）：写盘前快照保护，防中途强退丢失道具
 *
 * 【常见可调参数】
 *   - 回溯装箱搜索步数上限（PlanPositions 第 204 行 `20000`）：
 *     用于防止极端不可能排下的组合拖卡对话界面；一般无需调整。
 * ============================================================================
 */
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
    // 记录单件“被自动提取到任务交付区”的物品的来源档案，用于取消归还与写盘前快照保护。
    private sealed class Transfer
    {
        internal readonly InventoryItem Item;      // 物品实例
        internal readonly string StashId;          // 来源容器的 StashIdentifier
        internal readonly ItemGrid Source;         // 来源容器网格
        internal readonly InventoryData Original;  // 提取瞬间拍下的序列化快照（记住原位置、原宽高与是否旋转）
        internal Vector2Int Destination;           // 装箱算法算出的交付区目标坐标
        internal bool Rotated;                     // 放入交付区时是否需要旋转

        internal Transfer(InventoryItem item, string stashId, ItemGrid source)
        {
            Item = item;
            StashId = stashId;
            Source = source;
            Original = item.GetSerialized();
        }
    }

    // 绑定到“当前这一次打开的任务交付对话”的会话状态。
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

    // 核心提取主流程：条件校验 -> 跨容器凑道具 -> 规划装箱位置 -> 执行搬运。
    private static void Fill(QuestGiver giver, Quest? quest)
    {
        // 第一步：只在功能开启、位于教堂基地、任务交付界面已正常打开且玩家没在拖拽物品时执行。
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
        // 清理已失效的旧会话（切换存档或旧 NPC 已销毁）
        if (session != null && (!ReferenceEquals(session.Save, SulfurSaveState.active) || session.Giver == null))
        {
            session = null;
        }
        if (session != null && session.Giver != giver)
        {
            return;
        }

        // 第二步：校验任务需求合法性，以及交付区里有没有已经被玩家放进去的无关杂物。
        // 原版提交校验器是按物品实例计数的，且不支持同一个任务里出现两条重复 ItemId 的需求。
        var requirements = quest.requirements;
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

        // 第三步：按固定顺序（容器 ID 字典序 -> 容器内从上到下、从左到右）收集所有已解锁玩家容器里的候选物品。
        // 固定顺序让提取行为完全确定、可预测，且复用 BaseStorageAccess.AvailableStashes 确保不会偷拿未解锁箱子。
        var candidates = BaseStorageAccess.AvailableStashes(ui)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Where(pair => pair.Value.Grid.IsPlayerStash && pair.Value.Grid.owner == game.PlayerUnit)
            .SelectMany(pair => pair.Value.Grid.AllItemsInGridOnly()
                .Where(item => item.Owner == game.PlayerUnit && !item.isBeingDragged && item.ContainingGrid == pair.Value.Grid)
                .OrderByDescending(item => item.gridPosition.y).ThenBy(item => item.gridPosition.x)
                .Select(item => (Item: item, StashId: pair.Key, Grid: pair.Value.Grid)))
            .ToArray();

        // 第四步：逐条核对任务需求，扣掉交付区里已有的数量，凑足缺少的件数；任何一项凑不齐就直接放弃（全有或全无）。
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

        // 第五步：先在内存里跑二维回溯装箱，确认交付区放得下全部待提取物品；放得下才真正动手搬运。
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

    // 二维回溯装箱规划器：利用 64 位无符号整数（ulong）的每一个 bit 代表交付区的一格（原版交付区为 8x4 = 32 格 <= 64）。
    // 为什么用位掩码 + 记忆化回溯：
    //   纯贪心算法遇到“大物品 + 细长物品”混搭时容易拼出碎片导致误判放不下；
    //   用 ulong 位运算判断碰撞只需一条 `(used & footprint) != 0` 指令，配合面积降序与失败状态剪枝，
    //   既能找到混合旋转的紧凑摆法，又能控制在毫秒内完成。
    private static bool PlanPositions(ItemGrid grid, List<Transfer> plan)
    {
        if ((long)grid.gridSize.x * grid.gridSize.y > 64)
        {
            return false;
        }
        // 第一步：把交付区当前已被占用的格子编码进 occupied 位图，并统计剩余空格总数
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
        // 剪枝 1：待放入物品的总占地格数 > 剩余空格数，必然无解，秒拒
        if (plan.Sum(transfer => (long)transfer.Item.InventorySize.x * transfer.Item.InventorySize.y) > freeCells)
        {
            return false;
        }
        // 启发式优化：先把面积大的物品排前面放（大块最挑位置，先放能极大减少回溯分支）
        plan.Sort((a, b) => (b.Item.InventorySize.x * b.Item.InventorySize.y)
            .CompareTo(a.Item.InventorySize.x * a.Item.InventorySize.y));
        var failed = new HashSet<(int Index, ulong Occupied)>(); // 记忆化表：记录已证明无解的“(放到第几个, 当前占位图)”状态
        var attempts = 0;
        return Place(0, occupied);

        bool Place(int index, ulong used)
        {
            if (index == plan.Count)
            {
                return true; // 所有物品全部找到合法位置！
            }
            // 剪枝 2：查重已知死胡同，且设置 20000 步硬上限，保证极端无解布局绝不卡死对话界面
            if (failed.Contains((index, used)) || ++attempts > 20000)
            {
                return false;
            }
            var transfer = plan[index];
            var size = transfer.Item.InventorySize;
            // 非正方形物品尝试 0°（原朝向）和 90°（旋转）两种朝向
            for (var rotation = 0; rotation < (size.x == size.y ? 1 : 2); rotation++)
            {
                var dimensions = rotation == 0 ? size : new Vector2Int(size.y, size.x);
                // 按视觉习惯从上排往下排（y 降序）、从左往右（x 升序）枚举放置左上角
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

    // 通用跨网格搬运（遵循“先注销旧占位 -> 再改旋转 -> 再挂新网格 -> 再设新坐标”的安全顺序）。
    private static void Move(InventoryItem item, ItemGrid destination, Vector2Int position, bool rotated)
    {
        item.UnregisterAtItemGrid();
        item.SetRotated(rotated);
        item.SetContainingGrid(destination);
        item.SetToNewGridPosition(position);
    }

    // 取消或离开任务交付界面时，把“仍然留在交付区里”的自动提取物品送回原来的容器。
    // 如果玩家在界面里顺手把某件物品拖进了自己背包，它已不在 pending 集合中，会尊重玩家决定保留在背包。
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
            // 优先放回提取时的原坐标与原朝向；万一原位被占，则在原容器里另找空位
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

    // Harmony 后置补丁：进入 NPC 任务交付界面后立刻尝试从基地仓库补齐所需道具。
    [HarmonyPatch(typeof(QuestGiver), nameof(QuestGiver.Enter), new Type[0])]
    private static class OnEnter
    {
        private static void Postfix(QuestGiver __instance, Quest? ___currentQuest) => Fill(__instance, ___currentQuest);
    }

    // Harmony 后置补丁：提交完当前任务、NPC 刷出下一个连续任务时，继续自动尝试补齐下一个任务所需道具。
    [HarmonyPatch(typeof(QuestGiver), nameof(QuestGiver.RefreshQuest))]
    private static class OnRefresh
    {
        private static void Postfix(QuestGiver __instance, Quest? ___currentQuest) => Fill(__instance, ___currentQuest);
    }

    // Harmony 前置 + 后置补丁：退出任务交付界面时，Prefix 先把未提交的道具送回原容器，Postfix 再清空会话。
    // 为什么必须在 Prefix 归还：原版 QuestGiver.Exit() 内部会把交付区剩余物品退回玩家背包（满包还会掉地上！），
    // 在 Prefix 提前把我们自动拿出来的送回仓库，就能避免满背包退出时把仓库道具吐满一地。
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

    // Harmony 前置补丁：写盘前快照保护（拦截 SulfurSaveState.WriteActiveToDisk）。
    // 为什么这里极其关键：
    //   自动提取把物品从仓库移到了临时的任务交付区（游戏原版不持久化交付区里的物品！）。
    //   如果玩家开着交付界面还没点提交，此时触发了任何写盘操作（甚至正用鼠标拖着其中一件物品时关游戏），
    //   原版仓库已经少了这件物品、而交付区又不会保存它，重启后物品就会凭空消失！
    //   本 Prefix 在写盘前一瞬间，先刷新相关仓库的序列化数据，再把“仍在交付区或鼠标拖拽中”的自动提取物品
    //   按原位置/原朝向补写回原仓库的 STASH 存档列表，并同步刷新背包与装备栏数据，做到断电级零丢物！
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
                    // 未提交的物品（仍在交付区或正被鼠标拖着）以原始坐标快照补写回原仓库存档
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
            // 同步保存当前背包、装备栏和世界资源，确保若玩家把某件提取物手动拿进了背包也不会丢失或复制
            var inventory = ui.PlayerBackpackGrid.GetSerializedContents();
            inventory.AddRange(Plugin.UI.Paperdoll.GetSerializedContents());
            active.Save.INVENTORY = inventory;
            active.Save.WORLD_RESOURCES = game.PlayerUnit.Stats.SerializedWorldResourceData();
        }
    }
}
