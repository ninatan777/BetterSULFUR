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
using SulfurModConfig;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace BetterSulfur;

[BepInPlugin(Guid, "Better SULFUR Experience", "1.1.11")]
[BepInProcess("Sulfur.exe")]
[BepInDependency(ModConfigMenu.PluginGuid, "1.2.1")]
[BepInDependency(SulfurDamageNumbers.Plugin.PluginGuid, "1.2.0")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "local.sulfur.betterexperience";
    internal static Plugin Instance { get; private set; } = null!;
    internal static GameManager Game => StaticInstance<GameManager>.Instance;
    internal static UIManager UI => StaticInstance<UIManager>.Instance;
    internal static string Text(string english, string chinese) =>
        LocalizationManager.CurrentLanguageCode?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? chinese : english;

    private readonly List<IDisposable> groups = new();
    private Harmony? harmony;
    internal ConfigEntry<bool> HealthBars = null!;
    internal ConfigEntry<bool> ReuseKits = null!;
    internal ConfigEntry<bool> QuickRepair = null!;
    internal ConfigEntry<bool> DestroyItems = null!;
    internal ConfigEntry<bool> PickupHotkey = null!;
    private ConfigEntry<bool> pickupActive = null!;
    internal ConfigEntry<bool> PickUpOwnDrops = null!;
    internal ConfigEntry<bool> SellExpansion = null!;
    internal ConfigEntry<bool> AutoQuestItems = null!;
    internal ConfigEntry<bool> HoldToBuyAmmo = null!;
    internal ConfigEntry<Key> PickupKey = null!;
    private ConfigEntry<MouseShortcut> destroyShortcut = null!;
    private ConfigEntry<bool> transitionMarkersEnabled = null!;
    private ConfigEntry<Key> transitionMarkerKey = null!;
    private bool legacyPickup;
    private bool PickupKeyConflict => legacyPickup && PickupKey.Value == Key.J;
    internal bool AutoPickupActive => PickupHotkey.Value && !PickupKeyConflict && pickupActive.Value;
    private readonly EnemyHealth enemyHealth = new();
    private readonly OxygenHud oxygenHud = new();
    private readonly TransitionMarkers transitionMarkers = new();
    private string? notice;
    private float noticeUntil;
    private GUIStyle? noticeStyle;
    private readonly GUIContent noticeContent = new();

    private enum DestroyModifier { Alt, Shift, Control }

    private void Awake()
    {
        Instance = this;
        ConfigEntry<bool> Enabled(string section, bool initial = true) => Config.Bind(section, "Enabled", initial);
        HealthBars = Enabled("Enemy Health");
        ReuseKits = Enabled("Repair Kit Reuse");
        QuickRepair = Enabled("Quick Repair");
        DestroyItems = Enabled("Destroy Items");
        PickupHotkey = Enabled("Auto Pickup", false);
        pickupActive = Config.Bind("Auto Pickup", "Active", false,
            "The last auto-pickup state selected with the toggle key.");
        PickUpOwnDrops = Config.Bind("Auto Pickup", "Pick Up Own Drops", false);
        SellExpansion = Enabled("Stash Expansion");
        AutoQuestItems = Enabled("Auto Quest Items");
        HoldToBuyAmmo = Enabled("Bulk Ammo Hold");
        PickupKey = Config.Bind("Auto Pickup", "Toggle Key", Key.J);
        transitionMarkersEnabled = Enabled("Transition Markers");
        transitionMarkerKey = Config.Bind("Transition Markers", "Show Key", Key.P);
        var previousModifier = Config.Bind("Destroy Items", "Modifier", DestroyModifier.Alt).Value;
        var previousButton = Config.Bind("Destroy Items", "Mouse Button", PointerEventData.InputButton.Left).Value;
        var inheritedModifier = previousModifier switch
        {
            DestroyModifier.Shift => MouseShortcut.Shift,
            DestroyModifier.Control => MouseShortcut.Ctrl,
            _ => MouseShortcut.Alt
        };
        destroyShortcut = Config.Bind("Destroy Items", "Shortcut", inheritedModifier | MouseShortcutInput.GetButton(previousButton));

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

        harmony = new Harmony(Guid);
        try
        {
            harmony.PatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("Better SULFUR Experience loaded.");
        }
        catch (Exception error)
        {
            harmony.UnpatchSelf();
            foreach (var group in groups)
            {
                group.Dispose();
            }
            Logger.LogError(error);
            enabled = false;
        }
    }

    private void Start()
    {
        legacyPickup = Chainloader.PluginInfos.Values.Any(plugin =>
            string.Equals(Path.GetFileName(plugin.Location), "自动拾取.dll", StringComparison.OrdinalIgnoreCase));
        if (legacyPickup)
        {
            Logger.LogInfo("J is reserved for the existing auto-pickup plugin.");
        }
    }

    private static ModConfigLabel L(string english, string? chinese = null) => new(english, chinese);
    private static ModConfigOption Toggle(ConfigEntry<bool> entry, string english, string chinese) =>
        ModConfigOption.Toggle(entry, L(english, chinese));

    private void AddGroup(string id, ModConfigLabel label, params ModConfigOption[] options) =>
        groups.Add(ModConfigMenu.RegisterGroup(this, id, label, static () => { }, options));

    private static (int Value, Action<int> Apply)? OpenDifficulty()
    {
        var save = SulfurSaveState.active;
        if (Game == null || Game.gameState != GameState.Paused || Game.PlayerUnit == null || save == null || save.slotIndex <= 0)
        {
            return null;
        }

        return ((int)save.DIFFICULTY, value =>
        {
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
                save.DIFFICULTY = previous;
                throw;
            }
        });
    }

    internal static void WriteSave()
    {
        var result = SaveResults.OK;
        SulfurSaveState.WriteActiveToDisk(value =>
        {
            // The Windows writer can report OK after an error.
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

    internal void Notify(string message)
    {
        notice = message;
        noticeUntil = Time.unscaledTime + 2.5f;
    }

    internal void ReportError(string message) => Logger.LogError(message);

    private void Update()
    {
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

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint)
        {
            return;
        }
        enemyHealth.Draw(HealthBars.Value);
        transitionMarkers.Draw(Game);
        var oxygenBounds = oxygenHud.Draw();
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
                top = Mathf.Min(top, bounds.yMin - height - bounds.height * 0.18f);
            }
            GUI.Box(new Rect((Screen.width - width) * 0.5f, top, width, height), noticeContent, noticeStyle);
        }
    }

    private void OnDestroy()
    {
        foreach (var group in groups)
        {
            group.Dispose();
        }
        harmony?.UnpatchSelf();
        transitionMarkers.Dispose();
    }

    [HarmonyPatch(typeof(InventoryItem), nameof(InventoryItem.OnPointerClick))]
    private static class DestroyOnClick
    {
        private static bool Prefix(InventoryItem __instance, PointerEventData pointerEventData)
        {
            var keyboard = Keyboard.current;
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
