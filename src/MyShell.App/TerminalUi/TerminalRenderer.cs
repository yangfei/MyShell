using System.Text;
using System.Text.RegularExpressions;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI;
using MyShell.TermCore;
using Color = AwAUI.Color;
using XtermSharp.Net;

namespace MyShell.App.TerminalUi;

/// <summary>
/// 把终端引擎的屏幕缓冲录制到 AwAUI 画布上。
/// 每一行预先切成“背景色块”和“字形串”并缓存，只有内容变化的行才重新切分；
/// 录制时只是把缓存里的指令按顺序写进画布。
/// </summary>
public sealed class TerminalRenderer
{
    /// <summary>配色方案里的默认前景色。终端程序可以用 OSC 10 临时改写它。</summary>
    public Color DefaultForeground
    {
        get => _themeForeground;
        set { if (_themeForeground != value) { _themeForeground = value; RefreshColors(); } }
    }

    /// <summary>配色方案里的默认背景色。终端程序可以用 OSC 11 临时改写它。</summary>
    public Color DefaultBackground
    {
        get => _themeBackground;
        set { if (_themeBackground != value) { _themeBackground = value; RefreshColors(); } }
    }

    /// <summary>配色方案里加粗的默认色文字的颜色；为空时与普通文字一样。</summary>
    public Color? BoldColor
    {
        get => _boldColor;
        set { if (_boldColor != value) { _boldColor = value; RefreshColors(); } }
    }

    /// <summary>选中的格子的背景色；为空时不画选区。</summary>
    public Color? SelectionColor
    {
        get => _selectionColor;
        set { if (_selectionColor != value) { _selectionColor = value; MarkAllDirty(); } }
    }

    /// <summary>视口里第 row 行（0 起）的哪些列在选区里：从 <c>Start</c>（含）到 <c End</c>（不含）；这一行不在选区里时 End 为 -1。只在录制时调用。</summary>
    public Func<int, (int Start, int End)>? SelectionAt { get; set; }

    /// <summary>查找命中的格子的背景色（不是当前匹配的那些）；为空时不画查找高亮。</summary>
    public Color? SearchColor
    {
        get => _searchColor;
        set { if (_searchColor != value) { _searchColor = value; MarkAllDirty(); } }
    }

    /// <summary>当前匹配的格子的背景色；为空时用 <see cref="SearchColor"/>。</summary>
    public Color? CurrentSearchColor
    {
        get => _currentSearchColor;
        set { if (_currentSearchColor != value) { _currentSearchColor = value; MarkAllDirty(); } }
    }

    /// <summary>缓冲区第 line 行（含回滚的绝对行号）上被查找命中的列区间；没有时为空。只在录制时调用。</summary>
    public Func<int, IReadOnlyList<SearchRange>>? SearchAt { get; set; }

    /// <summary>关键字高亮（高亮集）的规则，按顺序匹配，先匹配上的规则优先；为空或空表时不做关键字高亮。</summary>
    public IReadOnlyList<HighlightRule>? Highlights
    {
        get => _highlights;
        set { if (!ReferenceEquals(_highlights, value)) { _highlights = value; MarkAllDirty(); } }
    }

    IReadOnlyList<HighlightRule>? _highlights;

    public TerminalMetrics Metrics => _metrics;

    TerminalMetrics _metrics;
    readonly FontManager _fonts;
    readonly string? _locale;
    readonly Dictionary<int, GlyphInfo> _glyphCache = new();
    readonly List<RowPaint?> _rows = new();
    readonly Color[] _palette = new Color[256];
    CellView[] _cells = new CellView[1024];
    Color _themeForeground = Color.FromRgb(0xbb, 0xbb, 0xbb);
    Color _themeBackground = Color.FromRgb(0, 0, 0);
    Color? _boldColor, _selectionColor, _searchColor, _currentSearchColor;
    Color _defaultForeground, _defaultBackground;
    int _paletteVersion = -1;

    public TerminalRenderer(TerminalMetrics metrics, FontManager fonts, string? locale = null)
    {
        _metrics = metrics;
        _fonts = fonts;
        _locale = locale;
    }

    /// <summary>换了字体或缩放比例之后换一套度量：字形缓存与行缓存全部作废。</summary>
    public void RebuildMetrics(TerminalMetrics metrics)
    {
        _metrics = metrics;
        _glyphCache.Clear();
        MarkAllDirty();
    }

