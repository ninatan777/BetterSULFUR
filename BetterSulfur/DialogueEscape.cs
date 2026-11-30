/*
 * ============================================================================
 * 【模块导读】ESC 快速退出友好 NPC 对话（对应版本：v0.13）
 * ============================================================================
 * 负责功能：
 *   原版里和教堂等处的友好 NPC 聊天时，往往只能点到「再见 / 退出」选项才能结束对话。
 *   本模块让你在友好 NPC 的初始选项、剧情对白或拉尔菲快速维修报价界面按一次 ESC
 *   就能直接关闭对话，同时保留已读/已选剧情选项的浅色标记；
 *   但会自动放行 Boss 对话、敌对 NPC、原版商店/维修界面以及背包打开时的 ESC 行为。
 *
 * 切入的游戏原版点位：
 *   - DialogController.Update（前置拦截 Prefix）
 *     游戏每一帧都会在 DialogController.Update 里处理对话界面的键盘导航与按键输入。
 *
 * 【常见可调参数】
 *   本文件没有需要手调的数值常量；若想改用其他按键退出，可把第 49 行的
 *   `escapeKey` 换成 `UnityEngine.InputSystem.Keyboard` 中的其他键位属性。
 * ============================================================================
 */
using System;
using HarmonyLib;
using NodeCanvas.DialogueTrees;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Units;
using UnityEngine.InputSystem;

namespace BetterSulfur;

// Harmony 前置补丁：插队在原版 DialogController.Update() 执行之前。
// 为什么选 Update 的 Prefix：在原版还没把这一帧的按键吃掉、也没推进对话节点前，先检查是不是按了 ESC；
// 如果满足安全退出条件，就直接结束对话树并返回 false，拦截掉原版这一帧的 Update，避免多走一次选项逻辑。
[HarmonyPatch(typeof(DialogController), "Update")]
internal static class DialogueEscape
{
    // 原版 DialogController.ToggleWaitForInputIcon 是私有方法，用 Harmony 的 AccessTools
    // 提前绑定成强类型委托（比每次用反射 Invoke 更快、零 GC 分配），退出对话时用来隐藏“按任意键继续”图标。
    private static readonly Action<DialogController, bool> ToggleWaitIcon =
        AccessTools.MethodDelegate<Action<DialogController, bool>>(
            AccessTools.Method(typeof(DialogController), "ToggleWaitForInputIcon"));

    // 参数说明（Harmony 特殊注入规则）：
    //   __instance            -> 当前正在运行的原版 DialogController 实例
    //   ___currentDialogueTree -> 读取 DialogController 的私有字段 currentDialogueTree（三个下划线）
    //   ref ___InChoices       -> 按引用读写私有字段 InChoices，方便我们在结束对话前清掉选项状态
    // 返回值含义：返回 true = 放行，继续跑游戏原版逻辑；返回 false = 拦截，跳过原版这一帧的 Update。
    private static bool Prefix(DialogController __instance, DialogueTree ___currentDialogueTree, ref bool ___InChoices)
    {
        // 第一步：只在“本帧刚按下 ESC”且当前确实有正在运行、未暂停的对话树时才介入，否则直接放行。
        if (Keyboard.current?.escapeKey.wasPressedThisFrame != true || ___currentDialogueTree == null
            || !___currentDialogueTree.isRunning || ___currentDialogueTree.isPaused
            || DialogueTree.currentDialogue != ___currentDialogueTree)
        {
            return true;
        }

        // 第二步：核对全局游戏与 UI 状态，防止误伤其他界面。
        // 只有在“因为对话而暂停（LockStatePadlock.Dialog）”且不是系统暂停菜单、没打开背包、
        // 没弹出提示弹窗，且本帧没有触发关闭背包动作时，才允许 ESC 退出对话。
        // 原版商店和维修界面打开时会处于背包/服务界面的关闭流程中，所以会自动在这里放行给原版处理。
        var game = Plugin.Game;
        var ui = Plugin.UI;
        if (game == null || game.PlayerScript == null || game.PlayerScript.dialogController != __instance
            || game.gameState != GameState.Paused || !game.IsGamePausedByState(LockStatePadlock.Dialog)
            || game.IsGamePausedByState(LockStatePadlock.Paused) || ui == null
            || ui.InventoryUI.IsOpened || ui.informationDialogsActive.Count != 0
            || game.PlayerActions.Inventory.CloseInventoryAlternative.WasPerformedThisFrame()
            || game.PlayerActions.Inventory.CloseInventory.WasPerformedThisFrame())
        {
            return true;
        }

        // 第三步：核对正在交谈的对象身份，确保对方是普通 NPC 而非 Boss，且对话树确实属于这个 NPC。
        var speaker = __instance.CurrentSpeakable;
        var player = game.PlayerUnit;
        if (speaker == null || !speaker.InDialog || !(speaker.unit is Npc npc) || npc == null
            || npc.unitSO == null || npc.IsBoss || npc.dialog == null || npc.dialog.graph != ___currentDialogueTree
            || player == null || player.unitSO == null)
        {
            return true;
        }

        // 第四步：排除真正的敌对 NPC（例如开战前强制触发剧情的敌人）。
        // 为什么要同时判断双向敌对：部分平民或受保护 NPC 所在阵营存在“单向敌对”配置，
        // 只有非受保护、非平民且双方互相敌对时，才算真正的敌对对话，禁止用 ESC 跳过。
        if (!npc.IsProtectedNpc && !npc.unitSO.isCivilian && npc.IsHostileTo(player) && player.IsHostileTo(npc))
        {
            return true;
        }

        // 第五步：按安全顺序收尾并终止对话树。
        // 防坑要点：Stop() 会销毁当前选项按钮，如果先 Stop 再清导航可能操作到已销毁对象，
        // 所以必须先把 ___InChoices 置为 false 并重置选项导航，再隐藏等待图标与说话动画，最后停止对话树。
        ___InChoices = false;
        __instance.NavigateDialogOptions(0);
        ToggleWaitIcon(__instance, false);
        speaker.ToggleTalkingAnimation(false);
        ___currentDialogueTree.Stop(success: false);

        // 返回 false 拦截掉原版 DialogController.Update 的剩余逻辑，避免这一帧再次响应输入。
        return false;
    }
}
