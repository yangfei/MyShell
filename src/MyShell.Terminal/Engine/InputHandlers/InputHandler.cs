#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
using System.Collections.Generic;
using System.Text;
using NStack;
using XtermSharp.Net.CommandExtensions;
using Rune = System.Rune; // CsSshClient vendor edit: net10 ImplicitUsings makes bare Rune ambiguous with System.Text.Rune

// 
// Not implemented (either in xterm.js):
// DECUDK (https://vt100.net/docs/vt510-rm/DECUDK.html)
// DCS + q Pt ST (xterm) * Request Terminfo String
//  DCS + p Pt ST (xterm) * set terminfo data

namespace XtermSharp.Net
{
	// 
	// The terminal's standard implementation of IInputHandler, this handles all
	// input from the Parser.
	// 
	// Refer to http://invisible-island.net/xterm/ctlseqs/ctlseqs.html to understand
	// each function's header comment.
	// 
	class InputHandler
	{
		readonly ReadingBuffer readingBuffer;
		readonly Terminal terminal;
		readonly EscapeSequenceParser parser;

		public InputHandler(Terminal terminal)
		{
			this.terminal = terminal;
			readingBuffer = new ReadingBuffer();

			parser = new EscapeSequenceParser();
			parser.SetCsiHandlerFallback((string collect, int[] pars, int flag) =>
			{
				terminal.Error("Unknown CSI code", collect, pars, flag);
			});
			parser.SetEscHandlerFallback((string collect, int flag) =>
			{
				terminal.Error("Unknown ESC code", collect, flag);
			});
			parser.SetExecuteHandlerFallback((code) =>
			{
				terminal.Error("Unknown EXECUTE code", code);
			});
			parser.SetOscHandlerFallback((int identifier, string data) =>
			{
				terminal.Error("Unknown OSC code", identifier, data);
			});

			// Print handler
			unsafe { parser.SetPrintHandler(Print); }
			parser.PrintStateReset = PrintStateReset;

			// CSI handler
			parser.SetCsiHandler('@', (pars, collect) => InsertChars(pars));
			parser.SetCsiHandler('A', (pars, collect) => terminal.csiCUU(pars));
			parser.SetCsiHandler('B', (pars, collect) => terminal.csiCUD(pars));
			parser.SetCsiHandler('C', (pars, collect) => terminal.csiCUF(pars));
			parser.SetCsiHandler('D', (pars, collect) => terminal.csiCUB(pars));
			parser.SetCsiHandler('E', (pars, collect) => CursorNextLine(pars));
			parser.SetCsiHandler('F', (pars, collect) => CursorPrecedingLine(pars));
			parser.SetCsiHandler('G', (pars, collect) => terminal.csiCHA(pars));
			parser.SetCsiHandler('H', (pars, collect) => terminal.csiCUP(pars));
			parser.SetCsiHandler('I', (pars, collect) => CursorForwardTab(pars));
			parser.SetCsiHandler('J', (pars, collect) => EraseInDisplay(pars));
			parser.SetCsiHandler('K', (pars, collect) => EraseInLine(pars));
			parser.SetCsiHandler('L', (pars, collect) => InsertLines(pars));
			parser.SetCsiHandler('M', (pars, collect) => DeleteLines(pars));
			parser.SetCsiHandler('P', (pars, collect) => terminal.csiDCH(pars));
			parser.SetCsiHandler('S', (pars, collect) => ScrollUp(pars));
			parser.SetCsiHandler('T', (pars, collect) => ScrollDown(pars));
			parser.SetCsiHandler('X', (pars, collect) => EraseChars(pars));
			parser.SetCsiHandler('Z', (pars, collect) => terminal.csiCBT(pars));
			parser.SetCsiHandler('`', (pars, collect) => CharPosAbsolute(pars));
			parser.SetCsiHandler('a', (pars, collect) => HPositionRelative(pars));
			parser.SetCsiHandler('b', (pars, collect) => RepeatPrecedingCharacter(pars));
			parser.SetCsiHandler('c', (pars, collect) => terminal.csiDA1(pars, collect));
			parser.SetCsiHandler('d', (pars, collect) => LinePosAbsolute(pars));
			parser.SetCsiHandler('e', (pars, collect) => VPositionRelative(pars));
			parser.SetCsiHandler('f', (pars, collect) => HVPosition(pars));
			parser.SetCsiHandler('g', (pars, collect) => TabClear(pars));
			parser.SetCsiHandler('h', (pars, collect) => SetMode(pars, collect));
			parser.SetCsiHandler('l', (pars, collect) => ResetMode(pars, collect));
			parser.SetCsiHandler('m', (pars, collect) => CharAttributes(pars));
			parser.SetCsiHandler('n', (pars, collect) => terminal.csiDSR(pars, collect));
			parser.SetCsiHandler('p', (pars, collect) =>
			{
				switch (collect)
				{
					case "!":
						terminal.SoftReset();
						break;
					case "\"":
						//TODO: SetConformanceLevel (pars, collect);
						break;
					default:
						terminal.Error("Unknown CSI code", collect, pars, "p");
						break;
				}
			});
			parser.SetCsiHandler('q', (pars, collect) =>
			{
				if (collect == "\"")
				{
					terminal.csiDECSCA(pars);
				}
				else
				{
					SetCursorStyle(pars, collect);
				}
			});
			parser.SetCsiHandler('r', (pars, collect) =>
			{
				if (collect == "")
				{
					terminal.csiDECSTBM(pars);
				}
			});
			parser.SetCsiHandler('s', (pars, collect) =>
			{
				// "CSI s" is overloaded, can mean save cursor, but also set the margins with DECSLRM
				if (terminal.MarginMode)
				{
					this.terminal.csiDECSLRM(pars);
				}
				else
				{
					terminal.SaveCursor();
				}
			});
			parser.SetCsiHandler('t', (pars, collect) => terminal.csiDISPATCH(pars));
			parser.SetCsiHandler('u', (pars, collect) => terminal.RestoreCursor());
			parser.SetCsiHandler('v', (pars, collect) => terminal.csiDECCRA(pars, collect));
			parser.SetCsiHandler('y', (pars, collect) => terminal.csiDECRQCRA(pars));
			parser.SetCsiHandler('x', (pars, collect) =>
			{
				switch (collect)
				{
					case "$":
						terminal.csiDECFRA(pars);
						break;
					default:
						terminal.Error("Unknown CSI code", collect, pars, "x");
						break;
				}
			});
			parser.SetCsiHandler('z', (pars, collect) =>
			{
				switch (collect)
				{
					case "$":
						terminal.csiDECERA(pars);
						break;
					case "'":
						// TODO: Enable Locator Reporting (DECELR)
						// Enable Locator Reporting (DECELR).
						// Valid values for the first parameter:
						//   Ps = 0  ⇒  Locator disabled (default).
						//   Ps = 1  ⇒  Locator enabled.
						//   Ps = 2  ⇒  Locator enabled for one report, then disabled.
						// The second parameter specifies the coordinate unit for locator
						// reports.
						// Valid values for the second parameter:
						//   Pu = 0  or omitted ⇒  default to character cells.
						//   Pu = 1  ⇐  device physical pixels.
						//   Pu = 2  ⇐  character cells.
						break;
					default:
						terminal.Error("Unknown CSI code", collect, pars, "z");
						break;
				}
			});
			parser.SetCsiHandler('{', (pars, collect) =>
			{
				switch (collect)
				{
					case "$":
						terminal.csiDECSERA(pars);
						break;
					default:
						terminal.Error("Unknown CSI code", collect, pars, "{");
						break;
				}
			});
			parser.SetCsiHandler('}', (pars, collect) =>
			{
				switch (collect)
				{
					case "'":
						terminal.csiDECIC(pars);
						break;
					default:
						terminal.Error("Unknown CSI code", collect, pars, "}");
						break;
				}
			});
			parser.SetCsiHandler('~', (pars, collect) => terminal.csiDECDC(pars));




			// Execute Handler
			parser.SetExecuteHandler(7, terminal.Bell);
			// 0.1.8: ENQ (0x05) transmits the answerback string (if configured).
			// Never blocks the parser; SendResponse is fire-and-forget.
			parser.SetExecuteHandler(5, () =>
			{
				if (!string.IsNullOrEmpty(terminal.Answerback))
				{
					terminal.SendResponse(terminal.Answerback);
				}
			});
			parser.SetExecuteHandler(10, terminal.LineFeed);
			parser.SetExecuteHandler(11, terminal.LineFeedBasic);   // VT Vertical Tab - ignores auto-new-line behavior in ConvertEOL
			parser.SetExecuteHandler(12, terminal.LineFeedBasic);
			parser.SetExecuteHandler(13, terminal.CarriageReturn);
			parser.SetExecuteHandler(8, terminal.Backspace);
			parser.SetExecuteHandler(9, Tab);
			parser.SetExecuteHandler(14, ShiftOut);
			parser.SetExecuteHandler(15, ShiftIn);
			// Comment in original FIXME:   What do to with missing? Old code just added those to print.

			// some C1 control codes - FIXME: should those be enabled by default?
			parser.SetExecuteHandler(0x84 /* Index */, () => terminal.Index());
			parser.SetExecuteHandler(0x85 /* Next Line */, terminal.NextLine);
			parser.SetExecuteHandler(0x88 /* Horizontal Tabulation Set */, TabSet);

			// 
			// OSC handler
			// 
			//   0 - icon name + title
			parser.SetOscHandler(0, SetTitleAndIcon);
			//   1 - icon name
			parser.SetOscHandler(1, SetIconTitle);
			//   2 - title
			parser.SetOscHandler(2, SetTitle);
			//   3 - set property X in the form "prop=value"
			//   4 - Change Color Number()
			//   5 - Change Special Color Number
			//   6 - Enable/disable Special Color Number c
			//   7 - current directory (file://host/path, used by most modern shells)
			parser.SetOscHandler(7, SetCurrentDirectory);
			//  10 - Change VT100 text foreground color to Pt.
			//  11 - Change VT100 text background color to Pt.
			//  12 - Change text cursor color to Pt.
			//  13 - Change mouse foreground color to Pt.
			//  14 - Change mouse background color to Pt.
			//  15 - Change Tektronix foreground color to Pt.
			//  16 - Change Tektronix background color to Pt.
			//  17 - Change highlight background color to Pt.
			//  18 - Change Tektronix cursor color to Pt.
			//  19 - Change highlight foreground color to Pt.
			//  46 - Change Log File to Pt.
			//  50 - Set Font to Pt.
			//  51 - reserved for Emacs shell.
			//  52 - Manipulate Selection Data.
			// 104 ; c - Reset Color Number c.
			// 105 ; c - Reset Special Color Number c.
			// 106 ; c; f - Enable/disable Special Color Number c.
			// 110 - Reset VT100 text foreground color.
			// 111 - Reset VT100 text background color.
			// 112 - Reset text cursor color.
			// 113 - Reset mouse foreground color.
			// 114 - Reset mouse background color.
			// 115 - Reset Tektronix foreground color.
			// 116 - Reset Tektronix background color.

			// CsSshClient vendor edit (0.1.7): color OSCs implemented —
			// 4/104 palette, 10/11/12 + 110/111/112 default fg/bg/cursor,
			// 52 clipboard (security-gated). Supersedes the 0.1.1 silent
			// no-ops for these ids (deliberate contract change).
			parser.SetOscHandler(4, data => terminal.OscSetPalette(data));
			parser.SetOscHandler(104, data => terminal.OscResetPalette(data));
			parser.SetOscHandler(10, data => terminal.OscSetSpecialColor(10, data));
			parser.SetOscHandler(11, data => terminal.OscSetSpecialColor(11, data));
			parser.SetOscHandler(12, data => terminal.OscSetSpecialColor(12, data));
			parser.SetOscHandler(110, data => terminal.OscResetSpecialColor(110, data));
			parser.SetOscHandler(111, data => terminal.OscResetSpecialColor(111, data));
			parser.SetOscHandler(112, data => terminal.OscResetSpecialColor(112, data));
			parser.SetOscHandler(52, data => terminal.OscClipboard(data));
			parser.SetOscHandler(8, data => terminal.OscHyperlink(data));

			// Remaining color-manipulation OSCs (5/6 special-color enable,
			// 13–19 mouse/Tektronix/highlight, 105/106/113–116 their resets)
			// stay no-ops: not rendered by this client. ncurses sends some on
			// every exit, so swallow silently instead of flooding the log.
			foreach (var oscId in new[] { 5, 6, 13, 14, 15, 16, 17, 18, 19, 105, 106, 113, 114, 115, 116 })
			{
				parser.SetOscHandler(oscId, _ => { /* no-op: unsupported color target, see comment above */ });
			}

			// 
			// ESC handlers
			// 
			parser.SetEscHandler("7", (c, f) => terminal.SaveCursor());
			parser.SetEscHandler("8", (c, f) => terminal.RestoreCursor());
			parser.SetEscHandler("D", (c, f) => { if (terminal.Vt52Mode) terminal.csiCUB(new int[] { 1 }); else terminal.Index(); });
			parser.SetEscHandler("E", (c, b) => terminal.NextLine());
			parser.SetEscHandler("H", (c, f) => { if (terminal.Vt52Mode) terminal.SetCursor(0, 0); else TabSet(); });
			parser.SetEscHandler("M", (c, f) => ReverseIndex());
			parser.SetEscHandler("=", (c, f) => KeypadApplicationMode());
			parser.SetEscHandler(">", (c, f) => KeypadNumericMode());
			// 0.1.8: VT52 submode escape sequences (only active when Vt52Mode).
			parser.SetEscHandler("A", (c, f) => { if (terminal.Vt52Mode) terminal.csiCUU(new int[] { 1 }); });
			parser.SetEscHandler("B", (c, f) => { if (terminal.Vt52Mode) terminal.csiCUD(new int[] { 1 }); });
			parser.SetEscHandler("C", (c, f) => { if (terminal.Vt52Mode) terminal.csiCUF(new int[] { 1 }); });
			parser.SetEscHandler("I", (c, f) => { if (terminal.Vt52Mode) terminal.ReverseIndex(); });
			parser.SetEscHandler("J", (c, f) => { if (terminal.Vt52Mode) EraseInDisplay(new int[] { 0 }); });
			parser.SetEscHandler("K", (c, f) => { if (terminal.Vt52Mode) EraseInLine(new int[] { 0 }); });
			parser.SetEscHandler("Z", (c, f) => { if (terminal.Vt52Mode) terminal.SendResponse("\x1b/Z"); });
			parser.SetEscHandler("<", (c, f) => { if (terminal.Vt52Mode) { terminal.Vt52Mode = false; terminal.SetgCharset(0, CharSets.Default); } });
			parser.SetEscHandler("c", (c, f) => Reset());
			parser.SetEscHandler("n", (c, f) => SetgLevel(2));
			parser.SetEscHandler("o", (c, f) => SetgLevel(3));
			parser.SetEscHandler("|", (c, f) => SetgLevel(3));
			parser.SetEscHandler("}", (c, f) => SetgLevel(2));
			parser.SetEscHandler("~", (c, f) => SetgLevel(1));
			parser.SetEscHandler("%@", (c, f) => SelectDefaultCharset());
			parser.SetEscHandler("%G", (c, f) => SelectDefaultCharset());
			parser.SetEscHandler("#3", (c, f) => SetDoubleHeightTop());         // dhtop
			parser.SetEscHandler("#4", (c, f) => SetDoubleHeightBottom());            // dhbot
			parser.SetEscHandler("#5", (c, f) => SingleWidthSingleHeight());          // swsh
			parser.SetEscHandler("#6", (c, f) => DoubleWidthSingleHeight());          // dwsh
																					  // CsSshClient vendor edit: DECALN (ESC #8) was unregistered — vttest
																					  // cursor-movement tests start with the E-fill alignment pattern.
			parser.SetEscHandler("#8", (c, f) => ScreenAlignmentPattern());           // DECALN
			foreach (var bflag in CharSets.All.Keys)
			{
				char flag = (char)bflag;
				parser.SetEscHandler("(" + flag, (code, f) => SelectCharset("(" + flag));
				parser.SetEscHandler(")" + flag, (code, f) => SelectCharset(")" + flag));
				parser.SetEscHandler("*" + flag, (code, f) => SelectCharset("*" + flag));
				parser.SetEscHandler("+" + flag, (code, f) => SelectCharset("+" + flag));
				parser.SetEscHandler("-" + flag, (code, f) => SelectCharset("-" + flag));
				parser.SetEscHandler("." + flag, (code, f) => SelectCharset("." + flag));
				parser.SetEscHandler("/" + flag, (code, f) => SelectCharset("/" + flag)); // TODO: supported?
			}

			// Error handler
			parser.SetErrorHandler((state) =>
			{
				terminal.Error("Parsing error, state: ", state);
				return state;
			});

			// DCS Handler
			parser.SetDcsHandler("$q", new DECRQSS(terminal));
		}