    /// <summary>标脏视口中的一行（0 起）。</summary>
    public void MarkRowDirty(int row)
    {
        if (row < 0) return;
        while (_rows.Count <= row) _rows.Add(null);
        _rows[row] = null;
    }

    /// <summary>标脏 <paramref name="firstRow"/> 到 <paramref name="lastRow"/> 行（闭区间，0 起）。</summary>
    public void MarkRowsDirty(int firstRow, int lastRow)
    {
        for (int row = firstRow; row <= lastRow; row++) MarkRowDirty(row);
    }

    /// <summary>全部标脏（滚动、改字体、改配色后调用）。</summary>
    public void MarkAllDirty()
    {
        for (int i = 0; i < _rows.Count; i++) _rows[i] = null;
        _paletteVersion = -1;
    }

    /// <summary>视口行数变化后调用：丢弃多出来的行缓存。</summary>
    public void ResizeRows(int rows)
    {
        while (_rows.Count > rows) _rows.RemoveAt(_rows.Count - 1);
    }

    /// <summary>只重新解析颜色（配色方案或调色板变了，行的文字切分不用动）。</summary>
    public void RefreshColors() => _paletteVersion = -1;

    /// <summary>
    /// 录制视口中 <paramref name="firstRow"/> 到 <paramref name="lastRow"/> 行（闭区间，0 起）。
    /// <paramref name="bounds"/> 是终端占据的区域（画布坐标）：先整块铺上默认背景，右侧和底部不够一格的零头也是这个颜色。
    /// </summary>
    public void DrawRows(DrawingContext dc, Terminal terminal, int firstRow, int lastRow, Rect bounds)
    {
        if (lastRow >= terminal.Rows) lastRow = terminal.Rows - 1;
        if (firstRow < 0) firstRow = 0;
        if (firstRow > lastRow || bounds.IsEmpty) return;
        SyncPalette(terminal);

        var metrics = Metrics;
        // 先把这一段的行都准备好（标脏过的行在这里重新切分）
        for (int row = firstRow; row <= lastRow; row++) GetRowPaint(terminal, row);

        dc.Save();
        dc.Translate(bounds.Left, bounds.Top);
        dc.FillRect(new Rect(0f, 0f, bounds.Width, bounds.Height), _defaultBackground);

        // 先画完所有行的背景，再画所有行的字：
        // 字母的下伸部分（g、p 的尾巴）会越进下一行的区域，如果边画背景边画字就会被下一行的背景盖住。
        for (int row = firstRow; row <= lastRow; row++)
        {
            foreach (var span in _rows[row]!.Backgrounds)
                dc.FillRects(span.Rects, span.Color);
        }
        for (int row = firstRow; row <= lastRow; row++)
        {
            var paint = _rows[row]!;
            float top = row * metrics.CellHeight;
            float baseline = top + metrics.Baseline;
            foreach (var run in paint.Runs)
            {
                dc.DrawGlyphRun(run.Glyphs, new Point(run.X, baseline), run.Color);
                if (run.Underline)
                    dc.FillRect(new Rect(run.X, baseline + metrics.UnderlineOffset, run.Width, metrics.LineThickness), run.Color);
                if (run.Strikethrough)
                    dc.FillRect(new Rect(run.X, top + metrics.StrikeY, run.Width, metrics.LineThickness), run.Color);
            }
        }
        dc.Restore();
    }

