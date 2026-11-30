/*
 * ============================================================================
 * 【模块导读】关卡转移点高亮显示（对应版本：v0.17）
 * ============================================================================
 * 负责功能：
 *   探索时按下热键（默认 P），在屏幕上高亮标记当前子关卡内所有已启用的转移目标：
 *   - 金黄色标记：子关卡黄色出口 / 跨关卡传送点（NextLevelTrigger）
 *   - 浅蓝色标记：可交互区域门与阻挡门（DoorBlocker / OpenableDoor）
 *   目标在视野内时直接贴在目标 3D 位置上；在视野外或背后时则吸附在屏幕边缘并带方向箭头，
 *   保留高低差与左右方向；默认显示 4 秒并在最后 0.6 秒平滑淡出，再次按键可刷新倒计时；
 *   换图、打开背包或暂停时自动清除标记。
 *
 * 切入的游戏原版点位：
 *   本文件不使用 Harmony 补丁，由 BetterSulfur/Plugin.cs 的 Update() 驱动扫描与计时，
 *   在 OnGUI() 中调用 Draw() 绘制图标与方向箭头。
 *
 * 【常见可调参数】
 *   1. DisplayDuration = 4f（单位：秒）：每次按 P 后高亮持续的总时长，改大看得更久。
 *   2. FadeDuration = 0.6f（单位：秒）：倒计时结束前的淡出过渡时长。
 *   3. ExitColor（默认金黄 255,208,93） / DoorColor（默认浅蓝 150,213,255）：出口与门的标记底色。
 *   4. 图标尺寸（Draw 方法第 131 行）：`Mathf.Clamp(pixelRect.height * 0.034f, 22f, 46f)`，
 *      默认占画面高度的 3.4%，并限制在 22~46 像素之间。
 * ============================================================================
 */
using System.Collections.Generic;
using System.IO;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.LevelGeneration;
using PerfectRandom.Sulfur.Core.World;
using UnityEngine;

namespace BetterSulfur;

internal sealed class TransitionMarkers
{
    private const float DisplayDuration = 4f;                            // 按下热键后的高亮持续时间（单位：秒）
    private const float FadeDuration = 0.6f;                             // 结束前渐隐淡出的时长（单位：秒）
    private static readonly Color ExitColor = new Color32(255, 208, 93, 255);  // 子关卡出口/传送点标记底色（金黄色）
    private static readonly Color DoorColor = new Color32(150, 213, 255, 255); // 可交互区域门标记底色（浅蓝色）

    // 缓存本轮扫描到的出口与门，避免在每帧 OnGUI 里反复 FindObjectsByType 造成卡顿。
    private readonly List<(NextLevelTrigger Trigger, Collider Volume)> exits = new();
    private readonly List<Interactable> doors = new();
    // 本帧已绘制标记的屏幕矩形列表，用来做重叠检测，防止同一位置的多个标记叠成一团。
    private readonly List<Rect> drawnBounds = new();
    private GameObject? player;  // 绑定当前玩家对象，一旦换图重生立刻失效清除
    private float visibleUntil;  // 高亮截止时间戳（使用 unscaledTime，不受慢动作影响）
    private Texture2D? icon;     // 内嵌资源图标 BetterSulfur.TransitionMarkers.png（对应 testing.png）

    // 由 Plugin.Update 每帧调用：处理失效清理，以及在玩家按下高亮热键时扫描场景转移点。
    internal void Update(GameManager? game, bool enabled, bool pressed)
    {
        // 第一步：功能关闭、非游玩状态（打开背包/暂停/读条转场）或玩家对象不存在时，立刻清空标记。
        if (!enabled || game == null || game.gameState != GameState.Running || game.PlayerUnit == null || game.PlayerObject == null)
        {
            Clear();
            return;
        }
        // 换图导致玩家对象更换，或倒计时结束时自动清空。
        if (player != game.PlayerObject || Time.unscaledTime >= visibleUntil)
        {
            Clear();
        }
        // 本帧没按热键、或角色正处于控制器锁定状态（过场/交互锁定）时不做新扫描。
        if (!pressed || game.PlayerControllerLocked)
        {
            return;
        }

        // 第二步：按下热键，重置缓存并重新计时（再按可刷新 4 秒）。
        Clear();
        icon ??= LoadIcon();
        player = game.PlayerObject;
        visibleUntil = Time.unscaledTime + DisplayDuration;

        // 第三步：扫描当前场景所有已启用的关卡出口触发器（NextLevelTrigger），取其第一个有效 Trigger 碰撞体作为中心。
        foreach (var exit in Object.FindObjectsByType<NextLevelTrigger>(FindObjectsSortMode.None))
        {
            if (!exit.isActiveAndEnabled)
            {
                continue;
            }
            foreach (var volume in exit.GetComponents<Collider>())
            {
                if (IsTrigger(volume))
                {
                    exits.Add((exit, volume));
                    break;
                }
            }
        }

        // 第四步：收集可交互区域门。
        // 防坑要点：长按交互门（DoorBlocker 继承自 HoldingInteractable）在等待玩家按住 F 时会把组件本身 enabled 设为 false，
        // 所以不能检查 door.enabled，而应检查整个 GameObject 在场景层级中是否激活（activeInHierarchy）。
        foreach (var door in game.doorBlockers)
        {
            if (door != null && door.gameObject.activeInHierarchy)
            {
                doors.Add(door);
            }
        }
        foreach (var door in Object.FindObjectsByType<OpenableDoor>(FindObjectsSortMode.None))
        {
            if (door.isActiveAndEnabled)
            {
                doors.Add(door);
            }
        }

        // 第五步：按距离玩家从近到远排序。
        // 为什么要排序：绘制时有防重叠检查，排在前面的（更近的、以及优先于普通门的出口）会优先保留显示。
        var origin = game.PlayerPosition;
        exits.Sort((left, right) => (left.Volume.bounds.center - origin).sqrMagnitude.CompareTo((right.Volume.bounds.center - origin).sqrMagnitude));
        doors.Sort((left, right) => (DoorPosition(left) - origin).sqrMagnitude.CompareTo((DoorPosition(right) - origin).sqrMagnitude));
    }

