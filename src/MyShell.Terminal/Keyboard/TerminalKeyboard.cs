// 按键到终端字节序列的换算，移植自 xterm.js 5.5.0 的 src/common/input/Keyboard.ts。
// Copyright (c) 2014 The xterm.js authors. All rights reserved.
// Copyright (c) 2012-2013, Christopher Jeffrey (MIT License)

using System;
using System.Collections.Generic;

namespace MyShell.TermCore;

/// <summary>
/// 把一次按键换算成要发给远端的字符序列（或终端自己的动作：翻页、全选）。
/// 可打印字符通常不经过这里——它们由文本输入路径（输入法提交、字符消息）直接发送；
/// 这里处理的是方向键、功能键、回车、退格、跳格、退出键，以及带控制键或换挡键的组合。
/// </summary>
public static class TerminalKeyboard
{
    const string ESC = "\x1b";

    /// <summary>F5–F12 在转义序列里的序号（F5 是 15，F6 是 17……）。</summary>
    static readonly string[] FunctionKeyNumbers = ["15", "17", "18", "19", "20", "21", "23", "24"];

    /// <summary>数字与标点键在美式布局上的「常规字符 / 上档字符」，按键码查。</summary>
    static readonly Dictionary<int, (string Regular, string Shifted)> UsShiftMappings = new()
    {
        [48] = ("0", ")"), [49] = ("1", "!"), [50] = ("2", "@"), [51] = ("3", "#"), [52] = ("4", "$"),
        [53] = ("5", "%"), [54] = ("6", "^"), [55] = ("7", "&"), [56] = ("8", "*"), [57] = ("9", "("),
        [186] = (";", ":"), [187] = ("=", "+"), [188] = (",", "<"), [189] = ("-", "_"), [190] = (".", ">"),
        [191] = ("/", "?"), [192] = ("`", "~"), [219] = ("[", "{"), [220] = ("\\", "|"), [221] = ("]", "}"),
        [222] = ("'", "\""),
    };

