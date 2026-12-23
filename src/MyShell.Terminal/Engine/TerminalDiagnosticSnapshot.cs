using System;
using System.Collections.Generic;

namespace XtermSharp.Net
{
    /// <summary>
    /// Immutable diagnostic snapshot of terminal state (safe metadata + bounded tail).
    /// </summary>
    public sealed class TerminalDiagnosticSnapshot
    {
        /// <summary>Creates a snapshot.</summary>
        public TerminalDiagnosticSnapshot(DateTimeOffset capturedUtc, int cols, int rows, int cursorX, int cursorY, int yBase, int yDisp, int scrollTop, int scrollBottom, bool isAlternateBuffer, int scrollbackCount, long resizeCount, long reflowCount, long eraseInDisplayCount, long eraseInLineCount, long scrollCount, IReadOnlyList<string> tail)
        {
            CapturedUtc = capturedUtc;
            Cols = cols;
            Rows = rows;
            CursorX = cursorX;
            CursorY = cursorY;
            YBase = yBase;
            YDisp = yDisp;
            ScrollTop = scrollTop;
            ScrollBottom = scrollBottom;
            IsAlternateBuffer = isAlternateBuffer;
            ScrollbackCount = scrollbackCount;
            ResizeCount = resizeCount;
            ReflowCount = reflowCount;
            EraseInDisplayCount = eraseInDisplayCount;
            EraseInLineCount = eraseInLineCount;
            ScrollCount = scrollCount;
            Tail = tail ?? Array.Empty<string>();
        }

        /// <summary>Capture time (UTC).</summary>
        public DateTimeOffset CapturedUtc { get; }
        /// <summary>Columns.</summary>
        public int Cols { get; }
        /// <summary>Rows.</summary>
        public int Rows { get; }
        /// <summary>Cursor X.</summary>
        public int CursorX { get; }
        /// <summary>Cursor Y.</summary>
        public int CursorY { get; }
        /// <summary>Buffer Y base.</summary>
        public int YBase { get; }
        /// <summary>Buffer Y display.</summary>
        public int YDisp { get; }
        /// <summary>Scroll top.</summary>
        public int ScrollTop { get; }
        /// <summary>Scroll bottom.</summary>
        public int ScrollBottom { get; }
        /// <summary>Whether alternate buffer is active.</summary>
        public bool IsAlternateBuffer { get; }
        /// <summary>Scrollback line count.</summary>
        public int ScrollbackCount { get; }
        /// <summary>Resize count.</summary>
        public long ResizeCount { get; }
        /// <summary>Reflow count.</summary>
        public long ReflowCount { get; }
        /// <summary>Erase-in-display count.</summary>
        public long EraseInDisplayCount { get; }
        /// <summary>Erase-in-line count.</summary>
        public long EraseInLineCount { get; }
        /// <summary>Scroll count.</summary>
        public long ScrollCount { get; }
        /// <summary>Diagnostic tail lines.</summary>
        public IReadOnlyList<string> Tail { get; }
    }
}
