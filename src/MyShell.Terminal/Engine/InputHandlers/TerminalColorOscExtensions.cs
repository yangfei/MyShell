#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
using System.Globalization;
using System.Text;

namespace XtermSharp.Net
{
	/// <summary>
	/// CsSshClient vendor edit (0.1.7): color &amp; clipboard OSC support.
	/// OSC 4/104 (palette), 10/11/12 + 110/111/112 (default fg/bg/cursor),
	/// 52 (security-gated clipboard). Supersedes the 0.1.1 "silent no-op"
	/// contract for these ids. All parsing is hostile-input safe: malformed
	/// specs are skipped, pair counts are capped (0.1.5 count-amplification
	/// lesson), payloads are length-bounded, nothing throws into the parser.
	/// </summary>
	internal static class TerminalColorOscExtensions
	{
		// Cap per-sequence pair/index count: a hostile OSC 4 with 100k pairs
		// would hold the parser lock for seconds (same DoS class as CSI counts).
		const int MaxPairs = 256;

		// OSC 52 caps: ~1 MiB decoded (base64 inflates 4/3), strict decode.
		const int MaxBase64Chars = 1_400_000;
		const int MaxDecodedBytes = 1_048_576;

		/// <summary>
		/// OSC 4 ; idx ; spec [; idx ; spec]... — set palette entries; "?"
		/// queries report the current color. Multiple pairs per sequence.
		/// </summary>
		internal static void OscSetPalette(this Terminal terminal, string data)
		{
			var parts = data.Split(';');
			for (var i = 0; i + 1 < parts.Length && i / 2 < MaxPairs; i += 2)
			{
				if (!TryParseIndex(parts[i], out var index))
					return; // malformed index: stop (rest of the sequence is untrustworthy)

				var spec = parts[i + 1];
				if (spec == "?")
				{
					// Query: report as 16-bit-per-channel rgb (xterm format).
					var c = terminal.Palette[index];
					terminal.SendResponse($"{terminal.ControlCodes.OSC}4;{index};{FormatColor16(c)}{terminal.ControlCodes.ST}");
				}
				else if (TryParseColorSpec(spec, out var color))
				{
					terminal.SetPaletteColor(index, color);
				}
				// else: malformed spec — skip this pair silently (never abort the parser).
			}
		}

		/// <summary>
		/// OSC 104 [; idx [; idx]...] — reset listed palette entries, or the
		/// whole palette when parameterless.
		/// </summary>
		internal static void OscResetPalette(this Terminal terminal, string data)
		{
			if (data.Length == 0)
			{
				terminal.ResetPalette(); // parameterless: reset all
				return;
			}

			var parts = data.Split(';');
			var count = Math.Min(parts.Length, MaxPairs);
			for (var i = 0; i < count; i++)
			{
				if (TryParseIndex(parts[i], out var index))
					terminal.ResetPalette(index);
			}
		}

		/// <summary>
		/// OSC 10/11/12 ; spec [; id ; spec]... — set default fg/bg/cursor
		/// colors; "?" queries report the effective color. Continuation pairs
		/// may target any of 10/11/12 (xterm allows chaining).
		/// </summary>
		internal static void OscSetSpecialColor(this Terminal terminal, int oscId, string data)
		{
			if (data.Length == 0)
				return; // parameterless OSC 10/11/12 is a no-op (reset uses 110/111/112)

			var parts = data.Split(';');
			// The parser strips the leading id, so parts[0] is the SPEC for
			// oscId itself (unlike OSC 4 where pairs start at parts[0]).
			ApplySpecial(terminal, oscId, parts[0]);

			// Continuation pairs "id;spec" may target any of 10/11/12.
			for (var i = 1; i + 1 < parts.Length && (i - 1) / 2 < MaxPairs; i += 2)
			{
				if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
					|| id < 10 || id > 12)
					return; // malformed continuation: rest is untrustworthy
				ApplySpecial(terminal, id, parts[i + 1]);
			}
		}

		/// <summary>Applies one special-color spec ("?" query or color set) for id 10/11/12.</summary>
		static void ApplySpecial(Terminal terminal, int id, string spec)
		{
			if (spec == "?")
			{
				var c = GetSpecialColor(terminal, id);
				terminal.SendResponse($"{terminal.ControlCodes.OSC}{id};{FormatColor16(c)}{terminal.ControlCodes.ST}");
			}
			else if (TryParseColorSpec(spec, out var color))
			{
				terminal.SetSpecialColor(id, color);
			}
			// else: malformed spec — skip silently (never abort the parser).
		}

		/// <summary>OSC 110/111/112 — reset the matching override to the theme default.</summary>
		internal static void OscResetSpecialColor(this Terminal terminal, int oscId, string data)
		{
			// Args are ignored per xterm; SetSpecialColor maps 110/111/112 → null.
			terminal.SetSpecialColor(oscId, null);
		}

