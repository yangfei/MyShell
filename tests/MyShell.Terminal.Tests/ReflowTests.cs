using System;
using System.Text;
using Xunit;

namespace XtermSharp.Net.Tests;

public sealed class ReflowTests
{
    private static TerminalHarness Create(int cols, int rows)
    {
        return new TerminalHarness(new TerminalOptions
        {
            Cols = cols,
            Rows = rows,
            Scrollback = 100,
        });
    }

    private static string RowText(TerminalHarness h, int viewportRow)
    {
        var line = h.Line(viewportRow);
        if (line == null)
            return "<NULL>";
        return line.TranslateToString(trimRight: true).ToString() ?? string.Empty;
    }

    [Fact]
    public void Narrow_RewrapsLongLineWithoutOrphanStubs()
    {
        // 20 cols: one long logical line wraps into 2 physical rows.
        var h = Create(20, 5);
        h.Feed("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123"); // 30 chars

        Assert.Equal("ABCDEFGHIJKLMNOPQRST", RowText(h, 0));
        Assert.Equal("UVWXYZ0123", RowText(h, 1));

        // Narrow to 10 cols: should become 3 wrapped rows, no orphan stubs.
        h.Terminal.Resize(10, 5);

        Assert.Equal("ABCDEFGHIJ", RowText(h, 0));
        Assert.Equal("KLMNOPQRST", RowText(h, 1));
        Assert.Equal("UVWXYZ0123", RowText(h, 2));
        Assert.Equal(string.Empty, RowText(h, 3));
    }

    [Fact]
    public void NarrowThenWide_RoundTripPreservesLogicalLine()
    {
        var h = Create(20, 6);
        const string text = "Lorem ipsum dolor sit amet, consectetur"; // 39 chars
        h.Feed(text);

        h.Terminal.Resize(10, 6);
        h.Terminal.Resize(20, 6);

        var joined = string.Concat(RowText(h, 0), RowText(h, 1));
        Assert.Contains("Lorem ipsum dolor sit amet, consectetur", joined);
        // No orphan stubs on rows that should be empty.
        Assert.Equal(string.Empty, RowText(h, 2));
        Assert.Equal(string.Empty, RowText(h, 3));
    }

    [Fact]
    public void Narrow_ClearsTrailingCellsAfterReflow()
    {
        // Regression: after reflow, old tail chars must not remain in cells beyond new line length.
        var h = Create(10, 4);
        h.Feed("ABCDEFGHIJ12345"); // wraps: ABCDEFGHIJ / 12345

        h.Terminal.Resize(5, 4);

        // Inspect raw cells beyond trimmed length on row 0 (should be cleared, not old chars).
        var line0 = h.Line(0);
        Assert.NotNull(line0);
        Assert.Equal("ABCDE", line0.TranslateToString(trimRight: true).ToString());
        for (int x = 5; x < line0.Length; x++)
        {
            var cell = line0[x];
            Assert.True(cell.IsEmpty || cell.Text == " ",
                $"Row0 col {x} should be cleared after narrow reflow but was '{cell.Text}' (code {cell.Code})");
        }

        var line1 = h.Line(1);
        Assert.NotNull(line1);
        Assert.Equal("FGHIJ", line1.TranslateToString(trimRight: true).ToString());
        for (int x = 5; x < line1.Length; x++)
        {
            var cell = line1[x];
            Assert.True(cell.IsEmpty || cell.Text == " ",
                $"Row1 col {x} should be cleared after narrow reflow but was '{cell.Text}' (code {cell.Code})");
        }
    }

