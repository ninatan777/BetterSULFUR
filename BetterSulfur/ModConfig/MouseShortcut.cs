/*
 * ============================================================================
 * 【模块导读】「修饰键 + 鼠标键」组合快捷键位掩码工具（BetterSulfur.ModConfig 公共类型）
 * ============================================================================
 * 负责功能：
 *   用 C# 的 `[Flags]` 位标志枚举 `MouseShortcut`，把“Ctrl / Alt / Shift 任意组合 + 鼠标左/右/中键”
 *   压缩成一个可被 BepInEx ConfigEntry 直接读写保存的枚举值（例如 `Alt | Left` 存成配置文本 `Left, Alt`），
 *   并提供从实时键盘/鼠标事件提取位掩码、以及格式化中/英文展示名（如 `Alt + 左键`）的工具方法。
 *   被 BetterSulfur/Plugin.cs（背包销毁物品快捷键）和 BetterSulfur/ModConfig/BindingCapture.cs 共用。
 *
 * 切入的游戏原版点位：
 *   本文件为纯 C# 数据结构与辅助方法，无 Harmony 补丁。
 *
 * 【常见可调参数】
 *   无常规手调参数；销毁物品的默认快捷键可在 BetterSulfur/Plugin.cs 的 Awake 中调整，或在游戏内「Mod 配置」直接录制。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace BetterSulfur.ModConfig;

// 位标志枚举：每一项都是 2 的幂（1, 2, 4, 8, 16, 32），可以用按位或 `|` 自由拼装成组合键，
// 例如 `MouseShortcut.Ctrl | MouseShortcut.Shift | MouseShortcut.Right`。
[Flags]
public enum MouseShortcut
{
    None = 0,
    Left = 1,    // 鼠标左键
    Right = 2,   // 鼠标右键
    Middle = 4,  // 鼠标中键
    Alt = 8,     // Alt 修饰键
    Shift = 16,  // Shift 修饰键
    Ctrl = 32    // Ctrl 修饰键
}

public static class MouseShortcutInput
{
    // 读取键盘此刻正按住的所有修饰键，合并为 MouseShortcut 位掩码。
    public static MouseShortcut GetModifiers(Keyboard? keyboard)
    {
        if (keyboard == null)
        {
            return MouseShortcut.None;
        }
        var value = MouseShortcut.None;
        if (keyboard.altKey.isPressed)
        {
            value |= MouseShortcut.Alt;
        }
        if (keyboard.shiftKey.isPressed)
        {
            value |= MouseShortcut.Shift;
        }
        if (keyboard.ctrlKey.isPressed)
        {
            value |= MouseShortcut.Ctrl;
        }
        return value;
    }

    // 将 Unity EventSystem 的鼠标按键枚举映射成对应的 MouseShortcut 标志位。
    public static MouseShortcut GetButton(PointerEventData.InputButton button) => button switch
    {
        PointerEventData.InputButton.Left => MouseShortcut.Left,
        PointerEventData.InputButton.Right => MouseShortcut.Right,
        PointerEventData.InputButton.Middle => MouseShortcut.Middle,
        _ => MouseShortcut.None
    };

    // 按固定顺序（Ctrl -> Alt -> Shift -> 鼠标键）把组合键格式化为人类可读的文本，例如 "Ctrl + Alt + 左键"。
    internal static string Display(MouseShortcut value, bool chinese)
    {
        var parts = new List<string>(4);
        if ((value & MouseShortcut.Ctrl) != 0) parts.Add("Ctrl");
        if ((value & MouseShortcut.Alt) != 0) parts.Add("Alt");
        if ((value & MouseShortcut.Shift) != 0) parts.Add("Shift");
        if ((value & MouseShortcut.Left) != 0) parts.Add(chinese ? "左键" : "Left Click");
        if ((value & MouseShortcut.Right) != 0) parts.Add(chinese ? "右键" : "Right Click");
        if ((value & MouseShortcut.Middle) != 0) parts.Add(chinese ? "中键" : "Middle Click");
        return string.Join(" + ", parts);
    }
}