    /// <summary>
    /// 在光标处画输入法的预编辑文本（正在输入、还没上屏的拼音或字词）：盖住它下面的内容，带底色；
    /// <paramref name="caret"/> 是预编辑文本内的光标（UTF-16 码元下标），画成一条竖线。
    /// </summary>
    public void DrawComposition(DrawingContext dc, Terminal terminal, Rect bounds, string text, int caret, Color background)
    {
        if (text.Length == 0 || bounds.IsEmpty) return;
        SyncPalette(terminal);
        var metrics = Metrics;
        var buffer = terminal.Buffer;
        int col = buffer.CursorX, row = buffer.CursorY, cols = terminal.Cols;
        int offset = 0;
        Rect caretRect = Rect.Empty;
        dc.Save();
        dc.Translate(bounds.Left, bounds.Top);
        while (offset < text.Length)
        {
            int codePoint = char.IsHighSurrogate(text[offset]) && offset + 1 < text.Length ? char.ConvertToUtf32(text, offset) : text[offset];
            int chars = codePoint > 0xFFFF ? 2 : 1;
            int width = TerminalScreen.CellWidth(codePoint);
            if (offset >= caret && caretRect.IsEmpty) caretRect = CellRect(col, row, Math.Max(width, 1));
            offset += chars;
            if (width == 0) continue;   // 组合用记号（重音符等）附着在前一个字符上，不单独占格
            if (col + width > cols) { col = 0; row++; }
            if (row >= terminal.Rows) break;
            float x = col * metrics.CellWidth, top = row * metrics.CellHeight;
            float cellWidth = width * metrics.CellWidth;
            dc.FillRect(new Rect(x, top, cellWidth, metrics.CellHeight), background);
            var glyph = GetGlyph(codePoint, bold: false, italic: false);
            if (glyph.Glyph != 0)
            {
                float inside = CenteredOffset(cellWidth, glyph.Advance);
                var run = GlyphRun.CreateHorizontalOwned(glyph.Face, metrics.FontSize, [glyph.Glyph], [new Point(inside, 0f)], 0f, cellWidth, glyph.StyleFlags);
                dc.DrawGlyphRun(run, new Point(x, top + metrics.Baseline), _defaultForeground);
            }
            col += width;
        }
        if (caretRect.IsEmpty) caretRect = CellRect(col, row, 1);
        dc.FillRect(new Rect(caretRect.X, caretRect.Top, metrics.LineThickness, caretRect.Height), _defaultForeground);
        dc.Restore();

        Rect CellRect(int c, int r, int width) =>
            new(c * metrics.CellWidth, r * metrics.CellHeight, width * metrics.CellWidth, metrics.CellHeight);
    }

    /// <summary>
    /// 画终端光标。有焦点时按远端设定的样式画（会闪烁的样式由 <paramref name="blinkOn"/> 控制显隐）；
    /// 没有焦点时画一个不闪烁的空心框，提示这里是哪个终端。
    /// </summary>
    public void DrawCursor(DrawingContext dc, Terminal terminal, Rect bounds, bool focused, bool blinkOn, Color color)
    {
        if (bounds.IsEmpty || terminal.CursorHidden) return;
        var buffer = terminal.Buffer;
        if (!buffer.IsCursorInViewport) return;
        SyncPalette(terminal);
        var metrics = Metrics;
        var style = terminal.CursorStyle;
        bool block = style is CursorStyle.BlinkBlock or CursorStyle.SteadyBlock;
        bool underline = style is CursorStyle.BlinkUnderline or CursorStyle.SteadyUnderline;
        bool blinks = style is CursorStyle.BlinkBlock or CursorStyle.BlinkUnderline or CursorStyle.BlinkingBar;
        var cell = new Rect(bounds.Left + buffer.CursorX * metrics.CellWidth, bounds.Top + buffer.CursorY * metrics.CellHeight,
            metrics.CellWidth, metrics.CellHeight);

        if (!focused)
        {
            // 空心框略小于格子，免得和左右格子的文字贴在一起
            float inset = metrics.LineThickness;
            dc.StrokeRect(new Rect(cell.X + inset, cell.Y + inset, cell.Width - inset * 2, cell.Height - inset * 2), color,
                new Stroke(metrics.LineThickness));
            return;
        }
        if (blinks && !blinkOn) return;
        if (underline)
        {
            float thickness = metrics.LineThickness * 2;
            dc.FillRect(new Rect(cell.X, cell.Bottom - thickness, cell.Width, thickness), color);
        }
        else if (block)
        {
            dc.FillRect(cell, color);
            // 光标格里的字反色重画，免得被光标盖住
            int cols = terminal.Cols;
            if (_cells.Length < cols) Array.Resize(ref _cells, cols);
            var cells = _cells.AsSpan(0, cols);
            TerminalScreen.ReadRow(terminal, buffer.CursorY, cells);
            var under = cells[buffer.CursorX];
            var flags = under.Style.Flags;
            if (under.Code is not (0 or 32) && (flags & CellFlags.Invisible) == 0)
            {
                var glyph = GetGlyph(under.Code, (flags & CellFlags.Bold) != 0, (flags & CellFlags.Italic) != 0);
                if (glyph.Glyph != 0)
                {
                    float width = Math.Max(1, under.Width) * metrics.CellWidth;
                    var run = GlyphRun.CreateHorizontalOwned(glyph.Face, metrics.FontSize, [glyph.Glyph],
                        [new Point(CenteredOffset(width, glyph.Advance), 0f)], 0f, width, glyph.StyleFlags);
                    dc.DrawGlyphRun(run, new Point(cell.X, cell.Y + metrics.Baseline), ResolveColor(under.Style, background: true));
                }
            }
        }
        else
        {
            float thickness = Math.Max(metrics.LineThickness * 2, metrics.CellWidth / 6f);
            dc.FillRect(new Rect(cell.X, cell.Y, thickness, cell.Height), color);
        }
    }