    [Fact]
    public void Narrow_RejoinsWrappedLines_NoSplitWordFragments()
    {
        // Simulates the lorem_ipsum_test.sh case: text wrapped at 39 cols then narrowed.
        var h = Create(39, 10);
        h.Feed("Lorem ipsum dolor sit amet, consectetur"); // 39 chars exactly fits
        h.Feed(" adipisci elit, sed eiusmod"); // wrapped continuation

        var before = RowText(h, 0) + RowText(h, 1);
        Assert.Contains("consectetur adipisci", before);

        h.Terminal.Resize(20, 10);

        // Reconstruct logical text from wrapped rows.
        var sb = new StringBuilder();
        for (int y = 0; y < h.Rows; y++)
        {
            var line = h.Line(y);
            if (line == null) { sb.Append("<NULL>"); continue; }
            sb.Append(line.TranslateToString(trimRight: true).ToString());
            if (!line.IsWrapped)
                sb.Append('\n');
        }
        var rebuilt = sb.ToString();
        Assert.Contains("consectetur", rebuilt);
        Assert.Contains("adipisci elit, sed eiusmod", rebuilt);
    }

    [Fact]
    public void Narrow_CjkWideChars_DoNotSplitGlyphCells()
    {
        // CJK chars are width 2. Narrowing must not split a wide glyph across lines.
        var h = Create(10, 5);
        h.Feed("漢字漢字漢字"); // 6 CJK chars = 12 cols -> wraps at 10

        h.Terminal.Resize(6, 5);

        // Each row must contain only whole CJK chars (no orphan half-cell visible as replacement).
        for (int y = 0; y < h.Rows; y++)
        {
            var line = h.Line(y);
            if (line == null) continue;
            for (int x = 0; x < line.Length; x++)
            {
                var cell = line[x];
                if (cell.Width == 2)
                {
                    // wide char must have space for trailing cell
                    Assert.True(x + 1 < line.Length, $"Wide char at row {y} col {x} has no room for spacer");
                    Assert.Equal(0, line[x + 1].Width);
                }
            }
            var text = line.TranslateToString(trimRight: true).ToString() ?? string.Empty;
            Assert.DoesNotContain("\uFFFD", text);
        }

        // Content is preserved.
        var all = string.Empty;
        for (int y = 0; y < h.Rows; y++) all += RowText(h, y);
        Assert.Equal("漢字漢字漢字", all);
    }

    [Fact]
    public void Resize_CaptureSizeSteps_80x24_145x43_153x43_PreserveLogicalText()
    {
        // Mirrors visual-errors/lorem_ipsum_test capture geometry (80x24 default, widened to ~145/153, narrowed back).
        var h = Create(80, 24);
        const string latin = "Lorem ipsum dolor sit amet, consectetur adipisci elit, sed eiusmod tempor incidunt ut labore et dolore magna aliqua.";
        const string polish = "Przykładowy akapit wypełniający pozwala szybko sprawdzić wygląd układu, wysokość linii oraz zachowanie nagłówków na mniejszych ekranach.";
        const string cyrillic = "Примерный текстовый абзац помогает быстро проверить, как макет отображается на экране после переноса строк и изменения размеров контейнера.";
        h.Feed(latin);
        h.Feed("\r\n");
        h.Feed(polish);
        h.Feed("\r\n");
        h.Feed(cyrillic);

        string Joined()
        {
            var sb = new StringBuilder();
            for (int y = 0; y < h.Rows; y++)
            {
                var line = h.Line(y);
                if (line == null) continue;
                // IsWrapped=true means this row is a continuation of the previous row.
                if (y > 0 && !line.IsWrapped)
                    sb.Append('\n');
                sb.Append(line.TranslateToString(trimRight: true).ToString());
            }
            return sb.ToString();
        }

        h.Terminal.Resize(145, 43);
        var wide145 = Joined();
        Assert.Contains("consectetur adipisci elit", wide145);
        Assert.Contains("wygląd układu", wide145);
        Assert.True(wide145.Contains("отображается на экране"), "missing cyrillic after 145x43. joined=" + wide145);

        h.Terminal.Resize(80, 24);
        var narrow80 = Joined();
        Assert.True(narrow80.Contains("consectetur adipisci elit"), "missing latin after 80x24. joined=" + narrow80);
        Assert.True(narrow80.Contains("wygląd układu"), "missing polish after 80x24. joined=" + narrow80);
        Assert.True(narrow80.Contains("отображается на экране"), "missing cyrillic after 80x24. joined=" + narrow80);

        h.Terminal.Resize(153, 43);
        var wide153 = Joined();
        Assert.Contains("consectetur adipisci elit", wide153);
        Assert.Contains("wygląd układu", wide153);
        Assert.Contains("отображается на экране", wide153);

        h.Terminal.Resize(80, 24);
        var narrowAgain = Joined();
        Assert.Contains("consectetur adipisci elit", narrowAgain);
        Assert.Contains("wygląd układu", narrowAgain);
        Assert.Contains("отображается на экране", narrowAgain);
        Assert.DoesNotContain("\uFFFD", narrowAgain);

        // No stray non-space cleared-tail cells on visible rows.
        for (int y = 0; y < h.Rows; y++)
        {
            var line = h.Line(y);
            if (line == null) continue;
            var text = line.TranslateToString(trimRight: true).ToString() ?? string.Empty;
            for (int x = text.Length; x < line.Length; x++)
            {
                var cell = line[x];
                Assert.True(cell.IsEmpty || cell.Text == " ", $"row {y} col {x} stale after size steps: '{cell.Text}' ({cell.Code})");
            }
        }
    }

