/*
 * ============================================================================
 * 【模块导读】自动拾取 & 敌人头顶血条（对应版本：基础功能 / v0.11 血条优化）
 * ============================================================================
 * 负责功能：
 *   本文件包含两个战斗探索相关的核心模块：
 *   1. AutoPickup（自动拾取）：开启开关后，周期性扫描玩家周围可交互的掉落物，
 *      检查视线没有被墙体遮挡、背包/装备栏放得下（或自动消耗品），然后自动调用原版拾取逻辑。
 *   2. EnemyHealth（敌人血条）：在 3D 敌人头顶绘制屏幕空间血条与“当前 / 最大”数字，
 *      内置距离上限、墙体/遮挡层射线检测、以及配合 EnemyHealthVisibility 的隐蔽与黑暗阶段隐藏。
 *
 * 切入的游戏原版点位：
 *   - InteractionManager.ManualUpdate（后置补丁 Postfix）：挂接自动拾取扫描。
 *   - EnemyHealth.Draw() 不使用 Harmony，由 BetterSulfur/Plugin.cs 的 OnGUI() 每帧调用。
 *
 * 【常见可调参数】
 *   1. 自动拾取扫描频率（AutoPickup.Postfix 第 66 行 `0.12f`）：
 *      单位：秒，默认每 0.12 秒扫一次（约每秒 8 次）；改小响应更快，改大更省性能。
 *   2. 自动拾取半径（AutoPickup.Postfix 第 70 行 `__instance.interactionRadius`）：
 *      默认直接沿用原版交互半径；想扩大拾取范围可以把这行改成例如 `var radius = __instance.interactionRadius * 1.8f;`
 *      再求平方（或在 `radiusSquared` 上乘倍率平方，例如 `* 2.25f` 即半径扩大到 1.5 倍）。
 *   3. 敌人血条外观（EnemyHealth 顶部常量）：
 *      - `BarWidth = 72f`（血条宽，像素）
 *      - `BarHeight = 12f`（血条高，像素）
 *      - `Border = 1f`（黑边厚度，像素）
 *      - `fontSize = 14`（血量数字字号，第 203 行）
 *      - 血条最大显示距离：`35f * 35f`（第 161 行，单位：米，默认 35 米内显示）。
 * ============================================================================
 */
using System.Collections.Generic;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.World;
using UnityEngine;

namespace BetterSulfur;

// Harmony 后置补丁：插队在原版 InteractionManager.ManualUpdate() 之后。
// 为什么选这里：原版每帧都会在 ManualUpdate 里维护附近可交互物体列表 ____activeInteractables，
// 我们紧跟其后直接复用这个现成列表，不用做昂贵的全场景物理球形搜索。
[HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.ManualUpdate))]
internal static class AutoPickup
{
    private delegate bool PickupAction(InteractionManager manager, Pickup pickup);
    // 把原版私有方法 InteractionManager.ExecutePickup 绑定为委托，触发和玩家手动按 F 拾取完全一致的逻辑与音效。
    private static readonly PickupAction Execute = AccessTools.MethodDelegate<PickupAction>(
        AccessTools.DeclaredMethod(typeof(InteractionManager), "ExecutePickup"));
    private static float nextScan; // 下一次允许扫描的游戏时间戳（秒），用于节流

