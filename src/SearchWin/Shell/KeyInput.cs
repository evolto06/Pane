using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace SearchWin.Shell;

/// <summary>
/// Maps WinUI key events to <see cref="KeyCombo"/> for shortcuts pressed while the chrome has focus.
/// (Keys pressed inside a page arrive through page_keys.js instead.)
/// </summary>
public static class KeyInput
{
    public static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    public static bool TryToKeyCombo(VirtualKey key, bool ctrl, bool shift, bool alt, out KeyCombo combo)
    {
        combo = default;
        string? name = key switch
        {
            VirtualKey.Escape => "escape",
            VirtualKey.Tab => "tab",
            VirtualKey.Enter => "return",
            VirtualKey.Left => "left",
            VirtualKey.Right => "right",
            VirtualKey.Up => "up",
            VirtualKey.Down => "down",
            (VirtualKey)188 => ",",
            (VirtualKey)219 => "[",
            (VirtualKey)221 => "]",
            >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)('0' + (key - VirtualKey.Number0))).ToString(),
            >= VirtualKey.A and <= VirtualKey.Z => ((char)('a' + (key - VirtualKey.A))).ToString(),
            _ => null
        };

        if (name is null) return false;
        if (!ctrl && !alt && name != "escape") return false;

        combo = new KeyCombo(name, Ctrl: ctrl, Shift: shift, Alt: alt);
        return true;
    }
}
