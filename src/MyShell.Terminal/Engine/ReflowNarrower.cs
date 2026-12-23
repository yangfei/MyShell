#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
using System.Collections.Generic;

namespace XtermSharp.Net
{
    class ReflowNarrower : ReflowStrategy
    {
        public ReflowNarrower(Buffer buffer) : base(buffer)
        {
        }

        public override void Reflow(int newCols, int newRows, int oldCols, int oldRows)
        {
            // Gather all BufferLines that need to be inserted into the Buffer here so that they can be
            // batched up and only committed once
            List<InsertionSet> toInsert = new List<InsertionSet>();
            int countToInsert = 0;
            int deferredPops = 0;

            // Go backwards as many lines may be trimmed and this will avoid considering them
            for (int y = Buffer.Lines.Length - 1; y >= 0; y--)
            {
                // Check whether this line is a problem or not, if not skip it
                BufferLine nextLine = Buffer.Lines[y];
                int lineLength = nextLine.GetTrimmedLength();
                if (!nextLine.IsWrapped && lineLength <= newCols)
                {
                    continue;
                }

                // Gather wrapped lines and adjust y to be the starting line
                List<BufferLine> wrappedLines = new List<BufferLine>();
                wrappedLines.Add(nextLine);
                while (nextLine.IsWrapped && y > 0)
                {
                    nextLine = Buffer.Lines[--y];
                    wrappedLines.Insert(0, nextLine);
                }

                int origCount = wrappedLines.Count;
                int lastLineLength = wrappedLines[origCount - 1].GetTrimmedLength();
                int[] destLineLengths = GetNewLineLengths(wrappedLines, oldCols, newCols);
                if (destLineLengths.Length == 0)
                {
                    destLineLengths = new int[] { 0 };
                }
                int linesToAdd = destLineLengths.Length - origCount;

                // Track cursor if it resides within this wrapped line group
                int absoluteY = Buffer.YBase + Buffer.Y;
                bool cursorInGroup = absoluteY >= y && absoluteY < y + origCount;
                int cursorOffset = 0;
                if (cursorInGroup)
                {
                    int cursorRelY = absoluteY - y;
                    for (int i = 0; i < cursorRelY; i++)
                    {
                        cursorOffset += GetWrappedLineTrimmedLength(wrappedLines, i, oldCols);
                    }
                    int maxCurLineLen = GetWrappedLineTrimmedLength(wrappedLines, cursorRelY, oldCols);
                    cursorOffset += Math.Min(Math.Max(Buffer.X, 0), maxCurLineLen);
                }

                int trimmedLines;
                if (Buffer.YBase == 0 && Buffer.Y != Buffer.Lines.Length - 1)
                {
                    // If the top section of the buffer is not yet filled
                    trimmedLines = Math.Max(0, Buffer.Y - Buffer.Lines.MaxLength + linesToAdd);
                }
                else
                {
                    trimmedLines = Math.Max(0, Buffer.Lines.Length - Buffer.Lines.MaxLength + linesToAdd);
                }

                // Add the new lines
                List<BufferLine> newLines = new List<BufferLine>();
                for (int i = 0; i < linesToAdd; i++)
                {
                    BufferLine newLine = Buffer.GetBlankLine(CharData.DefaultAttr, true);
                    newLines.Add(newLine);
                }

                if (newLines.Count > 0)
                {
                    toInsert.Add(new InsertionSet
                    {
                        Start = y + origCount,
                        Lines = newLines.ToArray()
                    });

                    countToInsert += newLines.Count;
                }

                newLines.ForEach(l => wrappedLines.Add(l));

                // Copy buffer data to new locations, this needs to happen backwards to do in-place
                int destLineIndex = destLineLengths.Length - 1; // Math.floor(cellsNeeded / newCols);
                int destCol = destLineLengths[destLineIndex]; // cellsNeeded % newCols;
                if (destCol == 0 && destLineIndex > 0)
                {
                    destLineIndex--;
                    destCol = destLineLengths[destLineIndex];
                }

                int srcLineIndex = origCount - 1;
                int srcCol = lastLineLength;
                while (srcLineIndex >= 0 && destLineIndex >= 0 && destCol > 0)
                {
                    if (srcCol == 0)
                    {
                        srcLineIndex--;
                        if (srcLineIndex < 0)
                            break;
                        srcCol = GetWrappedLineTrimmedLength(wrappedLines, srcLineIndex, oldCols);
                        continue;
                    }

                    int cellsToCopy = Math.Min(srcCol, destCol);
                    wrappedLines[destLineIndex].CopyCellsFrom(
                        wrappedLines[srcLineIndex],
                        srcCol - cellsToCopy,
                        destCol - cellsToCopy,
                        cellsToCopy);

                    destCol -= cellsToCopy;
                    if (destCol == 0)
                    {
                        destLineIndex--;
                        if (destLineIndex >= 0)
                            destCol = destLineLengths[destLineIndex];
                    }

                    srcCol -= cellsToCopy;
                    if (srcCol == 0)
                    {
                        srcLineIndex--;
                        if (srcLineIndex >= 0)
                            srcCol = GetWrappedLineTrimmedLength(wrappedLines, srcLineIndex, oldCols);
                    }
                }

                // Clear stale cells after the reflowed content. The copy above writes
                // [0, destLineLengths[i]) for each line; any old content beyond that
                // (including wide-char spacer remnants) must be erased to avoid stray
                // glyph artifacts after width decrease (visual-errors #2).
                for (int i = 0; i < wrappedLines.Count; i++)
                {
                    var line = wrappedLines[i];
                    int keep = i < destLineLengths.Length ? destLineLengths[i] : 0;
                    int limit = Math.Min(newCols, line.Length);
                    for (int c = keep; c < limit; c++)
                    {
                        line[c] = CharData.Null;
                    }
                }

                // Adjust viewport as needed
                int viewportAdjustments = linesToAdd - trimmedLines;
                while (viewportAdjustments-- > 0)
                {
                    if (Buffer.YBase == 0)
                    {
                        if (Buffer.Y < newRows - 1)
                        {
                            Buffer.Y++;
                            deferredPops++;
                        }
                        else
                        {
                            Buffer.YBase++;
                            Buffer.YDisp++;
                        }
                    }
                    else
                    {
                        // Ensure ybase does not exceed its maximum value
                        if (Buffer.YBase < Math.Min(Buffer.Lines.MaxLength, Buffer.Lines.Length + countToInsert) - newRows)
                        {
                            if (Buffer.YBase == Buffer.YDisp)
                            {
                                Buffer.YDisp++;
                            }

                            Buffer.YBase++;
                        }
                    }
                }

                // Restore mapped cursor coordinates if cursor belonged to this wrapped group
                if (cursorInGroup)
                {
                    int remaining = cursorOffset;
                    int newRelY = destLineLengths.Length - 1;
                    int newX = destLineLengths[newRelY];
                    for (int d = 0; d < destLineLengths.Length; d++)
                    {
                        int dLen = destLineLengths[d];
                        if (remaining < dLen || d == destLineLengths.Length - 1)
                        {
                            newRelY = d;
                            newX = Math.Min(remaining, newCols);
                            break;
                        }
                        remaining -= dLen;
                    }

                    int newAbsY = y + newRelY - trimmedLines;
                    Buffer.Y = Math.Max(0, Math.Min(newRows - 1, newAbsY - Buffer.YBase));
                    Buffer.X = Math.Max(0, Math.Min(newCols - 1, newX));
                }

                Buffer.SavedY = Math.Min(Buffer.SavedY + linesToAdd, Buffer.YBase + newRows - 1);
            }

            Rearrange(toInsert, countToInsert);

            while (deferredPops-- > 0 && Buffer.Lines.Length > newRows)
            {
                Buffer.Lines.Pop();
            }
        }

