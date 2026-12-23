using System;

namespace XtermSharp.Net;

/// <summary>
/// Immutable snapshot of a single terminal cell: the character it displays and the
/// packed SGR attribute that decorates it.
/// </summary>
/// <remarks>
/// <para>
/// A cell is produced from the engine's internal storage on demand; it does not keep
/// the buffer alive and it is safe to store for the duration of one render pass.
/// </para>
/// <para>
/// Column and row coordinates used together with this type are always <b>0-based</b>.
/// </para>
/// </remarks>
public readonly struct BufferCell : IEquatable<BufferCell>
{
    /// <summary>
    /// Initializes a cell from the engine's internal representation.
    /// </summary>
    /// <param name="cell">Engine cell to project.</param>
    internal BufferCell(CharData cell)
    {
        Attribute = cell.Attribute;
        Code = cell.Code;
        Width = cell.Width;
    }

    /// <summary>
    /// Gets the packed SGR attribute: <c>(flags &lt;&lt; 18) | (foreground &lt;&lt; 9) | background</c>.
    /// </summary>
    /// <remarks>
    /// Colour indices above 255 are the pseudo entries
    /// <c>Renderer.DefaultColor</c> (256) and <c>Renderer.InvertedDefaultColor</c> (257),
    /// which mean "use the terminal's default/overridden colour".
    /// </remarks>
    public int Attribute { get; }

    /// <summary>
    /// Gets the Unicode scalar value of the cell's character, or <c>0</c> for a cell
    /// that has never been written (blank).
    /// </summary>
    public int Code { get; }

    /// <summary>
    /// Gets the number of columns the character occupies: <c>1</c> for a normal
    /// character, <c>2</c> for a wide (CJK/emoji) character and <c>0</c> for the
    /// spacer cell that follows a wide character.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the foreground palette index encoded in <see cref="Attribute"/> (bits 9-17).
    /// </summary>
    public int ForegroundColorIndex => (Attribute >> 9) & 0x1ff;

    /// <summary>
    /// Gets the background palette index encoded in <see cref="Attribute"/> (bits 0-8).
    /// </summary>
    public int BackgroundColorIndex => Attribute & 0x1ff;

    /// <summary>
    /// Gets a value indicating whether the cell has never been written
    /// (a blank produced by erase or by an unfilled row).
    /// </summary>
    public bool IsEmpty => Code == 0;

    /// <summary>
    /// Gets the cell's text as a single UTF-16 string: the empty string for a blank
    /// cell, the replacement character for a value that is not a valid scalar.
    /// </summary>
    public string Text
    {
        get
        {
            // Surrogates and out-of-range values cannot be turned into UTF-32 text:
            // rendering a U+FFFD box is better than throwing inside a render pass.
            if (Code <= 0 || Code > 0x10ffff || (Code >= 0xd800 && Code <= 0xdfff))
                return Code <= 0 ? string.Empty : "\ufffd";
            return char.ConvertFromUtf32(Code);
        }
    }

    /// <inheritdoc/>
    public bool Equals(BufferCell other) =>
        Attribute == other.Attribute && Code == other.Code && Width == other.Width;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is BufferCell other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Attribute, Code, Width);

    /// <summary>
    /// Compares two cells for equality.
    /// </summary>
    /// <param name="left">Left cell.</param>
    /// <param name="right">Right cell.</param>
    /// <returns><c>true</c> when both cells carry the same code point, width and attribute.</returns>
    public static bool operator ==(BufferCell left, BufferCell right) => left.Equals(right);

    /// <summary>
    /// Compares two cells for inequality.
    /// </summary>
    /// <param name="left">Left cell.</param>
    /// <param name="right">Right cell.</param>
    /// <returns><c>true</c> when the cells differ.</returns>
    public static bool operator !=(BufferCell left, BufferCell right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() => $"BufferCell (Code={Code}, Width={Width}, Attribute={Attribute})";
}