		public void Parse(byte[] data, int length = -1)
		{
			if (length == -1)
				length = data.Length;

			var buffer = terminal.ActiveBuffer;
			var cursorStartX = buffer.X;
			var cursorStartY = buffer.Y;

			unsafe
			{
				fixed (byte* p = &data[0])
				{
					parser.Parse(p, length);
				}
			}

			buffer = terminal.ActiveBuffer;
		}

		public void Parse(IntPtr data, int length)
		{
			var buffer = terminal.ActiveBuffer;
			var cursorStartX = buffer.X;
			var cursorStartY = buffer.Y;

			unsafe { parser.Parse((byte*)data, length); }

			buffer = terminal.ActiveBuffer;
		}

		// 
		// CSI Ps L
		// Insert Ps Line(s) (default = 1) (IL).
		// 
		private void InsertLines(int[] pars)
		{
			var buffer = terminal.ActiveBuffer;
			var row = buffer.Y + buffer.YBase;
			// CsSshClient vendor edit (0.1.5 fuzz finding timeout-b67f6ce6):
			// clamp to the rows between cursor and scroll bottom — inserting
			// more blanks every line below the cursor is already blank, so a
			// hostile count (CSI 333333333 L) was a pure DoS splice loop.
			var p = Math.Min(Math.Max(pars.Length == 0 ? 1 : pars[0], 1),
				Math.Max(buffer.ScrollBottom - buffer.Y + 1, 1));

			var scrollBottomRowsOffset = terminal.Rows - 1 - buffer.ScrollBottom;
			var scrollBottomAbsolute = terminal.Rows - 1 + buffer.YBase - scrollBottomRowsOffset + 1;

			var eraseAttr = terminal.EraseAttr();
			while (p-- != 0)
			{
				// test: echo -e '\e[44m\e[1L\e[0m'
				// blankLine(true) - xterm/linux behavior
				buffer.Lines.Splice(scrollBottomAbsolute - 1, 1);
				var newLine = buffer.GetBlankLine(eraseAttr);
				buffer.Lines.Splice(row, 0, newLine);
			}

			// this.maxRange();
			terminal.UpdateRange(buffer.Y);
			terminal.UpdateRange(buffer.ScrollBottom);
		}

