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

[BepInPlugin(ModConfigMenu.PluginGuid, "SULFUR Mod Config", "1.2.0")]
[BepInProcess("Sulfur.exe")]
public sealed partial class Plugin : BaseUnityPlugin
{
    private const PlayerSetting.SettingCategory ModCategory = (PlayerSetting.SettingCategory)1000;
    private static readonly ConditionalWeakTable<OptionsScreen, Page> Pages = new();
    private static readonly ConditionalWeakTable<PlayerSetting, Draft> EditableRows = new();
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
                page ??= Pages.GetValue(__instance, _ => new Page(___isInGameScene));
                __state = page;
                page.AddRows(StaticInstance<AsyncAssetLoading>.Instance.playerSettings);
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
            ___options[___options.Count - 1].onButtonPressed += __instance.Hide;
            if (__state.SaveRow != null)
            {
                __state.AttachSaveButton(___options[___options.Count - 2]);
            }
        }

        private static void Finalizer(Page? __state) => __state?.RemoveTemporarySettings();
    }

    [HarmonyPatch(typeof(OptionsScreenOption), nameof(OptionsScreenOption.SetSetting))]
    private static class FormatSaveButton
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
    private static class EditDraft
    {
        private static bool Prefix(PlayerSetting ___setting, Slider ___slider, Toggle ___checkboxToggle, float ___currentValueFloat,
            OptionsScreen ___optionsScreen)
        {
            if (___setting == null || !EditableRows.TryGetValue(___setting, out var draft))
            {
                return true;
            }

            draft.Value = ___setting.settingType switch
            {
                PlayerSetting.SettingType.Alternative => ___currentValueFloat,
                PlayerSetting.SettingType.Bool => ___checkboxToggle.isOn ? 1f : 0f,
                _ => draft.Snap(___slider.value)
            };
            ___setting.currentValue = draft.Value;
            if (___setting.settingType != PlayerSetting.SettingType.Alternative)
            {
                ___setting.onValueChanged?.Invoke(draft.Value);
            }
            if (Pages.TryGetValue(___optionsScreen, out var page))
            {
                page.ResetSaveStatus();
            }
            return false;
        }
    }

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

    private sealed class Draft
    {
        internal ModConfigOption Option { get; }
        internal float Original { get; set; }
        internal float Value { get; set; }
        internal Action<int>? ApplyToSession { get; }

        internal Draft(ModConfigOption option, (int Value, Action<int> Apply)? session)
        {
            Option = option;
            ApplyToSession = session?.Apply;
            Original = Value = session.HasValue ? option.ChoiceIndex(session.Value.Value) : option.Read();
        }

        internal float Snap(float value)
        {
            var snapped = Option.Minimum + Mathf.Round((value - Option.Minimum) / Option.Step) * Option.Step;
            return value >= Option.Maximum ? Option.Maximum : Mathf.Clamp(snapped, Option.Minimum, Option.Maximum);
        }
    }

    private sealed class Page
    {
        private readonly List<(ModConfigMenu.Registration Mod, Draft[] Settings)> mods = new();
        private readonly bool inGame;
        private readonly List<PlayerSetting> rows = new();
        private readonly List<(int Index, PlayerSetting Row, Draft Draft)> bindingRows = new();
        private Dictionary<string, PlayerSetting>? gameSettings;
        private OptionsScreenOption? saveButton;
        private string? saveStatus;

        internal PlayerSetting? SaveRow { get; private set; }

        internal Page(bool inGame)
        {
            this.inGame = inGame;
            foreach (var mod in ModConfigMenu.RegisteredMods)
            {
                var drafts = new List<Draft>();
                foreach (var option in mod.Options)
                {
                    var session = inGame ? option.OpenSession?.Invoke() : null;
                    if (option.Entry != null || session.HasValue)
                    {
                        drafts.Add(new Draft(option, session));
                    }
                }
                if (drafts.Count > 0)
                {
                    mods.Add((mod, drafts.ToArray()));
                }
            }
        }

        internal void AddRows(Dictionary<string, PlayerSetting> settings)
        {
            // The original menu looks up a row by name during construction.
            gameSettings = settings;
            foreach (var (mod, drafts) in mods)
            {
                if (!mod.IsRegistered)
                {
                    continue;
                }

                AddRow(PlayerSetting.SettingType.Info, "<color=#F9CF61><b>" + mod.Title.InLanguage(Chinese) + "</b></color>");
                foreach (var draft in drafts)
                {
                    var option = draft.Option;
                    var isBinding = option.Binding != ModConfigOption.BindingKind.None;
                    var type = isBinding ? PlayerSetting.SettingType.Button
                        : option.Labels != null ? PlayerSetting.SettingType.Alternative
                        : option.Entry?.SettingType == typeof(bool) ? PlayerSetting.SettingType.Bool : PlayerSetting.SettingType.Slider;
                    var row = AddRow(type, isBinding ? BindingLabel(draft) : option.Label.InLanguage(Chinese));
                    if (isBinding)
                    {
                        bindingRows.Add((rows.Count - 1, row, draft));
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
                    row.currentValue = draft.Value;
                    EditableRows.Add(row, draft);
                }
            }

            if (rows.Count == 0)
            {
                AddRow(PlayerSetting.SettingType.Info, Text("No configurable mods", "没有可配置的 Mod"));
            }
            else
            {
                SaveRow = AddRow(PlayerSetting.SettingType.Button, saveStatus ?? Text("Save and Apply", "保存并应用"));
            }
            AddRow(PlayerSetting.SettingType.Button, inGame ? Text("Back", "返回") : Text("Back to Main Menu", "返回主菜单"));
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
            SaveRow = null;
            saveButton = null;
        }

        internal void AttachSaveButton(OptionsScreenOption button)
        {
            saveButton = button;
            button.onButtonPressed += Save;
        }

        internal void AttachBindingRows(OptionsScreen screen, GameObject overlay, List<OptionsScreenOption> options)
        {
            foreach (var (index, row, draft) in bindingRows)
            {
                var button = options[index];
                button.onButtonPressed += () =>
                {
                    if (capture == null)
                    {
                        capture = new BindingCapture(screen, overlay, this, draft, row, button);
                    }
                };
            }
        }

        internal void ResetSaveStatus()
        {
            if (saveStatus != null)
            {
                SetSaveStatus(null);
            }
        }

        private void SetSaveStatus(string? status)
        {
            saveStatus = status;
            if (SaveRow != null && saveButton != null)
            {
                var label = status ?? Text("Save and Apply", "保存并应用");
                SaveRow.prettyLabel = label;
                saveButton.SetLabel(label);
            }
        }

        private void Save()
        {
            var failed = false;
            var applied = 0;
            foreach (var (mod, settings) in mods)
            {
                var changed = settings.Where(draft => draft.Value != draft.Original).ToArray();
                if (mod.IsRegistered && changed.Length > 0)
                {
                    var configChanges = changed.Where(draft => draft.ApplyToSession == null).ToArray();
                    if (configChanges.Length > 0)
                    {
                        if (TryApply(mod, configChanges))
                        {
                            foreach (var draft in configChanges)
                            {
                                draft.Original = draft.Value = draft.Option.Read();
                            }
                            applied++;
                        }
                        else
                        {
                            failed = true;
                        }
                    }
                    foreach (var draft in changed.Where(draft => draft.ApplyToSession != null))
                    {
                        try
                        {
                            draft.ApplyToSession!(draft.Option.Choices![(int)draft.Value]);
                            draft.Original = draft.Value;
                            applied++;
                        }
                        catch (Exception error)
                        {
                            failed = true;
                            log.LogError(error);
                        }
                    }
                }
            }

            SetSaveStatus(failed ? Text("Apply failed. Retry", "应用失败，点击重试")
                : applied > 0 ? Text("Saved and applied", "已保存并应用")
                : Text("No changes to apply", "没有待应用的更改"));
        }

        private static bool TryApply(ModConfigMenu.Registration mod, Draft[] changed)
        {
            var config = mod.Config;
            var original = changed.Select(draft => draft.Option.Entry!.BoxedValue).ToArray();
            var autosave = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            try
            {
                foreach (var draft in changed)
                {
                    draft.Option.Entry!.BoxedValue = draft.Option.ToValue(draft.Value);
                }
                config.Save();
                config.Reload();
                mod.ReloadOptions();
                log.LogInfo("Saved and applied configuration for " + mod.Guid);
                return true;
            }
            catch (Exception error)
            {
                log.LogError("Could not apply configuration for " + mod.Guid + ": " + error);
                try
                {
                    for (var i = 0; i < changed.Length; i++)
                    {
                        changed[i].Option.Entry!.BoxedValue = original[i];
                    }
                    config.Save();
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
}