    // 参数 ____activeInteractables（三个下划线）是原版 InteractionManager 的私有字段：当前处于附近的可交互物列表。
    private static void Postfix(InteractionManager __instance, List<Interactable> ____activeInteractables)
    {
        // 第一步：只在自动拾取激活、游戏正常运行且冷却时间已到时执行扫描。
        var game = Plugin.Game;
        if (!Plugin.Instance.AutoPickupActive || game == null || game.gameState != GameState.Running || Time.time < nextScan)
        {
            return;
        }
        var backpack = Plugin.UI?.PlayerBackpackGrid;
        if (backpack == null)
        {
            return;
        }
        // 设置下一次扫描冷却：0.12 秒（既足够跟手，又避免每帧遍历背包空位造成卡顿）。
        nextScan = Time.time + 0.12f;

        // 第二步：准备距离判定参数。比较距离的平方（sqrMagnitude）而不是真实距离，省去开平方根运算。
        var eye = game.PlayerScript.aim.position;
        var radiusSquared = __instance.interactionRadius * __instance.interactionRadius;
        var includeOwnDrops = Plugin.Instance.PickUpOwnDrops.Value;

        // 第三步：倒序遍历附近可交互物。
        // 为什么必须倒序：ExecutePickup 成功后会调用 RemoveInteractable 把当前元素从列表删掉，
        // 倒序遍历删除元素不会导致下标错位漏扫。
        for (var i = ____activeInteractables.Count - 1; i >= 0; i--)
        {
            // 过滤掉非掉落物、已隐藏、冷却未到（刚掉出来的一瞬间）、不可交互、
            // 以及“玩家自己丢弃且未开启拾取自己丢弃物”的物品。
            if (i >= ____activeInteractables.Count || ____activeInteractables[i] is not Pickup pickup || pickup == null
                || !pickup.gameObject.activeInHierarchy || (!includeOwnDrops && DroppedItems.IsPlayerDrop(pickup))
                || Time.time < pickup.minPickupTime || !pickup.CanInteract())
            {
                continue;
            }
            // 检查是否在拾取半径内，并用 Linecast 确认玩家眼睛到物品之间没有被地形/墙壁隔开（防止隔墙偷东西）。
            var point = pickup.aimPoint != null ? pickup.aimPoint.position : pickup.transform.position;
            if ((point - eye).sqrMagnitude > radiusSquared
                || Physics.Linecast(eye, point, game.geometryOnlyLayer, QueryTriggerInteraction.Ignore))
            {
                continue;
            }
            // 跳过原版自带自动拾取的物品（例如金币/魂之类游戏本身就会吸走的），避免重复抢着捡。
            var item = pickup.ItemSO;
            if (item == null || !item.AllowedInGame || item.automaticPickup)
            {
                continue;
            }
            // 提前检查背包（原朝向 / 旋转 90°）或对应装备槽有没有空位；
            // 这样背包满的时候不会一直触发原版的“背包已满”提示音和抖动。
            var size = item.inventorySize;
            if (!item.automaticConsume && backpack.GetPossibleSpace(size, true, true).x < 0
                && backpack.GetPossibleSpace(new Vector2Int(size.y, size.x), true, true).x < 0
                && game.PlayerScript.equipmentManager.GetFreeSlotOfType(item.slotType) == InventorySlot.None)
            {
                continue;
            }
            // 全部条件满足：执行原版拾取，并在成功后立即将其移出可交互列表。
            if (Execute(__instance, pickup))
            {
                __instance.RemoveInteractable(pickup);
            }
        }
    }
}

// 敌人头顶血条渲染器：收集视野内可见敌人的屏幕坐标与血量，在 OnGUI 阶段绘制。
internal sealed class EnemyHealth
{
    private const float BarWidth = 72f;   // 血条总宽度（单位：像素）
    private const float BarHeight = 12f;  // 血条总高度（单位：像素）
    private const float Border = 1f;      // 血条外边框厚度（单位：像素）

    // 复用列表存放本帧筛选出的可见敌人数据（屏幕坐标、当前血量、最大血量），避免每帧 new List。
    private readonly List<(Vector2 Position, float Current, float Max)> visible = new();
    private GUIStyle? label;

