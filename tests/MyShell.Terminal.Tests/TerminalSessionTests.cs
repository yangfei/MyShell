using System.Text;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Terminal.Tests;

/// <summary>会话核心：鼠标选区、回滚、清除、粘贴。</summary>
public sealed class TerminalSessionTests
{
    /// <summary>一个够宽的终端，文字不会被自动换行打乱。</summary>
    static TerminalSession New(int rows = 2) => new(new TerminalOptions { Cols = 40, Rows = rows, Scrollback = 100 });

    static void Feed(TerminalSession session, string text) => session.Feed(Encoding.UTF8.GetBytes(text));

    /// <summary>屏幕上第 <paramref name="row"/> 行的文字（不带回滚，去掉行尾空白；还没写过的行是空的）。</summary>
    static string Row(TerminalSession session, int row)
    {
        lock (session.Sync)
        {
            var buffer = session.Terminal.Buffer;
            return buffer.GetLine(buffer.ViewportY + row) is { } line ? line.TranslateToString(trimRight: true).ToString() ?? "" : "";
        }
    }

    static int Scrollback(TerminalSession session)
    {
        lock (session.Sync) return session.Terminal.Buffer.ScrollbackCount;
    }

    /// <summary>写满四行：两行的屏幕上留着后两行，前两行进了回滚区。</summary>
    static TerminalSession Scrolled()
    {
        var session = New();
        Feed(session, "l1\r\nl2\r\nl3\r\nl4");
        return session;
    }

    sealed class Recorder(List<byte> sent) : ITerminalSender
    {
        public void Send(ReadOnlySpan<byte> data) => sent.AddRange(data.ToArray());
        public void Resize(int columns, int rows, int widthPixels, int heightPixels) { }
    }

    // ------------------------------------------------------------ 选区

    [Fact]
    public void 按下不拖就没有选区_拖开了才有()
    {
        var session = New();
        Feed(session, "hello world\r\nsecond");

        session.ArmSelection(0, 0);
        Assert.False(session.HasSelection);
        Assert.Equal("", session.SelectedText);

        session.ExtendSelection(0, 5);
        Assert.Equal("hello", session.SelectedText);
        // 画选区高亮用：起点那格算、终点那格不算
        Assert.Equal((0, 5), session.SelectedRange(0));
        Assert.True(session.IsSelected(0, 0));
        Assert.False(session.IsSelected(0, 5));
    }

    [Fact]
    public void 多行选区_行之间用回车换行()
    {
        var session = New(rows: 4);
        Feed(session, "one\r\ntwo\r\nthree");

        session.StartSelection(0, 1);
        session.ExtendSelection(2, 3);

        Assert.Equal("ne\r\ntwo\r\nthr", session.SelectedText);
        Assert.Equal((1, 40), session.SelectedRange(0));
        Assert.Equal((0, 40), session.SelectedRange(1));
        Assert.Equal((0, 3), session.SelectedRange(2));
        Assert.Equal((0, -1), session.SelectedRange(3));
    }

    [Fact]
    public void 往回拖也按从前到后取文字()
    {
        var session = New();
        Feed(session, "abcdef");

        session.StartSelection(0, 4);
        session.ExtendSelection(0, 1);

        Assert.Equal("bcd", session.SelectedText);
        Assert.Equal((1, 4), session.SelectedRange(0));
        session.ClearSelection();
        Assert.Equal("", session.SelectedText);
        Assert.False(session.HasSelection);
    }

    [Fact]
    public void 滚回去之后_选区按屏幕上看到的行来算()
    {
        var session = Scrolled();

        session.ScrollToTop();
        Assert.True(session.IsScrolledBack);
        session.StartSelection(0, 0);
        session.ExtendSelection(1, 2);

        Assert.Equal("l1\r\nl2", session.SelectedText);
        Assert.Equal((0, 40), session.SelectedRange(0));
        Assert.Equal((0, 2), session.SelectedRange(1));
    }

