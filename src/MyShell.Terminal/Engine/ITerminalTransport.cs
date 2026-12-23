using System;

namespace XtermSharp.Net;

/// <summary>
/// Host-side connection a terminal control is attached to: a PTY, an SSH channel or any
/// other byte pipe.
/// </summary>
/// <remarks>
/// <para>
/// The contract is deliberately transport-agnostic so the UI layer never depends on a
/// concrete SSH/PTY library; hosts write a small adapter over their client type.
/// </para>
/// <para>
/// Threading: <see cref="DataReceived"/> is raised on whichever thread the transport
/// reads on, while <see cref="Send"/> and <see cref="Resize"/> are called from the UI
/// thread. An implementation must not call back into the terminal from inside
/// <see cref="Send"/>.
/// </para>
/// </remarks>
public interface ITerminalTransport
{
    /// <summary>
    /// Raised for every chunk of remote output, in stream order.
    /// </summary>
    /// <remarks>
    /// The payload is only valid for the duration of the handler call: copy it when it
    /// has to outlive the callback (for example to queue a redraw).
    /// </remarks>
    event Action<ReadOnlyMemory<byte>>? DataReceived;

    /// <summary>
    /// Raised once when the connection ends, for any reason.
    /// </summary>
    event Action? Disconnected;

    /// <summary>
    /// Sends user input (typed keys, pasted text, encoded mouse events) to the remote side.
    /// </summary>
    /// <param name="userInput">UTF-8/VT bytes; valid only during the call.</param>
    void Send(ReadOnlySpan<byte> userInput);

    /// <summary>
    /// Notifies the remote side that the terminal grid or window size changed.
    /// </summary>
    /// <param name="columns">New column count.</param>
    /// <param name="rows">New row count.</param>
    /// <param name="widthPixels">Window width in pixels (0 when unknown).</param>
    /// <param name="heightPixels">Window height in pixels (0 when unknown).</param>
    void Resize(int columns, int rows, int widthPixels, int heightPixels);
}