		// 
		// ESC ( C
		//   Designate G0 Character Set, VT100, ISO 2022.
		// ESC ) C
		//   Designate G1 Character Set (ISO 2022, VT100).
		// ESC * C
		//   Designate G2 Character Set (ISO 2022, VT220).
		// ESC + C
		//   Designate G3 Character Set (ISO 2022, VT220).
		// ESC - C
		//   Designate G1 Character Set (VT300).
		// ESC . C
		//   Designate G2 Character Set (VT300).
		// ESC / C
		//   Designate G3 Character Set (VT300). C = A  -> ISO Latin-1 Supplemental. - Supported?
		// 
		void SelectCharset(string p)
		{
			if (p.Length != 2)
				SelectDefaultCharset();
			byte ch;

			Dictionary<byte, string> charset;
			if (!CharSets.All.TryGetValue((byte)p[1], out charset))
				charset = null;

			switch (p[0])
			{
				case '(':
					ch = 0;
					break;
				case ')':
				case '-':
					ch = 1;
					break;
				case '*':
				case '.':
					ch = 2;
					break;
				case '+':
					ch = 3;
					break;
				default:
					// includes '/' -> unsupported? (MIGUEL TODO)
					return;
			}
			terminal.SetgCharset(ch, charset);
		}

		//
		// ESC # NUMBER
		//
		void DoubleWidthSingleHeight()
		{
		}

		//
		// CsSshClient vendor edit: DECALN (ESC #8) — screen alignment display.
		// Fills the entire viewport with 'E' using the CURRENT SGR attributes
		// (xterm behavior), resets margins/origin/wrap state per DEC spec, and
		// homes the cursor. vttest menu 1 opens every pattern with this.
		//
		void ScreenAlignmentPattern()
		{
			var buffer = terminal.ActiveBuffer;
			var cell = new CharData(terminal.CurAttr, (Rune)'E', 1, 'E');
			for (var y = 0; y < terminal.Rows; y++)
			{
				var line = buffer.Lines[y + buffer.YBase];
				for (var x = 0; x < terminal.Cols; x++)
				{
					line[x] = cell;
				}
				line.IsWrapped = false;
			}

			// DECALN resets the scrolling region to full screen and homes the
			// cursor (VT100 User Guide: "moves the cursor to the home position").
			buffer.ScrollTop = 0;
			buffer.ScrollBottom = terminal.Rows - 1;
			terminal.MarginMode = false;
			buffer.X = 0;
			buffer.Y = 0;
			terminal.UpdateRange(0);
			terminal.UpdateRange(terminal.Rows - 1);
		}

		//
		// dhtop
		//
		void SetDoubleHeightTop() { }

		// dhbot
		void SetDoubleHeightBottom() { }          // dhbot

		//
		// swsh
		//
		void SingleWidthSingleHeight() { }

		// 
		// ESC % @
		// ESC % G
		//   Select default character set. UTF-8 is not supported (string are unicode anyways)
		//   therefore ESC % G does the same.
		// 
		void SelectDefaultCharset()
		{
			terminal.SetgLevel(0);
			terminal.SetgCharset(0, CharSets.Default);
		}

		// 
		// ESC n
		// ESC o
		// ESC |
		// ESC }
		// ESC ~
		//   DEC mnemonic: LS (https://vt100.net/docs/vt510-rm/LS.html)
		//   When you use a locking shift, the character set remains in GL or GR until
		//   you use another locking shift. (partly supported)
		// 
		void SetgLevel(int n)
		{
			terminal.SetgLevel(n);
		}

		// 
		// ESC c
		//   DEC mnemonic: RIS (https://vt100.net/docs/vt510-rm/RIS.html)
		//   Reset to initial state.
		// 
		void Reset()
		{
			parser.Reset();
			terminal.Reset();
		}

		// 
		// ESC >
		//   DEC mnemonic: DECKPNM (https://vt100.net/docs/vt510-rm/DECKPNM.html)
		//   Enables the keypad to send numeric characters to the host.
		// 
		void KeypadNumericMode()
		{
			terminal.ApplicationKeypad = false;
			terminal.SyncScrollArea();
		}

		// 
		// ESC =
		//   DEC mnemonic: DECKPAM (https://vt100.net/docs/vt510-rm/DECKPAM.html)
		//   Enables the numeric keypad to send application sequences to the host.
		// 
		void KeypadApplicationMode()
		{
			terminal.ApplicationKeypad = true;
			terminal.SyncScrollArea();
		}

		// 
		// ESC M
		// C1.RI
		//   DEC mnemonic: HTS
		//   Moves the cursor up one line in the same column. If the cursor is at the top margin,
		//   the page scrolls down.
		// 
		void ReverseIndex()
		{
			terminal.ReverseIndex();
		}

		/// <summary>
		/// OSC 0; &lt;data&gt; ST (set window and icon title)
		///   Proxy to set window title.
		/// </summary>
		/// <param name="data"></param>
		void SetCurrentDirectory(string data)
		{
			if (string.IsNullOrEmpty(data)) return;
			string value = data.Trim();
			if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
			{
				string rest = value[7..];
				int slash = rest.IndexOf('/');
				if (slash < 0) return;
				value = rest[slash..];
			}
			if (!value.StartsWith('/')) return;
			// percent-decode UTF-8 sequences (spaces, non-ASCII names)
			try { value = Uri.UnescapeDataString(value); } catch (Exception) { }
			terminal.SetCurrentDirectory(value);
		}

		void SetTitleAndIcon(string data)
		{
			terminal.SetTitle(data ?? string.Empty);
			terminal.SetIconTitle(data ?? string.Empty);
		}