    [Fact]
    public void 按住换挡键点击_把选区延伸到新位置()
    {
        var session = New();
        Feed(session, "abcdef");

        session.StartSelection(0, 1);
        session.ExtendSelection(0, 3);
        Assert.Equal("bc", session.SelectedText);

        session.ShiftExtendSelection(0, 5);
        Assert.Equal("bcde", session.SelectedText);
    }

    // ------------------------------------------------------------ 回滚与清除

    [Fact]
    public void 滚到顶再回到底()
    {
        var session = Scrolled();
        Assert.Equal(2, Scrollback(session));
        Assert.False(session.IsScrolledBack);

        session.ScrollLines(-1);
        Assert.True(session.IsScrolledBack);
        Assert.Equal("l2", Row(session, 0));
        // 已经到头了就不再动
        session.ScrollToTop();
        session.ScrollToTop();
        Assert.Equal("l1", Row(session, 0));

        session.ScrollToBottom();
        Assert.False(session.IsScrolledBack);
        Assert.Equal("l3", Row(session, 0));
        Assert.Equal("l4", Row(session, 1));
    }

    [Fact]
    public void 清除回滚缓冲区_屏幕内容和光标都留着()
    {
        var session = Scrolled();
        session.ScrollToTop();

        session.ClearScrollback();
        session.ClearScrollback();

        Assert.Equal(0, Scrollback(session));
        Assert.False(session.IsScrolledBack);
        Assert.Equal("l3\r\nl4\r\n", session.ScreenText);
        Assert.Equal((1, 2), session.CursorPosition);
    }

    [Fact]
    public void 清除回滚时选区一起清掉()
    {
        var session = Scrolled();
        session.SelectAll();
        Assert.StartsWith("l1", session.SelectedText);

        session.ClearScrollback();

        Assert.False(session.HasSelection);
    }

    [Fact]
    public void 清除屏幕与回滚_终端回到刚打开的样子_之后照常输出()
    {
        var session = Scrolled();
        session.SelectAll();
        Assert.StartsWith("l1", session.SelectedText);

        session.ClearScreenAndScrollback();
        session.ClearScreenAndScrollback();

        Assert.Equal(0, Scrollback(session));
        Assert.Equal("", session.SelectedText);
        Assert.Equal("", Row(session, 0));
        Assert.Equal("", Row(session, 1));
        Assert.Equal((0, 0), session.CursorPosition);

        Feed(session, "new line");
        Assert.Equal("new line", Row(session, 0));
        Assert.Equal((0, 8), session.CursorPosition);
        Assert.Equal("", Row(session, 1));
    }

    // ------------------------------------------------------------ 粘贴

    [Fact]
    public void 粘贴时换行变成回车_远端开了括号粘贴才加标记()
    {
        var session = New();
        var sent = new List<byte>();
        session.Sender = new Recorder(sent);

        session.Paste("a\r\nb\nc");
        Assert.Equal("a\rb\rc", Encoding.UTF8.GetString(sent.ToArray()));

        sent.Clear();
        Feed(session, "\x1b[?2004h");
        session.Paste("x");
        Assert.Equal("\x1b[200~x\x1b[201~", Encoding.UTF8.GetString(sent.ToArray()));

        sent.Clear();
        Feed(session, "\x1b[?2004l");
        session.Paste("y");
        Assert.Equal("y", Encoding.UTF8.GetString(sent.ToArray()));
    }

    [Fact]
    public void 没有连接时按键与粘贴都不出错()
    {
        var session = New();

        session.Send("ls\r");
        session.Paste("x");
        Feed(session, "ok");

        Assert.Equal("ok", Row(session, 0));
    }

    [Fact]
    public void 发送中断信号发送的是_Ctrl_C_字符()
    {
        var session = New();
        var sent = new List<byte>();
        session.Sender = new Recorder(sent);

        session.SendBreak();

        Assert.Equal(new byte[] { 0x03 }, sent.ToArray());

        // 没有连接时调用也不出错
        var silent = New();
        silent.SendBreak();
    }

    // ------------------------------------------------------------ 查找

