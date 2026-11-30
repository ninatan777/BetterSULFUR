/*
 * ============================================================================
 * 【模块导读】水下氧气槽 HUD 显示（对应版本：v0.15）
 * ============================================================================
 * 负责功能：
 *   当玩家潜入水下（player.isSubmerged）时，在屏幕底部中央靠下的位置绘制一条氧气进度条
 *   以及上方的一位小数剩余秒数；氧气越少条越短且颜色从蓝色渐变到红色；
 *   氧气彻底耗尽时显示红色空框、居中红色感叹号，且秒数固定为 0.0；离开水面后自动隐藏。
 *
 * 切入的游戏原版点位：
 *   本文件不使用 Harmony 补丁，而是纯 Unity IMGUI（OnGUI）绘制组件：
 *   由 BetterSulfur/Plugin.cs 的 OnGUI() 每一帧调用 OxygenHud.Draw()，
 *   直接读取游戏原版 PlayerUnit.isSubmerged 与 Stats 中的肺部空气属性。
 *
 * 【常见可调参数】
 *   1. FullColor / EmptyColor / FrameColor / TrackColor（下方 4 个颜色常量）：
 *      控制满氧蓝色、低氧/耗尽红色、边框色和深色底槽颜色（RGBA 0~255）。
 *   2. 屏幕位置（Draw 方法内的 `Screen.height * 0.89f`）：
 *      当前位于屏幕顶部往下 89%（即距离底部 11%）；改小会往上移，改大会往下移。
 *   3. 氧气槽尺寸（`300f * scale` 宽、`28f * scale` 高，基准分辨率 1080p）：
 *      想把条做宽/做细直接改这两个基准像素值即可，会自动按屏幕高度等比缩放。
 *   4. 秒数字号（`22f * scale`）：控制进度条上方剩余秒数文字的大小。
 * ============================================================================
 */
using System.Globalization;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using UnityEngine;

namespace BetterSulfur;

internal sealed class OxygenHud
{
    // 氧气槽配色（Color32 四个参数依次是 红R、绿G、蓝B、透明度A，范围 0~255）
    private static readonly Color FullColor = new Color32(64, 174, 255, 255);    // 满氧时的亮蓝色
    private static readonly Color EmptyColor = new Color32(255, 67, 67, 255);    // 低氧渐变终点 & 耗尽警示红
    private static readonly Color FrameColor = new Color32(204, 222, 237, 255);  // 正常状态下的浅灰蓝外框
    private static readonly Color TrackColor = new Color32(14, 18, 25, 230);     // 氧气条背后的半透明深色底槽

    // 复用 GUIContent 与 GUIStyle，并缓存“上一次显示的 0.1 秒整数”，
    // 避免 OnGUI 每秒调用上百次时频繁拼接字符串产生垃圾内存（GC 抖动）。
    private readonly GUIContent secondsContent = new();
    private GUIStyle? secondsStyle;
    private int displayedTenths = -1;

    // 由 Plugin.OnGUI 每帧调用；返回本次实际绘制的总屏幕区域（方便未来做避让或测试检查），
    // 不在水下或非运行状态时返回 null。
    internal Rect? Draw()
    {
        // 第一步：只在正常游玩中（非主菜单、非暂停）且玩家存活、正处于水下时才绘制。
        var game = Plugin.Game;
        if (game == null || game.gameState != GameState.Running)
        {
            return null;
        }

        var player = game.PlayerUnit;
        if (player == null || !player.IsAlive || !player.isSubmerged || player.Stats == null)
        {
            return null;
        }

        // 第二步：从原版属性系统读取当前肺部剩余空气（单位：秒）和最大肺活量（单位：秒）。
        var remaining = Mathf.Max(0f, player.Stats.GetStatus(EntityAttributes.Status_AirInLungs));
        var capacity = player.Stats.GetAttribute(EntityAttributes.Stat_LungCapacity);
        var fraction = capacity > 0f ? Mathf.Clamp01(remaining / capacity) : 0f; // 0~1 的填充比例
        var depleted = remaining <= 0f;

        // 第三步：按当前屏幕高度相对 1080p 计算等比缩放系数（限制在 0.65x ~ 2.0x，防止超宽/小窗变形）。
        var scale = Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f);
        var width = Mathf.Min(300f * scale, Screen.width * 0.8f); // 基准宽 300px，最宽不超过屏幕 80%
        var height = 28f * scale;                                  // 基准高 28px
        // 水平居中，垂直中心位于屏幕 89% 处（距离底边 11%）；想调上下位置改 0.89f 即可。
        var frame = new Rect((Screen.width - width) * 0.5f, Screen.height * 0.89f - height * 0.5f, width, height);
        var border = Mathf.Max(1f, Mathf.Round(2f * scale));       // 外框线宽（1080p 下为 2px）
        var track = new Rect(frame.x + border, frame.y + border, frame.width - 2f * border, frame.height - 2f * border);