    // 由 Plugin.OnGUI 每帧调用：把缓存的出口与门投影到屏幕并画出标记。
    internal void Draw(GameManager? game)
    {
        var remaining = visibleUntil - Time.unscaledTime;
        if (remaining <= 0f || icon == null || player == null || game == null || game.PlayerObject != player
            || game.gameState != GameState.Running || game.PlayerUnit == null || game.currentCamera is not { } camera || camera == null)
        {
            return;
        }

        var pixelRect = camera.pixelRect;
        var center = new Vector2(pixelRect.center.x, Screen.height - pixelRect.center.y);
        // 图标基准大小：随画面高度缩放（3.4%），限制在 22~46 像素之间。
        var size = Mathf.Clamp(pixelRect.height * 0.034f, 22f, 46f);
        // 屏幕安全内边距：给边缘箭头留出 1.2 倍图标大小的余量，避免图标或箭头被屏幕边缘裁掉。
        var halfExtent = new Vector2(pixelRect.width, pixelRect.height) * 0.5f - Vector2.one * (size * 1.2f);
        if (halfExtent.x <= 0f || halfExtent.y <= 0f)
        {
            return;
        }

        // 最后 FadeDuration（0.6 秒）内平滑从 1 降到 0，其余时间保持完全不透明 1。
        var opacity = Mathf.Clamp01(remaining / FadeDuration);
        var originalColor = GUI.color;
        drawnBounds.Clear();
        // 先画金色出口，再画蓝色区域门（出口优先级更高，重叠时保留出口）。
        foreach (var (trigger, volume) in exits)
        {
            if (trigger != null && trigger.isActiveAndEnabled && volume != null && IsTrigger(volume))
            {
                DrawMarker(camera, center, halfExtent, volume.bounds.center, size, ExitColor, opacity);
            }
        }
        foreach (var door in doors)
        {
            // 实时检查 door 是否已经被打开/消耗，门打开后立刻不再显示它的蓝色标记。
            if (door != null && door.gameObject.activeInHierarchy && !door.interactionConsumed
                && (door is DoorBlocker || door.enabled) && door.CanInteract())
            {
                DrawMarker(camera, center, halfExtent, DoorPosition(door), size, DoorColor, opacity);
            }
        }
        GUI.color = originalColor;
    }

    private static bool IsTrigger(Collider volume) => volume.enabled && volume.isTrigger && volume.gameObject.activeInHierarchy;

    // 优先使用原版交互瞄准点（门把手/中心），没有时则取脚底往上 1 米处。
    private static Vector3 DoorPosition(Interactable door) => door.aimPoint != null ? door.aimPoint.position : door.transform.position + Vector3.up;