		/// <summary>
		/// OSC 2; &lt;data&gt; ST (set window title)
		///   Proxy to set window title.
		/// </summary>
		/// <param name="data"></param>
		void SetTitle(string data)
		{
			terminal.SetTitle(data ?? string.Empty);
		}

		/// <summary>
		/// OSC 1; &lt;data&gt; ST (set window title)
		///   Proxy to set icon title.
		/// </summary>
		void SetIconTitle(string data)
		{
			terminal.SetIconTitle(data ?? string.Empty);
		}

		// 
		// ESC H
		// C1.HTS
		//   DEC mnemonic: HTS (https://vt100.net/docs/vt510-rm/HTS.html)
		//   Sets a horizontal tab stop at the column position indicated by
		//   the value of the active column when the terminal receives an HTS.
		// 
		void TabSet()
		{
			terminal.ActiveBuffer.TabSet(terminal.ActiveBuffer.X);
		}

		// SI
		// ShiftIn (Control-O) Switch to standard character set.  This invokes the G0 character set
		void ShiftIn()
		{
			terminal.SetgLevel(0);
		}

		// SO
		// ShiftOut (Control-N) Switch to alternate character set.  This invokes the G1 character set
		void ShiftOut()
		{
			terminal.SetgLevel(1);
		}

		//
		// Horizontal tab (Control-I)
		//
		void Tab()
		{
			terminal.ActiveBuffer.ClampPendingWrap();
			var originalX = terminal.ActiveBuffer.X;
			terminal.ActiveBuffer.X = terminal.ActiveBuffer.NextTabStop();
			if (terminal.Options.ScreenReaderMode)
				terminal.EmitA11yTab(terminal.ActiveBuffer.X - originalX);
		}

		// 
		// Helper method to erase cells in a terminal row.
		// The cell gets replaced with the eraseChar of the terminal.
		// @param y row index
		// @param start first cell index to be erased
		// @param end   end - 1 is last erased cell
		// 
		void EraseInBufferLine(int y, int start, int end, bool clearWrap = false)
		{
			var line = terminal.ActiveBuffer.Lines[terminal.ActiveBuffer.YBase + y];
			var cd = new CharData(terminal.EraseAttr());
			line.ReplaceCells(start, end, cd);
			if (clearWrap)
				line.IsWrapped = false;
		}

		// 
		// Helper method to reset cells in a terminal row.
		// The cell gets replaced with the eraseChar of the terminal and the isWrapped property is set to false.
		// @param y row index
		// 
		void ResetBufferLine(int y)
		{
			EraseInBufferLine(y, 0, terminal.Cols, true);
		}

		// 
		// CSI Ps SP q  Set cursor style (DECSCUSR, VT520).
		//   Ps = 0  -> blinking block.
		//   Ps = 1  -> blinking block (default).
		//   Ps = 2  -> steady block.
		//   Ps = 3  -> blinking underline.
		//   Ps = 4  -> steady underline.
		//   Ps = 5  -> blinking bar (xterm).
		//   Ps = 6  -> steady bar (xterm).
		// 
		void SetCursorStyle(int[] pars, string collect)
		{
			if (collect != " ")
				return;

			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);
			switch (p)
			{
				case 1:
					terminal.SetCursorStyle(CursorStyle.BlinkBlock);
					break;
				case 2:
					terminal.SetCursorStyle(CursorStyle.SteadyBlock);
					break;
				case 3:
					terminal.SetCursorStyle(CursorStyle.BlinkUnderline);
					break;
				case 4:
					terminal.SetCursorStyle(CursorStyle.SteadyUnderline);
					break;
				case 5:
					terminal.SetCursorStyle(CursorStyle.BlinkingBar);
					break;
				case 6:
					terminal.SetCursorStyle(CursorStyle.SteadyBar);
					break;
			}
		}


		// 
		// CSI Pm m  Character Attributes (SGR).
		//     Ps = 0  -> Normal (default).
		//     Ps = 1  -> Bold.
		//     Ps = 2  -> Faint, decreased intensity (ISO 6429).
		//     Ps = 4  -> Underlined.
		//     Ps = 5  -> Blink (appears as Bold).
		//     Ps = 7  -> Inverse.
		//     Ps = 8  -> Invisible, i.e., hidden (VT300).
		//     Ps = 2 2  -> Normal (neither bold nor faint).
		//     Ps = 2 4  -> Not underlined.
		//     Ps = 2 5  -> Steady (not blinking).
		//     Ps = 2 7  -> Positive (not inverse).
		//     Ps = 2 8  -> Visible, i.e., not hidden (VT300).
		//     Ps = 3 0  -> Set foreground color to Black.
		//     Ps = 3 1  -> Set foreground color to Red.
		//     Ps = 3 2  -> Set foreground color to Green.
		//     Ps = 3 3  -> Set foreground color to Yellow.
		//     Ps = 3 4  -> Set foreground color to Blue.
		//     Ps = 3 5  -> Set foreground color to Magenta.
		//     Ps = 3 6  -> Set foreground color to Cyan.
		//     Ps = 3 7  -> Set foreground color to White.
		//     Ps = 3 9  -> Set foreground color to default (original).
		//     Ps = 4 0  -> Set background color to Black.
		//     Ps = 4 1  -> Set background color to Red.
		//     Ps = 4 2  -> Set background color to Green.
		//     Ps = 4 3  -> Set background color to Yellow.
		//     Ps = 4 4  -> Set background color to Blue.
		//     Ps = 4 5  -> Set background color to Magenta.
		//     Ps = 4 6  -> Set background color to Cyan.
		//     Ps = 4 7  -> Set background color to White.
		//     Ps = 4 9  -> Set background color to default (original).
		// 
		//   If 16-color support is compiled, the following apply.  Assume
		//   that xterm's resources are set so that the ISO color codes are
		//   the first 8 of a set of 16.  Then the aixterm colors are the
		//   bright versions of the ISO colors:
		//     Ps = 9 0  -> Set foreground color to Black.
		//     Ps = 9 1  -> Set foreground color to Red.
		//     Ps = 9 2  -> Set foreground color to Green.
		//     Ps = 9 3  -> Set foreground color to Yellow.
		//     Ps = 9 4  -> Set foreground color to Blue.
		//     Ps = 9 5  -> Set foreground color to Magenta.
		//     Ps = 9 6  -> Set foreground color to Cyan.
		//     Ps = 9 7  -> Set foreground color to White.
		//     Ps = 1 0 0  -> Set background color to Black.
		//     Ps = 1 0 1  -> Set background color to Red.
		//     Ps = 1 0 2  -> Set background color to Green.
		//     Ps = 1 0 3  -> Set background color to Yellow.
		//     Ps = 1 0 4  -> Set background color to Blue.
		//     Ps = 1 0 5  -> Set background color to Magenta.
		//     Ps = 1 0 6  -> Set background color to Cyan.
		//     Ps = 1 0 7  -> Set background color to White.
		// 
		//   If xterm is compiled with the 16-color support disabled, it
		//   supports the following, from rxvt:
		//     Ps = 1 0 0  -> Set foreground and background color to
		//     default.
		// 
		//   If 88- or 256-color support is compiled, the following apply.
		//     Ps = 3 8  ; 5  ; Ps -> Set foreground color to the second
		//     Ps.
		//     Ps = 4 8  ; 5  ; Ps -> Set background color to the second
		//     Ps.
		// 
		void CharAttributes(int[] pars)
		{
			// Optimize a single SGR0.
			if (pars.Length == 1 && pars[0] == 0)
			{
				terminal.CurAttr = CharData.DefaultAttr;
				return;
			}

			var l = pars.Length;
			var flags = (FLAGS)(terminal.CurAttr >> 18);
			var fg = (terminal.CurAttr >> 9) & 0x1ff;
			var bg = terminal.CurAttr & 0x1ff;
			var def = CharData.DefaultAttr;

			for (var i = 0; i < l; i++)
			{
				int p = pars[i];
				if (p >= 30 && p <= 37)
				{
					// fg color 8
					fg = p - 30;
				}
				else if (p >= 40 && p <= 47)
				{
					// bg color 8
					bg = p - 40;
				}
				else if (p >= 90 && p <= 97)
				{
					// fg color 16
					p += 8;
					fg = p - 90;
				}
				else if (p >= 100 && p <= 107)
				{
					// bg color 16
					p += 8;
					bg = p - 100;
				}
				else if (p == 0)
				{
					// default

					flags = (FLAGS)(def >> 18);
					fg = (def >> 9) & 0x1ff;
					bg = def & 0x1ff;
					// flags = 0;
					// fg = 0x1ff;
					// bg = 0x1ff;
				}
				else if (p == 1)
				{
					// bold text
					flags |= FLAGS.BOLD;
				}
				else if (p == 3)
				{
					// italic text
					flags |= FLAGS.ITALIC;
				}
				else if (p == 4)
				{
					// underlined text
					flags |= FLAGS.UNDERLINE;
				}
				else if (p == 5)
				{
					// blink
					flags |= FLAGS.BLINK;
				}
				else if (p == 7)
				{
					// inverse and positive
					// test with: echo -e '\e[31m\e[42mhello\e[7mworld\e[27mhi\e[m'
					flags |= FLAGS.INVERSE;
				}
				else if (p == 8)
				{
					// invisible
					flags |= FLAGS.INVISIBLE;
				}
				else if (p == 2)
				{
					// dimmed text
					flags |= FLAGS.DIM;
				}
				else if (p == 22)
				{
					// not bold nor faint
					flags &= ~FLAGS.BOLD;
					flags &= ~FLAGS.DIM;
				}
				else if (p == 23)
				{
					// not italic
					flags &= ~FLAGS.ITALIC;
				}
				else if (p == 24)
				{
					// not underlined
					flags &= ~FLAGS.UNDERLINE;
				}
				else if (p == 25)
				{
					// not blink
					flags &= ~FLAGS.BLINK;
				}
				else if (p == 27)
				{
					// not inverse
					flags &= ~FLAGS.INVERSE;
				}
				else if (p == 28)
				{
					// not invisible
					flags &= ~FLAGS.INVISIBLE;
				}
				else if (p == 39)
				{
					// reset fg
					fg = (CharData.DefaultAttr >> 9) & 0x1ff;
				}
				else if (p == 49)
				{
					// reset bg
					bg = CharData.DefaultAttr & 0x1ff;
				}
				else if (p == 38)
				{
					// fg color 256 / truecolor
					// CsSshClient vendor edit (0.1.5 fuzz finding crash-a90b27f3):
					// truncated extended-color sequences (e.g. "CSI 38 m",
					// "CSI 38;2;1;14 m") must not index past pars. xterm consumes
					// what is present and ignores the incomplete tail.
					if (i + 1 < l && pars[i + 1] == 2 && i + 4 < l)
					{
						i += 2;
						fg = terminal.MatchColor(
							pars[i] & 0xff,
							pars[i + 1] & 0xff,
							pars[i + 2] & 0xff);
						if (fg == -1)
							fg = 0x1ff;
						i += 2;
					}
					else if (i + 1 < l && pars[i + 1] == 5 && i + 2 < l)
					{
						i += 2;
						p = pars[i] & 0xff;
						fg = p;
					}
					else
					{
						// Truncated: stop parsing — remaining params belong to
						// the incomplete color spec, not to new attributes.
						break;
					}
				}
				else if (p == 48)
				{
					// bg color 256 / truecolor — same truncation guard as 38.
					if (i + 1 < l && pars[i + 1] == 2 && i + 4 < l)
					{
						i += 2;
						bg = terminal.MatchColor(
							pars[i] & 0xff,
							pars[i + 1] & 0xff,
							pars[i + 2] & 0xff);
						if (bg == -1)
							bg = 0x1ff;
						i += 2;
					}
					else if (i + 1 < l && pars[i + 1] == 5 && i + 2 < l)
					{
						i += 2;
						p = pars[i] & 0xff;
						bg = p;
					}
					else
					{
						break;
					}
				}
				else if (p == 100)
				{
					// reset fg/bg
					fg = (def >> 9) & 0x1ff;
					bg = def & 0x1ff;
				}
				else
				{
					terminal.Error("Unknown SGR attribute: %d.", p);
				}
			}
			terminal.CurAttr = ((int)flags << 18) | (fg << 9) | bg;
		}

