#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
namespace XtermSharp.Net
{
    /// <summary>
    /// Cursor shapes a host renderer can draw, in the order used by DECSCUSR
    /// (CSI Ps SP q): blinking/steady block, underline and bar.
    /// </summary>
    public enum CursorStyle
    {
        /// <summary>Blinking filled block (DECSCUSR 0/1, the xterm default).</summary>
        BlinkBlock,
        /// <summary>Steady filled block (DECSCUSR 2).</summary>
        SteadyBlock,
        /// <summary>Blinking underline (DECSCUSR 3).</summary>
        BlinkUnderline,
        /// <summary>Steady underline (DECSCUSR 4).</summary>
        SteadyUnderline,
        /// <summary>Blinking vertical bar (DECSCUSR 5).</summary>
        BlinkingBar,
        /// <summary>Steady vertical bar (DECSCUSR 6).</summary>
        SteadyBar
    }

    /// <summary>
    /// Construction-time settings for a <see cref="Terminal"/>: grid size, terminal
    /// name report, host-visible behaviour toggles and the opt-in security/logging
    /// switches added on top of upstream XtermSharp.
    /// </summary>
    /// <remarks>
    /// Options are read once by the <see cref="Terminal"/> constructor; mutating them
    /// afterwards has no effect on the running terminal. Resize the grid with
    /// <see cref="Terminal.Resize"/> instead.
    /// </remarks>
    public class TerminalOptions
    {
        /// <summary>Initial number of columns (clamped to the engine minimum of 2).</summary>
        public int Cols;
        /// <summary>Initial number of rows (clamped to the engine minimum of 1).</summary>
        public int Rows;
        /// <summary>
        /// When <c>true</c> (default), a bare line feed also returns the cursor to
        /// column 0 (LNM-style conversion expected by most remote shells).
        /// </summary>
        public bool ConvertEol = true;
        /// <summary>Initial cursor blink preference; the DECSCUSR style takes precedence once set.</summary>
        public bool CursorBlink;
        /// <summary>
        /// Name reported to the remote host as the terminal type (<c>xterm</c> by default).
        /// </summary>
        public string TermName;
        /// <summary>Initial cursor shape.</summary>
        public CursorStyle CursorStyle;
        /// <summary>
        /// Enables screen-reader-friendly output conventions (xterm's
        /// <c>screenReaderMode</c>); off by default.
        /// </summary>
        public bool ScreenReaderMode;
        // CsSshClient vendor edit: init setters so hosts can configure
        // scrollback/tab width via object initializers (upstream: ctor-only).
        /// <summary>
        /// Number of lines kept above the viewport (default 1000, 0 disables
        /// scrollback). Ignored by the alternate screen buffer.
        /// </summary>
        public int? Scrollback { get; init; }
        /// <summary>Distance between tab stops in columns (default 8).</summary>
        public int? TabStopWidth { get; init; }
        // CsSshClient vendor edit: engine diagnostics (unknown CSI/ESC/OSC/
        // EXECUTE fallbacks) go to Console only when explicitly enabled. Default
        // off: hostile streams (e.g. /dev/urandom) trigger thousands of fallback
        // logs; synchronous Console writes under the parser lock stalled the
        // feed loop past 30 s in rig urandom-fuzz (0.1.1 T17 flake).
        /// <summary>
        /// When <c>true</c>, unhandled CSI/ESC/OSC/DCS sequences are written to
        /// <see cref="Console"/> for diagnostics. Off by default: hostile streams
        /// produce thousands of fallback messages that stall the parse loop.
        /// </summary>
        public bool EnableLogging;
        // CsSshClient vendor edit (0.1.7): OSC 52 clipboard security gates
        // (PuTTY-style). Write default DENIED (remote can overwrite the user's
        // clipboard); read default allowed (query responses are opt-out).
        /// <summary>
        /// Allows the remote host to overwrite the local clipboard via OSC 52.
        /// Denied by default because a remote program could replace user content.
        /// </summary>
        public bool AllowOsc52Write;
        /// <summary>
        /// Allows the remote host to read the local clipboard via OSC 52. Allowed by
        /// default; set to <c>false</c> to answer queries with an empty selection.
        /// </summary>
        public bool AllowOsc52Read = true;
        // CsSshClient vendor edit (0.1.8): answerback string transmitted on ENQ (0x05).
        // Empty (default) => ENQ is ignored, matching xterm default.
        /// <summary>
        /// String answered to an ENQ (0x05) byte. Empty by default, which matches
        /// xterm: the enquiry is ignored.
        /// </summary>
        public string Answerback = string.Empty;
        // 0.1.10: hyperlink handling (OSC 8 + plain URL detection).
        /// <summary>
        /// Enables OSC 8 hyperlink tracking and plain-URL detection (default on).
        /// </summary>
        public bool LinkHandling = true;

        /// <summary>
        /// Creates options for an 80x25 <c>xterm</c> terminal with 1000 lines of
        /// scrollback and 8-column tab stops.
        /// </summary>
        public TerminalOptions()
        {
            Cols = 80;
            Rows = 25;
            TermName = "xterm";
            Scrollback = 1000;
            TabStopWidth = 8;
        }
    }
}