    void SyncPalette(Terminal terminal)
    {
        if (_paletteVersion == terminal.ColorVersion) return;
        _paletteVersion = terminal.ColorVersion;
        var palette = terminal.Palette;
        for (int i = 0; i < 256 && i < palette.Length; i++)
            _palette[i] = Color.FromRgb(palette[i].Red, palette[i].Green, palette[i].Blue);

        // 终端程序可以通过 OSC 10/11 改写“默认前景/背景”，没有改写时用配色方案的值
        _defaultForeground = terminal.ForegroundOverride is { } f ? Color.FromRgb(f.Red, f.Green, f.Blue) : _themeForeground;
        _defaultBackground = terminal.BackgroundOverride is { } b ? Color.FromRgb(b.Red, b.Green, b.Blue) : _themeBackground;
        for (int i = 0; i < _rows.Count; i++) _rows[i] = null;
    }

    RowPaint GetRowPaint(Terminal terminal, int row)
    {
        while (_rows.Count <= row) _rows.Add(null);
        var cached = _rows[row];
        if (cached is not null) return cached;
        var paint = BuildRow(terminal, row);
        _rows[row] = paint;
        return paint;
    }

    RowPaint BuildRow(Terminal terminal, int row)
    {
        int cols = terminal.Cols;
        if (_cells.Length < cols) Array.Resize(ref _cells, Math.Max(cols, _cells.Length * 2));
        var cells = _cells.AsSpan(0, cols);
        TerminalScreen.ReadRow(terminal, row, cells);

        var metrics = Metrics;
        var backgrounds = new List<BackgroundSpan>();
        var runs = new List<TextRun>();
        TextRun? open = null;

        // 关键字高亮：把这一行的文字拿出来按顺序套每条规则，记下每一格属于哪条规则（先匹配上的算数）
        var rules = _highlights;
        int[]? highlightOf = rules is { Count: > 0 } ? HighlightMap(cells, cols, rules) : null;
        HighlightRule? RuleAt(int col) => highlightOf is not null && col >= 0 && col < highlightOf.Length && highlightOf[col] >= 0 ? rules![highlightOf[col]] : null;

        // 第一遍：连续且同色的背景格合成矩形，相接的同色矩形合成一批；与底色相同的格子不画（底色已整块铺过）。
        // 选中的格子、查找命中的格子、关键字高亮的格子换成各自的背景色，文字颜色不变；同时都在时选区优先、其次是查找。
        float y = row * metrics.CellHeight;
        var (selStart, selEnd) = SelectionColor is not null && SelectionAt is { } selectionAt ? selectionAt(row) : (0, -1);
        var searchRanges = SearchColor is not null && SearchAt is { } searchAt ? searchAt(terminal.Buffer.ViewportY + row) : null;
        Color? OverrideAt(int col)
        {
            if (col >= selStart && col < selEnd) return _selectionColor;
            if (searchRanges is { Count: > 0 })
            {
                for (int i = 0; i < searchRanges.Count; i++)
                {
                    var range = searchRanges[i];
                    if (col >= range.Start && col < range.End)
                        return range.IsCurrent ? CurrentSearchColor ?? SearchColor : SearchColor;
                }
            }
            if (highlightOf is not null && col >= 0 && col < highlightOf.Length && highlightOf[col] >= 0)
            {
                if (ParseColor(rules![highlightOf[col]].BackColor) is { } back) return back;
            }
            return null;
        }

        int c = 0;
        while (c < cols)
        {
            var style = cells[c].Style;
            var color = ResolveColor(style, background: true);
            int start = c;
            var over = OverrideAt(c);
            c++;
            while (c < cols && SameBackground(cells[c].Style, style) && OverrideAt(c) == over) c++;
            if (over is { } highlight) AddBackground(backgrounds, highlight, CellRect(start, c));
            else if (color != _defaultBackground) AddBackground(backgrounds, color, CellRect(start, c));
        }

        Rect CellRect(int first, int end) => new(first * metrics.CellWidth, y, (end - first) * metrics.CellWidth, metrics.CellHeight);

        // 第二遍：把相邻且“同字体、同字型、同颜色”的字符合成一个字形串
        c = 0;
        while (c < cols)
        {
            var cell = cells[c];
            if (cell.Width == 0) { c++; continue; }   // 宽字符的续格：不打断当前字段
            int next = c + cell.Width;
            var style = cell.Style;
            if (cell.Code is 0 or 32 || (style.Flags & CellFlags.Invisible) != 0)
            {
                open = null;
                c = next;
                continue;
            }

            bool bold = (style.Flags & CellFlags.Bold) != 0;
            bool italic = (style.Flags & CellFlags.Italic) != 0;
            var rule = RuleAt(c);
            if (rule is not null)
            {
                bold |= rule.Bold;
                italic |= rule.Italic;
            }
            var glyph = GetGlyph(cell.Code, bold, italic);
            if (glyph.Glyph == 0)
            {
                open = null;
                c = next;
                continue;
            }

            var color = ResolveColor(style, background: false);
            bool underline = (style.Flags & CellFlags.Underline) != 0;
            bool strike = (style.Flags & CellFlags.Strikethrough) != 0;
            if (rule is not null)
            {
                underline |= rule.Underline;
                strike |= rule.Strikeout;
                if (ParseColor(rule.TextColor) is { } textColor) color = textColor;
            }
            float cellW = cell.Width * metrics.CellWidth;
            float offset = CenteredOffset(cellW, glyph.Advance);

            if (open is not null && open.EndCell == c && open.Matches(glyph.Face, glyph.StyleFlags, color, underline, strike))
            {
                open.Append(glyph.Glyph, offset, cellW, next);
            }
            else
            {
                open = new TextRun(glyph.Face, Metrics.FontSize, glyph.StyleFlags, color, c * metrics.CellWidth, underline, strike);
                open.Append(glyph.Glyph, offset, cellW, next);
                runs.Add(open);
            }
            c = next;
        }

        var paint = new RowPaint(backgrounds.ToArray(), runs.ToArray());
        foreach (var run in paint.Runs) run.Seal();
        return paint;
    }

