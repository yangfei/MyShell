using System.Text;
using MyShell.TermCore;
using XtermSharp.Net;
using Xunit;

namespace MyShell.TermCore.Tests;

public sealed class KeyboardTests
{
    static KeyStroke Key(int keyCode, string key, string code, bool ctrl = false, bool shift = false, bool alt = false, bool meta = false) =>
        new() { KeyCode = keyCode, Key = key, Code = code, Ctrl = ctrl, Shift = shift, Alt = alt, Meta = meta };

    static string? Send(in KeyStroke stroke, bool applicationCursor = false) =>
        TerminalKeyboard.Evaluate(stroke, applicationCursor, isMac: false).Sequence;

    [Theory]
    [InlineData(37, "ArrowLeft", "ArrowLeft", "\u001b[D")]
    [InlineData(39, "ArrowRight", "ArrowRight", "\u001b[C")]
    [InlineData(38, "ArrowUp", "ArrowUp", "\u001b[A")]
    [InlineData(40, "ArrowDown", "ArrowDown", "\u001b[B")]
    [InlineData(36, "Home", "Home", "\u001b[H")]
    [InlineData(35, "End", "End", "\u001b[F")]
    [InlineData(45, "Insert", "Insert", "\u001b[2~")]
    [InlineData(46, "Delete", "Delete", "\u001b[3~")]
    [InlineData(33, "PageUp", "PageUp", "\u001b[5~")]
    [InlineData(34, "PageDown", "PageDown", "\u001b[6~")]
    [InlineData(13, "Enter", "Enter", "\r")]
    [InlineData(27, "Escape", "Escape", "\u001b")]
    [InlineData(9, "Tab", "Tab", "\t")]
    [InlineData(8, "Backspace", "Backspace", "\x7f")]
    public void NavigationKeys_SendXtermSequences(int keyCode, string key, string code, string expected) =>
        Assert.Equal(expected, Send(Key(keyCode, key, code)));

    [Theory]
    [InlineData(37, "ArrowLeft", "\u001bOD")]
    [InlineData(39, "ArrowRight", "\u001bOC")]
    [InlineData(38, "ArrowUp", "\u001bOA")]
    [InlineData(40, "ArrowDown", "\u001bOB")]
    [InlineData(36, "Home", "\u001bOH")]
    [InlineData(35, "End", "\u001bOF")]
    public void ApplicationCursorMode_UsesSs3Sequences(int keyCode, string key, string expected) =>
        Assert.Equal(expected, Send(Key(keyCode, key, key), applicationCursor: true));

    [Theory]
    [InlineData(112, "\u001bOP")]
    [InlineData(113, "\u001bOQ")]
    [InlineData(114, "\u001bOR")]
    [InlineData(115, "\u001bOS")]
    [InlineData(116, "\u001b[15~")]
    [InlineData(117, "\u001b[17~")]
    [InlineData(118, "\u001b[18~")]
    [InlineData(119, "\u001b[19~")]
    [InlineData(120, "\u001b[20~")]
    [InlineData(121, "\u001b[21~")]
    [InlineData(122, "\u001b[23~")]
    [InlineData(123, "\u001b[24~")]
    public void FunctionKeys_SendXtermSequences(int keyCode, string expected) =>
        Assert.Equal(expected, Send(Key(keyCode, "F" + (keyCode - 111), "F" + (keyCode - 111))));

    [Theory]
    [InlineData(65, "\x01")]
    [InlineData(67, "\x03")]
    [InlineData(77, "\x0d")]
    [InlineData(90, "\x1a")]
    [InlineData(32, "\0")]
    [InlineData(51, "\u001b")]
    [InlineData(52, "\x1c")]
    [InlineData(53, "\x1d")]
    [InlineData(54, "\x1e")]
    [InlineData(55, "\x1f")]
    [InlineData(56, "\x7f")]
    [InlineData(219, "\u001b")]
    [InlineData(220, "\x1c")]
    [InlineData(221, "\x1d")]
    public void ControlKey_SendsControlCharacters(int keyCode, string expected) =>
        Assert.Equal(expected, Send(Key(keyCode, "x", "KeyX", ctrl: true)));

    [Fact]
    public void ControlShiftLetter_IsNotSent()
    {
        // 控制键加换挡再加字母留给程序的快捷键，不发送（与 xterm.js 一致）
        Assert.Null(Send(Key(67, "C", "KeyC", ctrl: true, shift: true)));
    }

    [Theory]
    [InlineData(65, "a", "KeyA", false, "\u001ba")]
    [InlineData(65, "A", "KeyA", true, "\u001bA")]
    [InlineData(65, "a", "KeyA", false, "\u001b\x01", true)]
    public void AltLetter_SendsEscapePrefixedLetter(int keyCode, string key, string code, bool shift, string expected, bool ctrl = false) =>
        Assert.Equal(expected, Send(Key(keyCode, key, code, ctrl: ctrl, shift: shift, alt: true)));

