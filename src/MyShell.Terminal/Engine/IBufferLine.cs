namespace XtermSharp.Net;

/// <summary>
/// Read-only view of one line (row) of terminal cells.
/// </summary>
/// <remarks>
/// Lines are addressed by an absolute buffer index (scrollback included); convert a
/// viewport row to an absolute index with <see cref="ITerminalBuffer.ViewportY"/>.
/// Column indices are <b>0-based</b>.
/// </remarks>
public interface IBufferLine
{
    /// <summary>
    /// Gets the number of cells in the line (normally the terminal width).
    /// </summary>
    int Length { get; }

    /// <summary>
    /// Gets a value indicating whether this line was soft-wrapped into the next one,
    /// i.e. the two lines are one logical line for reflow and selection purposes.
    /// </summary>
    bool IsWrapped { get; }

    /// <summary>
    /// Gets the cell at the given column.
    /// </summary>
    /// <param name="column">0-based column index; must be within <c>0 .. Length - 1</c>.</param>
    /// <returns>The cell snapshot at that column.</returns>
    BufferCell this[int column] { get; }

    /// <summary>
    /// Renders the line (or a column range of it) to text, expanding wide characters to
    /// a single glyph and dropping the spacer cells behind them.
    /// </summary>
    /// <param name="trimRight">When <c>true</c>, trailing blank cells are removed.</param>
    /// <param name="startColumn">0-based first column to include.</param>
    /// <param name="endColumn">0-based last column to include, or <c>-1</c> for the end of the line.</param>
    /// <returns>The line content as text.</returns>
    string TranslateToString(bool trimRight = false, int startColumn = 0, int endColumn = -1);
}
