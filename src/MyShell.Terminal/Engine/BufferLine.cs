#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
//
// Note: does not handle combined, as this code uses Runes, rather than Utf16 encoded chars
//
using System;
using System.Collections.Generic;
using System.Diagnostics;
using NStack;

namespace XtermSharp.Net
{
    [DebuggerDisplay("Line: {DebuggerDisplay}")]
    internal class BufferLine : IBufferLine
    {
        CharData[] data = Array.Empty<CharData>();
        public int Length => data.Length;
        public bool IsWrapped;

        public BufferLine(int cols, CharData? fillCharData, bool isWrapped = false)
        {
            var fill = fillCharData ?? CharData.Null;

            data = new CharData[cols];
            for (int i = 0; i < cols; i++)
                data[i] = fill;
            this.IsWrapped = isWrapped;
        }

        public BufferLine(BufferLine other)
        {
            data = new CharData[other.data.Length];
            other.data.CopyTo(data, 0);
            IsWrapped = other.IsWrapped;
        }

        public CharData this[int idx]
        {
            get => data[idx];
            set
            {
                data[idx] = value;
            }
        }

        public int GetWidth(int index) => data[index].Width;

        /**
		   * Test whether contains any chars.
		   * Basically an empty has no content, but other cells might differ in FG/BG
		   * from real empty cells.
		   * */
        // TODO: not sue this is completely right
        public bool HasContent(int index) => data[index].Code != 0 || data[index].Attribute != CharData.DefaultAttr;

        public bool HasAnyContent()
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (HasContent(i)) return true;
            }

            return false;
        }

        string DebuggerDisplay
        {
            get
            {
                return TranslateToString(true, 0, -1).ToString();
            }
        }

        public void InsertCells(int pos, int n, int rightMargin, CharData fillCharData)
        {
            var len = Math.Min(rightMargin + 1, Length);
            pos = pos % len;
            if (n < len - pos)
            {
                for (var i = len - pos - n - 1; i >= 0; --i)
                    data[pos + n + i] = data[pos + i];
                for (var i = 0; i < n; i++)
                    data[pos + i] = fillCharData;
            }
            else
            {
                for (var i = pos; i < len; ++i)
                    data[i] = fillCharData;
            }
        }

        public void DeleteCells(int pos, int n, int rightMargin, CharData fillCharData)
        {
            var len = Math.Min(rightMargin + 1, Length);
            pos %= len;
            if (n < len - pos)
            {
                for (var i = 0; i < len - pos - n; ++i)
                    data[pos + i] = this[pos + n + i];
                for (var i = len - n; i < len; ++i)
                    data[i] = fillCharData;
            }
            else
            {
                for (var i = pos; i < len; ++i)
                    data[i] = fillCharData;
            }
        }

        public void ReplaceCells(int start, int end, CharData fillCharData)
        {
            var len = Length;

            // CsSshClient vendor edit: clamp hostile erase indices (fuzz
            // crash-fa92132a4: ECH via unclamped cursor state reached ReplaceCells
            // with a negative start -> IndexOutOfRangeException). No exception may
            // escape the parser; out-of-range replaces become bounded no-ops.
            if (start < 0)
                start = 0;
            if (end > len)
                end = len;

            while (start < end && start < len)
                data[start++] = fillCharData;
        }

        public void Resize(int cols, CharData fillCharData)
        {
            var len = Length;
            if (cols == len)
                return;

            if (cols > len)
            {
                var newData = new CharData[cols];
                if (len > 0)
                    data.CopyTo(newData, 0);
                data = newData;
                for (int i = len; i < cols; i++)
                    data[i] = fillCharData;
            }
            else
            {
                if (cols > 0)
                {
                    var newData = new CharData[cols];
                    Array.Copy(data, newData, cols);
                    data = newData;
                }
                else
                {
                    data = Array.Empty<CharData>();
                }
            }
        }

        public void Fill(CharData fillCharData)
        {
            var len = Length;
            for (int i = 0; i < len; i++)
                data[i] = fillCharData;
        }

        public void CopyFrom(BufferLine line)
        {
            if (data.Length != line.Length)
                data = new CharData[line.Length];

            line.data.CopyTo(data, 0);

            IsWrapped = line.IsWrapped;
        }

        public int GetTrimmedLength()
        {
            for (int i = data.Length - 1; i >= 0; --i)
                if (data[i].Code != 0)
                {
                    int width = 0;
                    for (int j = 0; j <= i; j++)
                        // CsSshClient vendor edit: upstream summed data[i].Width
                        // (typo for data[j]) — wrong whenever the last cell is wide
                        // or a zero-width spacer; selection/copy relies on this.
                        width += data[j].Width;
                    return width;
                }
            return 0;
        }

        public void CopyCellsFrom(BufferLine src, int srcCol, int dstCol, int len)
        {
            // CsSshClient vendor edit: clamp hostile reflow indices before Array.Copy
            // (fuzz crash-a96495fe: resize/reflow drove srcCol+len past the source line ->
            // ArgumentException 'source array was not long enough'). No exception may
            // escape the parser; out-of-range copies become bounded no-ops.
            if (src == null || srcCol < 0 || dstCol < 0 || len <= 0)
                return;

            var srcCount = Math.Min(len, src.data.Length - srcCol);
            var dstCount = Math.Min(len, data.Length - dstCol);
            if (srcCount <= 0 || dstCount <= 0)
                return;

            Array.Copy(src.data, srcCol, data, dstCol, srcCount);
        }

        public ustring TranslateToString(bool trimRight = false, int startCol = 0, int endCol = -1)
        {
            if (endCol == -1)
                endCol = data.Length;
            if (trimRight)
            {
                // make sure endCol is not before startCol if we set it to the trimmed length
                endCol = Math.Max(Math.Min(endCol, GetTrimmedLength()), startCol);
            }

            // CsSshClient vendor edit: skip zero-width spacer cells behind wide
            // glyphs (their Null rune U+0200 would render as garbage in copy/paste
            // and text extraction); the wide glyph itself already counts 2 columns.
            // Also map null cells (Code 0) to spaces — their U+0200 placeholder
            // rune leaked into extracted text on erase/tab screens (vttest menu 2).
            var runes = new List<Rune>(endCol - startCol);
            for (int i = startCol; i < endCol && i < data.Length; i++)
            {
                if (data[i].Width == 0)
                    continue;
                runes.Add(data[i].Code == 0 ? (Rune)' ' : data[i].Rune);
            }

            return ustring.Make(runes.ToArray());
        }

        // ---- IBufferLine: read-only projection for renderers and hosts ----

        bool IBufferLine.IsWrapped => IsWrapped;

        BufferCell IBufferLine.this[int column] => new BufferCell(data[column]);

        string IBufferLine.TranslateToString(bool trimRight, int startColumn, int endColumn) =>
            TranslateToString(trimRight, startColumn, endColumn).ToString();
    }
}