		void ResetMode(int[] pars, string collect)
		{
			if (pars.Length == 0)
				return;

			if (pars.Length > 1)
			{
				for (var i = 0; i < pars.Length; i++)
					terminal.csiDECRESET(pars[i], "");


				return;
			}
			terminal.csiDECRESET(pars[0], collect);
		}

		void SetMode(int[] pars, string collect)
		{
			if (pars.Length == 0)
				return;

			if (pars.Length > 1)
			{
				for (var i = 0; i < pars.Length; i++)
					terminal.csiDECSET(pars[i], "");


				return;
			}
			terminal.csiDECSET(pars[0], collect);
		}


		// 
		// CSI Ps g  Tab Clear (TBC).
		//     Ps = 0  -> Clear Current Column (default).
		//     Ps = 3  -> Clear All.
		// Potentially:
		//   Ps = 2  -> Clear Stops on Line.
		//   http://vt100.net/annarbor/aaa-ug/section6.html
		// 
		void TabClear(int[] pars)
		{
			var p = pars.Length == 0 ? 0 : pars[0];
			var buffer = terminal.ActiveBuffer;
			if (p == 0)
				buffer.ClearStop(buffer.X);
			else if (p == 3)
				buffer.ClearTabStops();
		}

		//
		// CSI Ps ; Ps f
		//   Horizontal and Vertical Position [row;column] (default =
		//   [1,1]) (HVP).
		//
		void HVPosition(int[] pars)
		{
			int p = 1;
			int q = 1;
			if (pars.Length > 0)
			{
				p = Math.Max(pars[0], 1);
				if (pars.Length > 1)
					q = Math.Max(pars[1], 1);
			}
			var buffer = terminal.ActiveBuffer;
			buffer.Y = p - 1;
			if (buffer.Y >= terminal.Rows)
				buffer.Y = terminal.Rows - 1;

			buffer.X = q - 1;
			if (buffer.X >= terminal.Cols)
				buffer.X = terminal.Cols - 1;
		}

		// 
		// CSI Pm e  Vertical Position Relative (VPR)
		//   [rows] (default = [row+1,column])
		// reuse CSI Ps B ?
		// 
		void VPositionRelative(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);
			var buffer = terminal.ActiveBuffer;

			var newY = buffer.Y + p;

			if (newY >= terminal.Rows)
			{
				buffer.Y = terminal.Rows - 1;
			}
			else
				buffer.Y = newY;

