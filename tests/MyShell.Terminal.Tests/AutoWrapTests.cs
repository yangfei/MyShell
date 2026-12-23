using Xunit;

namespace XtermSharp.Net.Tests;

public sealed class AutoWrapTests
{
    [Fact]
    public void DeferredWrap_WrapsOnNextPrintable_AcrossSeparateFeeds()
    {
        // 0.2.2 / visual-errors #2: pending-wrap (X==cols) must survive across feeds.
        var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
        h.Feed("ABCDEFGHIJ");

        Assert.Equal("ABCDEFGHIJ", h.Screen()[0]);
        Assert.Equal(string.Empty, h.Screen()[1]);

        h.Feed("K");
        Assert.Equal("ABCDEFGHIJ", h.Screen()[0]);
        Assert.Equal("K", h.Screen()[1]);
        Assert.Equal(1, h.CursorX);
        Assert.Equal(1, h.CursorY);
    }

    [Fact]
    public void DeferredWrap_SingleFeed_WrapsPastLastColumn()
    {
        var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
        h.Feed("ABCDEFGHIJ12345");

        Assert.Equal("ABCDEFGHIJ", h.Screen()[0]);
        Assert.Equal("12345", h.Screen()[1]);
        Assert.Equal(5, h.CursorX);
        Assert.Equal(1, h.CursorY);
    }

    [Fact]
    public void Index_AtPendingWrap_DoesNotDoubleWrapNextChar()
    {
        // t0006-IND regression: IND from pending-wrap must land on real last column.
        var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
        h.Feed("ABCDEFGHIJ\u001bDZ");

        Assert.Equal("ABCDEFGHIJ", h.Screen()[0]);
        Assert.Equal("         Z", h.Screen()[1]);
        Assert.Equal(string.Empty, h.Screen()[2]);
    }

    [Fact]
    public void EraseInDisplay_AtPendingWrap_ErasesLastColumn()
    {
        // t0056-ED regression: ED must erase the real last-column cell.
        var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
        h.Feed("123456789!\u001b[0J");

        // Cursor was in pending wrap at col 10 (last char was '!'); ED 0 erases from
        // cursor (clamped to last col) to end of display, so only '!' is erased.
        Assert.Equal("123456789", h.Screen()[0]);
    }
}
