namespace MyShell.TermCore;

/// <summary>
/// 一次按键的描述，与界面框架无关（拼写沿用网页标准：键盘事件的键值与物理键名）。
/// </summary>
public readonly struct KeyStroke
{
    /// <summary>
    /// 键码，沿用浏览器与 Windows 的虚拟键码：字母 65–90，数字 48–57，回车 13，退格 8，跳格 9，退出 27，
    /// 方向键 37–40，插入 45，删除 46，行首 36，行尾 35，上翻页 33，下翻页 34，F1–F12 为 112–123。
    /// </summary>
    public required int KeyCode { get; init; }

    /// <summary>逻辑键：可打印键是它产生的字符，其余是键名（回车 <c>Enter</c>、跳格 <c>Tab</c>、死键 <c>Dead</c>…）。</summary>
    public required string Key { get; init; }

    /// <summary>与布局无关的物理键名：<c>KeyA</c>、<c>Digit2</c>、<c>ArrowLeft</c>…</summary>
    public required string Code { get; init; }

    public bool Ctrl { get; init; }
    public bool Shift { get; init; }
    public bool Alt { get; init; }
    public bool Meta { get; init; }

    public override string ToString() =>
        (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + (Meta ? "Meta+" : "") + Key;
}

public enum KeyOutcome
{
    /// <summary>把 <see cref="KeyResult.Sequence"/> 发给远端。</summary>
    Send,
    /// <summary>终端自己向上翻一页（不发送）。</summary>
    PageUp,
    /// <summary>终端自己向下翻一页（不发送）。</summary>
    PageDown,
    /// <summary>全选（不发送）。</summary>
    SelectAll,
    /// <summary>这个按键与终端无关，没有动作。</summary>
    None,
}

public readonly struct KeyResult
{
    public KeyOutcome Outcome { get; init; }

    /// <summary>要发送的字符序列（发送前按 UTF-8 编码）。控制字符与转义序列都在里面。</summary>
    public string? Sequence { get; init; }

    /// <summary>是否应阻止界面框架的默认行为（移动焦点、滚动等）。</summary>
    public bool Cancel { get; init; }

    public static KeyResult None => default;

    public override string ToString() => Outcome == KeyOutcome.Send ? "发送 " + Escape(Sequence) : Outcome.ToString();

    /// <summary>把控制字符写成看得见的形式，写日志用：<c>^[A</c>、<c>^C</c>、<c>^[</c>。</summary>
    public static string Escape(string? text)
    {
        if (text is null) return "";
        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            if (c == '\x1b') sb.Append("^[");
            else if (c < 0x20) sb.Append('^').Append((char)(c + 0x40));
            else if (c == 0x7f) sb.Append("^?");
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