			// If the end of the line is hit, prevent this action from wrapping around to the next line.
			if (buffer.X >= terminal.Cols)
				buffer.X--;
		}

		// 
		// CSI Pm d  Vertical Position Absolute (VPA)
		//   [row] (default = [1,column])
		// 
		void LinePosAbsolute(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);
			var buffer = terminal.ActiveBuffer;

			if (p - 1 >= terminal.Rows)
				buffer.Y = terminal.Rows - 1;
			else
				buffer.Y = p - 1;
		}

		// 
		// CSI Ps b  Repeat the preceding graphic character Ps times (REP).
		//
		void RepeatPrecedingCharacter(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);

			var buffer = terminal.ActiveBuffer;
			var row = buffer.YBase + buffer.Y;
			// CsSshClient vendor edit (0.1.27 fuzz crash-ee53a748...): hostile
			// scroll-region state must not drive the row index out of range; the
			// repeat no-ops instead of letting the parser index throw.
			if (row < 0 || row >= buffer.Lines.Length)
				return;
			var line = buffer.Lines[row];

			// CsSshClient vendor edit: upstream never advanced the cursor after
			// REP, so ncurses cursor-addressed writes (htop bars) landed one cell
			// left of where the app expected. Repeats must go through the same
			// wrap logic as Print — htop REPs past the right margin.

			// No preceding cell on this row → nothing to repeat (xterm no-op).
			if (buffer.X <= 0 || buffer.X >= terminal.Cols)
				return;
			if (line == null)
				return;

			// Cursor sits behind a wide glyph's zero-width spacer: the glyph to
			// repeat is one cell further left (same lookup as combining chars).
			var prev = buffer.X - 1;
			// CsSshClient vendor edit (0.1.27 fuzz crash-ee53a748...): hostile
			// wrap/margin state can park X past the row end -> line[prev] OOB.
			// No exception may escape the parser; nothing to repeat is the no-op.
			if (prev < 0 || prev >= line.Length)
				return;
			if (line[prev].Width == 0 && prev > 0)
				prev--;
			var cd = line[prev];

			if (cd.Width > 0)
			{
				var width = Math.Max(cd.Width, 1);
				var right = terminal.MarginMode ? buffer.MarginRight : terminal.Cols - 1;
				// CsSshClient vendor edit (0.1.5 fuzz finding slow-unit-86493672):
				// clamp to one screenful of cells. With wrap ON a hostile count
				// (CSI 880260040 b from 8 bytes) wrote ~1e8 cells + per-row
				// scrolls — amplification DoS. After a full region of repeats
				// every visible row holds the same glyph, so extra iterations
				// only churn scrollback; legit senders (htop bars) stay ≤ one row.
				p = Math.Min(p, Math.Max(terminal.Rows * terminal.Cols, 1));
				while (p-- != 0)
				{
					// autowrap (DECAWM), mirroring Print's overflow handling
					if (buffer.X + width - 1 > right)
					{
						if (!terminal.Wraparound)
						{
							// CsSshClient vendor edit (0.1.5 fuzz finding):
							// with wrap off the cursor pins at the margin and
							// further repeats overwrite the same cell — stop
							// instead of spinning p (up to 2^31) iterations.
							buffer.X = right;
							break;
						}

						buffer.X = terminal.MarginMode ? buffer.MarginLeft : 0;
						if (buffer.Y >= buffer.ScrollBottom)
						{
							terminal.Scroll(isWrapped: true);
						}
						else
						{
							buffer.Y++;
							// CsSshClient vendor edit (0.1.27 fuzz crash-ee53a748...):
							// guard the unwrapped-row index; hostile Y must not throw.
							if (buffer.Y >= 0 && buffer.Y < buffer.Lines.Length)
								buffer.Lines[buffer.Y].IsWrapped = true;
						}

						var nextRow = buffer.YBase + buffer.Y;
						if (nextRow < 0 || nextRow >= buffer.Lines.Length)
							break;
						line = buffer.Lines[nextRow];
					}

					// CsSshClient vendor edit (0.1.18 fuzz crash-03e8c9879):
					// REP wrote line[buffer.X++] without re-checking the cell was
					// in range; hostile wrap/margin state can park X past the line.
					// No exception may escape the parser; stop the repeat instead.
					if (buffer.X < 0 || buffer.X >= line.Length)
						break;

					line[buffer.X++] = cd;
					// wide glyph: zero-width spacer, same convention as Print
					for (var w = width; --w != 0;)
					{
						var spacer = cd;
						spacer.Width = 0;
						// CsSshClient vendor edit (0.1.27 fuzz crash-ee53a748...): the
						// main-cell guard above did not cover the wide-glyph spacer write;
						// after writing the last cell X sits at line.Length -> OOB. No
						// exception may escape the parser; stop the repeat instead.
						if (buffer.X < 0 || buffer.X >= line.Length)
							break;
						line[buffer.X++] = spacer;
					}
				}
			}

			// REP dirties the row exactly like a normal print (upstream FIXME).
			terminal.UpdateRange(buffer.Y);
		}

		//
		//CSI Pm a  Character Position Relative
		//  [columns] (default = [row,col+1]) (HPR)
		//reuse CSI Ps C ?
		//
		void HPositionRelative(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);
			var buffer = terminal.ActiveBuffer;

			buffer.X += p;
			if (buffer.X >= terminal.Cols)
				buffer.X = terminal.Cols - 1;
		}

		// 
		// CSI Pm `  Character Position Absolute
		//   [column] (default = [row,1]) (HPA).
		// 
		void CharPosAbsolute(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);
			var buffer = terminal.ActiveBuffer;

			buffer.X = p - 1;
			if (buffer.X >= terminal.Cols)
				buffer.X = terminal.Cols - 1;
		}

		// 
		// CSI Ps X
		// Erase Ps Character(s) (default = 1) (ECH).
		// 
		void EraseChars(int[] pars)
		{
			var p = Math.Max(pars.Length == 0 ? 1 : pars[0], 1);

			var buffer = terminal.ActiveBuffer;
			buffer.Lines[buffer.Y + buffer.YBase].ReplaceCells(
				  buffer.X,
				  buffer.X + p,
				new CharData(terminal.EraseAttr()));
		}

		// 
		// CSI Ps T  Scroll down Ps lines (default = 1) (SD).
		// 
		void ScrollDown(int[] pars)
		{
			// CsSshClient vendor edit (0.1.5 fuzz finding slow-unit-2dbbd3e9):
			// clamp the count to the scroll-region height. Scrolling >= region
			// height leaves every line blank regardless of count, so the huge
			// per-line splice loop (10M+ iterations on hostile CSI ?...S) was
			// pure waste — a denial-of-service hang, not semantics.
			var buffer = terminal.ActiveBuffer;
			var region = buffer.ScrollBottom - buffer.ScrollTop + 1;
			var p = Math.Min(Math.Max(pars.Length == 0 ? 1 : pars[0], 1), Math.Max(region, 1));

			while (p-- != 0)
			{
				buffer.Lines.Splice(buffer.YBase + buffer.ScrollBottom, 1);
				buffer.Lines.Splice(buffer.YBase + buffer.ScrollBottom, 0, buffer.GetBlankLine(CharData.DefaultAttr));
			}
			// this.maxRange();
			terminal.UpdateRange(buffer.ScrollTop);
			terminal.UpdateRange(buffer.ScrollBottom);

		}

		// 
		// CSI Ps S  Scroll up Ps lines (default = 1) (SU).
		// 
		void ScrollUp(int[] pars)
		{
			// Same clamp as ScrollDown (0.1.5 fuzz finding): count beyond the
			// region height is equivalent to a full-region scroll.
			var buffer = terminal.ActiveBuffer;
			var region = buffer.ScrollBottom - buffer.ScrollTop + 1;
			var p = Math.Min(Math.Max(pars.Length == 0 ? 1 : pars[0], 1), Math.Max(region, 1));

			while (p-- != 0)
			{
				buffer.Lines.Splice(buffer.YBase + buffer.ScrollTop, 1);
				buffer.Lines.Splice(buffer.YBase + buffer.ScrollBottom, 0, buffer.GetBlankLine(CharData.DefaultAttr));
			}
			// this.maxRange();
			terminal.UpdateRange(buffer.ScrollTop);
			terminal.UpdateRange(buffer.ScrollBottom);
		}

		// 
		// CSI Ps M
		// Delete Ps Line(s) (default = 1) (DL).
		// 
		void DeleteLines(int[] pars)
		{
			var buffer = terminal.ActiveBuffer;
			var row = buffer.Y + buffer.YBase;
			// Same clamp as InsertLines (0.1.5 fuzz finding): deleting more
			// than the rows below the cursor just blanks them all.
			var p = Math.Min(Math.Max(pars.Length == 0 ? 1 : pars[0], 1),
				Math.Max(buffer.ScrollBottom - buffer.Y + 1, 1));
			int j;
			j = terminal.Rows - 1 - buffer.ScrollBottom;
			j = terminal.Rows - 1 + buffer.YBase - j;
			var eraseAttr = terminal.EraseAttr();
			while (p-- != 0)
			{
				// test: echo -e '\e[44m\e[1M\e[0m'
				// blankLine(true) - xterm/linux behavior
				buffer.Lines.Splice(row, 1);
				buffer.Lines.Splice(j, 0, buffer.GetBlankLine(eraseAttr));
			}

			// this.maxRange();
			terminal.UpdateRange(buffer.Y);
			terminal.UpdateRange(buffer.ScrollBottom);

		}

		// 
		// CSI Ps K  Erase in Line (EL).
		//     Ps = 0  -> Erase to Right (default).
		//     Ps = 1  -> Erase to Left.
		//     Ps = 2  -> Erase All.
		// CSI ? Ps K
		//   Erase in Line (DECSEL).
		//     Ps = 0  -> Selective Erase to Right (default).
		//     Ps = 1  -> Selective Erase to Left.
		//     Ps = 2  -> Selective Erase All.
		// 
		void EraseInLine(int[] pars)
		{
			terminal.Diagnostics.CountEraseInLine();
			var p = pars.Length == 0 ? 0 : pars[0];
			var buffer = terminal.ActiveBuffer;
			// Pending-wrap is not a real cell; erase operates on the last column.
			buffer.ClampPendingWrap();
			switch (p)
			{
				case 0:
					EraseInBufferLine(buffer.Y, buffer.X, terminal.Cols);
					break;
				case 1:
					EraseInBufferLine(buffer.Y, 0, buffer.X + 1);
					break;
				case 2:
					EraseInBufferLine(buffer.Y, 0, terminal.Cols);
					break;
			}
			terminal.UpdateRange(buffer.Y);
		}

		// 
		// CSI Ps J  Erase in Display (ED).
		//     Ps = 0  -> Erase Below (default).
		//     Ps = 1  -> Erase Above.
		//     Ps = 2  -> Erase All.
		//     Ps = 3  -> Erase Saved Lines (xterm).
		// CSI ? Ps J
		//   Erase in Display (DECSED).
		//     Ps = 0  -> Selective Erase Below (default).
		//     Ps = 1  -> Selective Erase Above.
		//     Ps = 2  -> Selective Erase All.
		// 
		void EraseInDisplay(int[] pars)
		{
			terminal.Diagnostics.CountEraseInDisplay();
			var p = pars.Length == 0 ? 0 : pars[0];
			var buffer = terminal.ActiveBuffer;
			// Pending-wrap is not a real cell; erase operates on the last column.
			buffer.ClampPendingWrap();
			int j;
			switch (p)
			{
				case 0:
					j = buffer.Y;
					terminal.UpdateRange(j);
					EraseInBufferLine(j++, buffer.X, terminal.Cols, buffer.X == 0);
					for (; j < terminal.Rows; j++)
					{
						ResetBufferLine(j);
					}
					terminal.UpdateRange(j - 1);
					break;
				case 1:
					j = buffer.Y;
					terminal.UpdateRange(j);
					// Deleted front part of line and everything before. This line will no longer be wrapped.
					EraseInBufferLine(j, 0, buffer.X + 1, true);
					// CsSshClient vendor edit (0.1.7 fuzz finding crash-8025eb2c):
					// j+1 is past the grid when the cursor sits on the last row
					// (CSI 1J at the bottom) — guard before touching the next line.
					if (buffer.X + 1 >= terminal.Cols && j + 1 < terminal.Rows)
					{
						// Deleted entire previous line. This next line can no longer be wrapped.
						buffer.Lines[j + 1].IsWrapped = false;
					}
					while (j-- != 0)
					{
						ResetBufferLine(j);
					}
					terminal.UpdateRange(0);
					break;
				case 2:
					j = terminal.Rows;
					terminal.UpdateRange(j - 1);
					while (j-- != 0)
					{
						ResetBufferLine(j);
					}
					terminal.UpdateRange(0);
					break;
				case 3:
					// Clear scrollback (everything not in viewport)
					var scrollBackSize = buffer.Lines.Length - terminal.Rows;
					if (scrollBackSize > 0)
					{
						buffer.Lines.TrimStart(scrollBackSize);
						buffer.YBase = Math.Max(buffer.YBase - scrollBackSize, 0);
						buffer.YDisp = Math.Max(buffer.YDisp - scrollBackSize, 0);
					}
					break;

			}
		}

		// 
		// CSI Ps I
		//   Cursor Forward Tabulation Ps tab stops (default = 1) (CHT).
		// 
		void CursorForwardTab(int[] pars)
		{
			var buffer = terminal.ActiveBuffer;
			// CsSshClient vendor edit (0.1.5 fuzz finding timeout-fb15e58f):
			// clamp the tab count to the column count — there are at most Cols
			// tab stops, after which NextTabStop pins at the margin; a hostile
			// CSI 9999999999082953610 I spun the loop ~2e9 times (DoS).
			int param = Math.Min(Math.Max(pars.Length > 0 ? pars[0] : 1, 1), buffer.Cols);
			while (param-- != 0)
				buffer.X = buffer.NextTabStop();
		}

		// 
		// CSI Ps F
		// Cursor Preceding Line Ps Times (default = 1) (CNL).
		// reuse CSI Ps A ?
		// 
		void CursorPrecedingLine(int[] pars)
		{
			int param = Math.Max(pars.Length > 0 ? pars[0] : 1, 1);
			var buffer = terminal.ActiveBuffer;

			buffer.Y -= param;
			var newY = buffer.Y - param;
			if (newY < 0)
				buffer.Y = 0;
			else
				buffer.Y = newY;
			buffer.X = 0;
		}

		// 
		// CSI Ps E
		// Cursor Next Line Ps Times (default = 1) (CNL).
		// same as CSI Ps B?
		// 
		void CursorNextLine(int[] pars)
		{
			int param = Math.Max(pars.Length > 0 ? pars[0] : 1, 1);
			var buffer = terminal.ActiveBuffer;

			var newY = buffer.Y + param;

			if (newY >= terminal.Rows)
				buffer.Y = terminal.Rows - 1;
			else
				buffer.Y = newY;

			buffer.X = 0;
		}

		//
		// CSI Ps @
		// Insert Ps (Blank) Character(s) (default = 1) (ICH).
		//
		void InsertChars(int[] pars)
		{
			terminal.RestrictCursor();
			var buffer = terminal.ActiveBuffer;
			var cd = new CharData(terminal.EraseAttr());

			buffer.Lines[buffer.Y + buffer.YBase].InsertCells(
				buffer.X,
				pars.Length > 0 ? Math.Max(pars[0], 1) : 1,
				rightMargin: terminal.MarginMode ? buffer.MarginRight : buffer.Cols - 1,
				cd);

			terminal.UpdateRange(buffer.Y);
		}

		void PrintStateReset()
		{
			readingBuffer.Reset();
		}

		unsafe void Print(byte* data, int start, int end)
		{
			readingBuffer.Prepare(data, start, end - start);

			var buffer = terminal.ActiveBuffer;
			var charset = terminal.Charset;
			var screenReaderMode = terminal.Options.ScreenReaderMode;
			var cols = terminal.Cols;
			var wrapAroundMode = terminal.Wraparound;
			var insertMode = terminal.InsertMode;
			var curAttr = terminal.CurAttr;
			// 0.1.8: DECSCA protection bit applied to newly written cells.
			if (terminal.ProtectMode)
			{
				curAttr |= 0x04000000;
			}
			var bufferRow = buffer.Lines[buffer.Y + buffer.YBase];

			// CsSshClient vendor edit (0.1.18 fuzz crash-a0e136db): hostile
			// state can leave the line slot null (unfilled/trimmed buffer) -> NRE
			// on the deref below. Substitute a blank line; no exception may escape
			// the parser.
			if (bufferRow == null)
			{
				bufferRow = buffer.GetBlankLine(CharData.DefaultAttr, true);
				buffer.Lines[buffer.Y + buffer.YBase] = bufferRow;
			}

			// CsSshClient vendor edit (0.1.7 fuzz finding crash-1423cf8f):
			// hostile CSI can park X past the row (DECCOLM shrink) OR negative;
			// clamp before printing. Also re-clamp per glyph below when the
			// effective right margin is narrower than the line (stale MarginRight).
			// Allow X == bufferRow.Length only as a legitimate DECAWM pending-wrap
			// position (cursor advanced past last column after printing there).
			if (buffer.X < 0) buffer.X = 0;
			if (bufferRow.Length > 0)
			{
				var maxStartX = wrapAroundMode ? bufferRow.Length : bufferRow.Length - 1;
				if (buffer.X > maxStartX)
					buffer.X = bufferRow.Length - 1;
			}
			if (buffer.Y < 0 || buffer.Y >= buffer.Rows)
			{
				buffer.Y = Math.Min(buffer.Rows - 1, Math.Max(0, buffer.Y));
				bufferRow = buffer.Lines[buffer.Y + buffer.YBase];
			}

			terminal.UpdateRange(buffer.Y);

			// CsSshClient vendor edit: bytes pulled from the reading buffer but
			// not yet consumed as glyph payload (a non-continuation that interrupted
			// a multi-byte sequence, plus any continuations already read). Drained
			// before the reading buffer so nothing is dropped or reordered.
			// A replacement char emitted for a truncated lead is NOT written here;
			// it is printed inline before the requeued bytes (upstream order).
			var pending = new Queue<byte>();

			while (pending.Count > 0 || readingBuffer.HasNext())
			{
				int code;
				byte bufferValue = pending.Count > 0 ? pending.Dequeue() : readingBuffer.GetNext();
				var n = RuneExt.ExpectedSizeFromFirstByte(bufferValue);
				if (n == -1)
				{
					// Invalid UTF-8 sequence, client sent us some junk, happens if we run with the wrong locale set
					// for example if LANG=en
					// CsSshClient vendor edit: raw 0x80-0x9f bytes are invalid
					// UTF-8 (stray continuations / would-be C1). A codepoint
					// decoder (xterm.js) emits U+FFFD, never a control — upstream
					// passed the raw value through, and ConsoleWidth(C1)=0 made
					// it a combining char that OVERWROTE the previous glyph
					// (rig urandom-fuzz: 0x98 merged into 0x9E, eating marker text).
					code = bufferValue >= 0x80 && bufferValue <= 0x9f ? 0xfffd : (int)((uint)bufferValue);
				}
				else if (n == 1)
				{
					code = bufferValue;
				}
				else
				{
					// CsSshClient vendor edit: validate continuations before
					// consuming. Upstream blindly grabbed n-1 bytes, so a lead
					// followed by a control char (e.g. 0xC4 0x0D in random data)
					// swallowed the CR into a bogus U+FFFD and misaligned
					// subsequent text (rig urandom-fuzz FUZZ_OK marker corruption).
					// xterm.js decodes codepoints, never control bytes.
					if (pending.Count + readingBuffer.BytesLeft() < n - 1)
					{
						// Split UTF-8 across Feeds: put the lead back untouched
						// (upstream behavior) and wait for the remaining bytes.
						readingBuffer.Putback(bufferValue);
						return;
					}
					var x = new byte[n];
					x[0] = bufferValue;
					int got = 1;
					while (got < n)
					{
						// Precheck guarantees enough bytes; pending drains first
						// because those bytes precede the reading buffer in stream order.
						byte next = pending.Count > 0 ? pending.Dequeue() : readingBuffer.GetNext();
						if (next < 0x80 || next > 0xbf)
						{
							// Not a continuation: re-queue it and any continuations
							// already gathered (in order) for reprocessing; the
							// truncated lead becomes a replacement char.
							for (int k = 1; k < got; k++)
								pending.Enqueue(x[k]);
							pending.Enqueue(next);
							break;
						}
						x[got++] = next;
					}
					if (got < n)
					{
						code = 0xfffd;
					}
					else
					{
						(var r, var size) = Rune.DecodeRune(x);
						code = (int)(uint)r;
					}
				}

				// MIGUEL-TODO: I suspect this needs to be a stirng in C# to cope with Grapheme clusters
				var ch = code;

				// calculate print space
				// expensive call, therefore we save width in line buffer

				// CsSshClient vendor edit: upstream hardcoded width 1 ("until we get
				// a fixed NStack"); the vendored wcwidth table (RuneHelper.ConsoleWidth)
				// is correct for CJK/combining marks, so use it. `code` is the fully
				// decoded codepoint here (the upstream TODO about single bytes is stale).
				var chWidth = ((uint)code).ConsoleWidth();

				// get charset replacement character
				// charset are only defined for ASCII, therefore we only
				// search for an replacement char if code < 127
				if (code < 127 && charset != null)
				{

					// MIGUEL-FIXME - this is broken for dutch cahrset that returns two letters "ij", need to figure out what to do
					if (charset.TryGetValue((byte)code, out var str))
					{
						ch = str[0];
						code = ch;
					}
				}
				if (screenReaderMode)
					terminal.EmitChar(ch);

				// insert combining char at last cursor position
				// FIXME: needs handling after cursor jumps
				// buffer.x should never be 0 for a combining char
				// since they always follow a cell consuming char
				// therefore we can test for buffer.x to avoid overflow left
				if (chWidth == 0 && buffer.X > 0)
				{
					// MIGUEL TODO: in the original code the getter might return a null value
					// does this mean that JS returns null for out of bounsd?
					if (buffer.X >= 1 && buffer.X < bufferRow.Length)
					{
						var chMinusOne = bufferRow[buffer.X - 1];
						if (chMinusOne.Width == 0)
						{
							// found empty cell after fullwidth, need to go 2 cells back
							// it is save to step 2 cells back here
							// since an empty cell is only set by fullwidth chars
							if (buffer.X >= 2)
							{
								// Combining mark after a wide char: keep base cell intact.
								// Single-Rune cell model cannot store grapheme clusters; do not
								// corrupt the base codepoint by adding the combining scalar.
							}
						}
						else
						{
							// Combining mark: keep base cell intact.
							// Single-Rune cell model cannot store grapheme clusters; do not
							// corrupt the base codepoint by adding the combining scalar.
						}
					}
					continue;
				}

				// goto next line if ch would overflow
				// TODO: needs a global min terminal width of 2
				// FIXME: additionally ensure chWidth fits into a line
				//   -->  maybe forbid cols<xy at higher level as it would
				//        introduce a bad runtime penalty here
				var right = terminal.MarginMode ? buffer.MarginRight : cols - 1;
				// CsSshClient vendor edit (0.1.7 fuzz hardening): the effective
				// right edge can never exceed the actual row length (DECCOLM
				// shrink leaves stale MarginRight/Cols references).
				if (right > bufferRow.Length - 1)
					right = bufferRow.Length - 1;
				// Stale cursor beyond the (narrower) margin: pull it back so the
				// write below cannot index out of bounds. Allow X == right + 1 only as
				// a legitimate DECAWM pending-wrap position.
				int maxLoopX = wrapAroundMode ? right + 1 : right;
				if (buffer.X > maxLoopX)
					buffer.X = right;
				if (buffer.X + chWidth - 1 > right)
				{
					// autowrap - DECAWM
					// automatically wraps to the beginning of the next line
					if (wrapAroundMode)
					{
						buffer.X = terminal.MarginMode ? buffer.MarginLeft : 0;

						if (buffer.Y >= buffer.ScrollBottom)
						{
							terminal.Scroll(isWrapped: true);
						}
						else
						{
							// The line already exists (eg. the initial viewport), mark it as a
							// wrapped line
							buffer.Lines[++buffer.Y].IsWrapped = true;
						}

						// row changed, get it again
						bufferRow = buffer.Lines[buffer.Y + buffer.YBase];
					}
					else
					{
						if (chWidth == 2)
						{
							// FIXME: check for xterm behavior
							// What to do here? We got a wide char that does not fit into last cell
							continue;
						}

						buffer.X = right;
					}
				}

				// CsSshClient vendor edit (0.1.7 fuzz hardening): final write
				// guard — spacer cells (wide glyphs) must also fit the actual row.
				if (buffer.X + chWidth > bufferRow.Length)
				{
					continue;
				}

				var empty = CharData.Null;
				empty.Attribute = curAttr;
				// insert mode: move characters to right
				if (insertMode)
				{
					// right shift cells according to the width
					bufferRow.InsertCells(buffer.X, chWidth, right, empty);
					// test last cell - since the last cell has only room for
					// a halfwidth char any fullwidth shifted there is lost
					// and will be set to eraseChar
					// CsSshClient vendor edit (0.1.7): use the row's real last
					// cell — cols can exceed the row after a DECCOLM shrink.
					var lastCell = bufferRow[bufferRow.Length - 1];
					if (lastCell.Width == 2)
						bufferRow[bufferRow.Length - 1] = empty;

				}

				// write current char to buffer and advance cursor
				var charData = new CharData(curAttr, (uint)code, chWidth, ch);
				if (buffer.X < 0 || buffer.X >= bufferRow.Length)
				{
					// CsSshClient vendor edit (0.1.7 fuzz finding crash-1423cf8f):
					// defensive guard — X must already be clamped above, but a
					// hostile InsertCells/Resize can still desync mid-loop.
					continue;
				}
				bufferRow[buffer.X++] = charData;

				// fullwidth char - also set next cell to placeholder stub and advance cursor
				// for graphemes bigger than fullwidth we can simply loop to zero
				// we already made sure above, that buffer.x + chWidth will not overflow right
				if (chWidth > 0)
				{
					while (--chWidth != 0)
					{
						// CsSshClient vendor edit: spacer cells must be Width=0 (xterm.js
						// convention) so renderers can skip them; CharData.Null defaults to 1.
						var spacer = empty;
						spacer.Width = 0;
						bufferRow[buffer.X++] = spacer;
					}
				}
			}
			terminal.UpdateRange(buffer.Y);
			readingBuffer.Done();
		}
	}
}
