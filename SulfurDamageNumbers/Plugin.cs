/*
 * ============================================================================
 * 【模块导读】独立插件：伤害飘字显示（SulfurDamageNumbers v1.3.2 / v0.11 配色字号优化）
 * ============================================================================
 * 负责功能：
 *   玩家攻击敌人时，在命中位置附近弹出带阴影的飘字伤害数字并向上淡出：
 *   1. 区分 14 种元素/特殊伤害类型（电、爆、火、冰、圣、物理、毒、惩戒、暗影、窒息、水、献祭、黑暗、流血）
 *      与普通白字伤害；
 *   2. 暴击时字号固定放大为 115%，属性暴击额外在末尾加上金黄色感叹号 `!`；
 *      非暴击的属性附伤字号固定缩小为 85%，避免枪油/附魔小字抢走主伤害的视觉焦点；
 *   3. 内置“镜头平面防重叠排布算法”，霰弹枪一枪多弹片命中时自动错开，不挤成一团；
 *   4. 软依赖配置总台 SulfurModConfig：装了总台就能在游戏「选项 -> Mod 配置」里实时拉滑块改大小/时长/上浮速度/散开距离，
 *      没装总台也能照常独立运行（读 BepInEx 配置文件）。
 *
 * 切入的游戏原版点位：
 *   - Unit.ReceiveDamage(float, DamageSourceData, Hitmesh.Data, Vector3?)（手动挂接 Prefix）
 *     当任意 NPC 即将受击时，给该 NPC 订阅一次原版事件 `unit.onDamageRecieved`，
 *     真正扣完血并算完抗性/暴击后，再由事件回调 ShowDamage 弹出最终实际伤害数字。
 *
 * 【常见可调参数】
 *   1. 基础字号滑块范围：`MinimumFontSize = 8`、`MaximumFontSize = 160`（单位：像素，默认基础字号 26，第 97 行）。
 *   2. 固定字号倍率（第 65~67 行）：
 *      - `NormalSizePercent = 100`（普通伤害 100%）
 *      - `TypedDamageSizePercent = 85`（属性/元素附伤 85%）
 *      - `CriticalSizePercent = 115`（暴击优先 115%）
 *   3. 暴击纯白转金黄配色与感叹号：`CriticalColor`（第 69 行，RGB 0~1）、`CriticalMarker`（第 70 行，默认 `"!"`）。
 *   4. 14 种属性颜色色号表：`GetDamageAppearance` 方法内（第 315~328 行，`Color32(R, G, B, 255)`），改配色直接改这里！
 *   5. 散开距离滑块范围：`MinimumHitSpread = 0.1f`、`MaximumHitSpread = 3f`（单位：米），
 *      同屏最多同时显示数字上限：`ActiveNumbers.Count > 80`（第 303 行）。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Bootstrap;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.Units;
using SulfurModConfig;
using UnityEngine;

namespace SulfurDamageNumbers;

// 注意 DependencyFlags.SoftDependency（软依赖）：
// 如果玩家装了 SulfurModConfig，BepInEx 会确保先加载总台；即使没装总台，本插件也不会报错，照常启动。
[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInProcess("Sulfur.exe")]
[BepInDependency(ModConfigGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "local.sulfur.damagenumbers";
    public const string PluginName = "SULFUR Damage Numbers";
    public const string PluginVersion = "1.3.2";
    private const string ModConfigGuid = "local.sulfur.modconfig";

    // ====== 常见可调常量（字号范围、散开距离范围、防重叠尝试次数、三种字号倍率） ======
    private const int MinimumFontSize = 8;           // 菜单滑块允许的最小基础字号（像素）
    private const int MaximumFontSize = 160;         // 菜单滑块允许的最大基础字号（像素）
    private const float MinimumHitSpread = 0.1f;     // 命中散开最小距离（世界坐标米）
    private const float MaximumHitSpread = 3f;       // 命中散开最大距离（世界坐标米）
    private const int PositionAttempts = 16;         // 每个数字寻找不重叠位置的最多随机尝试次数
    private const int NormalSizePercent = 100;       // 普通白字伤害字号百分比（100%）
    private const int TypedDamageSizePercent = 85;   // 属性/元素附伤字号百分比（85%）
    private const int CriticalSizePercent = 115;     // 暴击伤害字号百分比（115%，优先级高于属性缩小）

    private static readonly Color CriticalColor = new(1f, 0.86f, 0.38f); // 普通暴击数字与属性暴击 `!` 的亮金黄色
    private static readonly GUIContent CriticalMarker = new("!");         // 属性暴击末尾追加的标记符号

    // 弱引用表：记录每个 NPC 是否已经订阅过 onDamageRecieved 事件；NPC 死亡被销毁后自动回收，不泄漏内存。
    private static readonly ConditionalWeakTable<Unit, DamageReceiptListener> DamageListeners = new();
    // 当前正在屏幕上漂浮的所有伤害数字队列
    private static readonly List<DamageNumber> ActiveNumbers = new();
    private static Plugin? instance;

    // BepInEx 持久化配置项与对应的运行期缓存（避免在 OnGUI 热点循环里反复读取 ConfigEntry 属性）
    private ConfigEntry<int> fontSize = null!;
    private ConfigEntry<bool> showDamageNumbers = null!;
    private ConfigEntry<float> lifetime = null!;
    private ConfigEntry<float> riseSpeed = null!;
    private ConfigEntry<float> hitSpread = null!;
    private IDisposable? menuRegistration;
    private int activeFontSize;
    private bool activeDamageNumbers;
    private float activeLifetime;
    private float activeRiseSpeed;
    private float activeHitSpread;
    private Harmony? harmony;
    private GUIStyle? textStyle;

    private void Awake()
    {
        // 第一步：绑定 5 项持久化配置及各自的合法范围
        showDamageNumbers = Config.Bind("Damage Numbers", "Enabled", true);
        fontSize = Config.Bind("Damage Numbers", "Font Size", 26,
            new ConfigDescription("Screen-space font size for damage numbers.", new AcceptableValueRange<int>(MinimumFontSize, MaximumFontSize)));
        lifetime = Config.Bind("Damage Numbers", "Lifetime Seconds", 0.9f,
            new ConfigDescription("How long each number stays visible.", new AcceptableValueRange<float>(0.25f, 3f)));
        riseSpeed = Config.Bind("Damage Numbers", "Rise Speed", 0.75f,
            new ConfigDescription("World-space rise speed in units per second.", new AcceptableValueRange<float>(0.1f, 3f)));
        hitSpread = Config.Bind("Damage Numbers", "Hit Spread", 0.7f,
            new ConfigDescription("Maximum random distance from the hit point, in world units.", new AcceptableValueRange<float>(MinimumHitSpread, MaximumHitSpread)));

        // 第二步：先用反射检查目标方法 Unit.ReceiveDamage 和事件字段 onDamageRecieved 签名是否仍与当前游戏版本匹配；
        // 这样未来游戏大更新改名时只会安全打印警告并跳过，不会让整个游戏崩溃。
        var receiveDamage = AccessTools.Method(typeof(Unit), "ReceiveDamage", new[]
        {
            typeof(float),
            typeof(DamageSourceData),
            typeof(Hitmesh.Data),
            typeof(Vector3?)
        });
        var damageReceived = AccessTools.DeclaredField(typeof(Unit), "onDamageRecieved");
        if (receiveDamage == null || receiveDamage.ReturnType != typeof(bool)
            || damageReceived == null || damageReceived.FieldType != typeof(Unit.OnDamageRecieved))
        {
            Logger.LogWarning("The damage event has changed. Damage numbers were not enabled.");
            return;
        }

        // 第三步：手动给 Unit.ReceiveDamage 挂上 Prefix 补丁 WatchNpcDamage
        instance = this;
        harmony = new Harmony(PluginGuid);
        harmony.Patch(receiveDamage, prefix: new HarmonyMethod(typeof(Plugin), nameof(WatchNpcDamage)));
        ReloadOptions();

        // 第四步：仅当配置总台插件已加载时才调用 RegisterOptions() 注册可视化滑块菜单
        if (Chainloader.PluginInfos.ContainsKey(ModConfigGuid))
        {
            RegisterOptions();
        }
        Logger.LogInfo("Watching enemy damage events for floating damage numbers.");
    }

    // 防坑要点：[MethodImpl(MethodImplOptions.NoInlining)] 禁止 JIT 编译器把这个方法内联到 Awake() 里！
    // 因为本方法内部引用了 SulfurModConfig 的类型，如果内联进 Awake()，在没装 SulfurModConfig 时
    // 刚进入 Awake() 就会因找不到 SulfurModConfig.dll 而抛 FileNotFoundException。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RegisterOptions()
    {
        menuRegistration = ModConfigMenu.Register(this, new ModConfigLabel("Damage Numbers", "伤害数字"), ReloadOptions,
            ModConfigOption.Toggle(showDamageNumbers, new ModConfigLabel("Show damage numbers", "显示伤害数字")),
            ModConfigOption.Slider(fontSize, new ModConfigLabel("Font Size", "数字大小"), MinimumFontSize, MaximumFontSize),
            ModConfigOption.Slider(lifetime, new ModConfigLabel("Lifetime (s)", "显示时长（秒）"), 0.25f, 3f, 0.05f),
            ModConfigOption.Slider(riseSpeed, new ModConfigLabel("Rise Speed", "上浮速度"), 0.1f, 3f, 0.05f),
            ModConfigOption.Slider(hitSpread, new ModConfigLabel("Hit Spread", "命中散开距离"), MinimumHitSpread, MaximumHitSpread, 0.05f));
    }

    // 配置变更回调：当玩家在配置总台拖动任意滑块或点开关时，总台会自动调用此方法即时生效。
    private void ReloadOptions()
    {
        activeDamageNumbers = showDamageNumbers.Value;
        if (!activeDamageNumbers)
        {
            ActiveNumbers.Clear();
        }
        activeFontSize = fontSize.Value;
        activeLifetime = lifetime.Value;
        activeRiseSpeed = riseSpeed.Value;
        activeHitSpread = hitSpread.Value;
        Logger.LogInfo($"Damage number options applied: size={activeFontSize}, lifetime={activeLifetime}, rise speed={activeRiseSpeed}, hit spread={activeHitSpread}");
    }

    private void OnDestroy()
    {
        menuRegistration?.Dispose();
        harmony?.UnpatchSelf();
        ActiveNumbers.Clear();
        instance = null;
    }

    // 每帧推进所有飘字的存活时间（使用不受慢动作影响的 unscaledDeltaTime），超时的倒序移除。
    private void Update()
    {
        for (var i = ActiveNumbers.Count - 1; i >= 0; i--)
        {
            var number = ActiveNumbers[i];
            number.Age += Time.unscaledDeltaTime;
            if (number.Age >= activeLifetime)
            {
                ActiveNumbers.RemoveAt(i);
            }
        }
    }

    // 每帧把 3D 世界坐标中正在上浮的数字投影到 2D 屏幕并绘制（透明度随剩余时间线性淡出）。
    private void OnGUI()
    {
        if (ActiveNumbers.Count == 0)
        {
            return;
        }

        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }

        EnsureTextStyle();
        var previousGuiColor = GUI.color;
        try
        {
            GUI.color = Color.white;
            foreach (var number in ActiveNumbers)
            {
                // 世界坐标按 Age * 上浮速度持续升高，并跳过摄像机背后的点（screenPosition.z <= 0）
                var worldPosition = number.Position + Vector3.up * (number.Age * activeRiseSpeed);
                var screenPosition = camera.WorldToScreenPoint(worldPosition);
                if (screenPosition.z <= 0f)
                {
                    continue;
                }

                var alpha = Mathf.Clamp01(1f - number.Age / activeLifetime);
                DrawNumber(new Vector2(screenPosition.x, Screen.height - screenPosition.y), number, alpha);
            }
        }
        finally
        {
            GUI.color = previousGuiColor;
        }
    }

    // 绘制单个伤害数字；如果是带属性颜色的暴击，先画属性色数字，再紧挨着右边拼接一个金黄色 `!`。
    private void DrawNumber(Vector2 position, DamageNumber number, float alpha)
    {
        var style = textStyle!;
        var size = GetFontSize(number.SizePercent);
        style.fontSize = size;
        var rect = GetLabelRect(position, number.CharacterCount, size);
        if (!number.ShowCriticalMarker)
        {
            DrawLabel(rect, number.Content, number.Color, alpha);
            return;
        }

        var numberWidth = style.CalcSize(number.Content).x;
        var markerWidth = style.CalcSize(CriticalMarker).x;
        rect.x = position.x - (numberWidth + markerWidth) * 0.5f;
        rect.width = numberWidth;
        DrawLabel(rect, number.Content, number.Color, alpha);
        rect.x += numberWidth;
        rect.width = markerWidth;
        DrawLabel(rect, CriticalMarker, CriticalColor, alpha);
    }

    // 先往右下偏移 2px 画一层 90% 黑阴影，再在原位画彩色数字正文，保证在火焰/雪地等亮背景下也清晰可读。
    private void DrawLabel(Rect rect, GUIContent content, Color color, float alpha)
    {
        var style = textStyle!;
        style.normal.textColor = new Color(0f, 0f, 0f, alpha * 0.9f);
        GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), content, style);
        style.normal.textColor = new Color(color.r, color.g, color.b, alpha);
        GUI.Label(rect, content, style);
    }

    private void EnsureTextStyle()
    {
        textStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = UnityEngine.FontStyle.Bold,
            wordWrap = false,
            richText = false
        };
    }

    // Harmony 前置补丁（对应 Unit.ReceiveDamage）：
    // 为什么不直接在 ReceiveDamage 里取伤害数字，而是去订阅 onDamageRecieved？
    // 因为 ReceiveDamage 的入参是“原始未减伤伤害”，还没经过护甲、元素抗性、无敌帧或暴击结算！
    // 我们只在 NPC 第一次挨打前顺手给它挂上 onDamageRecieved 监听器，真正结算完毕后再弹出最终实际掉血量。
    private static void WatchNpcDamage(Unit __instance)
    {
        if (instance == null || __instance == null || !(__instance is Npc))
        {
            return;
        }

        var listener = DamageListeners.GetValue(__instance, _ => new DamageReceiptListener());
        listener.Subscribe(__instance);
    }

    // 原版 Unit.onDamageRecieved 事件回调：只显示玩家造成的对 NPC 的正数伤害。
    private static void ShowDamage(Unit unit, float damage, DamageSourceData sourceData, Vector3? collisionPoint)
    {
        if (instance == null || !instance.activeDamageNumbers || unit == null || damage <= 0f || !(unit is Npc)
            || (!sourceData.isPlayer && !(sourceData.sourceUnit != null && sourceData.sourceUnit.isPlayer)))
        {
            return;
        }

        // 如果伤害没有具体碰撞点（比如燃烧/中毒 DOT），默认取怪物脚底往上 1.25 米（胸口位置）
        var hitPosition = collisionPoint ?? (unit.transform.position + Vector3.up * 1.25f);
        var (color, sizePercent, showCriticalMarker) = GetDamageAppearance(sourceData.damageType, sourceData.isCritical);
        var text = Mathf.Max(1, Mathf.RoundToInt(damage)).ToString(); // 四舍五入为整数且至少显示 1
        var characterCount = text.Length + (showCriticalMarker ? 1 : 0);
        var position = instance.FindDisplayPosition(hitPosition, characterCount, sizePercent);
        ActiveNumbers.Add(new DamageNumber(position, text, color, sizePercent, showCriticalMarker));
        // 同屏最多保留 80 个数字，防止连发霰弹/AOE 炸出几百个数字把画面铺满或拖帧
        if (ActiveNumbers.Count > 80)
        {
            ActiveNumbers.RemoveAt(0);
        }
    }

    // 【调配色核心表】按伤害类型和是否暴击决定「颜色 + 字号倍率 + 是否追加暴击感叹号」。
    // 想修改任意元素颜色，直接修改下方对应行的 Color32(红R, 绿G, 蓝B, 255) 即可！
    private static (Color Color, int SizePercent, bool ShowCriticalMarker) GetDamageAppearance(DamageTypes damageType, bool isCritical)
    {
        Color typeColor = damageType switch
        {
            DamageTypes.Electric => new Color32(255, 255, 41, 255),   // 电击：亮黄
            DamageTypes.Explosive => new Color32(255, 156, 66, 255),  // 爆炸：橙黄
            DamageTypes.Fire => new Color32(255, 72, 64, 255),        // 火焰：炽红
            DamageTypes.Frost => new Color32(172, 233, 255, 255),     // 冰霜：浅冰蓝
            DamageTypes.Holy => new Color32(255, 248, 208, 255),      // 神圣：圣光奶白
            DamageTypes.Physics => new Color32(216, 185, 154, 255),   // 物理冲击：暖砂褐
            DamageTypes.Poison => new Color32(120, 235, 75, 255),     // 剧毒：亮绿
            DamageTypes.Punish => new Color32(255, 144, 195, 255),    // 惩戒：粉红
            DamageTypes.Shadow => new Color32(213, 164, 255, 255),    // 暗影：亮紫
            DamageTypes.Suffocate => new Color32(156, 174, 182, 255), // 窒息：灰蓝
            DamageTypes.Water => new Color32(76, 169, 255, 255),      // 水流：蔚蓝
            DamageTypes.Sacrifice => new Color32(240, 92, 196, 255),  // 献祭：洋红
            DamageTypes.Dark => new Color32(141, 122, 217, 255),      // 黑暗：深靛紫
            DamageTypes.Bleed => new Color32(223, 48, 102, 255),      // 流血：暗玫红
            _ => Color.white                                          // 其余普通子弹伤害：纯白
        };
        var hasTypeColor = typeColor != Color.white;

        // 暴击优先：字号放大到 115%；普通暴击用金黄色，属性暴击保留原属性色并在末尾拼金黄色 `!`
        if (isCritical || damageType == DamageTypes.Critical)
        {
            return (hasTypeColor ? typeColor : CriticalColor, CriticalSizePercent, hasTypeColor);
        }

        // 非暴击：属性伤害缩小到 85%，普通伤害维持 100%
        return (typeColor, hasTypeColor ? TypedDamageSizePercent : NormalSizePercent, false);
    }

    // 屏幕空间防重叠选点算法：
    // 在以命中点为中心、平行于摄像机画面的圆环区域（35%~100% hitSpread）内最多随机试 16 个候选点，
    // 只要找到 0 重叠的位置立刻采纳；如果全都有重叠，就退而求其次选重叠数最少的那一个。
    private Vector3 FindDisplayPosition(Vector3 hitPosition, int characterCount, int sizePercent)
    {
        var camera = Camera.main;
        if (camera == null)
        {
            return hitPosition + UnityEngine.Random.insideUnitSphere * activeHitSpread;
        }

        var size = GetFontSize(sizePercent);
        var leastOverlapping = hitPosition;
        var fewestOverlaps = int.MaxValue;
        for (var attempt = 0; attempt < PositionAttempts; attempt++)
        {
            var direction = UnityEngine.Random.insideUnitCircle.normalized;
            if (direction.sqrMagnitude < 0.01f)
            {
                direction = Vector2.right;
            }

            var distance = UnityEngine.Random.Range(activeHitSpread * 0.35f, activeHitSpread);
            var candidate = hitPosition
                + camera.transform.right * (direction.x * distance)
                + camera.transform.up * (direction.y * distance);
            var candidateRect = GetScreenRect(camera, candidate, characterCount, size);
            var overlaps = 0;
            foreach (var active in ActiveNumbers)
            {
                var activePosition = active.Position + Vector3.up * (active.Age * activeRiseSpeed);
                if (candidateRect.Overlaps(GetScreenRect(camera, activePosition, active.CharacterCount, GetFontSize(active.SizePercent))))
                {
                    overlaps++;
                }
            }

            if (overlaps == 0)
            {
                return candidate;
            }

            if (overlaps < fewestOverlaps)
            {
                fewestOverlaps = overlaps;
                leastOverlapping = candidate;
            }
        }

        return leastOverlapping;
    }

    private int GetFontSize(int sizePercent) => Mathf.RoundToInt(activeFontSize * sizePercent / 100f);

    private static Rect GetScreenRect(Camera camera, Vector3 worldPosition, int characterCount, int size)
    {
        var screenPosition = camera.WorldToScreenPoint(worldPosition);
        var position = new Vector2(screenPosition.x, Screen.height - screenPosition.y);
        return GetLabelRect(position, characterCount, size);
    }

    private static Rect GetLabelRect(Vector2 position, int characterCount, int size)
    {
        var width = Mathf.Max(size * 2f, characterCount * size * 0.8f);
        return new Rect(position.x - width / 2f, position.y - size, width, size * 2f);
    }

    // 单单位订阅包装器，配合 ConditionalWeakTable 确保同一个 NPC 绝不会被重复订阅多次导致弹出双倍数字。
    private sealed class DamageReceiptListener
    {
        private bool subscribed;

        internal void Subscribe(Unit unit)
        {
            if (subscribed)
            {
                return;
            }

            unit.onDamageRecieved += ShowDamage;
            subscribed = true;
        }
    }

    // 单个活跃飘字的数据模型
    private sealed class DamageNumber
    {
        internal readonly Vector3 Position;
        internal readonly GUIContent Content;
        internal readonly Color Color;
        internal readonly int SizePercent;
        internal readonly bool ShowCriticalMarker;
        internal int CharacterCount => Content.text.Length + (ShowCriticalMarker ? 1 : 0);
        internal float Age;

        internal DamageNumber(Vector3 position, string text, Color color, int sizePercent, bool showCriticalMarker)
        {
            Position = position;
            Content = new GUIContent(text);
            Color = color;
            SizePercent = sizePercent;
            ShowCriticalMarker = showCriticalMarker;
        }
    }
}
