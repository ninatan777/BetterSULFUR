/*
 * ============================================================================
 * 【模块导读】Mod 配置总台对外公开接口（SulfurModConfig 公共 API）
 * ============================================================================
 * 负责功能：
 *   给其他插件（如 BetterSulfur、SulfurDamageNumbers）提供的“说明书与注册前台”：
 *   1. ModConfigLabel：双语标签结构（同时提供英文与可选中文，跟随游戏语言自动切换）。
 *   2. ModConfigOption：6 种可视化配置控件工厂方法：
 *      - `Slider`（整数或浮点滑块）
 *      - `Toggle`（布尔勾选开关）
 *      - `Choice<T>`（枚举多选切换）
 *      - `KeyboardBinding`（单键盘热键录制）
 *      - `MouseBinding`（修饰键 + 鼠标键组合录制）
 *      - `SessionChoice`（不绑定配置文件、只在局内动态读写的特殊选项，如修改当前存档难度）
 *   3. ModConfigMenu.Register / RegisterGroup：把一个或多个配置项注册进总台，
 *      返回 `IDisposable` 句柄，插件卸载时调用 `Dispose()` 即可干净反注册。
 *
 * 切入的游戏原版点位：
 *   本文件是纯 C# 数据模型与注册表，不含 Harmony 补丁，也不直接操作 Unity UI。
 *
 * 【常见可调参数】
 *   本文件为公共 SDK 定义，无游戏手感数值；如果你想给自己的新功能加一个菜单开关或滑块，
 *   看 BetterSulfur/Plugin.cs 里的 `AddGroup(...)` 调用示例，再对照本文件挑对应工厂方法即可。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine.InputSystem;

namespace SulfurModConfig;

// 双语显示文本：支持中英文，若未传中文则在中文界面下自动回退显示英文。
public readonly struct ModConfigLabel
{
    private readonly string english;
    private readonly string? chinese;

    public ModConfigLabel(string english, string? chinese = null)
    {
        this.english = english;
        this.chinese = chinese;
    }

    internal string InLanguage(bool chineseUi) => chineseUi && chinese != null ? chinese : english;
}

// 描述「Mod 配置」页面里的单行配置控件及其类型转换规则。
public sealed class ModConfigOption
{
    internal ConfigEntryBase? Entry { get; }          // 绑定的 BepInEx 配置项（SessionChoice 时为 null）
    internal ModConfigLabel Label { get; }            // 该行左侧显示的选项名称
    internal float Minimum { get; }                   // 滑块最小值
    internal float Maximum { get; }                   // 滑块最大值（多选项时为选项数量 - 1）
    internal float Step { get; }                      // 滑块单步增量
    internal ModConfigLabel[]? Labels { get; }        // 多选项每个挡位的显示文案
    internal int[]? Choices { get; }                  // 多选项每个挡位对应的底层整数值
    internal Func<(int Value, Action<int> Apply)?>? OpenSession { get; } // 局内动态选项的读写委托
    internal BindingKind Binding { get; }             // 是否为热键录制按钮（无 / 键盘单键 / 修饰键+鼠标）

    internal enum BindingKind { None, Keyboard, ModifiedMouse }

    // 私有构造 1：热键录制行
    private ModConfigOption(ConfigEntryBase entry, ModConfigLabel label, BindingKind binding)
    {
        Entry = entry;
        Label = label;
        Binding = binding;
    }

    // 私有构造 2：滑块或开关行（严格校验上下界与步长，防止无效 NaN 或除零把原版 Slider 卡死）
    private ModConfigOption(ConfigEntryBase entry, ModConfigLabel label, float minimum, float maximum, float step)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        Label = label;
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        if (!float.IsFinite(minimum) || !float.IsFinite(maximum) || minimum >= maximum
            || !float.IsFinite(step) || step <= 0 || step > maximum - minimum)
        {
            throw new ArgumentOutOfRangeException(nameof(step), "A setting needs finite bounds and a positive step within its range.");
        }
    }

    // 私有构造 3：离散多选行（支持绑定枚举配置项或局内动态会话）
    private ModConfigOption(ConfigEntryBase? entry, ModConfigLabel label, (int Value, ModConfigLabel Label)[] choices,
        Func<(int Value, Action<int> Apply)?>? openSession = null)
    {
        if (choices.Length < 2 || choices.Select(choice => choice.Value).Distinct().Count() != choices.Length)
        {
            throw new ArgumentException("Provide at least two distinct choices.", nameof(choices));
        }
        Entry = entry;
        Label = label;
        Labels = choices.Select(choice => choice.Label).ToArray();
        Choices = choices.Select(choice => choice.Value).ToArray();
        Maximum = choices.Length - 1;
        Step = 1;
        OpenSession = openSession;
    }

    // ====== 以下为给外部 Mod 调用的 7 个静态工厂方法 ======

    public static ModConfigOption Slider(ConfigEntry<int> entry, ModConfigLabel label, int minimum, int maximum, int step = 1)
        => new(entry, label, minimum, maximum, step);

    public static ModConfigOption Slider(ConfigEntry<float> entry, ModConfigLabel label, float minimum, float maximum, float step)
        => new(entry, label, minimum, maximum, step);

    public static ModConfigOption Toggle(ConfigEntry<bool> entry, ModConfigLabel label)
        => new(entry, label, 0, 1, 1);

    public static ModConfigOption Choice<T>(ConfigEntry<T> entry, ModConfigLabel label,
        params (int Value, ModConfigLabel Label)[] choices) where T : Enum
        => new(entry, label, choices);

    public static ModConfigOption KeyboardBinding(ConfigEntry<Key> entry, ModConfigLabel label)
        => new(entry, label, BindingKind.Keyboard);

    public static ModConfigOption MouseBinding(ConfigEntry<MouseShortcut> entry, ModConfigLabel label)
        => new(entry, label, BindingKind.ModifiedMouse);

    public static ModConfigOption SessionChoice(ModConfigLabel label, Func<(int Value, Action<int> Apply)?> openSession,
        params (int Value, ModConfigLabel Label)[] choices)
        => new(null, label, choices, openSession ?? throw new ArgumentNullException(nameof(openSession)));

    // 把当前配置值统一转换成原版 PlayerSetting 使用的 float 表示（多选项转下标，其余转浮点）。
    internal float Read() => Choices == null ? Convert.ToSingle(Entry!.BoxedValue) : ChoiceIndex(Convert.ToInt32(Entry!.BoxedValue));

    internal int ChoiceIndex(int value) => Math.Max(0, Array.IndexOf(Choices!, value));

    // 反向转换：把原版 UI 传回来的 float 还原为 BepInEx ConfigEntry 所需的真实类型（Enum / bool / int / float）。
    internal object ToValue(float value)
    {
        if (Choices != null)
        {
            return Enum.ToObject(Entry!.SettingType, Choices[(int)value]);
        }

        if (Binding != BindingKind.None)
        {
            return Enum.ToObject(Entry!.SettingType, (int)value);
        }

        if (Entry!.SettingType == typeof(bool))
        {
            return value > 0.5f;
        }

        if (Entry.SettingType == typeof(int))
        {
            return (int)Math.Round(value);
        }

        return value;
    }
}

// 配置总台全局注册入口：保存所有已注册 Mod 分组的有序字典。
public static class ModConfigMenu
{
    public const string PluginGuid = "local.sulfur.modconfig";

    // 用 (插件 GUID, 分组 ID) 作为联合主键，允许像 BetterSulfur 这样的大 Mod 把选项拆成 10 个独立分组，
    // 同时也允许像 SulfurDamageNumbers 这样的小 Mod 直接用空分组名注册一整块。
    private static readonly Dictionary<(string Guid, string Group), Registration> registrations = new();

    internal static IEnumerable<Registration> RegisteredMods => registrations.Values;

    public static IDisposable Register(BaseUnityPlugin plugin, ModConfigLabel title, Action reloadOptions, params ModConfigOption[] options)
        => RegisterGroup(plugin, "", title, reloadOptions, options);

    public static IDisposable RegisterGroup(BaseUnityPlugin plugin, string group, ModConfigLabel title,
        Action reloadOptions, params ModConfigOption[] options)
    {
        if (plugin == null)
        {
            throw new ArgumentNullException(nameof(plugin));
        }
        if (reloadOptions == null)
        {
            throw new ArgumentNullException(nameof(reloadOptions));
        }
        // 安全校验：确保传入的配置项非空、全部归属于该插件自己的 Config 文件，且同一分组内没有重复注册同一个配置项
        if (options == null || options.Length == 0
            || options.Any(option => option == null || (option.Entry != null && option.Entry.ConfigFile != plugin.Config))
            || options.Where(option => option.Entry != null).GroupBy(option => option.Entry!.Definition).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("Register at least one unique entry from the plugin's Config file.", nameof(options));
        }

        var registration = new Registration(plugin, group, title, reloadOptions, options.ToArray());
        registrations.Add((registration.Guid, group), registration);
        return registration;
    }

    // 单条注册记录句柄：实现 IDisposable，插件销毁时调用 Dispose() 即可从总台移除该分组。
    internal sealed class Registration : IDisposable
    {
        internal string Guid { get; }
        internal string Group { get; }
        internal ModConfigLabel Title { get; }
        internal ConfigFile Config { get; }
        internal Action ReloadOptions { get; }
        internal ModConfigOption[] Options { get; }
        internal bool IsRegistered { get; private set; } = true;

        internal Registration(BaseUnityPlugin plugin, string group, ModConfigLabel title, Action reloadOptions, ModConfigOption[] options)
        {
            Guid = plugin.Info.Metadata.GUID;
            Group = group;
            Title = title;
            Config = plugin.Config;
            ReloadOptions = reloadOptions;
            Options = options;
        }

        public void Dispose()
        {
            if (IsRegistered)
            {
                registrations.Remove((Guid, Group));
                IsRegistered = false;
            }
        }
    }
}
