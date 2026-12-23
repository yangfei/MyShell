using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace MyShell.App.TerminalUi;

/// <summary>
/// 终端网格的字体度量：等宽格宽、行高与基线（逻辑像素）。
/// 格宽和行高都对齐到设备像素，这样每个字都落在整数像素上，不会被缩放模糊。
/// </summary>
public sealed class TerminalMetrics
{
    public required FontFace Primary { get; init; }
    public required FontQuery Query { get; init; }

    /// <summary>字体族自带的粗体字形；字体族没有粗体时为空，这时用“加粗描边”模拟。</summary>
    public required FontFace? Bold { get; init; }
    public required FontQuery BoldQuery { get; init; }
    public required float FontSize { get; init; }
    public required float CellWidth { get; init; }
    public required float CellHeight { get; init; }
    public required float Baseline { get; init; }

    /// <summary>下划线、删除线的粗细（一个设备像素）。</summary>
    public required float LineThickness { get; init; }

    /// <summary>下划线相对基线的偏移。</summary>
    public required float UnderlineOffset { get; init; }

    /// <summary>删除线相对行顶的偏移（大约在小写字母的中间）。</summary>
    public required float StrikeY { get; init; }

    /// <summary>屏幕缩放比例（1 表示 100%）。</summary>
    public required float Scale { get; init; }

    /// <param name="fonts">字体管理器（来自文字引擎）。</param>
    /// <param name="family">等宽字体族名，例如 Consolas、Cascadia Mono。</param>
    /// <param name="fontSize">字号（逻辑像素）。</param>
    /// <param name="lineSpacing">行距倍数，1 表示紧贴字体的行高。</param>
    /// <param name="scale">屏幕缩放比例。</param>
    public static TerminalMetrics Create(FontManager fonts, string family, float fontSize, float lineSpacing, float scale)
    {
        var query = new FontQuery(family);
        var primary = fonts.Match(query) ?? throw new InvalidOperationException($"找不到字体：{family}");
        var boldQuery = new FontQuery(family, FontWeight.Bold);
        var boldMatch = fonts.Match(boldQuery);
        // 没有单独的粗体时字体管理器会把常规字形原样返回
        var bold = boldMatch is { } b && !ReferenceEquals(b, primary) ? b : null;

        var m = primary.Metrics;
        float unitsPerEm = m.UnitsPerEm > 0 ? m.UnitsPerEm : 1f;
        float perUnit = fontSize / unitsPerEm;

        // 等宽字体里任何字符的步进都相同；优先用大写 M，其次用数字 0
        float advance;
        if (primary.TryGetGlyph('M', out ushort glyph) && glyph != 0) advance = primary.GetAdvance(glyph) * perUnit;
        else if (primary.TryGetGlyph('0', out glyph) && glyph != 0) advance = primary.GetAdvance(glyph) * perUnit;
        else advance = fontSize * 0.6f;

        // 行高按 Windows 程序的惯例取 winAscent + winDescent（系统界面与 Xshell 都是这个高度）；
        // 字体没有这组值时退回水平表里的上升与下降高度
        float ascent, descent;
        if (m.Win.Ascender > 0 && m.Win.Descender != 0)
        {
            ascent = m.Win.Ascender * perUnit;
            descent = MathF.Abs(m.Win.Descender) * perUnit;
        }
        else
        {
            ascent = MathF.Abs(m.Ascender) * perUnit;
            descent = MathF.Abs(m.Descender) * perUnit;
        }
        float cellHeight = Snap((ascent + descent) * lineSpacing, scale);
        float line = OneDevicePixel(scale);
        // 字体自带的线条位置（单位是字体设计单位）；没有时按经验值
        float underlineThickness = m.UnderlineThickness > 0 ? MathF.Max(line, Snap(m.UnderlineThickness * perUnit, scale)) : line;
        float underlineOffset = m.UnderlinePosition != 0 ? MathF.Max(line, Snap(MathF.Abs(m.UnderlinePosition) * perUnit, scale)) : line * 2f;
        float strikeAboveBaseline = m.StrikeoutPosition > 0 ? m.StrikeoutPosition * perUnit : ascent * 0.38f;
        // 行距大于 1 时多出来的空间上下平分，所以基线 = 上升高度 + 余量的一半
        float baseline = Snap(ascent + (cellHeight - ascent - descent) / 2f, scale);

        return new TerminalMetrics
        {
            Primary = primary,
            Query = query,
            Bold = bold,
            BoldQuery = boldQuery,
            FontSize = fontSize,
            CellWidth = Snap(advance, scale),
            CellHeight = cellHeight,
            Baseline = baseline,
            LineThickness = underlineThickness,
            UnderlineOffset = underlineOffset,
            StrikeY = Snap(baseline - strikeAboveBaseline, scale),
            Scale = scale,
        };
    }

    static float OneDevicePixel(float scale) => scale > 0 ? MathF.Max(1f, MathF.Round(scale)) / scale : 1f;

    static float Snap(float value, float scale) =>
        scale > 0 ? MathF.Round(value * scale) / scale : MathF.Round(value);
}
