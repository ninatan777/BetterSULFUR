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
    private const PlayerSetting.SettingCategory ModCategory = (PlayerSetting.SettingCategory)1000;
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
                ___checkboxToggle.SetIsOnWithoutNotify(setting.Value > 0.5f);
            }
            ___setting.onValueChanged?.Invoke(setting.Value);
            __instance.SetLabel(SaveLabel(___setting.prettyLabel, saved));
            return false;
        }
    }

    private static string SaveLabel(string label, bool saved) =>
        saved ? label : label + Text(" (save failed)", "（保存失败）");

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

    private sealed class Setting
    {
        private readonly ModConfigMenu.Registration mod;
        private readonly Action<int>? applyToSession;
        internal ModConfigOption Option { get; }
        internal float Value { get; private set; }

        internal Setting(ModConfigMenu.Registration mod, ModConfigOption option, (int Value, Action<int> Apply)? session)
        {
            this.mod = mod;
            Option = option;
            applyToSession = session?.Apply;
            Value = session.HasValue ? option.ChoiceIndex(session.Value.Value) : option.Read();
        }

        internal float Snap(float value)
        {
            var snapped = Option.Minimum + Mathf.Round((value - Option.Minimum) / Option.Step) * Option.Step;
            return value >= Option.Maximum ? Option.Maximum : Mathf.Clamp(snapped, Option.Minimum, Option.Maximum);
        }

        internal bool Apply(float value)
        {
            if (!mod.IsRegistered)
            {
                return false;
            }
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

    private sealed class Page
    {
        private readonly List<PlayerSetting> rows = new();
        private readonly List<(int Index, PlayerSetting Row, Setting Setting)> bindingRows = new();
        private Dictionary<string, PlayerSetting>? gameSettings;

        internal void AddRows(Dictionary<string, PlayerSetting> settings, bool inGame)
        {
            // The original menu looks up a row by name during construction.
            gameSettings = settings;
            foreach (var mod in ModConfigMenu.RegisteredMods)
            {
                var hasHeader = false;
                foreach (var option in mod.Options)
                {
                    var session = inGame ? option.OpenSession?.Invoke() : null;
                    if (option.Entry == null && !session.HasValue)
                    {
                        continue;
                    }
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
            row.orderPriority = rows.Count;
            rows.Add(row);
            gameSettings!.Add(row.name, row);
            return row;
        }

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