    [Fact]
    public void Resize_CaptureSizeStep_178x54_V3_PreservesMixedScriptLine()
    {
        // Mirrors visual-errors/lorem_ipsum_test-v3 (PuTTY Fixedsys 178x54 baseline): wide ruler/Latin line survives resize round-trip.
        var h = Create(178, 54);
        const string ruler = "01234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678";
        const string latin = "Lorem ipsum dolor sit amet, consectetur adipisci elit, sed eiusmod tempor incidunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrum exercitationem ullam corporis suscipit laboriosam, nisi ut aliquid ex ea commodi consequatur.";
        h.Feed(ruler);
        h.Feed("\r\n");
        h.Feed(latin);

        h.Terminal.Resize(120, 40);
        h.Terminal.Resize(178, 54);

        var row0 = RowText(h, 0);
        var row1 = RowText(h, 1);
        var joined = row0 + row1 + RowText(h, 2) + RowText(h, 3);
        Assert.StartsWith("012345678901234567890", row0);
        Assert.Contains("Lorem ipsum dolor sit amet", joined);
        Assert.Contains("ea commodi consequatur.", joined);
        Assert.DoesNotContain("\uFFFD", joined);
    }

    [Fact]
    public void Resize_BoxDrawingAndCjk_Smoke_NoCorruption()
    {
        // Deterministic smoke for visual-errors v3 box-drawing/CJK classes (not a PuTTY-bug parity case).
        var h = Create(40, 8);
        h.Feed("┌──────────┐ 漢字\r\n");
        h.Feed("│ box draw │ かな\r\n");
        h.Feed("└──────────┘ テスト");

        h.Terminal.Resize(20, 8);
        h.Terminal.Resize(40, 8);

        var all = string.Empty;
        for (int y = 0; y < h.Rows; y++) all += RowText(h, y) + "\n";
        Assert.Contains("┌──────────┐", all);
        Assert.Contains("│ box draw │", all);
        Assert.Contains("└──────────┘", all);
        Assert.Contains("漢字", all);
        Assert.Contains("かな", all);
        Assert.Contains("テスト", all);
        Assert.DoesNotContain("\uFFFD", all);
    }
    [Fact]
    public void Wider_LastBufferLineWrapped_DoesNotThrow()
    {
        // Regression: ReflowWider.GetLinesToRemove indexed past end when the last
        // buffer line was marked wrapped (inconsistent state during live resize).
        var h = Create(5, 3);
        h.Feed("ABCDEFGHIJ"); // wraps into rows 0-1

        // Force the last buffer line into wrapped state (synthetic inconsistent case).
        var buffer = (Buffer)h.Terminal.Buffer;
        var last = buffer.Lines[buffer.Lines.Length - 1];
        last.IsWrapped = true;

        var ex = Record.Exception(() => h.Terminal.Resize(10, 3));
        Assert.Null(ex);

        // Buffer remains usable after resize and content is preserved.
        var all = string.Empty;
        for (int y = 0; y < h.Rows; y++) all += RowText(h, y);
        Assert.Contains("ABCDE", all);
        Assert.Contains("FGHIJ", all);
    }
}