        void Rearrange(List<InsertionSet> toInsert, int countToInsert)
        {
            if (toInsert.Count == 0 || countToInsert <= 0)
                return;

            int oldLen = Buffer.Lines.Length;
            int totalLen = oldLen + countToInsert;
            int trimmed = Math.Max(0, totalLen - Buffer.Lines.MaxLength);
            int finalLen = totalLen - trimmed;

            BufferLine[] merged = new BufferLine[totalLen];
            int srcIdx = 0;
            int dstIdx = 0;

            // toInsert was collected bottom-to-top; iterate top-to-bottom so Start offsets align
            for (int i = toInsert.Count - 1; i >= 0; i--)
            {
                InsertionSet set = toInsert[i];
                while (srcIdx < set.Start && srcIdx < oldLen)
                {
                    merged[dstIdx++] = Buffer.Lines[srcIdx++];
                }
                for (int j = 0; j < set.Lines.Length; j++)
                {
                    merged[dstIdx++] = set.Lines[j];
                }
            }
            while (srcIdx < oldLen)
            {
                merged[dstIdx++] = Buffer.Lines[srcIdx++];
            }

            // If we trimmed from the top, adjust YBase/YDisp/SavedY to keep cursor/viewport stable.
            if (trimmed > 0)
            {
                Buffer.YBase = Math.Max(0, Buffer.YBase - trimmed);
                Buffer.YDisp = Math.Max(0, Buffer.YDisp - trimmed);
                Buffer.SavedY = Math.Max(0, Buffer.SavedY - trimmed);
            }

            Buffer.Lines.Length = finalLen;
            for (int i = 0; i < finalLen; i++)
            {
                Buffer.Lines[i] = merged[i + trimmed];
            }
        }

        static int[] GetNewLineLengths(List<BufferLine> wrappedLines, int oldCols, int newCols)
        {
            List<int> newLineLengths = new List<int>();
            int currentCol = 0;

            for (int lineIdx = 0; lineIdx < wrappedLines.Count; lineIdx++)
            {
                BufferLine line = wrappedLines[lineIdx];
                int srcLen = Math.Min(GetWrappedLineTrimmedLength(wrappedLines, lineIdx, oldCols), line.Length);

                for (int col = 0; col < srcLen; col++)
                {
                    int w = line.GetWidth(col);
                    if (w == 2 && newCols >= 2)
                    {
                        if (currentCol + 2 > newCols)
                        {
                            newLineLengths.Add(currentCol);
                            currentCol = 0;
                        }

                        currentCol += 2;
                        // Skip the trailing width-0 spacer cell belonging to this wide character
                        if (col + 1 < srcLen)
                        {
                            col++;
                        }

                        if (currentCol == newCols)
                        {
                            newLineLengths.Add(currentCol);
                            currentCol = 0;
                        }
                    }
                    else
                    {
                        currentCol++;
                        if (currentCol == newCols)
                        {
                            newLineLengths.Add(currentCol);
                            currentCol = 0;
                        }
                    }
                }
            }

            if (currentCol > 0 || newLineLengths.Count == 0)
            {
                newLineLengths.Add(currentCol);
            }

            return newLineLengths.ToArray();
        }

        struct InsertionSet
        {
            public BufferLine[] Lines;
            public int Start;
            public bool IsNull;
            public static InsertionSet Null => new InsertionSet { IsNull = true };
        }
    }
}



