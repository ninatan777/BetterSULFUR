/*
 * ============================================================================
 * 【模块导读】BetterSulfur 插件总入口 & 配置/热键/HUD 调度中心（对应版本：v1.2.0 / 总览）
 * ============================================================================
 * 负责功能：
 *   整个《更好的火湖体验》核心体验包的“总司令部”，继承自 BepInEx 的 BaseUnityPlugin：
 *   1. 在 Awake() 中绑定各项 BepInEx 持久化配置（存储在 BepInEx/config/*.cfg），
 *      初始化内置伤害数字后，再向配置总台注册其余 10 个可视化分组（含热键录制、开关、存档难度选择器）。
 *   2. 按旧插件检测结果逐类加载 Harmony 补丁，若任一补丁加载异常则全部回滚。
 *   3. 在 Start() 中检测是否并存旧版 `自动拾取.dll`，避免 J 键冲突。
 *   4. 在 Update() 中监听热键（P 键高亮转移点、J 键切换自动拾取并实时保存状态）。
 *   5. 在 OnGUI() 中统一绘制三大 HUD：敌人头顶血条、关卡转移点标记、水下氧气槽，以及底部居中提示条。
 *   6. 内含背包快捷键销毁物品补丁（DestroyOnClick，默认 Alt + 左键），自动保护任务与关键道具。
 *
 * 切入的游戏原版点位：
 *   - InventoryItem.OnPointerClick（前置拦截 Prefix）：实现背包内 Alt+左键快捷销毁物品。
 *   - 通过 CreateClassProcessor 挂载符合条件的补丁；旧模块已加载时跳过对应补丁。
 *
 * 【常见可调参数】
 *   1. 底部提示条停留时间（Notify 方法第 253 行）：`2.5f`（单位：秒）。
 *   2. 底部提示条位置与字号（OnGUI 第 330、334 行）：
 *      基准字号 `38f`（1080p 下，限制 24~64px），垂直位置 `Screen.height * 0.81f`（自动避开水下氧气槽）。
 *   3. 各项功能默认开关与默认热键（Awake 方法内的 `Config.Bind` 配置绑定区域）：
 *      例如自动拾取默认热键 `Key.J`、转移点高亮默认热键 `Key.P`、销毁默认修饰键 `Alt + 左键`。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using I2.Loc;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.UI;
using BetterSulfur.ModConfig;
using BetterSulfur.DamageNumbers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace BetterSulfur;

// BepInEx 插件元数据：
// - Guid：插件全球唯一标识，也决定了 BepInEx/config/ 下的配置文件名
// - BepInProcess：限定只在 Sulfur.exe 进程中加载
[BepInPlugin(Guid, "Better SULFUR Experience", "1.2.0")]
[BepInProcess("Sulfur.exe")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "local.sulfur.betterexperience";
    internal static Plugin Instance { get; private set; } = null!;

    // 快捷访问游戏原版核心单例（全局游戏管理器、全局 UI 管理器）
    internal static GameManager Game => StaticInstance<GameManager>.Instance;
    internal static UIManager UI => StaticInstance<UIManager>.Instance;

    // 极简中英双语切换助手：跟随游戏原版 I2.Loc 的当前语言代码（zh 开头用中文，其余用英文）
    internal static string Text(string english, string chinese) =>
        LocalizationManager.CurrentLanguageCode?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? chinese : english;

    private readonly List<IDisposable> groups = new(); // 已注册到配置总台的分组句柄，卸载时用来注销
    private Harmony? harmony;
    private DamageNumbersModule? damageNumbers;
    private bool legacyMenu;

    // 供各个模块读取的 BepInEx 持久化配置项
    internal ConfigEntry<bool> HealthBars = null!;             // 显示敌人血条
    internal ConfigEntry<bool> ReuseKits = null!;              // 维修工具保留剩余点数
    internal ConfigEntry<bool> QuickRepair = null!;            // 拉尔菲对话中显示快速全部维修
    internal ConfigEntry<bool> DestroyItems = null!;           // 背包快捷销毁开关
    internal ConfigEntry<bool> PickupHotkey = null!;           // 是否启用自动拾取热键
    private ConfigEntry<bool> pickupActive = null!;            // 自动拾取当前的开关态（跨游戏重启持久化）
    internal ConfigEntry<bool> PickUpOwnDrops = null!;         // 是否拾取玩家自己刚丢出来的物品
    internal ConfigEntry<bool> SellExpansion = null!;          // 拉尔菲是否出售仓库扩容
    internal ConfigEntry<bool> AutoQuestItems = null!;         // 基地任务交付自动从仓库提取道具
    internal ConfigEntry<bool> HoldToBuyAmmo = null!;          // 大号弹药箱长按左键连续购买
    internal ConfigEntry<Key> PickupKey = null!;               // 自动拾取切换热键（默认 J）
    private ConfigEntry<MouseShortcut> destroyShortcut = null!;// 销毁物品的“修饰键 + 鼠标键”组合（默认 Alt+左键）
    private ConfigEntry<bool> transitionMarkersEnabled = null!;// 关卡转移点高亮总开关
    private ConfigEntry<Key> transitionMarkerKey = null!;      // 关卡转移点高亮热键（默认 P）
    private bool legacyPickup;                                 // 检测到插件目录存在旧版「自动拾取.dll」时为 true

    // 当旧版「自动拾取.dll」也在加载且新版热键仍为 J 时，禁用新版自动拾取并提示玩家改键，防止两个插件抢按键
    private bool PickupKeyConflict => legacyPickup && PickupKey.Value == Key.J;
    internal bool AutoPickupActive => PickupHotkey.Value && !PickupKeyConflict && pickupActive.Value;

    // 三个在 OnGUI 阶段绘制的画面 HUD 模块实例
    private readonly EnemyHealth enemyHealth = new();
    private readonly OxygenHud oxygenHud = new();
    private readonly TransitionMarkers transitionMarkers = new();

    // 屏幕中下部临时提示横幅（例如“自动拾取已开启”“已增加两行”）的状态与缓存
    private string? notice;
    private float noticeUntil;
    private GUIStyle? noticeStyle;
    private readonly GUIContent noticeContent = new();

    // 兼容旧版配置文件中拆成两个字段的销毁热键枚举
    private enum DestroyModifier { Alt, Shift, Control }

    // Unity 生命周期：插件加载时执行一次，完成“绑定配置 -> 注册菜单 -> 注入 Harmony 补丁”三部曲。
    private void Awake()
    {
        try
        {
            legacyMenu = LegacyPluginLoaded(ModConfigMenu.LegacyPluginGuid, "SulfurModConfig.dll");
            var legacyNumbers = LegacyPluginLoaded(DamageNumbersModule.LegacyPluginGuid, "SulfurDamageNumbers.dll");
            Instance = this;
            ModConfigHost.Initialize(Logger);
            if (!legacyNumbers)
            {
                damageNumbers = new DamageNumbersModule();
                damageNumbers.Initialize(this, Logger);
            }
            RegisterSettings();
            harmony = new Harmony(Guid);
            foreach (var type in typeof(Plugin).Assembly.GetTypes())
            {
                if (type.IsDefined(typeof(HarmonyPatch), false)
                    && !(legacyMenu && BelongsToModule(type, typeof(ModConfigHost)))
                    && !(legacyNumbers && BelongsToModule(type, typeof(DamageNumbersModule))))
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
            }
            Logger.LogInfo("Better SULFUR Experience loaded.");
        }
        catch (Exception error)
        {
            Logger.LogError(error);
            enabled = false;
            OnDestroy();
        }
    }

    private bool LegacyPluginLoaded(string guid, string dll)
    {
        if (!Chainloader.PluginInfos.ContainsKey(guid))
        {
            return false;
        }
        Logger.LogWarning($"旧版 {dll} 已加载，已跳过对应内置补丁。请从 BepInEx/plugins 移除旧 DLL 并重启游戏。");
        return true;
    }

    private void RegisterSettings()
    {
        // 第一步：把所有配置项绑定到 BepInEx/config/local.sulfur.betterexperience.cfg
        ConfigEntry<bool> Enabled(string section, bool initial = true) => Config.Bind(section, "Enabled", initial);
        HealthBars = Enabled("Enemy Health");
        ReuseKits = Enabled("Repair Kit Reuse");
        QuickRepair = Enabled("Quick Repair");
        DestroyItems = Enabled("Destroy Items");
        PickupHotkey = Enabled("Auto Pickup", false); // 自动拾取热键默认关闭，需要玩家手动开启
        pickupActive = Config.Bind("Auto Pickup", "Active", false,
            "The last auto-pickup state selected with the toggle key.");
        PickUpOwnDrops = Config.Bind("Auto Pickup", "Pick Up Own Drops", false);
        SellExpansion = Enabled("Stash Expansion");
        AutoQuestItems = Enabled("Auto Quest Items");
        HoldToBuyAmmo = Enabled("Bulk Ammo Hold");
        PickupKey = Config.Bind("Auto Pickup", "Toggle Key", Key.J);
        transitionMarkersEnabled = Enabled("Transition Markers");
        transitionMarkerKey = Config.Bind("Transition Markers", "Show Key", Key.P);

        // 平滑迁移旧版销毁热键：旧版把修饰键和鼠标键分两条配置存，新版合并为一个 MouseShortcut 位掩码
        var previousModifier = Config.Bind("Destroy Items", "Modifier", DestroyModifier.Alt).Value;
        var previousButton = Config.Bind("Destroy Items", "Mouse Button", PointerEventData.InputButton.Left).Value;
        var inheritedModifier = previousModifier switch
        {
            DestroyModifier.Shift => MouseShortcut.Shift,
            DestroyModifier.Control => MouseShortcut.Ctrl,
            _ => MouseShortcut.Alt
        };
        destroyShortcut = Config.Bind("Destroy Items", "Shortcut", inheritedModifier | MouseShortcutInput.GetButton(previousButton));

        // 第二步：按模块分组注册到内置配置总台，玩家可在「选项 -> Mod 配置」里实时修改
        AddGroup("health", L("Enemy Health", "敌人血量"), Toggle(HealthBars, "Show enemy health", "显示敌人血量"));
        AddGroup("kits", L("Repair Kit Reuse", "维修工具复用"), Toggle(ReuseKits, "Keep remaining repair points", "保留剩余维修值"));
        AddGroup("repair", L("Quick Equipment Repair", "快速维修已装备物品"), Toggle(QuickRepair, "Show in Ralph's dialogue", "在拉尔菲对话中显示"));
        AddGroup("destroy", L("Destroy Items", "销毁物品"), Toggle(DestroyItems, "Enable inventory shortcut", "启用背包销毁快捷键"),
            ModConfigOption.MouseBinding(destroyShortcut, L("Destroy Shortcut", "销毁快捷键")));
        AddGroup("pickup", L("Auto Pickup", "自动拾取"), Toggle(PickupHotkey, "Enable toggle key", "启用自动拾取热键"),
            ModConfigOption.KeyboardBinding(PickupKey, L("Toggle Key", "切换按键")),
            Toggle(PickUpOwnDrops, "Pick up items you dropped", "自动拾取自己丢弃的物品"));
        AddGroup("difficulty", L("Current Save", "当前存档"), ModConfigOption.SessionChoice(L("Difficulty", "难度"),
            OpenDifficulty, (0, L("Very Easy", "极易")), (1, L("Easy", "简单")), (2, L("Medium", "中等")),
            (3, L("Hard", "困难")), (4, L("Hardcore", "硬核"))));
        AddGroup("stash", L("Stash Expansion", "仓库扩容"), Toggle(SellExpansion, "Offer stash expansion", "出售仓库扩容"));
        AddGroup("quest-items", L("Quest Items", "任务道具"),
            Toggle(AutoQuestItems, "Fill quest items from base storage", "自动从基地容器提取任务道具"));
        AddGroup("transitions", L("Transition Markers", "关卡转移点高亮"),
            Toggle(transitionMarkersEnabled, "Show transition markers", "启用转移点标记"),
            ModConfigOption.KeyboardBinding(transitionMarkerKey, L("Show Markers Key", "显示标记按键")));
        AddGroup("bulk-ammo", L("Bulk Ammo Hold", "弹药箱连购"),
            Toggle(HoldToBuyAmmo, "Hold left click to buy ammo", "长按左键连续购买子弹"));
    }

    // Unity 生命周期：所有插件都完成 Awake 之后执行，此时 Chainloader.PluginInfos 已经收集齐全部已加载插件。
    private void Start()
    {
        // 旧版 DLL 可能排在本插件之后加载，到 Start 再核对一次，撤回已由旧版接管的补丁。
        if (!legacyMenu && LegacyPluginLoaded(ModConfigMenu.LegacyPluginGuid, "SulfurModConfig.dll"))
        {
            RemoveModulePatches(typeof(ModConfigHost));
            ModConfigHost.Shutdown();
        }
        if (damageNumbers != null && LegacyPluginLoaded(DamageNumbersModule.LegacyPluginGuid, "SulfurDamageNumbers.dll"))
        {
            RemoveModulePatches(typeof(DamageNumbersModule));
            damageNumbers.Dispose();
            damageNumbers = null;
        }
        legacyPickup = Chainloader.PluginInfos.Values.Any(plugin =>
            string.Equals(Path.GetFileName(plugin.Location), "自动拾取.dll", StringComparison.OrdinalIgnoreCase));
        if (legacyPickup)
        {
            Logger.LogInfo("J is reserved for the existing auto-pickup plugin.");
        }
    }

    private static bool BelongsToModule(Type? type, Type module)
    {
        for (; type != null; type = type.DeclaringType)
        {
            if (type == module)
            {
                return true;
            }
        }
        return false;
    }

    private void RemoveModulePatches(Type module)
    {
        foreach (var original in harmony!.GetPatchedMethods().ToArray())
        {
            var patches = Harmony.GetPatchInfo(original);
            foreach (var patch in patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers).Concat(patches.Finalizers))
            {
                if (patch.owner == Guid && BelongsToModule(patch.PatchMethod.DeclaringType, module))
                {
                    harmony.Unpatch(original, patch.PatchMethod);
                }
            }
        }
    }

    private static ModConfigLabel L(string english, string? chinese = null) => new(english, chinese);
    private static ModConfigOption Toggle(ConfigEntry<bool> entry, string english, string chinese) =>
        ModConfigOption.Toggle(entry, L(english, chinese));

    private void AddGroup(string id, ModConfigLabel label, params ModConfigOption[] options) =>
        groups.Add(ModConfigMenu.RegisterGroup(this, id, label, static () => { }, options));

    // 为配置菜单的「当前存档 -> 难度」提供动态读写器：
    // 只有在局内暂停菜单（已加载有效存档）时才返回可编辑项，标题画面打开配置时返回 null（该项会自动隐藏）。
    private static (int Value, Action<int> Apply)? OpenDifficulty()
    {
        var save = SulfurSaveState.active;
        if (Game == null || Game.gameState != GameState.Paused || Game.PlayerUnit == null || save == null || save.slotIndex <= 0)
        {
            return null;
        }

        return ((int)save.DIFFICULTY, value =>
        {
            // 防呆：打开选项菜单期间如果存档意外切换或不再暂停，拒绝写入避免写串存档
            if (!ReferenceEquals(save, SulfurSaveState.active) || Game == null || Game.gameState != GameState.Paused)
            {
                throw new InvalidOperationException("The active save changed while the options menu was open.");
            }
            var previous = save.DIFFICULTY;
            var difficulty = (SulfurSave.Difficulty)value;
            save.DIFFICULTY = difficulty;
            try
            {
                WriteSave();
            }
            catch
            {
                // 写盘失败时立刻把内存里的难度还原，保证内存和磁盘一致
                save.DIFFICULTY = previous;
                throw;
            }
        });
    }

    // 统一的安全写盘封装（难度修改、快速维修、仓库扩容共用）。
    // 防坑要点：游戏原版 Windows 写盘器在遇到错误后有时会继续回调一个 OK，
    // 所以回调里只要出现过任何非 OK 值就锁住错误结果，绝不被后面的 OK 覆盖掉。
    internal static void WriteSave()
    {
        var result = SaveResults.OK;
        SulfurSaveState.WriteActiveToDisk(value =>
        {
            if (value != SaveResults.OK)
            {
                result = value;
            }
        });
        if (result != SaveResults.OK)
        {
            throw new IOException("SULFUR save write failed: " + result);
        }
    }

    // 在屏幕中下方显示一条持续 2.5 秒的粗体提示条。
    internal void Notify(string message)
    {
        notice = message;
        noticeUntil = Time.unscaledTime + 2.5f;
    }

    internal void ReportError(string message) => Logger.LogError(message);

    // Unity 生命周期：每帧执行，处理“转移点高亮热键”和“自动拾取开关热键”。
    private void Update()
    {
        damageNumbers?.Update();
        var key = transitionMarkerKey.Value;
        var showMarkers = transitionMarkersEnabled.Value && key != Key.None
            && Keyboard.current?[key]?.wasPressedThisFrame == true;
        transitionMarkers.Update(Game, transitionMarkersEnabled.Value, showMarkers);

        if (Game != null && Game.gameState == GameState.Running && PickupHotkey.Value
            && PickupKey.Value != Key.None && Keyboard.current != null
            && Keyboard.current[PickupKey.Value]?.wasPressedThisFrame == true)
        {
            if (PickupKeyConflict)
            {
                Notify(Text("Choose another key for Better SULFUR auto pickup", "J 键由旧自动拾取插件使用，请为新版选择其他键"));
            }
            else
            {
                ToggleAutoPickup();
            }
        }
    }

    // 切换自动拾取开关并立刻落盘，保证重启游戏后仍记住你上次是开还是关。
    // 防坑：先把 BepInEx 的自动写盘关掉，手动调 Config.Save() 以便捕获磁盘写入失败并回滚内存值。
    private void ToggleAutoPickup()
    {
        var previous = pickupActive.Value;
        var autosave = Config.SaveOnConfigSet;
        Config.SaveOnConfigSet = false;
        try
        {
            pickupActive.Value = !previous;
            Config.Save();
        }
        catch (Exception error)
        {
            pickupActive.Value = previous;
            Logger.LogError("Could not save auto-pickup state: " + error);
            Notify(Text("Could not save auto-pickup state", "自动拾取状态保存失败"));
            return;
        }
        finally
        {
            Config.SaveOnConfigSet = autosave;
        }

        Notify(pickupActive.Value ? Text("Auto pickup on", "自动拾取已开启") : Text("Auto pickup off", "自动拾取已关闭"));
    }

    private void LateUpdate() => ModConfigHost.LateUpdate();

    private void OnApplicationFocus(bool hasFocus) => ModConfigHost.OnApplicationFocus(hasFocus);

    // Unity IMGUI 绘制周期：每帧可能因布局/事件触发多次，只在真正重绘（Repaint）阶段画 HUD，省性能且防闪烁。
    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint)
        {
            return;
        }
        damageNumbers?.OnGUI();
        enemyHealth.Draw(HealthBars.Value);
        transitionMarkers.Draw(Game);
        var oxygenBounds = oxygenHud.Draw();

        // 若有未过期的底部通知，绘制居中黑底白字提示框；水下时自动向上抬高，避免挡住氧气槽！
        if (notice != null && Time.unscaledTime < noticeUntil)
        {
            noticeStyle ??= new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = UnityEngine.FontStyle.Bold,
                wordWrap = true,
                richText = false,
                padding = new RectOffset(22, 22, 12, 12)
            };
            noticeStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(Screen.height * 38f / 1080f), 24, 64);
            noticeContent.text = notice;
            var width = Mathf.Min(Screen.width * 0.9f, Mathf.Max(240f, noticeStyle.CalcSize(noticeContent).x + 8f));
            var height = noticeStyle.CalcHeight(noticeContent, width);
            var top = Screen.height * 0.81f - height * 0.5f;
            if (oxygenBounds is Rect bounds)
            {
                // 如果水下氧气槽正在显示，把提示框挪到氧气槽顶部上方，留出 18% 氧气槽高度的间距
                top = Mathf.Min(top, bounds.yMin - height - bounds.height * 0.18f);
            }
            GUI.Box(new Rect((Screen.width - width) * 0.5f, top, width, height), noticeContent, noticeStyle);
        }
    }

    // 插件销毁/热重载时做完整清理：注销配置菜单分组、卸载 Harmony 补丁、释放图标贴图显存。
    private void OnDestroy()
    {
        foreach (var group in groups)
        {
            group.Dispose();
        }
        groups.Clear();
        damageNumbers?.Dispose();
        damageNumbers = null;
        ModConfigHost.Shutdown();
        harmony?.UnpatchSelf();
        harmony = null;
        Instance = null!;
        transitionMarkers.Dispose();
    }

    // Harmony 前置拦截补丁：拦截背包物品被鼠标点击的事件（InventoryItem.OnPointerClick），
    // 当玩家按住配置的“修饰键 + 鼠标键”（默认 Alt + 左键）点击自己背包里的普通可售物品时，直接销毁它。
    // 返回 false 表示吞掉这次点击，避免原版再把它拿起来拖拽或使用。
    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.OnPointerClick))]
    private static class DestroyOnClick
    {
        private static bool Prefix(InventoryItem __instance, PointerEventData pointerEventData)
        {
            var keyboard = Keyboard.current;
            // 安全红线：仅在背包界面、未处于拖拽中、且物品就在玩家主背包里时生效；
            // 同时严格禁止销毁任务关联道具、不可出售物品、以及带回教堂可解锁检查点的关键道具。
            if (!Instance.DestroyItems.Value || Game == null || Game.gameState != GameState.Inventory
                || __instance.isBeingDragged || !__instance.OwnedByPlayer || keyboard == null || UI == null
                || __instance.ContainingGrid != UI.PlayerBackpackGrid
                || __instance.itemDefinition.purgeQuestsWithThisItem || !__instance.itemDefinition.sellable
                || __instance.itemDefinition.unlocksCheckpointWhenBroughtToChurch)
            {
                return true;
            }
            var modifiers = MouseShortcutInput.GetModifiers(keyboard);
            var button = MouseShortcutInput.GetButton(pointerEventData.button);
            if (modifiers == MouseShortcut.None || button == MouseShortcut.None
                || (modifiers | button) != Instance.destroyShortcut.Value)
            {
                return true;
            }
            __instance.GetRemovedByExternalFactor("Better SULFUR inventory shortcut");
            return false;
        }
    }
}