    [Theory]
    [InlineData(49, "1", "Digit1", false, "\u001b1")]
    [InlineData(49, "!", "Digit1", true, "\u001b!")]
    [InlineData(192, "`", "Backquote", false, "\u001b`")]
    [InlineData(189, "-", "Minus", false, "\u001b-")]
    public void AltDigitOrPunctuation_UsesTheCharacterTheKeyProduces(int keyCode, string key, string code, bool shift, string expected) =>
        Assert.Equal(expected, Send(Key(keyCode, key, code, shift: shift, alt: true)));

    [Fact]
    public void AltDeadLetter_UsesThePhysicalKey()
    {
        // 美式布局上选项键加部分字母是死键：按物理键名取字母
        var e = Send(Key(78, "Dead", "KeyN", alt: true));
        var shiftE = Send(Key(78, "Dead", "KeyN", alt: true, shift: true));
        Assert.Equal("\u001bn", e);
        Assert.Equal("\u001bN", shiftE);
    }

    [Fact]
    public void ShiftTab_SendsBacktab() => Assert.Equal("\u001b[Z", Send(Key(9, "Tab", "Tab", shift: true)));

    [Fact]
    public void ControlBackspace_SendsControlH() => Assert.Equal("\b", Send(Key(8, "Backspace", "Backspace", ctrl: true)));

    [Fact]
    public void AltEnter_And_AltEscape_AreEscapePrefixed()
    {
        Assert.Equal("\u001b\r", Send(Key(13, "Enter", "Enter", alt: true)));
        Assert.Equal("\u001b\u001b", Send(Key(27, "Escape", "Escape", alt: true)));
    }

    [Fact]
    public void ShiftInsert_IsLeftToTheHost() => Assert.Null(Send(Key(45, "Insert", "Insert", shift: true)));

    [Fact]
    public void CtrlInsert_IsLeftToTheHost() => Assert.Null(Send(Key(45, "Insert", "Insert", ctrl: true)));

    [Fact]
    public void AltLeftArrow_MovesOneWordBack()
    {
        // 选项 + 左方向键在非 macOS 上当作「向前移动一个单词」
        Assert.Equal("\u001b[1;5D", Send(Key(37, "ArrowLeft", "ArrowLeft", alt: true)));
    }

    [Fact]
    public void ShiftPageUp_ScrollsInsteadOfSending()
    {
        var result = TerminalKeyboard.Evaluate(Key(33, "PageUp", "PageUp", shift: true), applicationCursorMode: false, isMac: false);
        Assert.Equal(KeyOutcome.PageUp, result.Outcome);
        Assert.Null(result.Sequence);
    }

    [Fact]
    public void CtrlPageDown_HasModifierParameter() =>
        Assert.Equal("\u001b[6;5~", Send(Key(34, "PageDown", "PageDown", ctrl: true)));

    [Fact]
    public void ModifiedFunctionKeys_HaveModifierParameter()
    {
        Assert.Equal("\u001b[1;5P", Send(Key(112, "F1", "F1", ctrl: true)));
        Assert.Equal("\u001b[15;2~", Send(Key(116, "F5", "F5", shift: true)));
        Assert.Equal("\u001b[24;9~", Send(Key(123, "F12", "F12", meta: true)));
        // 非 macOS 上选项 + 上方向键当作「控制键 + 上方向键」（参数 5）
        Assert.Equal("\u001b[1;5A", Send(Key(38, "ArrowUp", "ArrowUp", alt: true)));
        // 仅选项键时按「当作控制键」的约定写成 5；真同时按下控制键与选项键时参数是 7
        Assert.Equal("\u001b[1;7A", Send(Key(38, "ArrowUp", "ArrowUp", alt: true, ctrl: true)));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("A", "A")]
    [InlineData("中", "中")]
    [InlineData("!", "!")]
    public void PlainPrintableKey_SendsItsCharacter(string key, string expected) =>
        Assert.Equal(expected, Send(Key(key == "!" ? 49 : 65, key, key == "!" ? "Digit1" : "KeyA")));

    [Fact]
    public void Space_IsLeftToTheTextInputPath()
    {
        // 与 xterm.js 一致：空格的键码小于 48，不由按键换算，留给文本输入路径
        Assert.Null(Send(Key(32, " ", "Space")));
    }

    [Theory]
    [InlineData("_", "\x1f")]
    [InlineData("@", "\0")]
    public void ControlUnderscore_And_ControlAt_AreControlCharacters(string key, string expected) =>
        Assert.Equal(expected, Send(Key(189, key, "Minus", ctrl: true, shift: true)));

    [Fact]
    public void Escape_ForLogs_ShowsControlCharacters()
    {
        Assert.Equal("^[[A", KeyResult.Escape("\u001b[A"));
        Assert.Equal("^C^?^[", KeyResult.Escape("\x03\x7f\u001b"));
        Assert.Equal("中文 a", KeyResult.Escape("中文 a"));
    }
}

