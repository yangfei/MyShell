using System;
using System.Linq;
using XtermSharp.Net;

namespace MyShell.TermCore;

/// <summary>
/// 一套终端配色：默认前景、背景、光标、加粗文字的颜色，以及 16 个标准色。颜色写成 <c>#rrggbb</c>。
/// 能直接读 Xshell 的配色文件（.scs），也能写成 JSON。
/// </summary>
public sealed class TerminalPalette
{
    public string Name { get; set; } = "";

    /// <summary>默认文字颜色。</summary>
    public string Foreground { get; set; } = "#e5e5e5";

    public string Background { get; set; } = "#000000";

    /// <summary>光标颜色；为空时跟前景一样。</summary>
    public string? Cursor { get; set; }

    /// <summary>加粗文字的颜色；为空时跟前景一样。</summary>
    public string? Bold { get; set; }

    /// <summary>选中文本的背景；为空时用界面层的默认值。</summary>
    public string? SelectionBackground { get; set; }

    /// <summary>16 个标准色：黑、红、绿、黄、蓝、品红、青、白，然后是它们的亮色版本。</summary>
    public string[] Colors { get; set; } = new string[16];

    /// <summary>Xshell 的「Xterm」配色（取自 Xshell 8 自带的配色文件）。</summary>
    public static TerminalPalette Xterm { get; } = new()
    {
        Name = "Xterm",
        Foreground = "#e5e5e5", Background = "#000000", Bold = "#ffffff",
        Colors =
        [
            "#000000", "#bb0000", "#006400", "#c8af00", "#1e90f5", "#bb00bb", "#00cdcd", "#ebebeb",
            "#555555", "#ff5555", "#55ff55", "#fff555", "#50beff", "#ff55ff", "#55ffff", "#ffffff",
        ],
    };

    /// <summary>适合浅色界面的一套：黑底白字反过来。</summary>
    public static TerminalPalette Light { get; } = new()
    {
        Name = "白底黑字",
        Foreground = "#000000", Background = "#ffffff", Bold = "#000000",
        Colors =
        [
            "#000000", "#bb0000", "#008400", "#a8a800", "#1e6ff5", "#bb00bb", "#008686", "#888888",
            "#555555", "#ff5555", "#22e222", "#d6d600", "#50beff", "#ff55ff", "#22e2e2", "#666666",
        ],
    };

    /// <summary>读 Xshell 的配色文件文本（「[Color Scheme]」下面一行一个「键=rrggbb」）。认不出的键忽略。</summary>
    public static TerminalPalette FromScs(string text, string? name = null)
    {
        var palette = new TerminalPalette { Name = name ?? "" };
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '[') continue;
            int at = line.IndexOf('=');
            if (at <= 0) continue;
            string key = line[..at].Trim().ToLowerInvariant();
            string? value = NormalizeColor(line[(at + 1)..].Trim());
            if (value is null) continue;
            bool bold = key.EndsWith("(bold)", StringComparison.Ordinal) || key.EndsWith("(bright)", StringComparison.Ordinal);
            if (bold) key = key[..key.IndexOf('(')];
            if (key is "text" or "foreground" or "fg") { if (bold) palette.Bold = value; else palette.Foreground = value; }
            else if (key is "background" or "bg") palette.Background = value;
            else if (key is "cursor" or "cursorcolor") palette.Cursor = value;
            else if (key is "cursor_text" or "cursor text" or "cursortext") { /* 光标下面的字的颜色：由界面层取反色，这里不存 */ }
            else if (key is "selection" or "selected" or "highlight") palette.SelectionBackground = value;
            else if (Index(key) is { } index) palette.Colors[bold ? index + 8 : index] = value;
        }
        // 缺的标准色用 Xterm 的补上
        for (int i = 0; i < 16; i++) palette.Colors[i] ??= Xterm.Colors[i];
        return palette;
    }

    /// <summary>颜色名 → 调色板序号：黑 0、红 1、绿 2、黄 3、蓝 4、品红 5、青 6、白 7。</summary>
    static int? Index(string key) => key switch
    {
        "black" => 0, "red" => 1, "green" => 2, "yellow" => 3, "blue" => 4, "magenta" => 5, "cyan" => 6, "white" => 7,
        "brightblack" => 8, "brightred" => 9, "brightgreen" => 10, "brightyellow" => 11, "brightblue" => 12, "brightmagenta" => 13, "brightcyan" => 14, "brightwhite" => 15,
        _ => null,
    };

    /// <summary>各种写法（rrggbb、#rrggbb、0xrrggbb、rrr,ggg,bbb）统一成 <c>#rrggbb</c>；认不出返回空。</summary>
    public static string? NormalizeColor(string text)
    {
        text = text.Trim().TrimStart('#');
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        string? hex;
        if (text.Length == 6 && Uri.IsHexDigit(text[0]) && text.All(Uri.IsHexDigit)) hex = text;
        else if (text.Length == 3 && text.All(Uri.IsHexDigit)) hex = string.Concat(text.Select(c => $"{c}{c}"));
        else if (text.Split(',') is { Length: 3 } parts && parts.All(p => int.TryParse(p.Trim(), out int n) && n is >= 0 and <= 255))
            hex = string.Concat(parts.Select(p => int.Parse(p.Trim()).ToString("x2")));
        else return null;
        return "#" + hex.ToLowerInvariant();
    }

    /// <summary>把 16 个标准色写进终端的调色板（远端还能用调色指令改写它们）。</summary>
    public void ApplyTo(Terminal terminal)
    {
        var palette = terminal.Palette;
        for (int i = 0; i < 16; i++)
            if (NormalizeColor(Colors[i]) is { } color) palette[i] = new Color(Convert.ToByte(color[1..3], 16), Convert.ToByte(color[3..5], 16), Convert.ToByte(color[5..7], 16));
    }

    public TerminalPalette Clone() => new()
    {
        Name = Name,
        Foreground = Foreground,
        Background = Background,
        Cursor = Cursor,
        Bold = Bold,
        SelectionBackground = SelectionBackground,
        Colors = [.. Colors],
    };
}
