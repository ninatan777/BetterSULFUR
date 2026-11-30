/*
 * ============================================================================
 * 【模块导读】敌人隐蔽状态与露西亚黑暗阶段判定（对应版本：v0.11）
 * ============================================================================
 * 负责功能：
 *   配合 CombatAndPickup.cs 中的敌人头顶血条使用，防止血条“剧透”藏起来的敌人：
 *   1. 识别潜地（Dig Dig、剧情版 Terrorbaum）、盆栽伪装（Snipa）、半透明未显形幽灵
 *      （Apparition / Poltergeist / Wraith）以及还没升出地面的 Maiden，隐藏它们的血条。
 *   2. 监听剧情版与无尽版 Boss「露西亚（Lucia）」的关灯/开灯事件，
 *      在黑暗阶段（关灯召唤眼球期间）隐藏整个战场全部敌人的血条，等眼球打完恢复灯光后再显示。
 *
 * 切入的游戏原版点位：
 *   - LuciaBossFightHelper.ToggleDarkness(bool)  （后置监听 Postfix）
 *   - LuciaBossEndlessHelper.ToggleDarkness(bool)（后置监听 Postfix）
 *   - LuciaBossFightHelper.OnBossDead()          （后置清理 Postfix）
 *
 * 【常见可调参数】
 *   本文件全部是规则判定逻辑，没有常规手调参数；
 *   血条的显示距离（35 米）、尺寸与配色请去 BetterSulfur/CombatAndPickup.cs 的 EnemyHealth 类调整。
 * ============================================================================
 */
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Units;
using PerfectRandom.Sulfur.Gameplay;

namespace BetterSulfur;

internal static class EnemyHealthVisibility
{
    // 用 Harmony FieldRef 直接读取游戏内部私有字段（等同于直接取引用，性能远高于每次反射 GetValue）：
    // - unitOpacity / unitTargetOpacity：幽灵类敌人当前的透明度与目标透明度，<= 0 表示尚未显形
    // - hasSpawned：露西亚召唤的 BlackGuildMaiden 是否已经从地下升起完成
    private static readonly AccessTools.FieldRef<Npc, float> Opacity =
        AccessTools.FieldRefAccess<Npc, float>("unitOpacity");
    private static readonly AccessTools.FieldRef<Npc, float> TargetOpacity =
        AccessTools.FieldRefAccess<Npc, float>("unitTargetOpacity");
    private static readonly AccessTools.FieldRef<BlackGuildMaiden, bool> MaidenHasSpawned =
        AccessTools.FieldRefAccess<BlackGuildMaiden, bool>("hasSpawned");

    // 记录当前正处于“关灯黑暗阶段”的露西亚 Boss 战斗控制器实例。
    // 使用 HashSet 可以同时兼容剧情版与无尽版，且天然去重。
    private static readonly HashSet<BossFightHelper> DarkLuciaFights = new();

    // 判断某个敌人当前是否处于“隐蔽/未现身”状态；返回 true 时，头顶血条会被隐藏。
    internal static bool IsConcealed(Npc npc)
    {
        // 通用隐身或隐藏模式标记
        if (npc.isInvisible || npc.HiddenMode)
        {
            return true;
        }

        // 按原版单位 ID 精准检查特定怪物的隐藏机制（核对自 SULFUR 1.0.7 程序集）
        var id = npc.unitSO.id;

        // 1. 三种幽灵怪：当前透明度或目标透明度为 0 时视为隐形状态
        if (id == UnitIds.GhostApparition || id == UnitIds.GhostPoltergeist || id == UnitIds.GhostWraith)
        {
            return Opacity(npc) <= 0f || TargetOpacity(npc) <= 0f;
        }
        // 2. 钻地怪 Dig Dig：钻在地下时不显示血条
        if (id == UnitIds.HellshrewDigga && npc.TryGetComponent<HellShrewDigga>(out var digga))
        {
            return digga.InGround;
        }
        // 3. 伪装成盆栽的狙击怪 Snipa：伪装中不显示血条
        if (id == UnitIds.HellshrewSnipa && npc.TryGetComponent<HellShrewSnipa>(out var snipa))
        {
            return snipa.IsHidden;
        }
        // 4. 剧情版树怪 Boss Terrorbaum：潜入地下时不显示血条
        if (id == UnitIds.Terrorbaum && npc.TryGetComponent<TerrorbaumBossFightHelper>(out var terrorbaum))
        {
            return terrorbaum.isUnderground;
        }
        // 5. 露西亚召唤的 BlackGuildMaiden：必须等它升出地面（hasSpawned == true）后才显示血条
        return id == UnitIds.BlackGuildMaiden && npc.TryGetComponent<BlackGuildMaiden>(out var maiden)
            && !MaidenHasSpawned(maiden);
    }

    // 检查当前战场是否存在仍处于黑暗阶段的露西亚 Boss 战。
    internal static bool IsLuciaDarknessActive()
    {
        // 防坑：玩家换图或重开时，旧的 BossFightHelper 会被 Unity 销毁（== null），先顺手清掉悬空引用
        DarkLuciaFights.RemoveWhere(fight => fight == null);
        foreach (var fight in DarkLuciaFights)
        {
            if (fight.isActiveAndEnabled)
            {
                return true;
            }
        }
        return false;
    }

    // Harmony 后置补丁：同时挂载到剧情版和无尽版露西亚的 ToggleDarkness(bool) 方法上。
    // 为什么用 TargetMethods()：两个类的关灯方法同名同参数，通过动态返回两个 MethodBase 可以复用同一段 Postfix。
    // 参数 __0 是 ToggleDarkness 的第一个参数（bool）：true 表示关灯进入黑暗阶段，false 表示恢复灯光。
    [HarmonyPatch]
    private static class LuciaLights
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(LuciaBossFightHelper), "ToggleDarkness", new[] { typeof(bool) });
            yield return AccessTools.DeclaredMethod(typeof(LuciaBossEndlessHelper), "ToggleDarkness", new[] { typeof(bool) });
        }

        private static void Postfix(BossFightHelper __instance, bool __0)
        {
            if (__0)
            {
                DarkLuciaFights.Add(__instance);
            }
            else
            {
                DarkLuciaFights.Remove(__instance);
            }
        }
    }

    // Harmony 后置补丁：兜底清理。万一剧情版露西亚在黑暗阶段被击杀而没有再次触发 ToggleDarkness(false)，
    // 在 OnBossDead 执行后立刻把它从黑暗集合移除，避免之后所有敌人的血条一直不显示。
    [HarmonyPatch(typeof(LuciaBossFightHelper), "OnBossDead")]
    private static class StoryLuciaDeath
    {
        private static void Postfix(LuciaBossFightHelper __instance) => DarkLuciaFights.Remove(__instance);
    }
}
