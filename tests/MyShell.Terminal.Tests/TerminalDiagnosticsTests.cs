using System;
using System.IO;
using XtermSharp.Net;
using Xunit;

namespace XtermSharp.Net.Tests
{
    public class TerminalDiagnosticsTests
    {
        [Fact]
        public void Diagnostics_RecordAndTail_AreBounded()
        {
            var diag = new TerminalDiagnostics(16);
            for (int i = 0; i < 20; i++) diag.Record("s", "m" + i);
            var tail = diag.Tail(100);
            Assert.Equal(16, tail.Count);
            Assert.Contains("m4", tail[0]);
            Assert.Contains("m19", tail[15]);
        }

        [Fact]
        public void Terminal_ResizeAndErase_UpdateCountersAndSnapshot()
        {
            var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
            var t = h.Terminal;
            t.Resize(12, 5);
            t.Feed("\x1b[2J");
            t.Feed("\x1b[K");

            var snap = t.GetDiagnosticSnapshot();
            Assert.Equal(12, snap.Cols);
            Assert.Equal(5, snap.Rows);
            Assert.True(snap.ResizeCount >= 1);
            Assert.True(snap.EraseInDisplayCount >= 1);
            Assert.True(snap.EraseInLineCount >= 1);
        }

        [Fact]
        public void Terminal_WriteDiagnosticSnapshot_WritesFile()
        {
            var h = new TerminalHarness(new TerminalOptions { Cols = 10, Rows = 5 });
            var t = h.Terminal;
            t.Diagnostics.Record("test", "hello");
            var dir = Path.Combine(Path.GetTempPath(), "xtermsharp-diag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "snapshot.txt");
            try
            {
                t.WriteDiagnosticSnapshot(path);
                Assert.True(File.Exists(path));
                var text = File.ReadAllText(path);
                Assert.Contains("XtermSharp.Net diagnostic snapshot", text);
                Assert.Contains("cols=10 rows=5", text);
                Assert.Contains("hello", text);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
