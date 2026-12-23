#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
//
// This could use an audit for the use of Rune when dealing with "code" values,
// in particular in Execute code paths
//
using System;
using System.Collections.Generic;
using System.Linq;
using NStack;

namespace XtermSharp.Net
{

    internal interface IDcsHandler
    {
        void Hook(string collect, int[] parameters, int flag);
        unsafe void Put(byte* data, int start, int end);
        void Unhook();
    }

    // Dummy DCS Handler as defaulta fallback
    class DcsDummy : IDcsHandler
    {
        public void Hook(string collect, int[] parameters, int flag) { }
        public unsafe void Put(byte* data, int start, int end) { }
        public void Unhook() { }
    }

    internal enum ParserState
    {
        Invalid = -1,
        Ground = 0,
        Escape,
        EscapeIntermediate,
        CsiEntry,
        CsiParam,
        CsiIntermediate,
        CsiIgnore,
        SosPmApcString,
        OscString,
        DcsEntry,
        DcsParam,
        DcsIgnore,
        DcsIntermediate,
        DcsPassthrough
    }

    internal class ParsingState
    {
        /// <summary>
        /// Position in Parse String
        /// </summary>
        public int Position;
        /// <summary>
        /// Actual character code
        /// </summary>
        public int Code;
        /// <summary>
        /// Current Parser State
        /// </summary>
        public ParserState CurrentState;
        /// <summary>
        /// Print buffer start index (-1 for not set)
        /// </summary>
        public int Print;
        /// <summary>
        ///  Buffer start index (-1 for not set)
        /// </summary>
        public int Dcs;
        /// <summary>
        /// Osc string buffer
        /// </summary>
        public string Osc;
        /// <summary>
        /// Collect buffer with intermediate characters
        /// </summary>
        public string Collect;
        /// <summary>
        /// Parameters buffer
        /// </summary>
        public int[] Parameters;
        // should abort (default: false)
        public bool Abort;

    }

    //
    // EscapeSequenceParser.
    // This class implements the ANSI/DEC compatible parser described by
    // Paul Williams (https://vt100.net/emu/dec_ansi_parser).
    // To implement custom ANSI compliant escape sequences it is not needed to
    // alter this parser, instead consider registering a custom handler.
    // For non ANSI compliant sequences change the transition table with
    // the optional `transitions` contructor argument and
    // reimplement the `parse` method.
    // NOTE: The parameter element notation is currently not supported.
    // TODO: implement error recovery hook via error handler return values
    // 
    internal class EscapeSequenceParser : IDisposable
    {


        enum ParserAction
        {
            Ignore,
            Error,
            Print,
            Execute,
            OscStart,
            OscPut,
            OscEnd,
            CsiDispatch,
            Param,
            Collect,
            EscDispatch,
            Clear,
            DcsHook,
            DcsPut,
            DcsUnhook
        }

        class TransitionTable
        {
            // data is packed like this:
            // currentState << 8 | characterCode  -->  action << 4 | nextState
            byte[] table;

            public TransitionTable(int length)
            {
                table = new byte[length];
            }

            public void Add(int code, ParserState state, ParserAction action, ParserState next = ParserState.Invalid)
            {
                table[(int)state << 8 | code] = (byte)((int)action << 4 | (int)(next == ParserState.Invalid ? state : next));
            }

            public void Add(int[] codes, ParserState state, ParserAction action, ParserState next = ParserState.Invalid)
            {
                foreach (var c in codes)
                    Add(c, state, action, next);
            }

            public byte this[int idx]
            {
                get => table[idx];
            }
        }
        static int[] PRINTABLES = r(0x20, 0x7f);
        // CsSshClient vendor edit (0.1.5 fuzz finding): EXECUTABLES must
        // EXCLUDE CAN (0x18) and SUB (0x1a) — the "anywhere" rules abort the
        // active sequence on those bytes. Upstream xterm.js uses 0x00-0x17 +
        // 0x19 + 0x1c-0x1f; the vendored range 0x00-0x18 wrongly included CAN,
        // so DcsPassthrough's DcsPut rule swallowed CAN as payload and a
        // pending DCS could never be cancelled (stale handler → duplicate
        // DECRPSS replies on the next request). EM (0x19) is executable.
        static int[] EXECUTABLES = r(0x00, 0x18).Concat(new[] { 0x19 }).Concat(r(0x1c, 0x20)).ToArray();

        static int[] r(int low, int high)
        {
            var c = high - low;
            var arr = new int[c];
            while (c-- > 0)
                arr[c] = --high;
            return arr;
        }

        static ParserState[] r(ParserState low, ParserState high)
        {
            var c = high - low;
            var arr = new ParserState[c];
            while (c-- > 0)
                arr[c] = --high;
            return arr;
        }

