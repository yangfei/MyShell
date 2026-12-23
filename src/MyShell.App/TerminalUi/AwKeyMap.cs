using AwAUI.Platform;
using AwAUI.UI;
using MyShell.TermCore;

namespace MyShell.App.TerminalUi;

/// <summary>把界面框架的按键事件换成终端核心的按键描述（终端核心不依赖界面框架，这样它可以单独测试）。</summary>
internal static class AwKeyMap
{
    public static KeyStroke ToStroke(KeyEvent e)
    {
        var m = e.Modifiers;
        return new KeyStroke
        {
            KeyCode = VirtualKey(e.PhysicalKey),
            Key = e.Key ?? "",
            Code = e.PhysicalKey == PhysicalKey.Space ? "Space" : e.PhysicalKey.ToString(),
            Ctrl = (m & KeyModifiers.Control) != 0,
            Shift = (m & KeyModifiers.Shift) != 0,
            Alt = (m & KeyModifiers.Alt) != 0,
            Meta = (m & KeyModifiers.Meta) != 0,
        };
    }

    /// <summary>
    /// 物理键对应的键码（与浏览器的键码、Windows 的虚拟键码相同：字母 65–90，数字 48–57，回车 13，F1 为 112……）。
    /// 没有对应键码的键返回 0。
    /// </summary>
    public static int VirtualKey(PhysicalKey key)
    {
        int k = (int)key;
        if (key >= PhysicalKey.KeyA && key <= PhysicalKey.KeyZ) return 'A' + (k - (int)PhysicalKey.KeyA);
        if (key >= PhysicalKey.Digit0 && key <= PhysicalKey.Digit9) return '0' + (k - (int)PhysicalKey.Digit0);
        if (key >= PhysicalKey.F1 && key <= PhysicalKey.F12) return 112 + (k - (int)PhysicalKey.F1);
        if (key >= PhysicalKey.F13 && key <= PhysicalKey.F24) return 124 + (k - (int)PhysicalKey.F13);
        if (key >= PhysicalKey.Numpad0 && key <= PhysicalKey.Numpad9) return 96 + (k - (int)PhysicalKey.Numpad0);
        return key switch
        {
            PhysicalKey.Enter or PhysicalKey.NumpadEnter => 13,
            PhysicalKey.Escape => 27,
            PhysicalKey.Backspace => 8,
            PhysicalKey.Tab => 9,
            PhysicalKey.Space => 32,
            PhysicalKey.Insert => 45,
            PhysicalKey.Delete => 46,
            PhysicalKey.Home => 36,
            PhysicalKey.End => 35,
            PhysicalKey.PageUp => 33,
            PhysicalKey.PageDown => 34,
            PhysicalKey.ArrowLeft => 37,
            PhysicalKey.ArrowUp => 38,
            PhysicalKey.ArrowRight => 39,
            PhysicalKey.ArrowDown => 40,
            PhysicalKey.Minus => 189,
            PhysicalKey.Equal => 187,
            PhysicalKey.BracketLeft => 219,
            PhysicalKey.BracketRight => 221,
            PhysicalKey.Backslash => 226,
            PhysicalKey.Semicolon => 186,
            PhysicalKey.Quote => 222,
            PhysicalKey.Backquote => 192,
            PhysicalKey.Comma => 188,
            PhysicalKey.Period => 190,
            PhysicalKey.Slash => 191,
            PhysicalKey.NumpadMultiply => 106,
            PhysicalKey.NumpadAdd => 107,
            PhysicalKey.NumpadSubtract => 109,
            PhysicalKey.NumpadDecimal => 110,
            PhysicalKey.NumpadDivide => 111,
            PhysicalKey.IntlBackslash => 226,
            PhysicalKey.IntlRo => 193,
            PhysicalKey.IntlYen => 229,
            PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight => 16,
            PhysicalKey.ControlLeft or PhysicalKey.ControlRight => 17,
            PhysicalKey.AltLeft or PhysicalKey.AltRight => 18,
            PhysicalKey.MetaLeft => 91,
            PhysicalKey.MetaRight => 92,
            PhysicalKey.ContextMenu => 93,
            PhysicalKey.PrintScreen => 44,
            PhysicalKey.ScrollLock => 145,
            PhysicalKey.Pause => 19,
            PhysicalKey.CapsLock => 20,
            PhysicalKey.NumLock => 144,
            _ => 0,
        };
    }
}
