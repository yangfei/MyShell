namespace XtermSharp.Net;

/// <summary>
/// Read-only view of a screen buffer (the normal buffer with scrollback, or the
/// alternate buffer used by full-screen applications).
/// </summary>
/// <remarks>
/// <para>
/// Obtained from <see cref="Terminal.Buffer"/>. The view does not copy the grid; it
/// projects the live engine state, so it must be read while the caller holds the
/// terminal lock (the engine is not thread-safe).
/// </para>
/// <para>
/// All row and column indices are <b>0-based</b>.
/// </para>
/// </remarks>
public interface ITerminalBuffer
{
    /// <summary>
    /// Gets a value indicating whether this is the alternate screen buffer.
    /// </summary>
    /// <remarks>
    /// The alternate buffer never keeps scrollback; applications such as <c>vim</c> or
    /// <c>htop</c> use it for full-screen output.
    /// </remarks>
    bool IsAlternateBuffer { get; }

    /// <summary>
    /// Gets the number of columns in the buffer.
    /// </summary>
    int Cols { get; }

    /// <summary>
    /// Gets the number of rows in the viewport.
    /// </summary>
    int Rows { get; }

    /// <summary>
    /// Gets the number of lines kept above the viewport (scrollback history).
    /// </summary>
    int ScrollbackCount { get; }

    /// <summary>
    /// Discards every line kept above the viewport and keeps what is on screen; the viewport returns to the bottom.
    /// </summary>
    void DiscardScrollback();

    /// <summary>
    /// Gets the absolute index of the first line shown in the viewport; scrolling up
    /// decreases it.
    /// </summary>
    int ViewportY { get; }

    /// <summary>
    /// Gets the 0-based column of the cursor within the viewport.
    /// </summary>
    int CursorX { get; }

    /// <summary>
    /// Gets the 0-based row of the cursor within the viewport.
    /// </summary>
    int CursorY { get; }

    /// <summary>
    /// Gets a value indicating whether the buffer keeps scrollback history at all.
    /// </summary>
    bool HasScrollback { get; }

    /// <summary>
    /// Gets a value indicating whether the cursor row is currently visible in the viewport.
    /// </summary>
    bool IsCursorInViewport { get; }

    /// <summary>
    /// Gets a line by its absolute buffer index.
    /// </summary>
    /// <param name="lineIndex">
    /// 0-based absolute index; valid range is <c>0 .. ScrollbackCount + Rows - 1</c>.
    /// </param>
    /// <returns>The requested line as a read-only view.</returns>
    IBufferLine GetLine(int lineIndex);

    /// <summary>
    /// Gets the cell at a viewport position.
    /// </summary>
    /// <param name="column">0-based column.</param>
    /// <param name="row">0-based viewport row (not an absolute buffer index).</param>
    /// <returns>The cell snapshot at that position.</returns>
    BufferCell GetCell(int column, int row);

    /// <summary>
    /// Renders one line of the buffer to text.
    /// </summary>
    /// <param name="lineIndex">0-based absolute buffer index.</param>
    /// <param name="trimRight">When <c>true</c>, trailing blanks are removed.</param>
    /// <param name="startColumn">0-based first column to include.</param>
    /// <param name="endColumn">0-based last column to include, or <c>-1</c> for the end of the line.</param>
    /// <returns>The line content as text.</returns>
    string TranslateLineToString(int lineIndex, bool trimRight = false, int startColumn = 0, int endColumn = -1);
}