    // 宽字符（例如中文）的字形宽度不一定正好等于两格，格子比字形宽时居中摆放
    static float CenteredOffset(float cellWidth, float glyphWidth) =>
        glyphWidth > 0 && glyphWidth < cellWidth ? (cellWidth - glyphWidth) / 2f : 0f;

    /// <summary>
    /// 一行的关键字高亮：把这一行拼成文字，逐条规则匹配，得到「第几列属于第几条规则」的表（先匹配上的规则优先，没匹配到是 -1）。
    /// </summary>
    static int[] HighlightMap(ReadOnlySpan<CellView> cells, int cols, IReadOnlyList<HighlightRule> rules)
    {
        var map = new int[cols];
        Array.Fill(map, -1);
        var text = new StringBuilder(cols);
        var columnOf = new List<int>(cols + 1);
        int endColumn = 0;
        for (int col = 0; col < cols; col++)
        {
            var cell = cells[col];
            if (cell.Width == 0) continue;   // 宽字符的续格
            int code = cell.Code <= 0 ? 32 : cell.Code;
            if (code < 0x10000) { text.Append((char)code); columnOf.Add(col); }
            else { text.Append(char.ConvertFromUtf32(code)); columnOf.Add(col); columnOf.Add(col); }
            endColumn = col + cell.Width;
        }
        columnOf.Add(endColumn);
        // 行尾的空白去掉（与查找的口径一致）
        int end = text.Length;
        while (end > 0 && text[end - 1] == ' ') end--;
        if (end == 0) return map;
        if (end < text.Length)
        {
            text.Length = end;
            columnOf.RemoveRange(end + 1, columnOf.Count - end - 1);
        }
        string row = text.ToString();

        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!rule.Enabled || rule.Keyword.Length == 0) continue;
            if (rule.UseRegex)
            {
                Regex regex;
                try
                {
                    regex = new Regex(rule.Keyword, RegexOptions.CultureInvariant | (rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase));
                }
                catch (ArgumentException) { continue; }   // 正则写法有误的规则跳过
                foreach (Match match in regex.Matches(row))
                {
                    if (match.Length > 0) MarkSpan(map, columnOf, match.Index, match.Length, i);
                }
            }
            else
            {
                var comparison = rule.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                int at = 0;
                int step = Math.Max(1, rule.Keyword.Length);
                while (at <= row.Length - rule.Keyword.Length)
                {
                    int found = row.IndexOf(rule.Keyword, at, comparison);
                    if (found < 0) break;
                    MarkSpan(map, columnOf, found, rule.Keyword.Length, i);
                    at = found + step;
                }
            }
        }
        return map;
    }

    static void MarkSpan(int[] map, List<int> columnOf, int index, int length, int rule)
    {
        if (index < 0 || length <= 0 || index + length >= columnOf.Count) return;
        int start = columnOf[index], end = columnOf[index + length];
        for (int col = start; col < end && col < map.Length; col++)
            if (map[col] < 0) map[col] = rule;   // 先匹配上的规则优先
    }

    static Color? ParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (TerminalPalette.NormalizeColor(text) is not { } hex) return null;
        return Color.FromRgb(Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));
    }

    static bool SameBackground(in CellStyle a, in CellStyle b) =>
        a.Background == b.Background && (a.Flags & CellFlags.Inverse) == (b.Flags & CellFlags.Inverse);

    static void AddBackground(List<BackgroundSpan> spans, Color color, Rect rect)
    {
        // 与上一批同色时并入同一批，减少绘制调用
        if (spans.Count > 0 && spans[^1].Color == color)
        {
            spans[^1].Add(rect);
            return;
        }
        spans.Add(new BackgroundSpan(color, rect));
    }

    /// <summary>解析一个格子实际显示的前景色或背景色（处理反色与暗淡；加粗的默认色文字用配色方案的加粗色）。</summary>
    public Color ResolveColor(in CellStyle style, bool background)
    {
        int fg = style.Foreground, bg = style.Background;
        if ((style.Flags & CellFlags.Inverse) != 0) (fg, bg) = (bg, fg);
        var color = Pick(fg, isBackground: false);
        if (!background && (style.Flags & CellFlags.Dim) != 0)
            color = Color.Lerp(color, Pick(bg, isBackground: true), 0.5f);
        if (!background && (style.Flags & CellFlags.Bold) != 0 && fg == CellStyle.DefaultColor) color = _boldColor ?? color;
        return background ? Pick(bg, isBackground: true) : color;

        // 索引 256 是默认前景、257 是“对面的默认色”；做背景用时两者对调
        Color Pick(int index, bool isBackground)
        {
            if (index < 256) return _palette[index];
            bool foregroundDefault = index == CellStyle.DefaultColor;
            return isBackground == foregroundDefault ? _defaultBackground : _defaultForeground;
        }
    }

    GlyphInfo GetGlyph(int code, bool bold, bool italic)
    {
        int key = (code << 2) | (bold ? 1 : 0) | (italic ? 2 : 0);
        if (_glyphCache.TryGetValue(key, out var cached)) return cached;
        var info = LookupGlyph(code, bold, italic);
        _glyphCache[key] = info;
        return info;
    }

    GlyphInfo LookupGlyph(int code, bool bold, bool italic)
    {
        var metrics = Metrics;
        // 双字体：指定了宽字符（中日韩文字等）的专用字体时，宽字符先用它，它没有这个字再走下面的回退
        if (metrics.Wide is { } wideFace && TerminalScreen.CellWidth(code) == 2)
        {
            var wide = bold && metrics.WideBold is { } wideBoldFace ? wideBoldFace : wideFace;
            if (wide.TryGetGlyph(code, out ushort wideGlyph) && wideGlyph != 0)
            {
                var wideFlags = GlyphRunFlags.None;
                if (bold && wide.Descriptor.Weight.Value < 600) wideFlags |= GlyphRunFlags.SyntheticBold;
                if (italic && wide.Descriptor.Style != FontStyle.Italic && wide.Descriptor.Style != FontStyle.Oblique)
                    wideFlags |= GlyphRunFlags.SyntheticOblique;
                return new GlyphInfo(wide, wideGlyph, Advance(wide, wideGlyph), wideFlags);
            }
        }
        // 字体族有真正的粗体就用它（笔画形状正确）；没有的字体（通常是回退的中文、表情字体）用加粗描边模拟
        FontFace face = bold && metrics.Bold is { } boldFace ? boldFace : metrics.Primary;
        var query = bold ? metrics.BoldQuery : metrics.Query;
        if (!face.TryGetGlyph(code, out ushort glyph) || glyph == 0)
        {
            // 主字体没有这个字（例如中文、表情）：按文字系统找回退字体
            var fallback = _fonts.Fallback(code, query, _locale);
            if (fallback is not null && fallback.TryGetGlyph(code, out glyph) && glyph != 0)
                face = fallback;
            else if (!face.TryGetGlyph(0xFFFD, out glyph) || glyph == 0)
                return default;   // 连缺字符都没有：不画
        }
        var flags = GlyphRunFlags.None;
        if (bold && face.Descriptor.Weight.Value < 600) flags |= GlyphRunFlags.SyntheticBold;
        if (italic && face.Descriptor.Style != FontStyle.Italic && face.Descriptor.Style != FontStyle.Oblique)
            flags |= GlyphRunFlags.SyntheticOblique;
        return new GlyphInfo(face, glyph, Advance(face, glyph), flags);
    }

    float Advance(FontFace face, ushort glyph)
    {
        var m = face.Metrics;
        return m.UnitsPerEm > 0 ? face.GetAdvance(glyph) * Metrics.FontSize / m.UnitsPerEm : 0f;
    }

    /// <summary>查到的字形：用哪个字体、字形编号、自身宽度（逻辑像素）以及要不要合成加粗。</summary>
    readonly record struct GlyphInfo(FontFace Face, ushort Glyph, float Advance, GlyphRunFlags StyleFlags);

    sealed class RowPaint
    {
        public readonly BackgroundSpan[] Backgrounds;
        public readonly TextRun[] Runs;
        public RowPaint(BackgroundSpan[] backgrounds, TextRun[] runs)
        {
            Backgrounds = backgrounds;
            Runs = runs;
        }
    }

    /// <summary>同一颜色的背景矩形批。</summary>
    sealed class BackgroundSpan
    {
        Rect[] _rects;
        int _count;
        public readonly Color Color;

        public BackgroundSpan(Color color, Rect first)
        {
            Color = color;
            _rects = new Rect[4];
            _rects[_count++] = first;
        }

        public void Add(Rect rect)
        {
            var last = _rects[_count - 1];
            if (MathF.Abs(last.Right - rect.Left) < 0.01f)
                _rects[_count - 1] = new Rect(last.Left, last.Top, last.Width + rect.Width, last.Height);
            else
            {
                if (_count == _rects.Length) Array.Resize(ref _rects, _rects.Length * 2);
                _rects[_count++] = rect;
            }
        }

        public ReadOnlySpan<Rect> Rects => _rects.AsSpan(0, _count);
    }

    /// <summary>一行里连续的一段文字：同一字体、同一字型、同一颜色，录制成一个字形串。</summary>
    sealed class TextRun
    {
        readonly FontFace _face;
        readonly float _size;
        readonly GlyphRunFlags _styleFlags;
        readonly List<ushort> _glyphs = new(32);
        readonly List<Point> _positions = new(32);
        float _end;

        public Color Color { get; }
        public float X { get; }
        /// <summary>下一段接着哪一列开始（用来判断两段是否相邻）。</summary>
        public int EndCell { get; private set; }
        public bool Underline { get; }
        public bool Strikethrough { get; }
        public float Width => _end;
        public GlyphRun Glyphs { get; private set; } = null!;

        public TextRun(FontFace face, float size, GlyphRunFlags styleFlags, Color color, float x, bool underline, bool strike)
        {
            _face = face;
            _size = size;
            _styleFlags = styleFlags;
            Color = color;
            X = x;
            Underline = underline;
            Strikethrough = strike;
        }

        public bool Matches(FontFace face, GlyphRunFlags styleFlags, Color color, bool underline, bool strike) =>
            face == _face && styleFlags == _styleFlags && color == Color && underline == Underline && strike == Strikethrough;

        public void Append(ushort glyph, float offset, float cellWidth, int nextCell)
        {
            _positions.Add(new Point(_end + offset, 0f));
            _glyphs.Add(glyph);
            _end += cellWidth;
            EndCell = nextCell;
        }

        public void Seal() =>
            Glyphs = GlyphRun.CreateHorizontalOwned(_face, _size, _glyphs.ToArray(), _positions.ToArray(), 0f, _end, _styleFlags);
    }
}