        // 第四步：先画外框与底槽，再按是否缺氧画不同内容。
        // 注意保存并在末尾还原 GUI.color，防止把 Unity 后续其他 IMGUI 界面染成奇怪的颜色。
        var originalColor = GUI.color;
        DrawRect(frame, depleted ? EmptyColor : FrameColor);
        DrawRect(track, TrackColor);

        if (depleted)
        {
            // 氧气耗尽状态：不画填充条，而是在空槽正中央用两个小矩形拼出醒目的红色感叹号“!”
            DrawRect(new Rect(frame.center.x - 2f * scale, frame.center.y - 9f * scale, 4f * scale, 12f * scale), EmptyColor);
            DrawRect(new Rect(frame.center.x - 2f * scale, frame.center.y + 5f * scale, 4f * scale, 4f * scale), EmptyColor);
        }
        else
        {
            // 正常倒计时状态：从左到右按剩余比例绘制填充条（随消耗从右向左缩短），并用 Color.Lerp 从蓝平滑过渡到红。
            var fill = new Rect(track.x, track.y, track.width * fraction, track.height);
            DrawRect(fill, Color.Lerp(EmptyColor, FullColor, fraction));
        }

        // 第五步：格式化剩余秒数（保留 1 位小数）。
        // 为什么用 CeilToInt（向上取整）而不是普通四舍五入：
        // 如果只剩 0.03 秒还四舍五入成 "0.0"，玩家会误以为已经耗尽；向上取整让最后一点正值显示为 "0.1"，
        // 只有真正归零（remaining == 0）时才显示 "0.0"，和上面的红色感叹号严格同步。
        var tenths = Mathf.CeilToInt(remaining * 10f);
        if (tenths != displayedTenths)
        {
            displayedTenths = tenths;
            secondsContent.text = (tenths / 10f).ToString("F1", CultureInfo.InvariantCulture);
        }

        // 惰性初始化文字样式（GUI.skin 只能在 OnGUI 内部访问，不能放构造函数里）。
        secondsStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = UnityEngine.FontStyle.Bold,
            padding = new RectOffset(),
            normal = { textColor = Color.white }
        };
        secondsStyle.fontSize = Mathf.RoundToInt(22f * scale); // 秒数字号，1080p 下为 22px
        var label = new Rect(frame.x, frame.yMin - 28f * scale, frame.width, 26f * scale);

        // 先往右下方偏移 1*scale 像素画一层黑色文字当阴影，再在原位画白色正文，保证水下亮暗背景都能看清。
        GUI.color = Color.black;
        GUI.Label(new Rect(label.x + scale, label.y + scale, label.width, label.height), secondsContent, secondsStyle);
        GUI.color = Color.white;
        GUI.Label(label, secondsContent, secondsStyle);
        GUI.color = originalColor;

        return Rect.MinMaxRect(frame.xMin, label.yMin, frame.xMax, frame.yMax);
    }

    // 用 Unity 自带的 1x1 纯白贴图搭配 GUI.color，画出任意颜色的纯色矩形。
    private static void DrawRect(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
    }
}