public sealed class TerminalSessionTests
{
    sealed class Recorder : ITerminalSender
    {
        public readonly StringBuilder Sent = new();
        public readonly List<(int Cols, int Rows)> Resizes = new();
        public void Send(ReadOnlySpan<byte> data) => Sent.Append(KeyResult.Escape(Encoding.UTF8.GetString(data)));
        public void Resize(int columns, int rows, int widthPixels, int heightPixels) => Resizes.Add((columns, rows));
    }

    static TerminalSession Create(Recorder recorder, int cols = 20, int rows = 5)
    {
        var session = new TerminalSession(new TerminalOptions { Cols = cols, Rows = rows, Scrollback = 100 });
        session.Sender = recorder;
        return session;
    }

    [Fact]
    public void Paste_ConvertsNewlinesToCarriageReturns()
    {
        var recorder = new Recorder();
        Create(recorder).Paste("a\r\nb\nc");
        Assert.Equal("a^Mb^Mc", recorder.Sent.ToString());
    }

    [Fact]
    public void Paste_WrapsInBracketedPaste_WhenRemoteEnabledIt()
    {
        var recorder = new Recorder();
        var session = Create(recorder);
        session.Feed(Encoding.UTF8.GetBytes("\u001b[?2004h"), 8);
        session.Paste("ls\n");
        Assert.Equal("^[[200~ls^M^[[201~", recorder.Sent.ToString());
    }

    [Fact]
    public void Resize_ForwardsNewGridToRemote()
    {
        var recorder = new Recorder();
        var session = Create(recorder);
        session.Resize(100, 30, 800, 600);
        session.Resize(100, 30, 800, 600);
        Assert.Single(recorder.Resizes);
        Assert.Equal((100, 30), recorder.Resizes[0]);
    }

    [Fact]
    public void Input_ScrollsBackToBottom()
    {
        var recorder = new Recorder();
        var session = Create(recorder, rows: 3);
        for (int i = 0; i < 10; i++) session.Feed(Encoding.UTF8.GetBytes($"line{i}\r\n"), 8);
        Assert.False(session.IsScrolledBack);
        session.ScrollLines(-4);
        Assert.True(session.IsScrolledBack);
        Assert.Equal(session.Terminal.Buffer.ScrollbackCount - 4, session.Terminal.Buffer.ViewportY);
        session.Send("x");
        Assert.False(session.IsScrolledBack);
    }

    [Fact]
    public void FocusReports_AreSentOnlyWhenRemoteAsked()
    {
        var recorder = new Recorder();
        var session = Create(recorder);
        session.FocusGained();
        Assert.Equal("", recorder.Sent.ToString());
        session.Feed(Encoding.UTF8.GetBytes("\u001b[?1004h"), 8);
        session.FocusGained();
        session.FocusLost();
        Assert.Equal("^[[I^[[O", recorder.Sent.ToString());
    }

    [Fact]
    public void Title_IsCaptured_FromOperatingSystemCommand()
    {
        var session = Create(new Recorder());
        session.Feed(Encoding.UTF8.GetBytes("\u001b]0;hello world\x07"), 16);
        Assert.Equal("hello world", session.Title);
    }

    [Fact]
    public void Selection_FollowsDrag_AndReportsWhichCellsAreSelected()
    {
        var session = Create(new Recorder(), cols: 10, rows: 4);
        session.Feed(Encoding.UTF8.GetBytes("abcdefghij\r\nklmnopqrst\r\nuvwxyz1234"), 30);
        int changes = 0;
        session.Changed += _ => changes++;

        session.StartSelection(0, 2);
        session.ExtendSelection(2, 3);

        Assert.True(session.HasSelection);
        Assert.Equal("cdefghij\r\nklmnopqrst\r\nuvw", session.SelectedText);   // 起点那格算、终点那格不算（与引擎一致）
        Assert.False(session.IsSelected(0, 1));
        Assert.True(session.IsSelected(0, 2));
        Assert.True(session.IsSelected(1, 0));
        Assert.True(session.IsSelected(2, 2));
        Assert.False(session.IsSelected(2, 3));
        Assert.False(session.IsSelected(3, 0));
        Assert.True(changes >= 2, "选区变化应触发重绘通知");

        session.ClearSelection();
        Assert.False(session.HasSelection);
        Assert.Equal("", session.SelectedText);
    }

    [Fact]
    public void Selection_SelectAllAndWord_AndCursorPosition()
    {
        var session = Create(new Recorder(), cols: 20, rows: 4);
        session.Feed(Encoding.UTF8.GetBytes("alpha beta gamma"), 16);

        Assert.Equal((0, 16), session.CursorPosition);
        session.SelectAll();
        Assert.Equal("alpha beta gamma", session.SelectedText.TrimEnd());
        session.SelectWord(0, 7);
        Assert.Equal("beta", session.SelectedText);
    }
}
