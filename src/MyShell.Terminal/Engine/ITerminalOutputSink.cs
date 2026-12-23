using System;

namespace XtermSharp.Net;

/// <summary>
/// Destination for the bytes a terminal produces for the remote side: device-status
/// replies, identity reports and mouse reports.
/// </summary>
/// <remarks>
/// The host decides how those bytes reach the PTY or SSH channel; the engine never
/// performs I/O itself. Implementations must copy the payload when they
/// retain it, because the span is only valid for the duration of the call.
/// </remarks>
public interface ITerminalOutputSink
{
    /// <summary>
    /// Writes bytes that must be sent back to the remote terminal.
    /// </summary>
    /// <param name="data">UTF-8/VT bytes to send; valid only during the call.</param>
    void Write(ReadOnlySpan<byte> data);
}