    // 筛选本帧应该显示血条的所有敌人。
    private void CollectVisible(bool enabled)
    {
        visible.Clear();
        var game = Plugin.Game;
        // 在关闭开关、非运行态、教堂基地、安全区或露西亚黑暗阶段时，一律不显示任何敌人血条。
        if (!enabled || game == null || game.gameState != GameState.Running || game.PlayerUnit == null
            || game.IsPlayerAtChurch || game.InSafeZone || EnemyHealthVisibility.IsLuciaDarknessActive())
        {
            return;
        }
        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }
        var eye = camera.transform.position;
        // 遮挡图层同时包含地形几何体层和游戏专用的敌人视线遮挡层。
        var occluders = game.geometryOnlyLayer.value | game.enemyOcclusionLayers.value;
        foreach (var npc in game.aliveNpcs)
        {
            // 过滤掉平民、受保护 NPC、全息投影，以及非双向敌对单位。
            if (npc == null || !npc.isActiveAndEnabled || npc.Stats == null || npc.unitSO == null
                || npc.IsCivilian || npc.IsProtectedNpc || npc.isHologram
                || !npc.IsHostileTo(game.PlayerUnit) || !game.PlayerUnit.IsHostileTo(npc))
            {
                continue;
            }
            // 把 3D 世界坐标（敌人头顶上方 0.17 米处）投影成 2D 屏幕坐标。
            var head = npc.TopOfUnit();
            var top = head + Vector3.up * 0.17f;
            var screen = camera.WorldToScreenPoint(top);
            // 距离超过 35 米、不在镜头画面内，或敌人处于潜地/伪装/隐形状态时跳过。
            if ((top - eye).sqrMagnitude > 35f * 35f || !IsOnScreen(camera, screen)
                || EnemyHealthVisibility.IsConcealed(npc))
            {
                continue;
            }
            // 视线遮挡判定：只要摄像机能直视敌人的“上半身（头顶往中心偏 15%）”或“身体中心”任意一点就算可见，
            // 既能防止隔墙透视，也不会因为矮掩体挡住敌人脚部就误藏血条。
            var center = npc.center != null ? npc.center.position : npc.transform.position;
            var upperBody = Vector3.Lerp(head, center, 0.15f);
            if (!CanSeePoint(camera, eye, upperBody, occluders) && !CanSeePoint(camera, eye, center, occluders))
            {
                continue;
            }
            var current = npc.Stats.GetStatus(EntityAttributes.Status_CurrentHealth);
            var max = npc.Stats.GetAttribute(EntityAttributes.Stat_MaxHealth);
            if (current > 0f && max > 0f)
            {
                // 注意坐标系转换：WorldToScreenPoint 的 Y 轴原点在左下角，而 OnGUI 的 Y 轴原点在左上角，
                // 所以要用 Screen.height - screen.y 上下翻转一次。
                visible.Add((new Vector2(screen.x, Screen.height - screen.y), current, max));
            }
        }
    }

    // 检查投影点是否在摄像机前后裁剪面之间，且落在屏幕像素矩形内。
    private static bool IsOnScreen(Camera camera, Vector3 screenPoint) =>
        screenPoint.z >= camera.nearClipPlane && screenPoint.z <= camera.farClipPlane
        && camera.pixelRect.Contains(new Vector2(screenPoint.x, screenPoint.y));

    // 检查目标点在屏幕内，且从摄像机到目标点之间没有被遮挡层打断（忽略 Trigger 触发器碰撞体）。
    private static bool CanSeePoint(Camera camera, Vector3 eye, Vector3 target, int occluders) =>
        IsOnScreen(camera, camera.WorldToScreenPoint(target))
        && !Physics.Linecast(eye, target, occluders, QueryTriggerInteraction.Ignore);

    // 由 Plugin.OnGUI 每帧调用，绘制所有通过筛选的敌人血条。
    internal void Draw(bool enabled)
    {
        CollectVisible(enabled);
        if (visible.Count == 0)
        {
            return;
        }
        label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 };
        var color = GUI.color;
        foreach (var entry in visible)
        {
            var bar = new Rect(entry.Position.x - BarWidth * 0.5f, entry.Position.y, BarWidth, BarHeight);
            // 先画深棕黑色半透明底框，再画按血量比例缩放的红色填充条。
            GUI.color = new Color(0.08f, 0.04f, 0.03f, 0.88f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = new Color(0.88f, 0.21f, 0.15f);
            var fillWidth = (BarWidth - 2 * Border) * Mathf.Clamp01(entry.Current / entry.Max);
            GUI.DrawTexture(new Rect(bar.x + Border, bar.y + Border, fillWidth, BarHeight - 2 * Border), Texture2D.whiteTexture);

            // 在血条正上方绘制“当前血量 / 最大血量”（向上取整避免丝血显示成 0），先画 1px 偏移黑影再画白字。
            var text = $"{Mathf.CeilToInt(entry.Current)} / {Mathf.CeilToInt(entry.Max)}";
            GUI.color = Color.black;
            GUI.Label(new Rect(bar.x + 1, bar.y - 17, bar.width, 17), text, label);
            GUI.color = Color.white;
            GUI.Label(new Rect(bar.x, bar.y - 18, bar.width, 17), text, label);
        }
        GUI.color = color;
    }
}