    [Fact]
    public void 查找整个缓冲区_含回滚区_当前匹配从视口顶部开始()
    {
        var session = New(rows: 2);
        Feed(session, "alpha beta\r\nalpha\r\nalpha gamma");   // 第一行进回滚区，屏幕上是后两行

        Assert.Equal(3, session.Search("alpha"));
        Assert.Equal((2, 3), session.SearchState);             // 视口里第一个匹配是第 2 个
        Assert.Equal(new SearchRange(0, 5, true), session.SearchRanges(1)[0]);
        Assert.Equal(new SearchRange(0, 5, false), session.SearchRanges(0)[0]);
        Assert.Equal(new SearchRange(0, 5, false), session.SearchRanges(2)[0]);
        Assert.Empty(session.SearchRanges(3));
        Assert.Equal("alpha", session.SearchText);
    }

    [Fact]
    public void 下一个_上一个_到两端绕回_并把视口滚到匹配处()
    {
        var session = New(rows: 2);
        Feed(session, "alpha beta\r\nalpha\r\nalpha gamma");
        session.Search("alpha");                               // 当前是第 2 个（第 1 行）

        Assert.Equal(2, session.SearchNext(1));
        Assert.Equal(0, session.SearchNext(1));                // 绕回第 0 行的匹配，视口滚过去
        Assert.True(session.IsScrolledBack);
        lock (session.Sync) Assert.Equal(0, session.Terminal.Buffer.ViewportY);
        Assert.Equal(2, session.SearchNext(-1));
        Assert.Equal(1, session.SearchNext(-1));
    }

    [Fact]
    public void 区分大小写_全字匹配_正则表达式()
    {
        var session = New(rows: 4);
        Feed(session, "Foo foo foobar FOO\r\n中文匹配 test");

        Assert.Equal(4, session.Search("foo"));
        Assert.Equal(2, session.Search("foo", caseSensitive: true));
        Assert.Equal(1, session.Search("foo", caseSensitive: true, wholeWord: true));
        Assert.Equal(2, session.Search(@"f\w+", caseSensitive: true, useRegex: true));
        Assert.Equal(0, session.Search("("));                       // 当普通文字找，找不到
        Assert.Null(session.SearchError);
        Assert.Equal(0, session.Search("(", useRegex: true));       // 正则写法有误
        Assert.NotNull(session.SearchError);
        Assert.Equal((0, 0), session.SearchState);

        session.ClearSearch();
        Assert.Null(session.SearchError);
        Assert.Equal("", session.SearchText);
        Assert.Equal((0, 0), session.SearchState);
        Assert.Empty(session.SearchRanges(0));
    }

    [Fact]
    public void 新输出送进来之后_匹配按新内容重算()
    {
        var session = New(rows: 3);
        Feed(session, "hello\r\n");
        Assert.Equal(1, session.Search("hello"));
        Assert.Equal((1, 1), session.SearchState);

        Feed(session, "hello again\r\n");

        Assert.Equal((1, 2), session.SearchState);
        Assert.Equal(new SearchRange(0, 5, false), session.SearchRanges(1)[0]);
    }

    [Fact]
    public void 查找时宽字符按列算_不是按字符个数()
    {
        var session = New(rows: 2);
        Feed(session, "中文 abc 中文");

        // 「中文」占 4 列：第一个在列 0..4，第二个在列 9..13（a b c 与空格各占一列）
        Assert.Equal(2, session.Search("中文"));
        Assert.Equal(new SearchRange(0, 4, true), session.SearchRanges(0)[0]);
        Assert.Equal(new SearchRange(9, 13, false), session.SearchRanges(0)[1]);
    }

    // ------------------------------------------------------------ 日志

    [Fact]
    public void 会话日志_开始停止_记录远端输出()
    {
        string path = Path.Combine(Path.GetTempPath(), "myshell-session-log-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            var session = New();
            Assert.Null(session.LogFilePath);
            session.StartLogging(path, append: false);
            Assert.Equal(Path.GetFullPath(path), session.LogFilePath);
            Feed(session, "\x1b[32mok\x1b[0m\r\n");
            session.StopLogging();
            Assert.Null(session.LogFilePath);
            Feed(session, "after stop\r\n");
            Assert.Equal("ok\r\n", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