        const int NonAsciiPrintable = 0xa0;

        // CsSshClient vendor edit (UTF-8-mode C1 semantics): raw single bytes
        // 0x80-0x9f are NEVER C1 controls in this parser. xterm.js parses decoded
        // UTF-32 codepoints: a raw 0x80-0x9f byte is either a UTF-8 continuation
        // (glyph payload, e.g. box drawing U+250C = E2 94 8C) or invalid UTF-8
        // (replacement char) — never a control. Genuine C1 controls arrive as
        // decoded codepoints (C2 80..C2 9F), which the Print path handles.
        // Treating raw bytes as C1 let random-stream 0x98/0x9E open SOS/PM/APC
        // strings that swallowed subsequent shell output (rig urandom-fuzz
        // FUZZ_OK marker loss, both after junk leads AND standalone after ASCII).
        // The table's raw-C1 "anywhere" rules are therefore unreachable; the
        // lookup below remaps the whole range to NonAsciiPrintable.

        static TransitionTable BuildVt500TransitionTable()
        {
            var table = new TransitionTable(4095);
            var states = r(ParserState.Ground, ParserState.DcsPassthrough + 1);

            // table with default transition
            foreach (var state in states)
            {
                for (var code = 0; code <= NonAsciiPrintable; ++code)
                    table.Add(code, state, ParserAction.Error, ParserState.Ground);
            }
            // printables
            table.Add(PRINTABLES, ParserState.Ground, ParserAction.Print, ParserState.Ground);

            // global anwyhere rules
            foreach (var state in states)
            {
                table.Add(new int[] { 0x18, 0x1a, 0x99, 0x9a }, state, ParserAction.Execute, ParserState.Ground);
                table.Add(r(0x80, 0x90), state, ParserAction.Execute, ParserState.Ground);
                table.Add(r(0x90, 0x98), state, ParserAction.Execute, ParserState.Ground);
                table.Add(0x9c, state, ParserAction.Ignore, ParserState.Ground); // ST as terminator
                table.Add(0x1b, state, ParserAction.Clear, ParserState.Escape);  // ESC
                table.Add(0x9d, state, ParserAction.OscStart, ParserState.OscString);  // OSC
                table.Add(new int[] { 0x98, 0x9e, 0x9f }, state, ParserAction.Ignore, ParserState.SosPmApcString);
                table.Add(0x9b, state, ParserAction.Clear, ParserState.CsiEntry);  // CSI
                table.Add(0x90, state, ParserAction.Clear, ParserState.DcsEntry);  // DCS
            }

            // rules for executable and 0x7f
            table.Add(EXECUTABLES, ParserState.Ground, ParserAction.Execute, ParserState.Ground);
            table.Add(EXECUTABLES, ParserState.Escape, ParserAction.Execute, ParserState.Escape);
            table.Add(0x7f, ParserState.Escape, ParserAction.Ignore, ParserState.Escape);
            table.Add(EXECUTABLES, ParserState.OscString, ParserAction.Ignore, ParserState.OscString);
            table.Add(EXECUTABLES, ParserState.CsiEntry, ParserAction.Execute, ParserState.CsiEntry);
            table.Add(0x7f, ParserState.CsiEntry, ParserAction.Ignore, ParserState.CsiEntry);
            table.Add(EXECUTABLES, ParserState.CsiParam, ParserAction.Execute, ParserState.CsiParam);
            table.Add(0x7f, ParserState.CsiParam, ParserAction.Ignore, ParserState.CsiParam);
            table.Add(EXECUTABLES, ParserState.CsiIgnore, ParserAction.Execute, ParserState.CsiIgnore);
            table.Add(EXECUTABLES, ParserState.CsiIntermediate, ParserAction.Execute, ParserState.CsiIntermediate);
            table.Add(0x7f, ParserState.CsiIntermediate, ParserAction.Ignore, ParserState.CsiIntermediate);
            table.Add(EXECUTABLES, ParserState.EscapeIntermediate, ParserAction.Execute, ParserState.EscapeIntermediate);
            table.Add(0x7f, ParserState.EscapeIntermediate, ParserAction.Ignore, ParserState.EscapeIntermediate);
            // osc
            table.Add(0x5d, ParserState.Escape, ParserAction.OscStart, ParserState.OscString);
            table.Add(PRINTABLES, ParserState.OscString, ParserAction.OscPut, ParserState.OscString);
            table.Add(0x7f, ParserState.OscString, ParserAction.OscPut, ParserState.OscString);
            table.Add(new int[] { 0x9c, 0x1b, 0x18, 0x1a, 0x07 }, ParserState.OscString, ParserAction.OscEnd, ParserState.Ground);
            table.Add(r(0x1c, 0x20), ParserState.OscString, ParserAction.Ignore, ParserState.OscString);
            // sos/pm/apc does nothing
            table.Add(new int[] { 0x58, 0x5e, 0x5f }, ParserState.Escape, ParserAction.Ignore, ParserState.SosPmApcString);
            table.Add(PRINTABLES, ParserState.SosPmApcString, ParserAction.Ignore, ParserState.SosPmApcString);
            table.Add(EXECUTABLES, ParserState.SosPmApcString, ParserAction.Ignore, ParserState.SosPmApcString);
            table.Add(0x9c, ParserState.SosPmApcString, ParserAction.Ignore, ParserState.Ground);
            table.Add(0x7f, ParserState.SosPmApcString, ParserAction.Ignore, ParserState.SosPmApcString);
            // CsSshClient vendor edit: C1 SOS/PM/APC introducers (0x98/0x9e/0x9f)
            // must swallow UTF-8 continuation bytes too (upstream only listed
            // ASCII printables, so a random high byte hit the default Error rule
            // → Ground, ending the string early and leaking its payload as text).
            // Matches the OSC high-byte rule; 0x9c ST above still terminates.
            table.Add(NonAsciiPrintable, ParserState.SosPmApcString, ParserAction.Ignore, ParserState.SosPmApcString);
            // csi entries
            table.Add(0x5b, ParserState.Escape, ParserAction.Clear, ParserState.CsiEntry);
            table.Add(r(0x40, 0x7f), ParserState.CsiEntry, ParserAction.CsiDispatch, ParserState.Ground);
            table.Add(r(0x30, 0x3a), ParserState.CsiEntry, ParserAction.Param, ParserState.CsiParam);
            table.Add(0x3b, ParserState.CsiEntry, ParserAction.Param, ParserState.CsiParam);
            table.Add(new int[] { 0x3c, 0x3d, 0x3e, 0x3f }, ParserState.CsiEntry, ParserAction.Collect, ParserState.CsiParam);
            table.Add(r(0x30, 0x3a), ParserState.CsiParam, ParserAction.Param, ParserState.CsiParam);
            table.Add(0x3b, ParserState.CsiParam, ParserAction.Param, ParserState.CsiParam);
            table.Add(r(0x40, 0x7f), ParserState.CsiParam, ParserAction.CsiDispatch, ParserState.Ground);
            table.Add(new int[] { 0x3a, 0x3c, 0x3d, 0x3e, 0x3f }, ParserState.CsiParam, ParserAction.Ignore, ParserState.CsiIgnore);
            table.Add(r(0x20, 0x40), ParserState.CsiIgnore, ParserAction.Ignore, ParserState.CsiIgnore);
            table.Add(0x7f, ParserState.CsiIgnore, ParserAction.Ignore, ParserState.CsiIgnore);
            table.Add(r(0x40, 0x7f), ParserState.CsiIgnore, ParserAction.Ignore, ParserState.Ground);
            table.Add(0x3a, ParserState.CsiEntry, ParserAction.Ignore, ParserState.CsiIgnore);
            table.Add(r(0x20, 0x30), ParserState.CsiEntry, ParserAction.Collect, ParserState.CsiIntermediate);
            table.Add(r(0x20, 0x30), ParserState.CsiIntermediate, ParserAction.Collect, ParserState.CsiIntermediate);
            table.Add(r(0x30, 0x40), ParserState.CsiIntermediate, ParserAction.Ignore, ParserState.CsiIgnore);
            table.Add(r(0x40, 0x7f), ParserState.CsiIntermediate, ParserAction.CsiDispatch, ParserState.Ground);
            table.Add(r(0x20, 0x30), ParserState.CsiParam, ParserAction.Collect, ParserState.CsiIntermediate);
            // escIntermediate
            table.Add(r(0x20, 0x30), ParserState.Escape, ParserAction.Collect, ParserState.EscapeIntermediate);
            table.Add(r(0x20, 0x30), ParserState.EscapeIntermediate, ParserAction.Collect, ParserState.EscapeIntermediate);
            table.Add(r(0x30, 0x7f), ParserState.EscapeIntermediate, ParserAction.EscDispatch, ParserState.Ground);
            table.Add(r(0x30, 0x50), ParserState.Escape, ParserAction.EscDispatch, ParserState.Ground);
            table.Add(r(0x51, 0x58), ParserState.Escape, ParserAction.EscDispatch, ParserState.Ground);
            table.Add(new int[] { 0x59, 0x5a, 0x5c }, ParserState.Escape, ParserAction.EscDispatch, ParserState.Ground);
            table.Add(r(0x60, 0x7f), ParserState.Escape, ParserAction.EscDispatch, ParserState.Ground);
            // dcs entry
            table.Add(0x50, ParserState.Escape, ParserAction.Clear, ParserState.DcsEntry);
            table.Add(EXECUTABLES, ParserState.DcsEntry, ParserAction.Ignore, ParserState.DcsEntry);
            table.Add(0x7f, ParserState.DcsEntry, ParserAction.Ignore, ParserState.DcsEntry);
            table.Add(r(0x1c, 0x20), ParserState.DcsEntry, ParserAction.Ignore, ParserState.DcsEntry);
            table.Add(r(0x20, 0x30), ParserState.DcsEntry, ParserAction.Collect, ParserState.DcsIntermediate);
            table.Add(0x3a, ParserState.DcsEntry, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(r(0x30, 0x3a), ParserState.DcsEntry, ParserAction.Param, ParserState.DcsParam);
            table.Add(0x3b, ParserState.DcsEntry, ParserAction.Param, ParserState.DcsParam);
            table.Add(new int[] { 0x3c, 0x3d, 0x3e, 0x3f }, ParserState.DcsEntry, ParserAction.Collect, ParserState.DcsParam);
            table.Add(EXECUTABLES, ParserState.DcsIgnore, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(r(0x20, 0x80), ParserState.DcsIgnore, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(r(0x1c, 0x20), ParserState.DcsIgnore, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(EXECUTABLES, ParserState.DcsParam, ParserAction.Ignore, ParserState.DcsParam);
            table.Add(0x7f, ParserState.DcsParam, ParserAction.Ignore, ParserState.DcsParam);
            table.Add(r(0x1c, 0x20), ParserState.DcsParam, ParserAction.Ignore, ParserState.DcsParam);
            table.Add(r(0x30, 0x3a), ParserState.DcsParam, ParserAction.Param, ParserState.DcsParam);
            table.Add(0x3b, ParserState.DcsParam, ParserAction.Param, ParserState.DcsParam);
            table.Add(new int[] { 0x3a, 0x3c, 0x3d, 0x3e, 0x3f }, ParserState.DcsParam, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(r(0x20, 0x30), ParserState.DcsParam, ParserAction.Collect, ParserState.DcsIntermediate);
            table.Add(EXECUTABLES, ParserState.DcsIntermediate, ParserAction.Ignore, ParserState.DcsIntermediate);
            table.Add(0x7f, ParserState.DcsIntermediate, ParserAction.Ignore, ParserState.DcsIntermediate);
            table.Add(r(0x1c, 0x20), ParserState.DcsIntermediate, ParserAction.Ignore, ParserState.DcsIntermediate);
            table.Add(r(0x20, 0x30), ParserState.DcsIntermediate, ParserAction.Collect, ParserState.DcsIntermediate);
            table.Add(r(0x30, 0x40), ParserState.DcsIntermediate, ParserAction.Ignore, ParserState.DcsIgnore);
            table.Add(r(0x40, 0x7f), ParserState.DcsIntermediate, ParserAction.DcsHook, ParserState.DcsPassthrough);
            table.Add(r(0x40, 0x7f), ParserState.DcsParam, ParserAction.DcsHook, ParserState.DcsPassthrough);
            table.Add(r(0x40, 0x7f), ParserState.DcsEntry, ParserAction.DcsHook, ParserState.DcsPassthrough);
            table.Add(EXECUTABLES, ParserState.DcsPassthrough, ParserAction.DcsPut, ParserState.DcsPassthrough);
            table.Add(PRINTABLES, ParserState.DcsPassthrough, ParserAction.DcsPut, ParserState.DcsPassthrough);
            table.Add(0x7f, ParserState.DcsPassthrough, ParserAction.Ignore, ParserState.DcsPassthrough);
            table.Add(new int[] { 0x1b, 0x9c }, ParserState.DcsPassthrough, ParserAction.DcsUnhook, ParserState.Ground);
            // CsSshClient vendor edit: same UTF-8 swallow fix as SOS/PM/APC —
            // DCS passthrough must not exit to Ground on high bytes (random
            // streams ended the DCS early and printed its payload).
            table.Add(NonAsciiPrintable, ParserState.DcsPassthrough, ParserAction.DcsPut, ParserState.DcsPassthrough);
            table.Add(NonAsciiPrintable, ParserState.OscString, ParserAction.OscPut, ParserState.OscString);

            return table;
        }

        public delegate void CsiHandler(int[] parameters, string collect);
        public delegate void OscHandler(string data);
        public delegate void EscHandler(string collect, int flag);
        public unsafe delegate void PrintHandler(byte* data, int start, int end);
        public delegate void ExecuteHandler();

        // Handler lookup container
        public Dictionary<byte, List<CsiHandler>> CsiHandlers;
        public Dictionary<int, List<OscHandler>> OscHandlers;
        public Dictionary<byte, ExecuteHandler> ExecuteHandlers;
        public Dictionary<string, EscHandler> EscHandlers;
        public Dictionary<string, IDcsHandler> DcsHandlers;
        public IDcsHandler ActiveDcsHandler;
        public Func<ParsingState, ParsingState> ErrorHandler;

        public ParserState initialState, currentState;

        static void EmptyExecuteHandler(byte code) { }
        static ParsingState EmptyErrorHandler(ParsingState state) => state;

        // Fallback handlers
        public unsafe PrintHandler PrintHandlerFallback = (data, start, end) => { };
        public Action<byte> ExecuteHandlerFallback = EmptyExecuteHandler;
        public Action<string, int[], int> CsiHandlerFallback = (collect, parameters, flag) => { Console.WriteLine("Can not handle ESC-[" + flag); };
        public EscHandler EscHandlerFallback = (collect, flag) => { };
        public Action<int, string> OscHandlerFallback = (identifier, data) => { };
        public IDcsHandler DcsHandlerFallback = new DcsDummy();
        public Func<ParsingState, ParsingState> ErrorHandlerFallback = (state) => state;

        // buffers over several parser calls
        string _osc;
        List<int> _pars;
        string _collect;
        unsafe PrintHandler printHandler = (data, start, end) => { };
        public Action PrintStateReset = () => { };


        TransitionTable table;
        public EscapeSequenceParser()
        {
            table = BuildVt500TransitionTable();
            CsiHandlers = new Dictionary<byte, List<CsiHandler>>();
            OscHandlers = new Dictionary<int, List<OscHandler>>();
            ExecuteHandlers = new Dictionary<byte, ExecuteHandler>();
            EscHandlers = new Dictionary<string, EscHandler>();
            DcsHandlers = new Dictionary<string, IDcsHandler>();

            initialState = ParserState.Ground;
            currentState = initialState;
            _osc = "";
            _pars = new List<int> { 0 };
            _collect = "";
            SetEscHandler("\\", EscHandlerFallback);
        }

        public void Dispose()
        {
            CsiHandlers = null;
            OscHandlers = null;
            ExecuteHandlers = null;
            EscHandlers = null;
            DcsHandlers = null;
            ActiveDcsHandler = null;
            ErrorHandler = null;
            PrintHandlerFallback = null;
            ExecuteHandlerFallback = null;
            CsiHandlerFallback = null;
            EscHandlerFallback = null;
            OscHandlerFallback = null;
            DcsHandlerFallback = null;
            ErrorHandlerFallback = null;
            printHandler = null;
        }

        public void SetPrintHandler(PrintHandler printHandler) => this.printHandler = printHandler;
        public void ClearPrintHandler() => printHandler = PrintHandlerFallback;

        public void SetExecuteHandler(byte flag, ExecuteHandler handler) => ExecuteHandlers[flag] = handler;
        public void ClearExecuteHandler(byte flag) => ExecuteHandlers.Remove(flag);
        public void SetExecuteHandlerFallback(Action<byte> fallback) => ExecuteHandlerFallback = fallback;

        public void SetEscHandler(string flag, EscHandler callback) => EscHandlers[flag] = callback;
        public void ClearEscHandler(string flag) => EscHandlers.Remove(flag);
        public void SetEscHandlerFallback(EscHandler fallback) => EscHandlerFallback = fallback;

        class CsiHandlerRemover : IDisposable
        {
            public List<CsiHandler> Container;
            public CsiHandler ToRemove;

            void IDisposable.Dispose()
            {
                Container.Remove(ToRemove);
            }
        }

        IDisposable AddCsiHandler(byte flag, CsiHandler callback)
        {
            List<CsiHandler> list;

            if (!CsiHandlers.ContainsKey(flag))
            {
                list = new List<CsiHandler>();
                CsiHandlers[flag] = list;
            }
            else
                list = CsiHandlers[flag];

            list.Add(callback);
            return new CsiHandlerRemover()
            {
                Container = list,
                ToRemove = callback
            };
        }

        public void SetCsiHandler(char flag, CsiHandler callback) => CsiHandlers[(byte)flag] = new List<CsiHandler>() { callback };
        public void ClearCsiHandler(byte flag) => CsiHandlers.Remove(flag);
        public void SetCsiHandlerFallback(Action<string, int[], int> fallback) => CsiHandlerFallback = fallback;

        class OscHandlerRemover : IDisposable
        {
            public List<OscHandler> Container;
            public OscHandler ToRemove;

            void IDisposable.Dispose()
            {
                Container.Remove(ToRemove);
            }
        }

        IDisposable AddOscHandler(int identifier, OscHandler callback)
        {
            List<OscHandler> list;

            if (!OscHandlers.ContainsKey(identifier))
            {
                list = new List<OscHandler>();
                OscHandlers[identifier] = list;
            }
            else
                list = OscHandlers[identifier];

            list.Add(callback);
            return new OscHandlerRemover()
            {
                Container = list,
                ToRemove = callback
            };
        }

        public void SetOscHandler(int identifier, OscHandler callback) => OscHandlers[identifier] = new List<OscHandler>() { callback };
        public void ClearOscHandler(int identifier) => OscHandlers.Remove(identifier);
        public void SetOscHandlerFallback(Action<int, string> fallback) => OscHandlerFallback = fallback;

        public void SetDcsHandler(string flag, IDcsHandler handler) => DcsHandlers[flag] = handler;
        public void ClearDcsHandler(string flag) => DcsHandlers.Remove(flag);
        public void SetDcsHandlerFallback(IDcsHandler fallback) => DcsHandlerFallback = fallback;

        public void SetErrorHandler(Func<ParsingState, ParsingState> errorHandler) => ErrorHandler = errorHandler;
        public void ClearErrorHandler() => ErrorHandler = EmptyErrorHandler;

        public void Reset()
        {
            currentState = initialState;
            _osc = "";
            _pars.Clear();
            _pars.Add(0);
            _collect = "";
            ActiveDcsHandler = null;
            PrintStateReset();
        }

        unsafe public void Parse(byte* data, int len)
        {
            byte code = 0;
            var transition = 0;
            var error = false;
            var currentState = this.currentState;
            var print = -1;
            var dcs = -1;
            var osc = this._osc;
            var collect = this._collect;
            var pars = this._pars;
            var dcsHandler = ActiveDcsHandler;

            // process input string
            for (var i = 0; i < len; ++i)
            {
                code = data[i];

#if false
				// shortcut for most chars (print action)
				if (currentState == ParserState.Ground && code > 0x1f && code < 0x80) {
					print = (~print != 0) ? print : i;
					do { i++; } while (i < len && data [i] > 0x1f && data [i] < 0x80);
					i--;
					continue;
				}
#else
                // This version eliminates the check for < 0x80, as we allow any UTF8 sequences.
                // CsSshClient vendor edit (UTF-8-mode C1 semantics): ALL bytes
                // > 0x1f print in Ground, including raw 0x80-0x9f — they are UTF-8
                // payload or invalid bytes (replacement chars), never C1 controls
                // (see comment at NonAsciiPrintable). Only C0 controls end the run;
                // the Execute action flushes the pending print (upstream flow).
                if (currentState == ParserState.Ground && code > 0x1f)
                {
                    print = (~print != 0) ? print : i;
                    do { i++; } while (i < len && data[i] > 0x1f);
                    i--;
                    continue;
                }

#endif

                // shorcut for CSI params
                if (currentState == ParserState.CsiParam && (code > 0x2f && code < 0x39))
                {
                    pars[pars.Count - 1] = pars[pars.Count - 1] * 10 + code - 48;
                    continue;
                }

                // Normal transition and action lookup.
                // CsSshClient vendor edit (UTF-8-mode C1 semantics): remap the
                // WHOLE 0x80+ range to the non-ascii-printable pseudo-character.
                // Raw 0x80-0x9f bytes are never C1 controls here (xterm.js parses
                // decoded codepoints); this makes the table's raw-C1 "anywhere"
                // rules unreachable and routes high bytes to each state's
                // payload rule (Print/OscPut/DcsPut/Ignore).
                var lookupCode = code < 0x80 ? code : NonAsciiPrintable;
                transition = table[(int)currentState << 8 | lookupCode];
                var action = (ParserAction)(transition >> 4);
                switch (action)
                {
                    case ParserAction.Print:
                        print = (~print != 0) ? print : i;
                        break;
                    case ParserAction.Execute:
                        if (~print != 0)
                        {
                            printHandler(data, print, i);
                            print = -1;
                        }
                        // CsSshClient vendor edit (0.1.5 fuzz finding): CAN (0x18)
                        // and SUB (0x1a) abort the active escape/OSC/DCS sequence
                        // (vt100 parser "anywhere" rules). Without this, a DCS
                        // cancelled mid-passthrough left ActiveDcsHandler set, and
                        // the NEXT DCS $q unhook replayed the stale handler → two
                        // DECRPSS replies for one request (host protocol desync).
                        if ((code == 0x18 || code == 0x1a) && dcsHandler != null)
                        {
                            dcsHandler = null;
                            dcs = -1;
                            osc = "";
                            pars.Clear();
                            pars.Add(0);
                            collect = "";
                        }
                        if (ExecuteHandlers.TryGetValue(code, out var callback))
                            callback();
                        else
                            ExecuteHandlerFallback(code);
                        break;
                    case ParserAction.Ignore:
                        // handle leftover print or dcs chars
                        if (~print != 0)
                        {
                            printHandler(data, print, i);
                            print = -1;
                        }
                        else if (~dcs != 0)
                        {
                            dcsHandler?.Put(data, dcs, i);
                            dcs = -1;
                        }
                        break;
                    case ParserAction.Error:
                        // chars higher than 0x9f are handled by this action
                        // to keep the transition table small
                        if (code > 0x9f)
                        {
                            switch (currentState)
                            {
                                case ParserState.Ground:
                                    print = (~print != 0) ? print : i;
                                    break;
                                case ParserState.CsiIgnore:
                                    transition |= (int)ParserState.CsiIgnore;
                                    break;
                                case ParserState.DcsIgnore:
                                    transition |= (int)ParserState.DcsIgnore;
                                    break;
                                case ParserState.DcsPassthrough:
                                    dcs = (~dcs != 0) ? dcs : i;
                                    transition |= (int)ParserState.DcsPassthrough;
                                    break;
                                default:
                                    error = true;
                                    break;
                            }
                        }
                        else
                        {
                            error = true;
                        }
                        // if we end up here a real error happened
                        if (error)
                        {
                            var inject = ErrorHandler(new ParsingState()
                            {
                                Position = i,
                                Code = code,
                                CurrentState = currentState,
                                Print = print,
                                Dcs = dcs,
                                Osc = osc,
                                Collect = collect,
                            });
                            if (inject.Abort)
                                return;
                            error = false;
                        }
                        break;
                    case ParserAction.CsiDispatch:
                        // Trigger CSI handler
                        if (CsiHandlers.TryGetValue(code, out var csiHandlers))
                        {

                            var jj = csiHandlers.Count - 1;
                            for (; jj >= 0; jj--)
                            {
                                csiHandlers[jj](pars.ToArray(), collect);
                            }
                        }
                        else
                            CsiHandlerFallback(collect, pars.ToArray(), code);
                        break;
                    case ParserAction.Param:
                        if (code == 0x3b)
                            pars.Add(0);
                        else
                            pars[pars.Count - 1] = pars[pars.Count - 1] * 10 + code - 48;
                        break;
                    case ParserAction.Collect:
                        // AUDIT: make collect a ustring
                        collect += (char)(code);
                        break;
                    case ParserAction.EscDispatch:
                        if (EscHandlers.TryGetValue(collect + (char)code, out var ehandler))
                            ehandler(collect, code);
                        else
                            EscHandlerFallback(collect, code);
                        break;
                    case ParserAction.Clear:
                        if (~print != 0)
                        {
                            printHandler(data, print, i);
                            print = -1;
                        }
                        osc = "";
                        pars.Clear();
                        pars.Add(0);
                        collect = "";
                        dcs = -1;
                        // CsSshClient vendor edit (0.1.5 fuzz finding): ESC
                        // abandons any active DCS — the handler reference MUST die
                        // here too, or it is persisted to ActiveDcsHandler at feed
                        // end and the NEXT DCS unhook replays the stale handler
                        // (duplicate DECRPSS reply → host protocol desync).
                        dcsHandler = null;
                        PrintStateReset();
                        break;
                    case ParserAction.DcsHook:
                        if (DcsHandlers.TryGetValue(collect + (char)code, out dcsHandler))
                            dcsHandler.Hook(collect, pars.ToArray(), code);
                        else
                        {
                            // CsSshClient vendor edit (0.1.5 fuzz finding): the
                            // out-var above NULLS dcsHandler on a lookup miss; the
                            // dummy fallback must be assigned too, or a subsequent
                            // DcsUnhook replays the PREVIOUS persisted handler
                            // (duplicate DECRPSS → host protocol desync).
                            dcsHandler = DcsHandlerFallback;
                            dcsHandler.Hook(collect, pars.ToArray(), code);
                        }
                        break;
                    case ParserAction.DcsPut:
                        dcs = (~dcs != 0) ? dcs : i;
                        break;
                    case ParserAction.DcsUnhook:
                        if (dcsHandler != null)
                        {
                            if (~dcs != 0)
                                dcsHandler.Put(data, dcs, i);
                            // CsSshClient vendor edit (0.1.5 fuzz finding): guard
                            // against a nested DCS introducer inside passthrough
                            // (Clear resets state but a stale handler reference could
                            // survive); never unhook twice for one request.
                            var hook = dcsHandler;
                            dcsHandler = null;
                            hook.Unhook();
                        }
                        if (code == 0x1b)
                            transition |= (int)ParserState.Escape;
                        osc = "";
                        pars.Clear();
                        pars.Add(0);
                        collect = "";
                        dcs = -1;
                        PrintStateReset();
                        break;
                    case ParserAction.OscStart:
                        if (~print != 0)
                        {
                            printHandler(data, print, i);
                            print = -1;
                        }
                        osc = "";
                        break;
                    case ParserAction.OscPut:
                        // CsSshClient vendor edit (0.1.7): the triggering byte
                        // data[i] IS payload — include it in the block. Upstream
                        // scanned from i+1 and set i=j-1, which silently DROPPED
                        // the first payload byte of every OSC ("4;1;spec" arrived
                        // as ";1;spec" → identifier 0, misrouted). Scanning from
                        // i instead would re-process the terminator as a plain
                        // Execute (BEL) and never dispatch the OSC in the same
                        // feed. Correct shape: block = data[i..j), i = j-1 so the
                        // terminator byte runs its OscEnd transition next.
                        // Raw 0x80-0x9e are payload in UTF-8 mode (only C0 and
                        // 0x9f-range stop the scan), matching the table rules.
                        for (var j = i + 1; ; j++)
                        {
                            // CsSshClient vendor edit: j >= len (was j > len) — the
                            // old bound read data[len] one past the buffer; with the
                            // bridge's 512-byte slices that byte belongs to the NEXT
                            // slice, so an OSC ending exactly at a slice boundary
                            // swallowed the following byte (lost marker text).
                            if (j >= len || (data[j] < 0x20) || (data[j] > 0x7f && data[j] < 0x9f))
                            {
                                var block = new byte[j - i];
                                for (int k = i; k < j; k++)
                                    block[k - i] = data[k];
                                // TODO: Audit, the code below as I would not like the code below to abort on invalid UTF8
                                // So we need a way of producing memory blocks.
                                osc += System.Text.Encoding.UTF8.GetString(block);

                                i = j - 1;
                                break;
                            }
                        }
                        break;
                    case ParserAction.OscEnd:
                        if (osc != "" && code != 0x18 && code != 0x1a)
                        {
                            // NOTE: OSC subparsing is not part of the original parser
                            // we do basic identifier parsing here to offer a jump table for OSC as well
                            int idx = osc.IndexOf(';');
                            if (idx == -1)
                            {
                                // CsSshClient vendor edit: parameterless OSCs (e.g.
                                // ncurses OSC 104 "reset color", no ';') are legal —
                                // parse the whole payload as the identifier instead
                                // of logging "mal-formed" noise. Non-numeric stays -1.
                                int bareId;
                                if (Int32.TryParse(osc, out bareId))
                                {
                                    int cb = -1;
                                    if (OscHandlers.TryGetValue(bareId, out var bhandlers))
                                    {
                                        for (cb = bhandlers.Count - 1; cb >= 0; cb--)
                                        {
                                            bhandlers[cb]("");
                                            break;
                                        }
                                    }
                                    if (cb < 0)
                                        OscHandlerFallback(bareId, "");
                                }
                                else
                                    OscHandlerFallback(-1, osc); // this is an error mal-formed OSC
                            }
                            else
                            {
                                // Note: NaN is not handled here
                                // either catch it with the fallback handler
                                // or with an explicit NaN OSC handler
                                _ = int.TryParse(osc.AsSpan(0, idx), out int identifier);
                                var content = osc.Substring(idx + 1);
                                // Trigger OSC handler
                                int c = -1;
                                if (OscHandlers.TryGetValue(identifier, out var ohandlers))
                                {
                                    c = ohandlers.Count - 1;
                                    for (; c >= 0; c--)
                                    {
                                        ohandlers[c](content);
                                        break;
                                    }
                                }
                                if (c < 0)
                                    OscHandlerFallback(identifier, content);
                            }
                        }
                        if (code == 0x1b)
                            transition |= (int)ParserState.Escape;
                        osc = "";
                        pars.Clear();
                        pars.Add(0);
                        collect = "";
                        dcs = -1;
                        PrintStateReset();
                        break;
                }
                currentState = (ParserState)(transition & 15);
            }
            // push leftover pushable buffers to terminal
            if (currentState == ParserState.Ground && (~print != 0))
            {
                printHandler(data, print, len);
            }
            else if (currentState == ParserState.DcsPassthrough && (~dcs != 0) && dcsHandler != null)
            {
                dcsHandler.Put(data, dcs, len);
            }

            // save non pushable buffers
            _osc = osc;
            _collect = collect;
            _pars = pars;

            // save active dcs handler reference
            ActiveDcsHandler = dcsHandler;

            // save state
            this.currentState = currentState;
        }
    }
}
