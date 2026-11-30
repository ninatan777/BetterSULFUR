/*
 * ============================================================================
 * 【模块导读】热键与鼠标组合键实时录制器（ModConfigHost 局部类）
 * ============================================================================
 * 负责功能：
 *   当玩家在「Mod 配置」里点击一个热键按钮（如「切换按键 [ J ]」或「销毁快捷键 [ Alt + 左键 ]」）时：
 *   1. 复用游戏原版按键重绑遮罩层（`rebindOverlay`），弹出中/英文操作提示；
 *   2. 监听 Unity 新输入系统最底层的 `InputSystem.onEvent`，支持单键盘键录制与“修饰键 + 鼠标键”组合录制；
 *   3. 录制期间按 ESC 取消只会关闭录制弹窗，绝不会把整个选项菜单一起关掉；
 *   4. 确认新键位后立即落盘保存并刷新按钮显示，窗口失焦或关闭菜单时自动安全中止录制。
 *
 * 切入的游戏原版点位：
 *   - OptionsScreen.HandleCancel（前置拦截 Prefix）：录制热键期间拦截 ESC 取消事件，避免关掉整个选项页。
 *
 * 【常见可调参数】
 *   本文件为输入录制状态机，无常规手调数值；若想修改录制弹窗提示文案，可见 BindingCapture 构造函数第 107~108 行。
 * ============================================================================
 */
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace BetterSulfur.ModConfig;

internal static partial class ModConfigHost
{
    // 全局同一时刻只允许存在一个进行中的热键录制会话
    private static BindingCapture? capture;

    // 拼接热键按钮的显示文字，例如：“切换按键   [ J ]” 或 “销毁快捷键   [ Alt + 左键 ]”。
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

    // 玩家录制到一半 Alt+Tab 切出游戏窗口时，自动取消录制并还原遮罩层，防止切回来卡死在弹窗里。
    internal static void OnApplicationFocus(bool focused)
    {
        if (!focused)
        {
            FinishCapture();
        }
    }

    // 在 LateUpdate 中推进录制收尾（等录到的按键彻底松开后再关弹窗并保存，避免按键抬起事件漏给底层 UI）。
    internal static void LateUpdate()
    {
        if (capture != null && capture.Tick())
        {
            FinishCapture();
        }
    }

    // Harmony 前置拦截补丁：拦截原版 OptionsScreen.HandleCancel（按 ESC 退出选项页）。
    // 为什么需要它：录制时玩家按 ESC 是为了“取消本次录制”，而不是“关闭整个选项菜单”；
    // 只要当前页面正在录制，就返回 false 拦截原版关闭菜单逻辑。
    [HarmonyPatch(typeof(OptionsScreen), nameof(OptionsScreen.HandleCancel))]
    private static class KeepMenuOpenWhileRecording
    {
        private static bool Prefix(OptionsScreen __instance) => capture?.Screen != __instance;
    }

    // 单次热键录制会话的状态机
    private sealed class BindingCapture
    {
        internal OptionsScreen Screen { get; }
        internal Page Page { get; }
        private readonly GameObject overlay;
        private readonly TextMeshProUGUI? prompt;
        private readonly string? previousPrompt;     // 备份原版遮罩层的原始文案，结束时原样还回去
        private readonly Setting setting;
        private readonly PlayerSetting row;
        private readonly OptionsScreenOption button;
        private readonly int startedAt = Time.frameCount; // 记录开始录制时的帧号，用于忽略启动当帧的鼠标点击残留
        private ButtonControl? capturedControl;      // 已经捕获到的触发按键控件（等待其彻底松开后才收尾）
        private int? capturedValue;                  // 捕获到的新键值（null 表示玩家按了 ESC 取消）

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
            // 订阅 Unity InputSystem 底层事件流，这样无论哪个键被按下都能在原版 UI 消费前第一时间拿到
            InputSystem.onEvent += OnInput;
        }

        // 每帧 LateUpdate 调用；返回 true 表示本次录制已圆满完成或异常失效，通知外层关闭弹窗。
        internal bool Tick()
        {
            if (Screen == null || !Screen.IsShown || button == null)
            {
                return true;
            }
            if (capturedControl != null)
            {
                // 防坑要点：录到按键（包括 ESC）后，必须等到玩家松开该键且跳过“刚松开的那一帧”才真正结束！
                // 否则如果按完就立刻把 capture 置空，同一帧的 ESC 抬起或键盘确认事件会被原版选项菜单吃掉导致误操作。
                if (capturedControl.isPressed || capturedControl.wasReleasedThisFrame)
                {
                    return false;
                }
                if (capturedValue.HasValue)
                {
                    // 确认新热键：立即写入配置并自动保存，同时刷新按钮上的“[ 新键名 ]”文字
                    var saved = setting.Apply(capturedValue.Value);
                    row.currentValue = setting.Value;
                    row.prettyLabel = BindingLabel(setting);
                    button.SetLabel(SaveLabel(row.prettyLabel, saved));
                }
                return true;
            }
            return false;
        }

        // 底层输入事件回调：过滤掉非状态事件与启动当帧残留，识别 ESC 取消、键盘单键或“修饰键 + 鼠标键”。
        private void OnInput(InputEventPtr inputEvent, InputDevice device)
        {
            // 防坑：跳过 Time.frameCount == startedAt（开始录制的那一帧），避免把刚才点开录制按钮的那下左键给录进去
            if (capturedControl != null || Time.frameCount == startedAt
                || (!inputEvent.IsA<StateEvent>() && !inputEvent.IsA<DeltaStateEvent>()))
            {
                return;
            }
            if (device is Keyboard keyboard)
            {
                // 任何模式下按 ESC 都只记下 capturedControl 而不设 capturedValue -> 松手后取消录制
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
            // 修饰键 + 鼠标键模式：必须先按住 Ctrl / Alt / Shift 中至少一个修饰键，再点左/右/中键才生效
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

        // 判断某个按键在这个底层输入事件里是不是“从没按下变成刚按下”（上升沿触发，防长按连发）。
        private static bool Pressed(ButtonControl control, InputEventPtr inputEvent) =>
            !control.isPressed && control.ReadValueFromEvent(inputEvent, out var value) && value >= control.pressPointOrDefault;

        private void RecordClick(ButtonControl control, MouseShortcut shortcut)
        {
            capturedControl = control;
            capturedValue = (int)shortcut;
        }

        // 清理录制态：退订底层输入事件、恢复原版重绑遮罩层的原始文本并隐藏遮罩。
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
