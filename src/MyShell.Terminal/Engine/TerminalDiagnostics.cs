using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace XtermSharp.Net
{
    /// <summary>
    /// Bounded in-memory diagnostics for a terminal instance (ring + counters).
    /// BCL-only, best-effort, no I/O.
    /// </summary>
    public sealed class TerminalDiagnostics
    {
        private readonly object _gate = new object();
        private readonly Queue<string> _ring;
        private readonly int _capacity;

        /// <summary>Creates diagnostics with a bounded ring capacity.</summary>
        public TerminalDiagnostics(int capacity = 500)
        {
            _capacity = capacity < 16 ? 16 : capacity;
            _ring = new Queue<string>(_capacity);
        }

        /// <summary>Maximum number of ring entries.</summary>
        public int RingCapacity => _capacity;

        /// <summary>Number of resize operations observed.</summary>
        public long ResizeCount => Interlocked.Read(ref _resizeCount);
        /// <summary>Number of reflow operations observed.</summary>
        public long ReflowCount => Interlocked.Read(ref _reflowCount);
        /// <summary>Number of erase-in-display operations observed.</summary>
        public long EraseInDisplayCount => Interlocked.Read(ref _eraseInDisplayCount);
        /// <summary>Number of erase-in-line operations observed.</summary>
        public long EraseInLineCount => Interlocked.Read(ref _eraseInLineCount);
        /// <summary>Number of scroll operations observed.</summary>
        public long ScrollCount => Interlocked.Read(ref _scrollCount);

        private long _resizeCount;
        private long _reflowCount;
        private long _eraseInDisplayCount;
        private long _eraseInLineCount;
        private long _scrollCount;

        /// <summary>Records a sanitized diagnostic message into the ring.</summary>
        public void Record(string source, string message)
        {
            if (message == null) return;
            var text = (source ?? "term") + ": " + message;
            text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (text.Length > 512) text = text.Substring(0, 512) + "...";
            lock (_gate)
            {
                if (_ring.Count == _capacity) _ring.Dequeue();
                _ring.Enqueue(DateTimeOffset.UtcNow.ToString("HH:mm:ss.fff") + " " + text);
            }
        }

        /// <summary>Returns last <paramref name="count"/> entries, oldest first.</summary>
        public IReadOnlyList<string> Tail(int count = 200)
        {
            if (count <= 0) return Array.Empty<string>();
            lock (_gate)
            {
                if (count >= _ring.Count) return _ring.ToArray();
                return _ring.Skip(_ring.Count - count).ToArray();
            }
        }

        internal void CountResize() => Interlocked.Increment(ref _resizeCount);
        internal void CountReflow() => Interlocked.Increment(ref _reflowCount);
        internal void CountEraseInDisplay() => Interlocked.Increment(ref _eraseInDisplayCount);
        internal void CountEraseInLine() => Interlocked.Increment(ref _eraseInLineCount);
        internal void CountScroll() => Interlocked.Increment(ref _scrollCount);
    }
}
