/*
 * ============================================================================
 * 【模块导读】独立插件：Mod 配置总台渲染与即时保存引擎（SulfurModConfig v1.2.1）
 * ============================================================================
 * 负责功能：
 *   本插件把「Mod 配置」无缝融入游戏原版的「选项（OptionsScreen）」菜单里（标题画面与局内暂停均可用），
 *   让 BetterSulfur、SulfurDamageNumbers 以及未来任何第三方 Mod 共享同一个原版画风的配置页面：
 *   1. 在原版选项左侧分类栏末尾追加一个虚拟分类 `ModCategory (1000)`，显示为「Mod 配置 / Mod Config」。
 *   2. 切进「Mod 配置」时，临时用 ScriptableObject 拼出各 Mod 的分组标题（金色加粗）、开关、滑块、
 *      多选项和热键按钮行，交由原版 OptionsScreen 按原版样式排版，排完后立即撤回临时注册项不污染原版设置字典。
 *   3. 实现「修改即生效并自动写盘」（v0.11 移除了底部保存按钮）：任意改动先关自动保存、写入新值、
 *      触发对应 Mod 的 ReloadOptions() 回调、再手动 Save()；任一步报错则立刻回滚到旧值并提示“（保存失败）”。
 *   （本类声明为 `partial class Plugin`，热键录制相关代码拆分在同目录的 BindingCapture.cs 中。）
 *
 * 切入的游戏原版点位：
 *   - OptionsScreen.SetupMenu（Postfix）：在左侧分类栏追加「Mod 配置」按钮
 *   - OptionsScreenCategory.UpdateLabel（Prefix）：为自定义分类 1000 填入中/英文标题并拦截原版查表
 *   - OptionsScreen.SetCategory（Prefix + Postfix + Finalizer）：进页时临时注入行 -> 绑定热键点击 -> 撤除临时字典项
 *   - OptionsScreenOption.SetSetting（Postfix）：隐藏热键按钮行右侧多余的滑块数字文本
 *   - OptionsScreenOption.OnPointerEnter / OnPointerExit（Prefix）：为 Mod 行直接切换悬停高亮，避免原版逻辑越界
 *   - OptionsScreenOption.SaveData（Prefix）：接管 Mod 行的保存流程，改为直接写对应 Mod 的 BepInEx Config 或存档会话
 *   - OptionsScreen.Hide / OnDestroy（Postfix）：关闭或销毁选项页时彻底清理临时 ScriptableObject，防内存泄漏
 *
 * 【常见可调参数】
 *   - 分组标题金色色号（Page.AddRows 第 392 行）：`#F9CF61`（富文本颜色标签）。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using I2.Loc;
using PerfectRandom.Sulfur.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SulfurModConfig;

[BepInPlugin(ModConfigMenu.PluginGuid, "SULFUR Mod Config", "1.2.1")]
[BepInProcess("Sulfur.exe")]
public sealed partial class Plugin : BaseUnityPlugin
{
    // 借用一个远超原版枚举范围的整数（1000）作为我们专属的「Mod 配置」分类 ID，不会与游戏原版分类冲突。
    private const PlayerSetting.SettingCategory ModCategory = (PlayerSetting.SettingCategory)1000;
    // 分别追踪每个选项屏幕的临时页面对象，以及每一行临时 PlayerSetting 对应的可编辑包装器。
    private static readonly ConditionalWeakTable<OptionsScreen, Page> Pages = new();
    private static readonly ConditionalWeakTable<PlayerSetting, Setting> EditableRows = new();
    private static ManualLogSource log = null!;
    private Harmony? harmony;

    private static bool Chinese => LocalizationManager.CurrentLanguageCode?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
    private static string Text(string english, string chinese) => Chinese ? chinese : english;

    private void Awake()
    {
        log = Logger;
        harmony = new Harmony(ModConfigMenu.PluginGuid);
        try
        {
            harmony.PatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("Mod Config registered with the title and pause Options menus.");
        }
        catch (Exception error)
        {
            harmony.UnpatchSelf();
            Logger.LogError(error);
        }
    }

    private void OnDestroy()
    {
        FinishCapture();
        harmony?.UnpatchSelf();
    }

    // Harmony 后置补丁：原版 OptionsScreen.SetupMenu() 生成完画质/音频/控制等左侧分类按钮后，
    // 克隆一个原版分类按钮挂在最底下，把它的分类值设为 ModCategory (1000)。
    [HarmonyPatch(typeof(OptionsScreen), "SetupMenu")]
    private static class AppendCategory
    {
        private static void Postfix(GameObject ___optionsCategoryButtonPrefab,
            GameObject ___optionsCategoryMenu, List<OptionsScreenCategory> ___categoryObjects)
        {
            if (___categoryObjects.Any(category => category.category == ModCategory))
            {
                return;
            }

            var button = Instantiate(___optionsCategoryButtonPrefab, ___optionsCategoryMenu.transform)
                .GetComponent<OptionsScreenCategory>();
            button.SetToCategory(ModCategory);
            ___categoryObjects.Add(button);
        }
    }

    // Harmony 前置拦截补丁：原版 UpdateLabel 会按枚举名去 I2.Loc 本地化表里找标题，我们的 1000 在表里不存在；
    // 所以遇到 ModCategory 直接填入“Mod 配置 / Mod Config”并返回 false 拦掉原版查表。
    [HarmonyPatch(typeof(OptionsScreenCategory), "UpdateLabel")]
    private static class CategoryLabel
    {
        private static bool Prefix(OptionsScreenCategory __instance, TextMeshProUGUI ___label)
        {
            if (__instance.category != ModCategory)
            {
                return true;
            }

            ___label.text = Text("Mod Config", "Mod 配置");
            return false;
        }
    }

    // Harmony 三段式补丁（Prefix + Postfix + Finalizer）包裹 OptionsScreen.SetCategory（玩家切换左侧选项分类时）：
    //   1. Prefix：先清理上一次生成的旧 Mod 行；如果切进的是「Mod 配置」，临时把所有已注册 Mod 的配置项做成
    //      PlayerSetting 塞进原版全局设置字典 playerSettings，让紧接着运行的原版 SetCategory 自动生成整页 UI！
    //   2. Postfix：原版 UI 行建好后，把“热键按钮行”的点击事件挂接到 BindingCapture 录制器。
    //   3. Finalizer：无论原版 SetCategory 成功还是抛异常，立刻把临时 PlayerSetting 从原版全局字典里移除，
    //      保证游戏原版设置系统永远不会被我们的临时行污染！
    [HarmonyPatch(typeof(OptionsScreen), nameof(OptionsScreen.SetCategory))]
    private static class BuildPage
    {
        private static void Prefix(OptionsScreen __instance, OptionsScreenCategory category,
            List<OptionsScreenCategory> ___categoryObjects, ref int ___menuSelectedIndex,
            ref int ___selectedIndex, ref OptionsScreenOption? ___currentOption, bool ___isInGameScene, out Page? __state)
        {
            __state = null;
            Pages.TryGetValue(__instance, out var page);
            page?.RemoveRows();

            var isModPage = category.category == ModCategory;
            // 进出 Mod 配置页时同步左侧选中索引并清空右侧当前高亮项，防止键盘/手柄导航指向已销毁的旧行
            if (isModPage || (___menuSelectedIndex >= 0 && ___menuSelectedIndex < ___categoryObjects.Count
                && ___categoryObjects[___menuSelectedIndex].category == ModCategory))
            {
                var index = ___categoryObjects.IndexOf(category);
                if (index >= 0 && index != ___menuSelectedIndex)
                {
                    ___menuSelectedIndex = index;
                    __instance.menuSelected = true;
                }
                ___selectedIndex = -1;
                ___currentOption = null;
            }

            if (isModPage)
            {
                page ??= Pages.GetValue(__instance, _ => new Page());
                __state = page;
                page.AddRows(StaticInstance<AsyncAssetLoading>.Instance.playerSettings, ___isInGameScene);
            }
        }

        private static void Postfix(OptionsScreen __instance, Page? __state, List<OptionsScreenOption> ___options,
            GameObject ___rebindOverlay)
        {
            if (__state == null)
            {
                return;
            }
            __state.AttachBindingRows(__instance, ___rebindOverlay, ___options);
        }

        private static void Finalizer(Page? __state) => __state?.RemoveTemporarySettings();
    }

    // Harmony 后置补丁：原版 Button 类型选项行有时仍显示着滑块数值文本（sliderValueText），
    // 我们把热键按钮行的这个多余文本框关掉，让界面干净整齐。
    [HarmonyPatch(typeof(OptionsScreenOption), nameof(OptionsScreenOption.SetSetting))]
    private static class FormatBindingButton
    {
        private static void Postfix(PlayerSetting setting, TextMeshProUGUI ___sliderValueText)
        {
            if (setting.settingCategory == ModCategory && setting.settingType == PlayerSetting.SettingType.Button
                && ___sliderValueText != null)
            {
                ___sliderValueText.enabled = false;
            }
        }
    }

    // Harmony 前置拦截补丁：接管 Mod 配置行的鼠标移入/移出高亮。
    // 原版悬停逻辑可能会顺带访问原版设置说明或索引，拦截后直接调 SetHovered 既安全又顺滑。
    [HarmonyPatch]
    private static class HoverModRow
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(OptionsScreenOption), nameof(OptionsScreenOption.OnPointerEnter));
            yield return AccessTools.DeclaredMethod(typeof(OptionsScreenOption), nameof(OptionsScreenOption.OnPointerExit));
        }

        private static bool Prefix(OptionsScreenOption __instance, PlayerSetting ___setting, MethodBase __originalMethod)
        {
            if (___setting == null || ___setting.settingCategory != ModCategory)
            {
                return true;
            }

            __instance.SetHovered(__originalMethod.Name == nameof(OptionsScreenOption.OnPointerEnter));
            return false;
        }
    }

    // Harmony 前置拦截补丁：拦截原版 OptionsScreenOption.SaveData（每次勾选复选框、拖动滑块、切换多选项都会触发）。
    // 原版 SaveData 会把数据写进游戏的 PlayerPrefs；遇到 Mod 配置行时我们接管它，改为直接写入对应 Mod 的
    // BepInEx ConfigFile（或动态存档会话回调）并立刻落盘，然后返回 false 跳过原版 PlayerPrefs 写入！
    [HarmonyPatch(typeof(OptionsScreenOption), "SaveData")]
    private static class SaveSetting
    {
        private static bool Prefix(OptionsScreenOption __instance, PlayerSetting ___setting, Slider ___slider,
            Toggle ___checkboxToggle, float ___currentValueFloat)
        {
            if (___setting == null || ___setting.settingCategory != ModCategory)
            {
                return true;
            }
            if (!EditableRows.TryGetValue(___setting, out var setting))
            {
                return false;
            }

            var value = ___setting.settingType switch
            {
                PlayerSetting.SettingType.Alternative => ___currentValueFloat,
                PlayerSetting.SettingType.Bool => ___checkboxToggle.isOn ? 1f : 0f,
                _ => setting.Snap(___slider.value)
            };
            var saved = setting.Apply(value);
            ___setting.currentValue = setting.Value;
            if (___setting.settingType == PlayerSetting.SettingType.Bool)
            {
                // 如果保存失败触发了回滚，静默把勾选框拨回旧状态，避免死循环再次触发 onValueChanged
                ___checkboxToggle.SetIsOnWithoutNotify(setting.Value > 0.5f);
            }
            ___setting.onValueChanged?.Invoke(setting.Value);
            __instance.SetLabel(SaveLabel(___setting.prettyLabel, saved));
            return false;
        }
    }

    private static string SaveLabel(string label, bool saved) =>
        saved ? label : label + Text(" (save failed)", "（保存失败）");

    // Harmony 后置补丁：当选项菜单隐藏或销毁时，清理本页创建的所有临时 ScriptableObject 与录制态。
    [HarmonyPatch]
    private static class ClosePage
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(OptionsScreen), nameof(OptionsScreen.Hide));
            yield return AccessTools.DeclaredMethod(typeof(OptionsScreen), "OnDestroy");
        }

        private static void Postfix(OptionsScreen __instance)
        {
            if (Pages.TryGetValue(__instance, out var page))
            {
                page.RemoveRows();
                Pages.Remove(__instance);
            }
        }
    }

    // 单个可编辑配置行的运行时控制器：负责数值步进吸附、自动保存与异常回滚。
    private sealed class Setting
    {
        private readonly ModConfigMenu.Registration mod;
        private readonly Action<int>? applyToSession; // 非空时表示这是“局内动态存档选项”（如难度修改），而非 BepInEx 配置文件项
        internal ModConfigOption Option { get; }
        internal float Value { get; private set; }

        internal Setting(ModConfigMenu.Registration mod, ModConfigOption option, (int Value, Action<int> Apply)? session)
        {
            this.mod = mod;
            Option = option;
            applyToSession = session?.Apply;
            Value = session.HasValue ? option.ChoiceIndex(session.Value.Value) : option.Read();
        }

        // 把滑块的连续浮点值吸附到 Option.Step 的离散步长上（例如 0.05 秒一档）。
        internal float Snap(float value)
        {
            var snapped = Option.Minimum + Mathf.Round((value - Option.Minimum) / Option.Step) * Option.Step;
            return value >= Option.Maximum ? Option.Maximum : Mathf.Clamp(snapped, Option.Minimum, Option.Maximum);
        }

        // 将用户的新操作应用到配置文件或当前存档会话；返回 true 表示保存成功，false 表示失败并已回滚。
        internal bool Apply(float value)
        {
            if (!mod.IsRegistered)
            {
                return false;
            }
            // 分支 1：普通 BepInEx 持久化配置项
            if (applyToSession == null)
            {
                Value = Option.Read();
                if (value != Value && !SaveConfig(value))
                {
                    return false;
                }
                Value = Option.Read();
                return true;
            }
            // 分支 2：局内动态会话项（例如「当前存档 -> 难度」）
            if (value == Value)
            {
                return true;
            }
            try
            {
                applyToSession(Option.Choices![(int)value]);
                Value = value;
                return true;
            }
            catch (Exception error)
            {
                log.LogError("Could not save session setting for " + mod.Guid + ": " + error);
                return false;
            }
        }

        // 事务化写配置：先关 BepInEx 自动写盘 -> 设新值 -> 通知对应 Mod 热更新 -> 手动写盘；
        // 只要中间任何一步（包括 Mod 的 ReloadOptions 或磁盘写入）抛异常，就把值回滚到 previous 并再次通知 Mod 还原。
        private bool SaveConfig(float value)
        {
            var entry = Option.Entry!;
            var config = entry.ConfigFile;
            var previous = entry.BoxedValue;
            var autosave = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            try
            {
                entry.BoxedValue = Option.ToValue(value);
                mod.ReloadOptions();
                config.Save();
                return true;
            }
            catch (Exception error)
            {
                log.LogError("Could not apply configuration for " + mod.Guid + ": " + error);
                try
                {
                    entry.BoxedValue = previous;
                    mod.ReloadOptions();
                }
                catch (Exception rollbackError)
                {
                    log.LogError("Could not restore configuration for " + mod.Guid + ": " + rollbackError);
                }
                return false;
            }
            finally
            {
                config.SaveOnConfigSet = autosave;
            }
        }
    }

    // 代表某个 OptionsScreen 中当前打开的「Mod 配置」页面，负责管理临时生成的 PlayerSetting 行及其完整生命周期。
    private sealed class Page
    {
        private readonly List<PlayerSetting> rows = new();
        private readonly List<(int Index, PlayerSetting Row, Setting Setting)> bindingRows = new();
        private Dictionary<string, PlayerSetting>? gameSettings;

        // 遍历所有已注册的 Mod 分组，按原版 PlayerSetting 格式动态生成分组标题行和各类控件行。
        internal void AddRows(Dictionary<string, PlayerSetting> settings, bool inGame)
        {
            // 原版 OptionsScreen.SetCategory 在建表时会按名称从全局 playerSettings 字典里查找每一行
            gameSettings = settings;
            foreach (var mod in ModConfigMenu.RegisteredMods)
            {
                var hasHeader = false;
                foreach (var option in mod.Options)
                {
                    // 仅局内可用的动态会话项（如当前存档难度）在标题画面返回 null，自动跳过不显示
                    var session = inGame ? option.OpenSession?.Invoke() : null;
                    if (option.Entry == null && !session.HasValue)
                    {
                        continue;
                    }
                    // 该分组至少有 1 个可见项时，先插入一行金色加粗的分组标题
                    if (!hasHeader)
                    {
                        AddRow(PlayerSetting.SettingType.Info, "<color=#F9CF61><b>" + mod.Title.InLanguage(Chinese) + "</b></color>");
                        hasHeader = true;
                    }
                    var setting = new Setting(mod, option, session);
                    var isBinding = option.Binding != ModConfigOption.BindingKind.None;
                    var type = isBinding ? PlayerSetting.SettingType.Button
                        : option.Labels != null ? PlayerSetting.SettingType.Alternative
                        : option.Entry?.SettingType == typeof(bool) ? PlayerSetting.SettingType.Bool : PlayerSetting.SettingType.Slider;
                    var row = AddRow(type, isBinding ? BindingLabel(setting) : option.Label.InLanguage(Chinese));
                    row.currentValue = setting.Value;
                    if (isBinding)
                    {
                        // 热键按钮行稍后在 Postfix 里单独绑定点击录制事件
                        bindingRows.Add((rows.Count - 1, row, setting));
                        continue;
                    }
                    if (option.Labels != null)
                    {
                        row.alternatives = option.Labels.Select(label =>
                        {
                            var alternative = ScriptableObject.CreateInstance<PlayerSettingAlternative>();
                            alternative.label = label.InLanguage(Chinese);
                            return alternative;
                        }).ToList();
                    }
                    row.minValue = option.Minimum;
                    row.maxValue = option.Maximum;
                    row.increments = option.Step;
                    row.showDecimals = option.Entry?.SettingType == typeof(float);
                    EditableRows.Add(row, setting);
                }
            }

            if (rows.Count == 0)
            {
                AddRow(PlayerSetting.SettingType.Info, Text("No configurable mods", "没有可配置的 Mod"));
            }
        }

        private PlayerSetting AddRow(PlayerSetting.SettingType type, string label)
        {
            var row = ScriptableObject.CreateInstance<PlayerSetting>();
            row.name = ModConfigMenu.PluginGuid + ".row." + rows.Count;
            row.settingCategory = ModCategory;
            row.settingType = type;
            row.showInsideSession = true;
            row.prettyLabel = label;
            row.orderPriority = rows.Count; // 按注册先后顺序严格排列
            rows.Add(row);
            gameSettings!.Add(row.name, row);
            return row;
        }

        // 把刚才借壳塞进原版全局字典里的临时 PlayerSetting 全部撤回，恢复原版字典的干净状态。
        internal void RemoveTemporarySettings()
        {
            if (gameSettings == null)
            {
                return;
            }

            foreach (var row in rows)
            {
                if (gameSettings.TryGetValue(row.name, out var registered) && ReferenceEquals(registered, row))
                {
                    gameSettings.Remove(row.name);
                }
            }
            gameSettings = null;
        }

        // 彻底销毁本页动态创建的所有 ScriptableObject，防止反复切换菜单导致 Unity 托管/原生对象堆积。
        internal void RemoveRows()
        {
            if (capture?.Page == this)
            {
                FinishCapture();
            }
            RemoveTemporarySettings();
            foreach (var row in rows)
            {
                EditableRows.Remove(row);
                if (row.alternatives != null)
                {
                    foreach (var alternative in row.alternatives)
                    {
                        Object.Destroy(alternative);
                    }
                }
                Object.Destroy(row);
            }
            rows.Clear();
            bindingRows.Clear();
        }

        // 把每一条热键按钮的点击事件连接到 BindingCapture 录制弹窗。
        internal void AttachBindingRows(OptionsScreen screen, GameObject overlay, List<OptionsScreenOption> options)
        {
            foreach (var (index, row, setting) in bindingRows)
            {
                var button = options[index];
                button.onButtonPressed += () =>
                {
                    if (capture == null)
                    {
                        capture = new BindingCapture(screen, overlay, this, setting, row, button);
                    }
                };
            }
        }
    }
}