    /// <summary>
    /// 换算一次按键。
    /// </summary>
    /// <param name="ev">按键。</param>
    /// <param name="applicationCursorMode">远端是否开启了「应用光标模式」（此时方向键发送另一种序列）。</param>
    /// <param name="isMac">是否 macOS 约定（选项键的行为与命令键组合不同）。</param>
    /// <param name="macOptionIsMeta">macOS 上是否把选项键当作元键（发送转义前缀）。</param>
    public static KeyResult Evaluate(in KeyStroke ev, bool applicationCursorMode, bool isMac, bool macOptionIsMeta = false)
    {
        // xterm 的修饰键参数：1 + (换挡 1 | 换档选项 2 | 控制 4 | 元 8)
        int shift = ev.Shift ? 1 : 0, alt = ev.Alt ? 2 : 0, ctrl = ev.Ctrl ? 4 : 0, meta = ev.Meta ? 8 : 0;
        int modifiers = shift | alt | ctrl | meta;
        string? key = null;
        bool cancel = false;
        var outcome = KeyOutcome.Send;

        // 带修饰键的方向键、功能键：ESC [ 1 ; 修饰键参数 ; 末字母
        void Modified(char letter) => key = $"{ESC}[1;{modifiers + 1}{letter}";

        switch (ev.KeyCode)
        {
            case 8:
                // 退格：控制键按下时发 ^H，否则发删除符；再带选项键时前面加退出键
                key = ev.Ctrl ? "\b" : "\x7f";
                if (ev.Alt) key = ESC + key;
                break;
            case 9:
                // 跳格；上档时是反向跳格
                if (ev.Shift)
                {
                    key = ESC + "[Z";
                    break;
                }
                key = "\t";
                cancel = true;
                break;
            case 13:
                key = ev.Alt ? ESC + "\r" : "\r";
                cancel = true;
                break;
            case 27:
                key = ev.Alt ? ESC + ESC : ESC;
                cancel = true;
                break;
            case 37:
                // 左方向键
                if (ev.Meta) break;
                if (modifiers != 0)
                {
                    Modified('D');
                    // 选项 + 左方向键当作「向前移动一个单词」；macOS 的序列不同
                    if (key == ESC + "[1;3D") key = ESC + (isMac ? "b" : "[1;5D");
                }
                else key = ESC + (applicationCursorMode ? "OD" : "[D");
                break;
            case 39:
                // 右方向键
                if (ev.Meta) break;
                if (modifiers != 0)
                {
                    Modified('C');
                    if (key == ESC + "[1;3C") key = ESC + (isMac ? "f" : "[1;5C");
                }
                else key = ESC + (applicationCursorMode ? "OC" : "[C");
                break;
            case 38:
                // 上方向键
                if (ev.Meta) break;
                if (modifiers != 0)
                {
                    Modified('A');
                    if (!isMac && key == ESC + "[1;3A") key = ESC + "[1;5A";
                }
                else key = ESC + (applicationCursorMode ? "OA" : "[A");
                break;
            case 40:
                // 下方向键
                if (ev.Meta) break;
                if (modifiers != 0)
                {
                    Modified('B');
                    if (!isMac && key == ESC + "[1;3B") key = ESC + "[1;5B";
                }
                else key = ESC + (applicationCursorMode ? "OB" : "[B");
                break;
            case 45:
                // 插入键：上档或控制键按下时留给界面的复制粘贴
                if (!ev.Shift && !ev.Ctrl) key = ESC + "[2~";
                break;
            case 46:
                // 删除键
                key = ESC + "[3" + (modifiers != 0 ? ";" + (modifiers + 1) : "") + "~";
                break;
            case 36:
                // 行首
                if (modifiers != 0) Modified('H');
                else key = ESC + (applicationCursorMode ? "OH" : "[H");
                break;
            case 35:
                // 行尾
                if (modifiers != 0) Modified('F');
                else key = ESC + (applicationCursorMode ? "OF" : "[F");
                break;
            case 33:
                // 上翻页：上档时终端自己翻页，控制键时带修饰键参数发送
                if (ev.Shift) outcome = KeyOutcome.PageUp;
                else key = ESC + "[5" + (ev.Ctrl ? ";" + (modifiers + 1) : "") + "~";
                break;
            case 34:
                // 下翻页
                if (ev.Shift) outcome = KeyOutcome.PageDown;
                else key = ESC + "[6" + (ev.Ctrl ? ";" + (modifiers + 1) : "") + "~";
                break;
            case 112 or 113 or 114 or 115:
                // F1–F4：ESC O P/Q/R/S；带修饰键时 ESC [ 1 ; 参数 P/Q/R/S
                {
                    char letter = (char)('P' + ev.KeyCode - 112);
                    key = modifiers != 0 ? $"{ESC}[1;{modifiers + 1}{letter}" : ESC + "O" + letter;
                }
                break;
            case >= 116 and <= 123:
                // F5–F12：ESC [ 序号 ~ ；带修饰键时 ESC [ 序号 ; 参数 ~
                {
                    string number = FunctionKeyNumbers[ev.KeyCode - 116];
                    key = modifiers != 0 ? $"{ESC}[{number};{modifiers + 1}~" : $"{ESC}[{number}~";
                }
                break;
            default:
                // 字母、数字、标点与空格
                if (ev.Ctrl && !ev.Shift && !ev.Alt && !ev.Meta)
                {
                    if (ev.KeyCode is >= 65 and <= 90) key = ((char)(ev.KeyCode - 64)).ToString();
                    else if (ev.KeyCode == 32) key = "\0";
                    else if (ev.KeyCode is >= 51 and <= 55) key = ((char)(ev.KeyCode - 51 + 27)).ToString();   // 退出、文件分隔、组分隔、记录分隔、单元分隔
                    else if (ev.KeyCode == 56) key = "\x7f";
                    else if (ev.KeyCode == 219) key = ESC;
                    else if (ev.KeyCode == 220) key = "\x1c";
                    else if (ev.KeyCode == 221) key = "\x1d";
                }
                else if ((!isMac || macOptionIsMeta) && ev.Alt && !ev.Meta)
                {
                    // 选项键 / 替换键：退出键前缀加字符
                    if (PrintableAltChar(ev, out string ch)) key = ESC + ch;
                    else if (ev.KeyCode is >= 65 and <= 90)
                    {
                        int code = ev.Ctrl ? ev.KeyCode - 64 : ev.KeyCode + 32;
                        var letter = ((char)code).ToString();
                        if (ev.Shift) letter = letter.ToUpperInvariant();
                        key = ESC + letter;
                    }
                    else if (ev.KeyCode == 32) key = ESC + (ev.Ctrl ? "\0" : " ");
                    else if (ev.Key == "Dead" && ev.Code.StartsWith("Key", StringComparison.Ordinal))
                    {
                        // 美式布局上选项键加部分字母（N/E/U…）会成为死键：按物理键名取字母
                        string letter = ev.Code.Substring(3, 1);
                        if (!ev.Shift) letter = letter.ToLowerInvariant();
                        key = ESC + letter;
                        cancel = true;
                    }
                }
                else if (isMac && !ev.Alt && !ev.Ctrl && !ev.Shift && ev.Meta)
                {
                    if (ev.KeyCode == 65) outcome = KeyOutcome.SelectAll;   // 命令键 + A
                }
                else if (ev.Key.Length == 1 && !ev.Ctrl && !ev.Alt && !ev.Meta && ev.KeyCode >= 48)
                {
                    // 不带控制键的可打印键：直接发它产生的字符（只取只产生一个字符的键）
                    key = ev.Key;
                }
                else if (ev.Ctrl && ev.Key.Length == 1)
                {
                    // 控制键 + 下档线 / at：^_ 与 ^@
                    if (ev.Key == "_") key = "\x1f";
                    else if (ev.Key == "@") key = "\0";
                }
                break;
        }

        return new KeyResult { Outcome = outcome, Sequence = outcome == KeyOutcome.Send ? key : null, Cancel = cancel };
    }

    /// <summary>
    /// 选项键加数字或标点键时要发的字符：优先用当前布局上这个键实际产生的字符（上档时是上档字符），
    /// 布局没有给出时退回美式布局的字符表。字母、空格与其它键返回 false（由调用方另行处理）。
    /// </summary>
    static bool PrintableAltChar(in KeyStroke ev, out string ch)
    {
        if (ev.Key.Length == 1 && ev.Key[0] >= 0x20 && ev.Key[0] != 0x7f && ev.KeyCode is not (>= 65 and <= 90) && ev.KeyCode != 32)
        {
            ch = ev.Key;
            return true;
        }
        if (UsShiftMappings.TryGetValue(ev.KeyCode, out var mapping))
        {
            ch = ev.Shift ? mapping.Shifted : mapping.Regular;
            return true;
        }
        ch = "";
        return false;
    }
}