		/// <summary>
		/// OSC 52 ; selection ; base64|? — clipboard set/query. Engine never
		/// touches the system clipboard (parser thread): raises events the
		/// bridge routes to the UI thread. Gates: write default DENY, read
		/// default ALLOW (TerminalOptions). Denials log ONE diagnostic line.
		/// </summary>
		internal static void OscClipboard(this Terminal terminal, string data)
		{
			var sep = data.IndexOf(';');
			if (sep < 0)
				return; // malformed: no payload field

			var selection = data.Substring(0, sep);
			var payload = data.Substring(sep + 1);

			// Selection targets c (clipboard) / p (primary) / q,s,0-7 (cut buffers):
			// all map to the single system clipboard on Windows. Empty → c.
			if (selection.Length == 0)
				selection = "c";
			foreach (var ch in selection)
			{
				if (ch != 'c' && ch != 'p' && ch != 'q' && ch != 's' && (ch < '0' || ch > '7'))
					return; // unknown selection: ignore the whole request
			}

			if (payload == "?")
			{
				// Query: host reads the clipboard and answers asynchronously.
				if (!terminal.Options.AllowOsc52Read)
				{
					terminal.Log("OSC 52 clipboard read denied (AllowOsc52Read=false)");
					// Empty-payload response so waiting apps don't hang.
					terminal.SendResponse($"{terminal.ControlCodes.OSC}52;{selection};{terminal.ControlCodes.ST}");
					return;
				}
				terminal.RaiseClipboardQuery(selection);
				return;
			}

			if (!terminal.Options.AllowOsc52Write)
			{
				// Security gate (PuTTY-style): never silent — one diagnostic line.
				terminal.Log("OSC 52 clipboard write denied (AllowOsc52Write=false)");
				return;
			}

			// Hostile-input caps BEFORE decoding (0.1.5 lesson: bound the work).
			if (payload.Length > MaxBase64Chars)
			{
				terminal.Log($"OSC 52 write ignored: payload {payload.Length} chars exceeds cap");
				return;
			}

			var decoded = new byte[(payload.Length / 4 + 1) * 3];
			if (!Convert.TryFromBase64String(payload, decoded, out var written) || written > MaxDecodedBytes)
			{
				terminal.Log("OSC 52 write ignored: invalid base64 or decoded size over cap");
				return;
			}

			// Strict UTF-8: invalid sequences must not reach the clipboard as U+FFFD soup.
			string text;
			try
			{
				text = new UTF8Encoding(false, true).GetString(decoded, 0, written);
			}
			catch (DecoderFallbackException)
			{
				terminal.Log("OSC 52 write ignored: payload is not valid UTF-8");
				return;
			}

			terminal.RaiseClipboardWrite(text);
		}

		/// <summary>Effective special color for queries (override or theme default).</summary>
		static Color GetSpecialColor(Terminal terminal, int oscId)
		{
			switch (oscId)
			{
				case 10: return terminal.ForegroundOverride ?? Color.DefaultForeground;
				case 11: return terminal.BackgroundOverride ?? Color.DefaultBackground;
				default: return terminal.CursorOverride ?? Color.DefaultForeground;
			}
		}

		/// <summary>Formats a color as xterm query response "rgb:RRRR/GGGG/BBBB" (16-bit channels).</summary>
		internal static string FormatColor16(Color c)
			=> $"rgb:{c.Red * 257:x4}/{c.Green * 257:x4}/{c.Blue * 257:x4}";

		/// <summary>Parses a palette index (0–255, strict digits).</summary>
		static bool TryParseIndex(string s, out int index)
		{
			index = 0;
			return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out index)
				&& index >= 0 && index < 256;
		}

		/// <summary>
		/// Parses an X color spec: "rgb:R/G/B" (1–4 hex digits per channel,
		/// scaled to 8 bit) or "#RGB"/"#RRGGBB"/"#RRRRGGGGBBBB". X11 names are
		/// not supported (documented gap). Malformed → false, never throws.
		/// </summary>
		internal static bool TryParseColorSpec(string spec, out Color color)
		{
			color = null;
			if (spec.StartsWith("rgb:", StringComparison.Ordinal))
			{
				var channels = spec.Substring(4).Split('/');
				if (channels.Length != 3)
					return false;
				var values = new byte[3];
				for (var i = 0; i < 3; i++)
				{
					if (!TryParseHexChannel(channels[i], out values[i]))
						return false;
				}
				color = new Color(values[0], values[1], values[2]);
				return true;
			}

			if (spec.Length > 1 && spec[0] == '#')
			{
				var hex = spec.Substring(1);
				int digits;
				switch (hex.Length)
				{
					case 3: digits = 1; break;
					case 6: digits = 2; break;
					case 12: digits = 4; break;
					default: return false;
				}
				var values = new byte[3];
				for (var i = 0; i < 3; i++)
				{
					if (!TryParseHexChannel(hex.Substring(i * digits, digits), out values[i]))
						return false;
				}
				color = new Color(values[0], values[1], values[2]);
				return true;
			}

			return false; // X11 names / unknown forms: unsupported, skip silently
		}

		/// <summary>Parses 1–4 hex digits as a channel, scaled to 8 bit (xterm semantics).</summary>
		static bool TryParseHexChannel(string s, out byte value)
		{
			value = 0;
			if (s.Length < 1 || s.Length > 4)
				return false;
			if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
				return false;
			// Scale by digit count: F→FF, FF→FF, FFF→FF (take high byte of 16-bit expansion).
			value = s.Length switch
			{
				1 => (byte)(v * 17),
				2 => (byte)v,
				3 => (byte)((v * 4096 / 15) >> 8),
				_ => (byte)(v >> 8)
			};
			return true;
		}
	}
}