    // 绘制单个标记：防重叠检查 -> 深色描边底框 -> 彩色底块 -> (视野外时)旋转小箭头 -> 居中图标。
    private void DrawMarker(Camera camera, Vector2 center, Vector2 halfExtent, Vector3 worldPosition, float size, Color tint, float opacity)
    {
        var position = Project(camera, center, halfExtent, worldPosition, out var direction);
        // 计算本次标记连同方向箭头占用的总屏幕矩形，如果和已经画过的高优先级标记重叠就跳过。
        var bounds = CenteredRect(position, size + 4f);
        if (direction != Vector2.zero)
        {
            var arrow = position + direction * (size * 0.78f);
            bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, arrow.x - 5f), Mathf.Min(bounds.yMin, arrow.y - 5f),
                Mathf.Max(bounds.xMax, arrow.x + 5f), Mathf.Max(bounds.yMax, arrow.y + 5f));
        }
        foreach (var drawn in drawnBounds)
        {
            if (drawn.Overlaps(bounds))
            {
                return;
            }
        }
        drawnBounds.Add(bounds);

        // 1. 深色外描边，保证在亮色雪地/岩浆背景下依然清晰
        GUI.color = new Color(0.07f, 0.06f, 0.05f, opacity * 0.94f);
        GUI.DrawTexture(CenteredRect(position, size + 2f), Texture2D.whiteTexture);
        // 2. 分类主题色块（金色=出口，蓝色=门）
        tint.a = opacity;
        GUI.color = tint;
        GUI.DrawTexture(CenteredRect(position, size - 2f), Texture2D.whiteTexture);
        // 3. 当目标位于屏幕外时（direction != zero），在图标外侧旋转绘制一个指向目标的阶梯小箭头
        if (direction != Vector2.zero)
        {
            var arrow = position + direction * (size * 0.78f);
            var angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            var matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, arrow);
            GUI.DrawTexture(new Rect(arrow.x - 5f, arrow.y - 4f, 6f, 8f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(arrow.x + 1f, arrow.y - 2f, 2f, 4f), Texture2D.whiteTexture);
            GUI.matrix = matrix; // 立刻还原矩阵，防止把后续 UI 全画歪
        }
        // 4. 在色块中央叠加内嵌图标贴图
        GUI.color = new Color(1f, 1f, 1f, opacity);
        GUI.DrawTexture(CenteredRect(position, size * 0.86f), icon, ScaleMode.ScaleToFit);
    }

    // 将 3D 目标投影到 2D GUI 屏幕坐标；若超出安全边框或在摄像机背后，则吸附到屏幕边缘并返回指向方向。
    private static Vector2 Project(Camera camera, Vector2 center, Vector2 halfExtent, Vector3 worldPosition, out Vector2 direction)
    {
        var screen = camera.WorldToScreenPoint(worldPosition);
        // 转换为以屏幕中心为原点、Y 轴向下的偏移向量
        var offset = new Vector2(screen.x - center.x, Screen.height - screen.y - center.y);
        // 情况 A：目标在摄像机前方（screen.z > 0）且位于安全边框内，直接显示在目标实际投影点，不画箭头。
        if (screen.z > 0f && Mathf.Abs(offset.x) <= halfExtent.x && Mathf.Abs(offset.y) <= halfExtent.y)
        {
            direction = Vector2.zero;
            return center + offset;
        }

        // 情况 B：目标在摄像机背后（screen.z <= 0）。
        // 防坑要点：不能直接把屏幕坐标取反，那样靠近背后正中时方向会剧烈翻转；
        // 改用目标方向向量与摄像机右向量/上向量的点积，确保目标在左后方时箭头稳稳指左边、在高处时指上方。
        if (screen.z <= 0f)
        {
            var bearing = (worldPosition - camera.transform.position).normalized;
            offset = new Vector2(Vector3.Dot(bearing, camera.transform.right), -Vector3.Dot(bearing, camera.transform.up));
            if (offset.sqrMagnitude < 0.000001f)
            {
                // 目标正好在正后方死角时，默认贴在屏幕下边缘（GUI 坐标系 Y 向下增大）
                offset = Vector2.up;
            }
        }
        // 把方向向量等比拉伸/压缩到刚好贴在屏幕安全边框（halfExtent）的边缘上。
        direction = offset.normalized;
        var edge = Mathf.Max(Mathf.Abs(offset.x) / halfExtent.x, Mathf.Abs(offset.y) / halfExtent.y);
        return center + offset / edge;
    }

    private static Rect CenteredRect(Vector2 center, float size) => new(center.x - size * 0.5f, center.y - size * 0.5f, size, size);

    // 从编译进 DLL 的内嵌资源里读取 PNG 字节并生成 Texture2D（路径定义见 BetterSulfur.csproj）。
    private static Texture2D? LoadIcon()
    {
        using var stream = typeof(TransitionMarkers).Assembly.GetManifestResourceStream("BetterSulfur.TransitionMarkers.png");
        if (stream != null)
        {
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (texture.LoadImage(bytes.ToArray(), markNonReadable: true))
            {
                return texture;
            }
            Object.Destroy(texture);
        }
        Plugin.Instance.ReportError("Could not load the transition marker icon.");
        return null;
    }

    private void Clear()
    {
        player = null;
        visibleUntil = 0f;
        exits.Clear();
        doors.Clear();
    }

    // 插件卸载时释放手动创建的贴图显存。
    internal void Dispose()
    {
        if (icon != null)
        {
            Object.Destroy(icon);
        }
    }
}
