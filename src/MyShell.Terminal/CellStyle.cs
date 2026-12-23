using System;

namespace MyShell.TermCore;

/// <summary>终端单元格的显示标志，对应引擎打包属性整数的高位。</summary>
[Flags]
public enum CellFlags : byte
{
    None = 0,
    Bold = 1,
    Underline = 2,
    Blink = 4,
    Inverse = 8,
    Invisible = 16,
    Dim = 32,
    Italic = 64,
    Strikethrough = 128,
}

/// <summary>
/// 从引擎的打包属性整数里解码出来的单元格样式。
/// 打包格式：低 9 位是背景色索引，中 9 位是前景色索引，高位是 <see cref="CellFlags"/>。
/// </summary>
public readonly record struct CellStyle(int Foreground, int Background, CellFlags Flags)
{
    /// <summary>前景色、背景色的“默认色”索引。</summary>
    public const int DefaultColor = 256;

    /// <summary>反转视频模式下前景、背景互换后的“默认色”索引。</summary>
    public const int InvertedDefaultColor = 257;

    public static CellStyle FromAttribute(int attribute) =>
        new((attribute >> 9) & 0x1ff, attribute & 0x1ff, (CellFlags)(attribute >> 18));

    public bool IsDefaultForeground => Foreground is DefaultColor or InvertedDefaultColor;
    public bool IsDefaultBackground => Background is DefaultColor or InvertedDefaultColor;
}

/// <summary>供绘制器读取的单元格快照。</summary>
/// <param name="Code">码点；空格子为 0。</param>
/// <param name="Width">占几格：0 表示宽字符的续格，1 或 2 表示本身占的格数。</param>
/// <param name="Style">显示样式。</param>
public readonly record struct CellView(int Code, int Width, CellStyle Style);
