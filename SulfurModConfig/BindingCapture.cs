using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace SulfurModConfig;

public sealed partial class Plugin
{
    private static BindingCapture? capture;

    private static string BindingLabel(Setting setting)
    {
        var value = (int)setting.Value;
        var name = setting.Option.Binding == ModConfigOption.BindingKind.Keyboard
            ? ((Key)value).ToString()
            : MouseShortcutInput.Display((MouseShortcut)value, Chinese);
        return setting.Option.Label.InLanguage(Chinese) + "   [ " + name + " ]";
    }

    private static void FinishCapture()
    {
        var current = capture;
        capture = null;
        current?.Close();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused)
        {
            FinishCapture();
        }
    }

    private void LateUpdate()
    {
        if (capture != null && capture.Tick())
        {
            FinishCapture();
        }
    }

    [HarmonyPatch(typeof(OptionsScreen), nameof(OptionsScreen.HandleCancel))]
    private static class KeepMenuOpenWhileRecording
    {
        private static bool Prefix(OptionsScreen __instance) => capture?.Screen != __instance;
    }

    private sealed class BindingCapture
    {
        internal OptionsScreen Screen { get; }
        internal Page Page { get; }
        private readonly GameObject overlay;
        private readonly TextMeshProUGUI? prompt;
        private readonly string? previousPrompt;
        private readonly Setting setting;
        private readonly PlayerSetting row;
        private readonly OptionsScreenOption button;
        private readonly int startedAt = Time.frameCount;
        private ButtonControl? capturedControl;
        private int? capturedValue;

        internal BindingCapture(OptionsScreen screen, GameObject overlay, Page page, Setting setting,
            PlayerSetting row, OptionsScreenOption button)
        {
            Screen = screen;
            Page = page;
            this.overlay = overlay;
            this.setting = setting;
            this.row = row;
            this.button = button;
            prompt = overlay.GetComponentInChildren<TextMeshProUGUI>(includeInactive: true);
            if (prompt != null)
            {
                previousPrompt = prompt.text;
                prompt.text = setting.Option.Binding == ModConfigOption.BindingKind.Keyboard
                    ? Text("Press a key  •  Esc to cancel", "按下一个键 · Esc 取消")
                    : Text("Hold Ctrl, Alt or Shift, then click  •  Esc to cancel", "按住 Ctrl、Alt 或 Shift，再点击鼠标 · Esc 取消");
            }
            overlay.SetActive(true);
            InputSystem.onEvent += OnInput;
        }

        internal bool Tick()
        {
            if (Screen == null || !Screen.IsShown || button == null)
            {
                return true;
            }
            if (capturedControl != null)
            {
                if (capturedControl.isPressed || capturedControl.wasReleasedThisFrame)
                {
                    return false;
                }
                if (capturedValue.HasValue)
                {
                    var saved = setting.Apply(capturedValue.Value);
                    row.currentValue = setting.Value;
                    row.prettyLabel = BindingLabel(setting);
                    button.SetLabel(SaveLabel(row.prettyLabel, saved));
                }
                return true;
            }
            return false;
        }

        private void OnInput(InputEventPtr inputEvent, InputDevice device)
        {
            if (capturedControl != null || Time.frameCount == startedAt
                || (!inputEvent.IsA<StateEvent>() && !inputEvent.IsA<DeltaStateEvent>()))
            {
                return;
            }
            if (device is Keyboard keyboard)
            {
                if (Pressed(keyboard.escapeKey, inputEvent))
                {
                    capturedControl = keyboard.escapeKey;
                    return;
                }
                if (setting.Option.Binding == ModConfigOption.BindingKind.Keyboard)
                {
                    foreach (var key in keyboard.allKeys)
                    {
                        if (key.keyCode != Key.None && Pressed(key, inputEvent))
                        {
                            capturedControl = key;
                            capturedValue = (int)key.keyCode;
                            break;
                        }
                    }
                }
                return;
            }
            if (device is Mouse mouse && setting.Option.Binding == ModConfigOption.BindingKind.ModifiedMouse)
            {
                var modifiers = MouseShortcutInput.GetModifiers(Keyboard.current);
                if (modifiers == MouseShortcut.None)
                {
                    return;
                }
                if (Pressed(mouse.leftButton, inputEvent))
                {
                    RecordClick(mouse.leftButton, MouseShortcut.Left | modifiers);
                }
                else if (Pressed(mouse.rightButton, inputEvent))
                {
                    RecordClick(mouse.rightButton, MouseShortcut.Right | modifiers);
                }
                else if (Pressed(mouse.middleButton, inputEvent))
                {
                    RecordClick(mouse.middleButton, MouseShortcut.Middle | modifiers);
                }
            }
        }

        private static bool Pressed(ButtonControl control, InputEventPtr inputEvent) =>
            !control.isPressed && control.ReadValueFromEvent(inputEvent, out var value) && value >= control.pressPointOrDefault;

        private void RecordClick(ButtonControl control, MouseShortcut shortcut)
        {
            capturedControl = control;
            capturedValue = (int)shortcut;
        }

        internal void Close()
        {
            InputSystem.onEvent -= OnInput;
            if (prompt != null)
            {
                prompt.text = previousPrompt;
            }
            if (overlay != null)
            {
                overlay.SetActive(false);
            }
        }
    }
}
