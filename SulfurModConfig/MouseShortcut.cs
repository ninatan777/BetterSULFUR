using System;
using System.Collections.Generic;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace SulfurModConfig;

[Flags]
public enum MouseShortcut
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4,
    Alt = 8,
    Shift = 16,
    Ctrl = 32
}

public static class MouseShortcutInput
{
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

    public static MouseShortcut GetButton(PointerEventData.InputButton button) => button switch
    {
        PointerEventData.InputButton.Left => MouseShortcut.Left,
        PointerEventData.InputButton.Right => MouseShortcut.Right,
        PointerEventData.InputButton.Middle => MouseShortcut.Middle,
        _ => MouseShortcut.None
    };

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
