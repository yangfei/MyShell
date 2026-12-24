#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XtermSharp.Net
{

    /// <summary>
    /// VT100/xterm-compatible terminal emulator: escape-sequence parser plus the
    /// screen buffer, scrollback, alternate screen, scroll regions, mouse reporting and
    /// colour state.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The engine is <b>not thread-safe</b>: the host must serialise <see cref="Feed(byte[], int)"/>
    /// (typically called from a transport read loop) and every read of <see cref="Buffer"/>
    /// / <see cref="Cols"/> / <see cref="CursorStyle"/> (UI thread) through its own lock.
    /// </para>
    /// <para>
    /// The terminal never performs I/O. Replies destined for the remote side are routed
    /// through <see cref="ITerminalDelegate.Send"/> (upstream contract) or an
    /// <see cref="ITerminalOutputSink"/> assigned by the host.
    /// </para>
    /// </remarks>
    public class Terminal
    {
        const int MINIMUM_COLS = 2;
        const int MINIMUM_ROWS = 1;

        //static Dictionary<int, int> matchColorCache = new Dictionary<int, int> ();
        readonly ITerminalDelegate terminalDelegate;
        readonly ControlCodes controlCodes;
        readonly List<string> titleStack;
        readonly List<string> iconTitleStack;
        readonly BufferSet buffers;
        readonly InputHandler input;

        BufferLine blankLine;

        // modes
        bool insertMode;
        bool bracketedPasteMode;

        // saved modes
        bool savedMarginMode;
        bool savedOriginMode;
        bool savedWraparound;
        bool savedReverseWraparound;

        // unsorted
        bool applicationKeypad, applicationCursor;
        // CsSshClient vendor edit: removed the private cursorHidden field —
        // it desynced from the public CursorHidden property (DECTCEM wrote the
        // property, Reset/ShowCursor wrote the field), so RIS never un-hid the
        // cursor. Single source of truth: the property.
        Dictionary<byte, string> charset;
        int gcharset;
        int gLevel;
        int refreshStart = Int32.MaxValue;
        int refreshEnd = -1;
        bool userScrolling;

        // CsSshClient vendor edit (0.1.7): per-session color state for the
        // palette OSCs (4/104) and default fg/bg/cursor OSCs (10/11/12/110/111/112).
        // The renderer reads these under the terminal lock; ColorVersion is its
        // cache key (bumped on ANY color mutation, palette or override).
        Color[] palette;
        Color foregroundOverride, backgroundOverride, cursorOverride;
        int colorVersion;

        /// <summary>
        /// Creates a terminal from options (both arguments optional).
        /// </summary>
        /// <param name="terminalDelegate">Host callbacks; <c>null</c> installs the no-op <see cref="TerminalDelegate"/>.</param>
        /// <param name="options">Grid size and behaviour switches; <c>null</c> uses <see cref="TerminalOptions"/> defaults (80x25).</param>
        public Terminal(ITerminalDelegate terminalDelegate = null, TerminalOptions options = null)
        {
            this.terminalDelegate = terminalDelegate ?? new TerminalDelegate();
            controlCodes = new ControlCodes() { Send8bit = false };
            titleStack = new List<string>();
            iconTitleStack = new List<string>();
            input = new InputHandler(this);

            Options = options ?? new TerminalOptions();
            // CsSshClient vendor edit (0.1.8): answerback string (ENQ).
            Answerback = Options.Answerback ?? string.Empty;
            Cols = Math.Max(Options.Cols, MINIMUM_COLS);
            Rows = Math.Max(Options.Rows, MINIMUM_ROWS);

            buffers = new BufferSet(this);
            Setup();
        }

        /// <summary>
        /// Gets the delegate for the terminal
        /// </summary>
        public ITerminalDelegate Delegate => terminalDelegate;

        /// <summary>
        /// Gets the control codes for the terminal (engine-internal; the byte values
        /// are an implementation detail of the parser).
        /// </summary>
        internal ControlCodes ControlCodes => controlCodes;

        /// <summary>
        /// Gets or sets the answerback string transmitted on ENQ (0x05, 0.1.8).
        /// Empty (default) means ENQ is ignored (xterm default).
        /// </summary>
        public string Answerback { get; set; } = string.Empty;

        /// <summary>
        /// Gets the current title of the terminal.
        /// CsSshClient vendor edit (0.1.5 fuzz finding crash-2533eefc):
        /// defaults to "" — CSI 21 t (report title) dereferences it before
        /// any OSC 0/2 has set a title; null threw NullReferenceException.
        /// </summary>
        public string Title { get; private set; } = "";

        /// <summary>
        /// Gets the current icon title of the terminal ("" default, see Title).
        /// </summary>
        public string IconTitle { get; private set; } = "";

        /// <summary>Gets the directory reported by the shell via OSC 7 ("" when unknown).</summary>
        public string CurrentDirectory { get; private set; } = "";

        /// <summary>
        /// Gets a read-only view of the currently active screen buffer.
        /// </summary>
        public ITerminalBuffer Buffer => buffers.Active;

        /// <summary>
        /// Gets bounded in-memory diagnostics (ring + counters) for this terminal.
        /// </summary>
        public TerminalDiagnostics Diagnostics { get; } = new TerminalDiagnostics();

        /// <summary>
        /// Gets the active buffer in its mutable engine form. Internal on purpose:
        /// writing through it outside the terminal lock corrupts parser state.
        /// </summary>
        internal Buffer ActiveBuffer => buffers.Active;

        /// <summary>
        /// Gets both screen buffers (engine-internal; use <see cref="Buffer"/> publicly).
        /// </summary>
        internal BufferSet Buffers => buffers;

        /// <summary>
        /// Gets the margin mode of the terminal
        /// </summary>
        public bool MarginMode { get; internal set; }

        /// <summary>
        /// Gets the origin mode of the terminal
        /// </summary>
        public bool OriginMode { get; internal set; }

        /// <summary>
        /// Gets the Wraparound mode of the terminal
        /// </summary>
        public bool Wraparound { get; internal set; }

        /// <summary>
        /// Gets the ReverseWraparound mode of the terminal
        /// </summary>
        public bool ReverseWraparound { get; internal set; }

        /// <summary>
        /// Gets the current mouse mode
        /// </summary>
        public MouseMode MouseMode { get; internal set; }

        /// <summary>
        /// Gets the current mouse protocol
        /// </summary>
        public MouseProtocolEncoding MouseProtocol { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether the terminal can be resized to 132
        /// </summary>
        public bool Allow80To132 { get; internal set; }

        /// <summary>
        /// Gets or sets the character set currently mapped to the active GL designation
        /// (the DEC graphics sets selected with ESC ( 0 etc.).
        /// </summary>
        public Dictionary<byte, string> Charset
        {
            get => charset;
            set
            {
                charset = value;
            }
        }

        /// <summary>
        /// Gets a value indicating whether cursor keys send application sequences
        /// (DECCKM, <c>CSI ? 1 h</c>) instead of ANSI ones.
        /// </summary>
        public bool ApplicationCursor { get; internal set; }

        /// <summary>
        /// Gets the column count in effect before a DECCOLM switch to 132 columns, so the
        /// host can restore the previous width.
        /// </summary>
        public int SavedCols { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether the keypad sends application sequences (DECKPAM).
        /// </summary>
        public bool ApplicationKeypad { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether focus in/out notifications are enabled (mode 1004).
        /// </summary>
        public bool SendFocus { get; internal set; }

        // CsSshClient vendor edit (0.1.7): public color surface for the
        // renderer + OSC handlers. All access must hold the host's terminal lock.

        /// <summary>Per-session 256-color palette (OSC 4 sets, OSC 104 resets).</summary>
        public Color[] Palette => palette;

        /// <summary>Monotonic color-state version; renderer cache invalidation key.</summary>
        public int ColorVersion => colorVersion;

        /// <summary>OSC 10 default-foreground override; null = theme default.</summary>
        public Color ForegroundOverride => foregroundOverride;

        /// <summary>OSC 11 default-background override; null = theme default.</summary>
        public Color BackgroundOverride => backgroundOverride;

        /// <summary>OSC 12 cursor-color override; null = theme default.</summary>
        public Color CursorOverride => cursorOverride;

        /// <summary>Sets one palette entry (OSC 4). Out-of-range indices are ignored.</summary>
        internal void SetPaletteColor(int index, Color color)
        {
            if (index < 0 || index >= 256)
                return;
            palette[index] = color;
            colorVersion++;
        }

        /// <summary>Resets one palette entry, or all when index &lt; 0 (OSC 104).</summary>
        internal void ResetPalette(int index = -1)
        {
            if (index < 0)
            {
                InitPalette();
            }
            else if (index < 256)
            {
                palette[index] = Color.DefaultAnsiColors[index];
            }
            else
            {
                return; // hostile index: ignore, don't bump the version
            }
            colorVersion++;
        }

        /// <summary>
        /// Sets/clears a default fg/bg/cursor override (OSC 10/11/12 set,
        /// 110/111/112 reset with null). Other ids are ignored.
        /// </summary>
        internal void SetSpecialColor(int oscId, Color color)
        {
            switch (oscId)
            {
                case 10: case 110: foregroundOverride = color; break;
                case 11: case 111: backgroundOverride = color; break;
                case 12: case 112: cursorOverride = color; break;
                default: return; // unsupported special color: no state change
            }
            colorVersion++;
        }

        /// <summary>Copies the stock ANSI table into the per-session palette.</summary>
        void InitPalette()
        {
            palette = new Color[256];
            for (var i = 0; i < 256; i++)
                palette[i] = Color.DefaultAnsiColors[i];
        }

        /// <summary>Restores palette + overrides to theme defaults (RIS/DECSTR).</summary>
        void ResetColors()
        {
            InitPalette();
            foregroundOverride = null;
            backgroundOverride = null;
            cursorOverride = null;
            colorVersion++;
        }

        /// <summary>
        /// Gets a value indicating whether the text cursor is hidden (DECTCEM, <c>CSI ? 25 l</c>).
        /// </summary>
        public bool CursorHidden { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether the remote program wants pastes wrapped in
        /// <c>CSI 200 ~</c> / <c>CSI 201 ~</c> (bracketed paste mode, 2004).
        /// </summary>
        public bool BracketedPasteMode { get; internal set; }

        /// <summary>Gets the options the terminal was constructed with.</summary>
        public TerminalOptions Options { get; private set; }

        /// <summary>Gets the current number of columns.</summary>
        public int Cols { get; private set; }

        /// <summary>Gets the current number of rows.</summary>
        public int Rows { get; private set; }

        /// <summary>Gets or sets insert mode (IRM): writing shifts the rest of the line right.</summary>
        public bool InsertMode;

        /// <summary>
        /// Gets or sets the packed SGR attribute applied to newly written characters
        /// (<c>(flags &lt;&lt; 18) | (foreground &lt;&lt; 9) | background</c>, see <see cref="BufferCell.Attribute"/>).
        /// </summary>
        public int CurAttr;
        // CsSshClient vendor edit (0.1.8): DECSCA selective-erase protection
        // state applied to subsequently written characters.
        /// <summary>
        /// Gets or sets whether newly written characters are protected from selective
        /// erase (DECSCA / DECSED / DECSERA).
        /// </summary>
        public bool ProtectMode;

        // CsSshClient vendor edit (0.1.8): VT52 submode (DECANM ?2).
        /// <summary>
        /// Gets or sets VT52 submode: ESC sequences use the one-letter VT52 addressing
        /// forms until <c>ESC &lt;</c> returns to ANSI mode.
        /// </summary>
        public bool Vt52Mode;

        // CsSshClient vendor edit (0.1.10): OSC 8 current hyperlink URI (null = none).
        /// <summary>
        /// Gets or sets the hyperlink URI applied to subsequent output by OSC 8;
        /// <c>null</c> when no hyperlink is open.
        /// </summary>
        public string CurrentHyperlink;

        /// <summary>
        /// Exports the terminal screen (and optionally scrollback) as plain text
        /// (0.1.16 a11y foundation). Uses TranslateToString.
        /// </summary>
        public string ExportText(bool includeScrollback)
        {
            var buffer = ActiveBuffer;
            var sb = new System.Text.StringBuilder();
            int start = includeScrollback ? 0 : buffer.YDisp;
            int end = buffer.YDisp + Rows;
            if (end > buffer.Lines.Length) end = buffer.Lines.Length;
            for (int i = start; i < end; i++)
            {
                if (i >= buffer.Lines.Length) break;
                var line = buffer.Lines[i];
                sb.AppendLine(line.TranslateToString(true, 0, -1).ToString());
            }
            return sb.ToString();
        }

        /// <summary>
        /// Creates a safe diagnostic snapshot (metadata + bounded diagnostics tail).
        /// </summary>
        public TerminalDiagnosticSnapshot GetDiagnosticSnapshot(int tailLines = 200)
        {
            var b = ActiveBuffer;
            return new TerminalDiagnosticSnapshot(
                DateTimeOffset.UtcNow,
                Cols,
                Rows,
                b.X,
                b.Y,
                b.YBase,
                b.YDisp,
                b.ScrollTop,
                b.ScrollBottom,
                ((ITerminalBuffer)b).IsAlternateBuffer,
                ((ITerminalBuffer)b).ScrollbackCount,
                Diagnostics.ResizeCount,
                Diagnostics.ReflowCount,
                Diagnostics.EraseInDisplayCount,
                Diagnostics.EraseInLineCount,
                Diagnostics.ScrollCount,
                Diagnostics.Tail(tailLines));
        }

        /// <summary>
        /// Writes a diagnostic snapshot to a caller-supplied path (no retention/config).
        /// </summary>
        public void WriteDiagnosticSnapshot(string path, int tailLines = 200)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", nameof(path));
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var snap = GetDiagnosticSnapshot(tailLines);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("XtermSharp.Net diagnostic snapshot");
            sb.AppendLine("capturedUtc=" + snap.CapturedUtc.ToString("O"));
            sb.AppendLine("cols=" + snap.Cols + " rows=" + snap.Rows);
            sb.AppendLine("cursor=" + snap.CursorX + "," + snap.CursorY);
            sb.AppendLine("yBase=" + snap.YBase + " yDisp=" + snap.YDisp);
            sb.AppendLine("scrollTop=" + snap.ScrollTop + " scrollBottom=" + snap.ScrollBottom);
            sb.AppendLine("alternateBuffer=" + snap.IsAlternateBuffer + " scrollback=" + snap.ScrollbackCount);
            sb.AppendLine("resizeCount=" + snap.ResizeCount + " reflowCount=" + snap.ReflowCount + " eraseDisplayCount=" + snap.EraseInDisplayCount + " eraseLineCount=" + snap.EraseInLineCount + " scrollCount=" + snap.ScrollCount);
            sb.AppendLine("--- tail ---");
            foreach (var line in snap.Tail) sb.AppendLine(line);
            File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(false));
        }

        /// <summary>
        /// Provides a baseline set of environment variables that would be useful to run the terminal,
        /// you can customzie these accordingly.
        /// </summary>
        public static string[] GetEnvironmentVariables(string termName = null)
        {
            var l = new List<string>();
            if (termName == null)
                termName = "xterm-256color";

            l.Add("TERM=" + termName);

            // Without this, tools like "vi" produce sequences that are not UTF-8 friendly
            l.Add("LANG=en_US.UTF-8");
            foreach (var x in new[] { "LOGNAME", "USER", "DISPLAY", "LC_TYPE", "USER", "HOME", "PATH" })
            {
                var value = Environment.GetEnvironmentVariable(x);
                if (value != null)
                    l.Add($"{x}={value}");
            }
            return l.ToArray();
        }

        /// <summary>
        /// Called by input handlers to set the title
        /// </summary>
        internal void SetTitle(string text)
        {
            Title = text;
            terminalDelegate.SetTerminalTitle(this, text);
        }

        /// <summary>
        /// Called by input handlers to push the current title onto the stack
        /// </summary>
        internal void PushTitle()
        {
            titleStack.Insert(0, Title);
        }

        /// <summary>
        /// Called by input handlers to pop and set the title to the last one on the stack
        /// </summary>
        internal void PopTitle()
        {
            if (titleStack.Count > 0)
            {
                Title = titleStack[0];
                titleStack.RemoveAt(0);
            }

            terminalDelegate.SetTerminalTitle(this, Title);
        }

        /// <summary>
        /// Called by the OSC 7 handler to record the shell working directory.
        /// </summary>
        internal void SetCurrentDirectory(string path)
        {
            if (!string.IsNullOrEmpty(path) && path != CurrentDirectory)
            {
                CurrentDirectory = path;
                terminalDelegate.SetCurrentDirectory(this, path);
            }
        }

        /// <summary>
        /// Called by input handlers to set the icon title
        /// </summary>
        internal void SetIconTitle(string text)
        {
            IconTitle = text;
            terminalDelegate.SetTerminalIconTitle(this, text);
        }

        /// <summary>
        /// Called by input handlers to push the current icon title onto the stack
        /// </summary>
        internal void PushIconTitle()
        {
            iconTitleStack.Insert(0, IconTitle);
        }

        /// <summary>
        /// Called by input handlers to pop and set the icon title to the last one on the stack
        /// </summary>
        internal void PopIconTitle()
        {
            if (iconTitleStack.Count > 0)
            {
                IconTitle = iconTitleStack[0];
                iconTitleStack.RemoveAt(0);
            }

            terminalDelegate.SetTerminalIconTitle(this, IconTitle);
        }

        /// <summary>
        /// Sends a response to a command
        /// </summary>
        public void SendResponse(string txt)
        {
            terminalDelegate.Send(Encoding.UTF8.GetBytes(txt));
        }

        /// <summary>
        /// Sends a response to a command
        /// </summary>
        public void SendResponse(params object[] args)
        {
            if (args == null)
            {
                return;
            }

            int len = args.Length;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is string s)
                {
                    len += s != null ? s.Length - 1 : 0;
                }
                else if (args[i] is byte[] ba)
                {
                    len += ba.Length - 1;
                }
            }

            var buffer = new byte[len];

            int bufferIndex = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == null)
                {
                    buffer[bufferIndex] = 0;
                }
                else if (args[i] is byte b)
                {
                    buffer[bufferIndex] = b;
                }
                else if (args[i] is string s)
                {
                    if (s == null)
                    {
                        buffer[bufferIndex] = 0;
                    }
                    else
                    {
                        foreach (var sb in Encoding.UTF8.GetBytes(s))
                        {
                            buffer[bufferIndex++] = sb;
                        }
                    }
                    bufferIndex--;
                }
                else if (args[i] is byte[] ba)
                {
                    foreach (var bab in ba)
                    {
                        buffer[bufferIndex++] = bab;
                    }
                    bufferIndex--;
                }
                else
                {
                    Error("Unsupported type in SendResponse", args[i].GetType());
                }

                bufferIndex++;
            }

            terminalDelegate.Send(buffer);
        }

        /// <summary>
        /// Reports an error to the system log
        /// </summary>
        public void Error(string txt, params object[] args)
        {
            Report("ERROR", txt, args);
        }

        /// <summary>
        /// Logs a message to the system log
        /// </summary>
        public void Log(string text, params object[] args)
        {
            Report("LOG", text, args);
        }

        /// <summary>
        /// Feeds a whole buffer of remote output into the parser.
        /// </summary>
        /// <param name="data">Buffer containing the bytes; not retained.</param>
        public void Feed(byte[] data)
        {
            Feed(data, -1);
        }

        /// <summary>
        /// Feeds <paramref name="len"/> bytes of remote output into the parser.
        /// </summary>
        /// <param name="data">Buffer containing the bytes; not retained.</param>
        /// <param name="len">Number of bytes to consume, or <c>-1</c> for the whole array.</param>
        public void Feed(byte[] data, int len)
        {
            input.Parse(data, len);
        }

        /// <summary>
        /// Feeds remote output from unmanaged memory into the parser.
        /// </summary>
        /// <param name="data">Pointer to the first byte; not retained.</param>
        /// <param name="len">Number of bytes to consume; <c>-1</c> is not supported for pointer input.</param>
        public void Feed(IntPtr data, int len)
        {
            input.Parse(data, len);
        }

        /// <summary>
        /// Feeds a string into the parser after UTF-8 encoding it.
        /// </summary>
        /// <param name="text">Text to parse as terminal output.</param>
        public void Feed(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Feed(bytes, bytes.Length);
        }

        internal void UpdateRange(int y)
        {
            if (y < 0)
                throw new ArgumentOutOfRangeException(nameof(y));

            if (y < refreshStart)
                refreshStart = y;
            if (y > refreshEnd)
                refreshEnd = y;
        }

        /// <summary>
        /// Gets the rows dirtied since the last <see cref="ClearUpdateRange"/> call.
        /// </summary>
        /// <param name="startY">First dirty row (viewport-relative).</param>
        /// <param name="endY">Last dirty row, or <c>-1</c> when nothing changed.</param>
        public void GetUpdateRange(out int startY, out int endY)
        {
            startY = refreshStart;
            endY = refreshEnd;
        }

        /// <summary>Resets the dirty-row range after the host has redrawn.</summary>
        public void ClearUpdateRange()
        {
            refreshStart = Int32.MaxValue;
            refreshEnd = -1;
        }

        internal void EmitChar(int ch)
        {
            // For accessibility purposes 'a11y.char' in the original source.
        }

        //
        // ESC c Full Reset (RIS)
        //
        // CsSshClient vendor edit: DECCOLM (?3h/?3l) must CLEAR the screen and
        // home the cursor per DEC spec — not reflow. The generic reflow path
        // (designed for UI window resizes) mangled vttest's 132→80 transition:
        // wrapped E-fill rows were re-wrapped into scrollback and the cursor
        // landed mid-screen. Reset() already restores modes; clear + home here.
        internal void Reset()
        {
            Options.Rows = Rows;
            Options.Cols = Cols;

            Setup();
            // CsSshClient vendor edit: RIS (ESC c) must restore the INITIAL
            // state — cursor visible (VT100 power-on). Upstream preserved the
            // hidden flag across reset; DECCOLM clears the screen anyway, so
            // preserving it there had no visible benefit.
            CursorHidden = false;

            // DECCOLM semantics: erase the viewport, drop scrollback, home cursor.
            var buffer = ActiveBuffer;
            if (buffer.Lines.Length > 0)
            {
                buffer.Lines.TrimStart(buffer.Lines.Length);
            }
            buffer.YBase = 0;
            buffer.YDisp = 0;
            for (var y = 0; y < Rows; y++)
            {
                buffer.Lines.Push(buffer.GetBlankLine(EraseAttr()));
            }
            // CsSshClient vendor edit: RIS/DECCOLM reset the scroll region to
            // full screen (Setup() only resets modes, not margins).
            buffer.ScrollTop = 0;
            buffer.ScrollBottom = Rows - 1;
            buffer.SetMargins(0, Cols - 1);
            SetCursor(0, 0);

            Refresh(0, Rows - 1);
            SyncScrollArea();
        }

        // 
        // ESC D Index (Index is 0x84)
        //
        internal void Index()
        {
            var buffer = ActiveBuffer;
            // Pending-wrap (X == right+1) must be resolved to a real column before
            // vertical movement; otherwise the next Print() double-wraps (t0006-IND).
            buffer.ClampPendingWrap();
            var newY = buffer.Y + 1;
            if (newY > buffer.ScrollBottom)
            {
                Scroll();
            }
            else
            {
                buffer.Y = newY;
            }
        }

        internal void Scroll(bool isWrapped = false)
        {
            var buffer = ActiveBuffer;
            Diagnostics.CountScroll();
            BufferLine newLine = blankLine;
            if (newLine == null || newLine.Length != Cols || newLine[0].Attribute != EraseAttr())
            {
                newLine = buffer.GetBlankLine(EraseAttr(), isWrapped);
                blankLine = newLine;
            }
            newLine.IsWrapped = isWrapped;

            var topRow = buffer.YBase + buffer.ScrollTop;
            var bottomRow = buffer.YBase + buffer.ScrollBottom;

            if (buffer.ScrollTop == 0)
            {
                // Determine whether the buffer is going to be trimmed after insertion.
                var willBufferBeTrimmed = buffer.Lines.IsFull;

                // Insert the line using the fastest method
                if (bottomRow == buffer.Lines.Length - 1)
                {
                    if (willBufferBeTrimmed)
                    {
                        buffer.Lines.Recycle().CopyFrom(newLine);
                    }
                    else
                    {
                        buffer.Lines.Push(new BufferLine(newLine));
                    }
                }
                else
                {
                    buffer.Lines.Splice(bottomRow + 1, 0, new BufferLine(newLine));
                }

                // Only adjust ybase and ydisp when the buffer is not trimmed
                if (!willBufferBeTrimmed)
                {
                    buffer.YBase++;
                    // Only scroll the ydisp with ybase if the user has not scrolled up
                    if (!userScrolling)
                    {
                        buffer.YDisp++;
                    }
                }
                else
                {
                    // When the buffer is full and the user has scrolled up, keep the text
                    // stable unless ydisp is right at the top
                    if (userScrolling)
                    {
                        buffer.YDisp = Math.Max(buffer.YDisp - 1, 0);
                    }
                }
            }
            else
            {
                // scrollTop is non-zero which means no line will be going to the
                // scrollback, instead we can just shift them in-place.
                var scrollRegionHeight = bottomRow - topRow + 1/*as it's zero-based*/;

                if (scrollRegionHeight > 1)
                {
                    buffer.Lines.ShiftElements(topRow + 1, scrollRegionHeight - 1, -1);
                }

                buffer.Lines[bottomRow] = new BufferLine(newLine);
            }

            // Move the viewport to the bottom of the buffer unless the user is
            // scrolling.
            if (!userScrolling)
            {
                buffer.YDisp = buffer.YBase;
            }

            // Flag rows that need updating
            UpdateRange(buffer.ScrollTop);
            UpdateRange(buffer.ScrollBottom);

            // This event is emitted whenever the terminal is scrolled.

            // The one parameter passed is the new y display position.

            //

            // @event scroll
            Scrolled?.Invoke(this, buffer.YDisp);
        }

        /// <summary>
        /// Scroll the display of the terminal
        /// </summary>
        /// <param name="disp">The number of lines to scroll down (negative scroll up)</param>
        /// <param name="suppressScrollEvent">Don't emit the scroll event as scrollLines. This is use to avoid unwanted
        /// events being handled by the viewport when the event was triggered from the viewport originally.</param>
        public void ScrollLines(int disp, bool suppressScrollEvent = false)
        {
            if (disp < 0)
            {
                if (ActiveBuffer.YDisp == 0)
                {
                    return;
                }

                this.userScrolling = true;
            }
            else if (disp + ActiveBuffer.YDisp >= ActiveBuffer.YBase)
            {
                this.userScrolling = false;
            }

            int oldYdisp = ActiveBuffer.YDisp;
            ActiveBuffer.YDisp = Math.Max(Math.Min(ActiveBuffer.YDisp + disp, ActiveBuffer.YBase), 0);

            // No change occurred, don't trigger scroll/refresh
            if (oldYdisp == ActiveBuffer.YDisp)
            {
                return;
            }

            if (!suppressScrollEvent)
            {
                Scrolled?.Invoke(this, ActiveBuffer.YDisp);
            }

            Refresh(0, this.Rows - 1);
        }

        /// <summary>
        /// Raised after the viewport scrolled, with the new absolute index of the first
        /// visible line.
        /// </summary>
        public event Action<Terminal, int> Scrolled;

        /// <summary>Raised when the engine emits data outside the reply path (OSC title/metadata sinks).</summary>
        public event Action<Terminal, string> DataEmitted;

        // CsSshClient vendor edit: surface BEL to the host application
        // (upstream swallowed it). Required by ITerminalBridge.BellRang.
        /// <summary>Raised on BEL (0x07) so the host can flash the window or play a sound.</summary>
        public event Action<Terminal> BellEvent;

        internal void Bell()
        {
            BellEvent?.Invoke(this);
        }

        /// <summary>Raises <see cref="LineFeedEvent"/>; called by the parser after a line feed when a host wants per-line hooks.</summary>
        public void EmitLineFeed()
        {
            if (LineFeedEvent != null)
                LineFeedEvent(this);
        }

        /// <summary>Raised for every line feed the engine performs (for example to track output activity).</summary>
        public event Action<Terminal> LineFeedEvent;

        internal void EmitA11yTab(object p)
        {
            throw new NotImplementedException();
        }

        internal void SetgLevel(int v)
        {
            gLevel = v;
            if (CharSets.All.TryGetValue((byte)v, out var cs))
                Charset = cs;
            else
                Charset = null;
        }

        internal int EraseAttr()
        {
            return (CharData.DefaultAttr & ~0x1ff) | CurAttr & 0x1ff;
        }

        internal void EmitScroll(int v)
        {
            return;
            throw new NotImplementedException();
        }

        internal void SetgCharset(byte v, Dictionary<byte, string> charset)
        {
            CharSets.All[v] = charset;
            if (gLevel == v)
                this.charset = charset;
        }

        /// <summary>
        /// Resizes the grid, reflowing scrollback, re-laying tab stops and resizing both
        /// screen buffers. Values below the engine minimum (2 columns, 1 row) are clamped.
        /// </summary>
        /// <param name="cols">New column count.</param>
        /// <param name="rows">New row count.</param>
        public void Resize(int cols, int rows)
        {
            if (cols < MINIMUM_COLS)
                cols = MINIMUM_COLS;
            if (rows < MINIMUM_ROWS)
                rows = MINIMUM_ROWS;
            if (cols == Cols && rows == Rows)
                return;

            var oldCols = Cols;
            Cols = cols;
            Rows = rows;
            Diagnostics.CountResize();
            Diagnostics.Record("resize", "cols=" + oldCols + "->" + cols + " rows=" + rows);
            Buffers.Resize(cols, rows);
            buffers.SetupTabStops(oldCols);
            Refresh(0, Rows - 1);
        }

        internal void SyncScrollArea()
        {
            // This should call the viewport syncscrollarea
            //throw new NotImplementedException ();
        }

        /// <summary>
        /// Implemented by subclasses - must refresh the display from the starting to the end row.
        /// </summary>
        /// <param name="startRow">Initial row to update, offset starts at zero.</param>
        /// <param name="endRow">Last row to update.</param>
        public void Refresh(int startRow, int endRow)
        {
            // TO BE HONEST - This probably should not be called directly,
            // instead the view shoudl after feeding data, determine if there is a need
            // to refresh based on the parameters provided for refresh ranges, and then
            // update, to avoid the backend rtiggering this multiple times.

            UpdateRange(startRow);
            UpdateRange(endRow);
        }

        /// <summary>
        /// Makes the cursor visible again (DECTCEM show) and notifies the delegate.
        /// </summary>
        public void ShowCursor()
        {
            if (CursorHidden == false)
                return;
            CursorHidden = false;
            Refresh(ActiveBuffer.Y, ActiveBuffer.Y);
            terminalDelegate.ShowCursor(this);
        }

        /// <summary>
        /// Encodes button and position to characters
        /// </summary>
        void EncodeMouseUtf(List<byte> data, int ch)
        {
            if (ch == 2047)
            {
                data.Add(0);
                return;
            }
            if (ch < 127)
            {
                data.Add((byte)ch);
            }
            else
            {
                if (ch > 2047)
                    ch = 2047;
                data.Add((byte)(0xC0 | (ch >> 6)));
                data.Add((byte)(0x80 | (ch & 0x3F)));
            }
        }

        /// <summary>
        /// Encodes the mouse button.
        /// </summary>
        /// <returns>The mouse button.</returns>
        /// <param name="button">Button (0, 1, 2 for left, middle, right) and 4 for wheel up, and 5 for wheel down.</param>
        /// <param name="release">If set to <c>true</c> release.</param>
        /// <param name="shift">If set to <c>true</c> shift.</param>
        /// <param name="meta">If set to <c>true</c> meta.</param>
        /// <param name="control">If set to <c>true</c> control.</param>
        public int EncodeMouseButton(int button, bool release, bool shift, bool meta, bool control)
        {
            int value;

            if (release)
                value = 3;
            else
            {
                switch (button)
                {
                    case 0:
                        value = 0;
                        break;
                    case 1:
                        value = 1;
                        break;
                    case 2:
                        value = 2;
                        break;
                    case 4:
                        value = 64;
                        break;
                    case 5:
                        value = 65;
                        break;
                    default:
                        value = 0;
                        break;
                }
            }

            if (MouseMode.SendsModifiers())
            {
                if (shift)
                    value |= 4;
                if (meta)
                    value |= 8;
                if (control)
                    value |= 16;
            }
            return value;
        }

        /// <summary>
        /// Sends a mouse event for a specific button at the specific location
        /// </summary>
        /// <param name="buttonFlags">Button flags encoded in Cb mode.</param>
        /// <param name="x">The x coordinate.</param>
        /// <param name="y">The y coordinate.</param>
        public void SendEvent(int buttonFlags, int x, int y)
        {
            switch (MouseProtocol)
            {
                case MouseProtocolEncoding.X10:
                    SendResponse(ControlCodes.CSI, "M", (byte)(buttonFlags + 32), (byte)Math.Min(255, (32 + x + 1)), (byte)Math.Min(255, (32 + y + 1)));
                    break;
                case MouseProtocolEncoding.SGR:
                    var bflags = ((buttonFlags & 3) == 3) ? (buttonFlags & ~3) : buttonFlags;
                    var m = ((buttonFlags & 3) == 3) ? "m" : "M";
                    SendResponse(ControlCodes.CSI, $"<{bflags};{x + 1};{y + 1}{m}");
                    break;
                case MouseProtocolEncoding.URXVT:
                    SendResponse(ControlCodes.CSI, $"{buttonFlags + 32};{x + 1};{y + 1}M");
                    break;
                case MouseProtocolEncoding.UTF8:
                    var utf8 = new List<byte>() { 0x4d /* M */ };
                    EncodeMouseUtf(utf8, ch: buttonFlags + 32);
                    EncodeMouseUtf(utf8, ch: x + 33);
                    EncodeMouseUtf(utf8, ch: y + 33);
                    SendResponse(ControlCodes.CSI, utf8.ToArray());
                    break;
            }
        }

        /// <summary>
        /// Reports pointer motion (or a drag) to the remote program in the active mouse
        /// protocol, adding the motion bit to <paramref name="buttonFlags"/>.
        /// </summary>
        /// <param name="buttonFlags">Encoded button state (see <see cref="MouseProtocolEncoding"/>).</param>
        /// <param name="x">0-based column.</param>
        /// <param name="y">0-based row.</param>
        public void SendMouseMotion(int buttonFlags, int x, int y)
        {
            SendEvent(buttonFlags + 32, x, y);

        }

        // CsSshClient vendor edit (0.1.24 fuzz finding crash-69b76b43): MatchColor was an
        // unimplemented stub (NotImplementedException) reachable via SGR 38/48;2;r;g;b truecolor.
        // Implement nearest 256-color palette match so truecolor input degrades to the closest
        // indexed color instead of throwing. Uses the standard xterm 256-color palette.
        /// <summary>
        /// Maps a 24-bit colour to the closest entry of the standard 256-colour palette,
        /// so truecolor SGR degrades to an indexed colour instead of failing.
        /// </summary>
        /// <param name="r1">Red channel (0-255).</param>
        /// <param name="g1">Green channel (0-255).</param>
        /// <param name="b1">Blue channel (0-255).</param>
        /// <returns>Palette index in <c>0..255</c> with the smallest squared RGB distance.</returns>
        public int MatchColor(int r1, int g1, int b1)
        {
            int best = 0;
            int bestDist = int.MaxValue;
            for (int i = 0; i < 256; i++)
            {
                var (r, g, b) = IndexToPaletteRgb(i);
                int dr = r - r1, dg = g - g1, db = b - b1;
                int dist = dr * dr + dg * dg + db * db;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = i;
                }
            }
            return best;
        }

        private static (int r, int g, int b) IndexToPaletteRgb(int i)
        {
            if (i < 16)
            {
                int[] std = {
                    0x000000, 0x800000, 0x008000, 0x808000, 0x000080, 0x800080, 0x008080, 0xc0c0c0,
                    0x808080, 0xff0000, 0x00ff00, 0xffff00, 0x0000ff, 0xff00ff, 0x00ffff, 0xffffff
                };
                int v = std[i];
                return ((v >> 16) & 0xff, (v >> 8) & 0xff, v & 0xff);
            }
            if (i < 232)
            {
                int idx = i - 16;
                int r = idx / 36, g = (idx / 6) % 6, b = idx % 6;
                int[] levels = { 0, 95, 135, 175, 215, 255 };
                return (levels[r], levels[g], levels[b]);
            }
            int gray = 8 + (i - 232) * 10;
            return (gray, gray, gray);
        }

        internal void EmitData(string txt)
        {
            DataEmitted?.Invoke(this, txt);
        }

        // CsSshClient vendor edit: remember the DECSCUSR style and notify the
        // host application (upstream ignored the style entirely). The renderer
        // reads CursorStyle and subscribes to CursorStyleChanged.
        /// <summary>Gets the cursor shape requested by DECSCUSR (CSI Ps SP q).</summary>
        public CursorStyle CursorStyle { get; private set; } = CursorStyle.BlinkBlock;

        /// <summary>Raised when DECSCUSR changed the cursor shape, so the renderer can redraw it.</summary>
        public event Action<Terminal, CursorStyle> CursorStyleChanged;

        // CsSshClient vendor edit (0.1.7): OSC 52 clipboard seams. The engine
        // runs on the parser thread and must NEVER touch the system clipboard;
        // the bridge subscribes and routes to the UI thread (threading rule).

        /// <summary>OSC 52 set (gate passed): decoded UTF-8 text for the host clipboard.</summary>
        public event Action<Terminal, string> ClipboardWrite;

        /// <summary>OSC 52 query (gate passed): host must answer via the bridge response API.</summary>
        public event Action<Terminal, string> ClipboardQuery;

        /// <summary>Raises the OSC 52 write seam (handler use only).</summary>
        internal void RaiseClipboardWrite(string text) => ClipboardWrite?.Invoke(this, text);

        /// <summary>Raises the OSC 52 query seam (handler use only).</summary>
        internal void RaiseClipboardQuery(string selection) => ClipboardQuery?.Invoke(this, selection);

        /// <summary>
        /// Implement to change the cursor style, call the base implementation.
        /// </summary>
        /// <param name="style"></param>
        public void SetCursorStyle(CursorStyle style)
        {
            CursorStyle = style;
            CursorStyleChanged?.Invoke(this, style);
        }

        internal void ReverseIndex()
        {
            var buffer = ActiveBuffer;
            // Pending-wrap is a print-state, not a real cursor column.
            buffer.ClampPendingWrap();

            if (buffer.Y == buffer.ScrollTop)
            {
                // possibly move the code below to term.reverseScroll();
                // test: echo -ne '\e[1;1H\e[44m\eM\e[0m'
                // blankLine(true) is xterm/linux behavior
                var scrollRegionHeight = buffer.ScrollBottom - buffer.ScrollTop;
                buffer.Lines.ShiftElements(buffer.Y + buffer.YBase, scrollRegionHeight, 1);
                buffer.Lines[buffer.Y + buffer.YBase] = buffer.GetBlankLine(EraseAttr());
                UpdateRange(buffer.ScrollTop);
                UpdateRange(buffer.ScrollBottom);
            }
            else if (buffer.Y > 0)
            {
                // CsSshClient vendor edit (0.1.5 fuzz finding crash-240d56b7):
                // guard Y > 0 (xterm.js parity). With a non-zero ScrollTop the
                // cursor can sit ABOVE the region (DECSTBM homes to 0,0 which
                // may be < top); RI there must not decrement past row 0 —
                // Y=-1 indexed Lines[-1] on the next Print.
                buffer.Y--;
            }
        }


        #region Cursor Commands
        /// <summary>
        /// Sets the location of the cursor (zero based)
        /// </summary>
        public void SetCursor(int col, int row)
        {
            var buffer = ActiveBuffer;

            // make sure we stay within the boundaries
            col = Math.Min(Math.Max(col, 0), buffer.Cols - 1);
            row = Math.Min(Math.Max(row, 0), buffer.Rows - 1);

            if (OriginMode)
            {
                buffer.X = col + (IsUsingMargins() ? buffer.MarginLeft : 0);
                // CsSshClient vendor edit: clamp to the scroll region — an
                // out-of-region row (vttest menu-2 origin test sends CUP 99)
                // otherwise indexes past the buffer in Print (xterm clamps to
                // ScrollBottom).
                buffer.Y = Math.Min(buffer.ScrollTop + row, buffer.ScrollBottom);
            }
            else
            {
                buffer.X = col;
                buffer.Y = row;
            }
        }
        /// <summary>
        /// Moves the cursor up by rows
        /// </summary>
        public void CursorUp(int rows)
        {
            var buffer = ActiveBuffer;
            buffer.ClampPendingWrap();
            var top = buffer.ScrollTop;

            if (buffer.Y < top)
            {
                top = 0;
            }

            if (buffer.Y - rows < top)
                buffer.Y = top;
            else
                buffer.Y -= rows;
        }

        /// <summary>
        /// Moves the cursor down by rows
        /// </summary>
        public void CursorDown(int rows)
        {
            var buffer = ActiveBuffer;
            buffer.ClampPendingWrap();
            var bottom = buffer.ScrollBottom;

            // When the cursor starts below the scroll region, CUD moves it down to the
            // bottom of the screen.
            if (buffer.Y > bottom)
            {
                bottom = buffer.Rows - 1;
            }

            var newY = buffer.Y + rows;

            if (newY >= bottom)
                buffer.Y = bottom;
            else
                buffer.Y = newY;
        }

        /// <summary>
        /// Moves the cursor forward by cols
        /// </summary>
        public void CursorForward(int cols)
        {
            var buffer = ActiveBuffer;
            buffer.ClampPendingWrap();
            var right = MarginMode ? buffer.MarginRight : buffer.Cols - 1;

            if (buffer.X > right)
            {
                right = buffer.Cols - 1;
            }

            buffer.X += cols;
            if (buffer.X > right)
            {
                buffer.X = right;
            }
        }

        /// <summary>
        /// Moves the cursor backward by cols
        /// </summary>
        public void CursorBackward(int cols)
        {
            var buffer = ActiveBuffer;
            buffer.ClampPendingWrap();

            // What is our left margin - depending on the settings.
            var left = MarginMode ? buffer.MarginLeft : 0;

            // If the cursor is positioned before the margin, we can go backwards to the first column
            if (buffer.X < left)
            {
                left = 0;
            }
            buffer.X -= cols;

            if (buffer.X < left)
            {
                buffer.X = left;
            }
        }

        /// <summary>
        /// Performs a backwards tab
        /// </summary>
        public void CursorBackwardTab(int tabs)
        {
            var buffer = ActiveBuffer;
            buffer.ClampPendingWrap();
            // Same clamp as CursorForwardTab (0.1.5 fuzz finding): at most
            // Cols tab stops exist; beyond that PreviousTabStop pins at 0.
            tabs = Math.Min(Math.Max(tabs, 1), buffer.Cols);
            while (tabs-- != 0)
            {
                buffer.X = buffer.PreviousTabStop();
            }
        }

        /// <summary>
        /// Moves the cursor to the given column
        /// </summary>
        public void CursorCharAbsolute(int col)
        {
            var buffer = ActiveBuffer;
            buffer.X = (IsUsingMargins() ? buffer.MarginLeft : 0) + Math.Min(col - 1, buffer.Cols - 1);
        }

        /// <summary>
        /// Performs a linefeed
        /// </summary>
        public void LineFeed()
        {
            var buffer = ActiveBuffer;
            if (Options.ConvertEol)
            {
                buffer.X = MarginMode ? buffer.MarginLeft : 0;
            }

            LineFeedBasic();
        }

        /// <summary>
        /// Performs a basic linefeed
        /// </summary>
        public void LineFeedBasic()
        {
            var buffer = ActiveBuffer;
            var by = buffer.Y;

            if (by == buffer.ScrollBottom)
            {
                Scroll(isWrapped: false);
            }
            else if (by == buffer.Rows - 1)
            {
            }
            else
            {
                buffer.Y = by + 1;
            }

            // If the end of the line is hit, prevent this action from wrapping around to the next line.
            if (buffer.X >= buffer.Cols)
            {
                buffer.X -= 1;
            }

            // This event is emitted whenever the terminal outputs a LF or NL.
            EmitLineFeed();
        }

        /// <summary>
        /// Moves cursor to first position on next line.
        /// </summary>
        public void NextLine()
        {
            var buffer = ActiveBuffer;
            buffer.X = IsUsingMargins() ? buffer.MarginLeft : 0;
            Index();
        }

        /// <summary>
        /// Save cursor (ANSI.SYS).
        /// </summary>
        public void SaveCursor()
        {
            var buffer = ActiveBuffer;
            buffer.SaveCursor(CurAttr);
        }

        /// <summary>
        /// Restores the cursor and modes
        /// </summary>
        public void RestoreCursor()
        {
            var buffer = ActiveBuffer;
            CurAttr = buffer.RestoreCursor();
            MarginMode = savedMarginMode;
            OriginMode = savedOriginMode;
            Wraparound = savedWraparound;
            ReverseWraparound = savedReverseWraparound;
        }

        /// <summary>
        /// Restrict cursor to viewport size / scroll margin (origin mode)
        /// - Parameter limitCols: by default it is true, but the reverseWraparound mechanism in Backspace needs `x` to go beyond.
        /// </summary>
        public void RestrictCursor(bool limitCols = true)
        {
            var buffer = ActiveBuffer;
            buffer.X = Math.Min(buffer.Cols - (limitCols ? 1 : 0), Math.Max(0, buffer.X));
            buffer.Y = OriginMode
                ? Math.Min(buffer.ScrollBottom, Math.Max(buffer.ScrollTop, buffer.Y))
                : Math.Min(buffer.Rows - 1, Math.Max(0, buffer.Y));

            UpdateRange(buffer.Y);
        }

        /// <summary>
        /// Returns true if the terminal is using margins in origin mode
        /// </summary>
        internal bool IsUsingMargins()
        {
            return OriginMode && MarginMode;
        }

        #endregion

        /// <summary>
        /// Performs a carriage return
        /// </summary>
        public void CarriageReturn()
        {
            var buffer = ActiveBuffer;
            if (MarginMode)
            {
                if (buffer.X < buffer.MarginLeft)
                {
                    buffer.X = 0;
                }
                else
                {
                    buffer.X = buffer.MarginLeft;
                }
            }
            else
            {
                buffer.X = 0;
            }
        }

        #region Text Manupulation
        /// <summary>
        /// Backspace handler (Control-h)
        /// </summary>
        public void Backspace()
        {
            var buffer = ActiveBuffer;

            RestrictCursor(!ReverseWraparound);

            int left = MarginMode ? buffer.MarginLeft : 0;
            int right = MarginMode ? buffer.MarginRight : buffer.Cols - 1;

            if (buffer.X > left)
            {
                buffer.X--;
            }
            else if (ReverseWraparound)
            {
                if (buffer.X <= left)
                {
                    if (buffer.Y > buffer.ScrollTop && buffer.Y <= buffer.ScrollBottom && (buffer.Lines[buffer.Y + buffer.YBase].IsWrapped || MarginMode))
                    {
                        if (!MarginMode)
                        {
                            buffer.Lines[buffer.Y + buffer.YBase].IsWrapped = false;
                        }

                        buffer.Y--;
                        buffer.X = right;
                        // TODO: find actual last cell based on width used
                    }
                    else if (buffer.Y == buffer.ScrollTop)
                    {
                        buffer.X = right;
                        buffer.Y = buffer.ScrollBottom;
                    }
                    else if (buffer.Y > 0)
                    {
                        buffer.X = right;
                        buffer.Y--;
                    }
                }
            }
            else
            {
                if (buffer.X < left && buffer.X > 0)
                {
                    // This compensates for the scenario where backspace is supposed to move one step
                    // backwards if the "x" position is behind the left margin.
                    // CsSshClient vendor edit (0.1.24 fuzz finding): never decrement below 0
                    // (crash-97a76894: repeated/initial backspace at X=0 with left>0 drove X to -1).
                    // Test BS_MovesLeftWhenLeftOfLeftMargin
                    buffer.X--;
                }
                else if (buffer.X > left)
                {
                    // If we have not reached the limit, we can go back, otherwise stop at the margin
                    // Test BS_StopsAtLeftMargin
                    buffer.X--;

                }
            }
        }

        /// <summary>
        /// Deletes charstoDelete chars from the cursor position to the right margin
        /// </summary>
        public void DeleteChars(int charsToDelete)
        {
            // CsSshClient vendor edit (0.1.7 fuzz finding): restrict the cursor
            // first, like ICH does — after a DECCOLM shrink X can exceed the line
            // length, and DeleteCells then indexes out of bounds (crash artifact
            // crash-eb196f11...). Also clamps Y after a row shrink.
            RestrictCursor();
            var buffer = ActiveBuffer;

            if (MarginMode)
            {
                // Cursor may sit right of the right margin: xterm treats DCH
                // there as a no-op; clamp to zero instead of going negative.
                charsToDelete = Math.Max(0, Math.Min(charsToDelete, buffer.MarginRight - buffer.X));
            }

            if (charsToDelete <= 0)
            {
                return; // nothing to delete; avoid touching the line at all
            }

            buffer.Lines[buffer.Y + buffer.YBase].DeleteCells(buffer.X, charsToDelete, MarginMode ? buffer.MarginRight : buffer.Cols - 1, new CharData(EraseAttr()));

            UpdateRange(buffer.Y);
        }

        /// <summary>
        /// Inserts columns
        /// </summary>
        public void InsertColumn(int columns)
        {
            var buffer = ActiveBuffer;
            // CsSshClient vendor edit (0.1.7 fuzz hardening): clamp X to the
            // current line width — after a DECCOLM shrink it can exceed the row.
            var x = Math.Min(buffer.X, buffer.Cols - 1);

            for (int row = buffer.ScrollTop; row < buffer.ScrollBottom; row++)
            {
                var line = buffer.Lines[row + buffer.YBase];
                // TODO:is this the right filldata?
                line.InsertCells(x, columns, MarginMode ? buffer.MarginRight : buffer.Cols - 1, CharData.WhiteSpace);
                line.IsWrapped = false;
            }

            UpdateRange(buffer.ScrollTop);
            UpdateRange(buffer.ScrollBottom);
        }

        /// <summary>
        /// Deletes columns
        /// </summary>
        public void DeleteColumn(int columns)
        {
            var buffer = ActiveBuffer;

            if (buffer.Y > buffer.ScrollBottom || buffer.Y < buffer.ScrollTop)
                return;

            // CsSshClient vendor edit (0.1.7 fuzz hardening): clamp X to the
            // current line width — after a DECCOLM shrink it can exceed the row.
            var x = Math.Min(buffer.X, buffer.Cols - 1);

            for (int row = buffer.ScrollTop; row < buffer.ScrollBottom; row++)
            {
                var line = buffer.Lines[row + buffer.YBase];
                line.DeleteCells(x, columns, MarginMode ? buffer.MarginRight : buffer.Cols - 1, CharData.Null);
                line.IsWrapped = false;
            }

            UpdateRange(buffer.ScrollTop);
            UpdateRange(buffer.ScrollBottom);
        }



        #endregion

        /// <summary>
        /// Sets the scroll region
        /// </summary>
        public void SetScrollRegion(int top, int bottom)
        {
            var buffer = ActiveBuffer;

            if (bottom == 0)
                bottom = buffer.Rows;
            bottom = Math.Min(bottom, buffer.Rows);

            // normalize (make zero based)
            bottom--;

            // only set the scroll region if top < bottom
            if (top < bottom)
            {
                buffer.ScrollBottom = bottom;
                buffer.ScrollTop = top;
            }

            SetCursor(0, 0);
        }


        /// <summary>
        /// Performs a soft reset
        /// </summary>
        public void SoftReset()
        {
            var buffer = ActiveBuffer;

            CursorHidden = false;
            InsertMode = false;
            OriginMode = false;

            Wraparound = true;  // defaults: xterm - true, vt100 - false
            ReverseWraparound = false;
            ApplicationKeypad = false;
            SyncScrollArea();
            ApplicationCursor = false;
            CurAttr = CharData.DefaultAttr;
            ProtectMode = false;
            Vt52Mode = false;
            CurrentHyperlink = null;

            Charset = null;
            SetgLevel(0);

            savedOriginMode = false;
            savedMarginMode = false;
            savedWraparound = false;
            savedReverseWraparound = false;

            buffer.ScrollTop = 0;
            buffer.ScrollBottom = buffer.Rows - 1;
            buffer.SavedAttr = CharData.DefaultAttr;
            buffer.SavedY = 0;
            buffer.SavedX = 0;
            buffer.SetMargins(0, buffer.Cols - 1);
            //conformance = .vt500

            // CsSshClient vendor edit (0.1.7): DECSTR also restores theme
            // colors per spec §4 (xterm proper keeps them — deliberate deviation).
            ResetColors();
            Refresh(0, Rows - 1);
        }


        /// <summary>
        /// Reports a message to the system log
        /// </summary>
        void Report(string prefix, string text, object[] args)
        {
            // CsSshClient vendor edit: opt-in logging (see TerminalOptions.
            // EnableLogging). Silent by default so hostile-stream fallback floods
            // cannot stall the parse loop with synchronous console writes.
            if (!Options.EnableLogging)
                return;
            Console.WriteLine($"{prefix}: {text}");
            for (int i = 0; i < args.Length; i++)
                Console.WriteLine("    {0}: {1}", i, args[i]);
        }

        /// <summary>
        /// Sets up the terminals initial state
        /// </summary>
        void Setup()
        {
            CursorHidden = false;

            // modes
            applicationKeypad = false;
            applicationCursor = false;
            OriginMode = false;
            MarginMode = false;
            InsertMode = false;
            Wraparound = true;
            bracketedPasteMode = false;

            // charset
            charset = null;
            gcharset = 0;
            gLevel = 0;

            CurAttr = CharData.DefaultAttr;
            ProtectMode = false;
            Vt52Mode = false;
            CurrentHyperlink = null;

            MouseMode = MouseMode.Off;
            MouseProtocol = MouseProtocolEncoding.X10;

            // CsSshClient vendor edit (0.1.7): RIS restores theme colors
            // (palette + fg/bg/cursor overrides) per spec §4.
            ResetColors();

            Allow80To132 = false;
            // TODO REST
        }
    }
}
