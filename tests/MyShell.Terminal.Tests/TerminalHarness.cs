#nullable disable // Test-harness file: mirrors the engine's own pre-nullable vendored style for host-side glue.
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using XtermSharp.Net;

namespace XtermSharp.Net.Tests;

/// <summary>
/// Headless engine harness for the library test suite. Owns a <see cref="Terminal"/> plus a
/// recording <see cref="TerminalDelegate"/> that captures engine replies, and exposes the
/// read-only buffer surface through a lock (the engine is not thread-safe; tests are single
/// threaded but keep the production contract explicit).
/// </summary>
public sealed class TerminalHarness
{
    private readonly Terminal _terminal;
    private readonly RecordingDelegate _delegate;
    private readonly List<byte[]> _responses = new List<byte[]>();

    public TerminalHarness(TerminalOptions options = null)
    {
        _responses = new List<byte[]>();
        _delegate = new RecordingDelegate(_responses);
        _terminal = new Terminal(_delegate, options ?? new TerminalOptions());
        _terminal.DataEmitted += OnDataEmitted;
    }

    /// <summary>Feeds remote-output bytes into the engine (UTF-8 decoded from the string).</summary>
    public void Feed(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        _terminal.Feed(bytes, bytes.Length);
    }

    /// <summary>Feeds raw bytes into the engine (hostile-input tests).</summary>
    public void Feed(byte[] data)
    {
        _terminal.Feed(data, data.Length);
    }

    /// <summary>Sends a reply the engine asked for (DSR/DA/DECRQSS answers, titles, ...).</summary>
    public void SendResponse(string txt)
    {
        _terminal.SendResponse(txt);
    }

    /// <summary>All replies captured from the engine so far.</summary>
    public List<byte[]> Sent => _responses;

    /// <summary>All captured replies joined as ASCII (one reply per Send).</summary>
    public string Responses
    {
        get { return string.Concat(_responses.Select(s => Encoding.ASCII.GetString(s))); }
    }

    /// <summary>The live engine behind this harness.</summary>
    public Terminal Terminal => _terminal;

    /// <summary>Read-only line view at a viewport row (absolute index via <see cref="ITerminalBuffer.ViewportY"/>).</summary>
    public IBufferLine Line(int viewportRow) => _terminal.Buffer.GetLine(_terminal.Buffer.ViewportY + viewportRow);

    /// <summary>Cell snapshot at (column, viewport row).</summary>
    public BufferCell Cell(int column, int row) => _terminal.Buffer.GetCell(column, row);

    /// <summary>Current cursor X (0-based column) and Y (0-based viewport row).</summary>
    public int CursorX => _terminal.Buffer.CursorX;

    public int CursorY => _terminal.Buffer.CursorY;

    public int Cols => _terminal.Cols;

    public int Rows => _terminal.Rows;

    /// <summary>Snapshot of the whole viewport as trimmed rows (one string per visible row).</summary>
    public string[] Screen()
    {
        var rows = new string[Rows];
        for (var y = 0; y < Rows; y++)
        {
            var line = Line(y);
            rows[y] = line.TranslateToString(trimRight: true).ToString() ?? string.Empty;
        }
        return rows;
    }

    /// <summary>The cursor position as a (column, row) pair.</summary>
    public (int X, int Y) Cursor => (CursorX, CursorY);

    public int ScrollbackCount => _terminal.Buffer.ScrollbackCount;

    public bool HasScrollback => _terminal.Buffer.HasScrollback;

    private void OnDataEmitted(Terminal source, string txt)
    {
        _responses.Add(Encoding.UTF8.GetBytes(txt));
    }

    private sealed class RecordingDelegate : TerminalDelegate
    {
        private readonly List<byte[]> _responses;

        public RecordingDelegate(List<byte[]> responses) => _responses = responses;

        public override void Send(byte[] data) => _responses.Add(data);
    }
}
