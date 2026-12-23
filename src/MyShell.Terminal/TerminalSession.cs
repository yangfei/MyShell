using System;
using System.Text;
using XtermSharp.Net;

namespace MyShell.TermCore;

/// <summary>把终端的字节送到远端的通道（安全外壳协议连接、本地伪终端、串口……都实现它）。</summary>
public interface ITerminalSender
{
    /// <summary>发送用户输入（键盘、粘贴）与终端对远端查询的应答。</summary>
    void Send(ReadOnlySpan<byte> data);

    /// <summary>终端网格大小变了，远端据此调整程序的窗口大小。</summary>
    void Resize(int columns, int rows, int widthPixels, int heightPixels);
}

/// <summary>
/// 一个终端会话的核心：终端引擎、发往远端的通道、变化通知。
/// 远端输出可能来自任何线程（网络的读循环）；键盘输入与绘制来自界面线程，读写字幕缓冲要以 <see cref="Sync"/> 加锁。
/// </summary>
public sealed class TerminalSession : TerminalDelegate
{
    readonly object _gate = new();
    readonly Terminal _terminal;
    readonly SelectionService _selection;
    readonly Action<ReadOnlyMemory<byte>>? _inputLog;
    string _title = "";

    public TerminalSession(TerminalOptions options, Action<ReadOnlyMemory<byte>>? inputLog = null)
    {
        _terminal = new Terminal(this, options);
        _selection = new SelectionService(_terminal);
        _terminal.BellEvent += _ => Bell?.Invoke(this);
        _selection.SelectionChanged += () => Changed?.Invoke(this);
    }

    public Terminal Terminal => _terminal;

    /// <summary>选区：拖动、全选、取选中的文字。行是视口里的行（从 0 起），列是格子列。</summary>
    public SelectionService Selection => _selection;

    /// <summary>输入送到哪里（连接）。连接建立后接上，重连后换成新的；没有连接时按键被丢弃。</summary>
    public ITerminalSender? Sender { get; set; }

    /// <summary>读写字幕缓冲时用的锁。</summary>
    public object Sync => _gate;

    /// <summary>窗口标题（远端通过操作系统命令设置的）。读之前先拿 <see cref="Sync"/>。</summary>
    public string Title
    {
        get { lock (_gate) return _title; }
    }

    /// <summary>屏幕上的文字（不带回滚），按行用换行分开。复制、查找、日志用。</summary>
    public string ScreenText
    {
        get { lock (_gate) return _terminal.ExportText(false); }
    }

    /// <summary>选中的文字（行与行之间用回车换行，贴到 Windows 程序里就是对的样子）；没有选区时为空。</summary>
    public string SelectedText
    {
        get
        {
            lock (_gate)
            {
                if (!_selection.Active) return "";
                // 引擎给的是单个换行；Windows 剪贴板要回车换行
                return _selection.GetSelectedText().Replace("\r\n", "\n").Replace("\n", "\r\n");
            }
        }
    }

    public bool HasSelection
    {
        get { lock (_gate) return _selection.Active; }
    }

    /// <summary>光标在视口里的行、列（都从 0 起），给状态栏用。</summary>
    public (int Row, int Column) CursorPosition
    {
        get { lock (_gate) return (_terminal.Buffer.CursorY, _terminal.Buffer.CursorX); }
    }

    /// <summary>画面可能变了：远端输出、滚动、光标、标题或选区变化。可能在后台线程触发，界面层应投递到界面线程再重画。</summary>
    public event Action<TerminalSession>? Changed;

    /// <summary>远端敲了响铃字符。</summary>
    public event Action<TerminalSession>? Bell;

    // ------------------------------------------------------------ 选区

    public void SelectAll()
    {
        lock (_gate) _selection.SelectAll();
    }

    public void ClearSelection()
    {
        lock (_gate) _selection.SelectNone();
    }

    /// <summary>从视口的 (行, 列) 开始拖选。</summary>
    public void StartSelection(int row, int column)
    {
        lock (_gate) _selection.StartSelection(row, column);
    }

    /// <summary>
    /// 记下鼠标按下的位置但先不选中（按下去不拖就不应该有选区）。
    /// 之后用 <see cref="ExtendSelection"/> 把选区拉开。
    /// </summary>
    public void ArmSelection(int row, int column)
    {
        lock (_gate) _selection.SetSoftStart(row, column);
    }

    /// <summary>拖选时把终点移到视口的 (行, 列)。还没有选区的话从按下的位置开始。</summary>
    public void ExtendSelection(int row, int column)
    {
        lock (_gate)
        {
            if (!_selection.Active) _selection.StartSelection();
            _selection.DragExtend(row, column);
        }
    }

    /// <summary>按住 Shift 点击：以原来的起点为基准延伸选区。</summary>
    public void ShiftExtendSelection(int row, int column)
    {
        lock (_gate) _selection.ShiftExtend(row, column);
    }

    /// <summary>双击：选中 (行, 列) 处的单词。</summary>
    public void SelectWord(int row, int column)
    {
        lock (_gate) _selection.SelectWordOrExpression(column, row);
    }

    /// <summary>三击：选中视口的第 <paramref name="row"/> 整行。</summary>
    public void SelectRow(int row)
    {
        lock (_gate) _selection.SelectRow(row);
    }

    /// <summary>
    /// 缓冲区里第 <paramref name="bufferRow"/> 行（含回滚的绝对行号）第 <paramref name="column"/> 格是否在选区里。
    /// 与引擎取文字的口径一致：起点那格算选中，终点那格不算。渲染选区高亮用。调用前先拿 <see cref="Sync"/>。
    /// </summary>
    public bool IsSelected(int bufferRow, int column)
    {
        if (!_selection.Active) return false;
        var (first, last) = Ordered(_selection.Start, _selection.End);
        if (bufferRow < first.Y || bufferRow > last.Y) return false;
        if (bufferRow == first.Y && column < first.X) return false;
        return bufferRow != last.Y || column < last.X;
    }

    /// <summary>
    /// 缓冲区里第 <paramref name="bufferRow"/> 行（含回滚的绝对行号）在选区里的列的范围：从起点（含）到终点（不含），
    /// 与 <see cref="IsSelected"/> 同一个口径。这一行不在选区里时终点为 -1。渲染选区高亮用。调用前先拿 <see cref="Sync"/>。
    /// </summary>
    public (int Start, int End) SelectedRange(int bufferRow)
    {
        if (!_selection.Active) return (0, -1);
        var (first, last) = Ordered(_selection.Start, _selection.End);
        if (bufferRow < first.Y || bufferRow > last.Y) return (0, -1);
        int start = bufferRow == first.Y ? first.X : 0;
        int end = bufferRow == last.Y ? last.X : _terminal.Cols;
        return end > start ? (start, end) : (0, -1);
    }

    static (System.Drawing.Point First, System.Drawing.Point Last) Ordered(System.Drawing.Point a, System.Drawing.Point b) =>
        a.Y < b.Y || (a.Y == b.Y && a.X <= b.X) ? (a, b) : (b, a);

    // ------------------------------------------------------------ 远端 → 终端

    /// <summary>送入一段远端输出。任何线程都可调用。</summary>
    public void Feed(byte[] data, int length)
    {
        if (length <= 0) return;
        lock (_gate) _terminal.Feed(data, length);
        Changed?.Invoke(this);
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        lock (_gate) _terminal.Feed(data.ToArray(), data.Length);
        Changed?.Invoke(this);
    }

    /// <summary>连接断开了：以后不再有输出。</summary>
    public void Disconnected() => Changed?.Invoke(this);

    // ------------------------------------------------------------ 终端 → 远端

    /// <summary>发送键盘输入的一个字符序列（按键已按终端协议换算好）。</summary>
    public void Send(string sequence) => Send(Encoding.UTF8.GetBytes(sequence));

    public void Send(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        byte[] copy = data.ToArray();
        _inputLog?.Invoke(copy);
        Sender?.Send(copy);
        // 用户一有输入就回到最底部，与新输出保持同步
        ScrollToBottom();
    }

    /// <summary>
    /// 粘贴文本：换行规范成回车；远端开启了「括号粘贴」时用转义序列包起来，让编辑器把整段当作粘贴而不是逐键输入。
    /// </summary>
    public void Paste(string text)
    {
        if (text.Length == 0) return;
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        lock (_gate)
        {
            if (_terminal.BracketedPasteMode) text = "\x1b[200~" + text + "\x1b[201~";
        }
        Send(text);
    }

    /// <summary>终端网格大小变了。</summary>
    public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        lock (_gate)
        {
            if (_terminal.Cols == columns && _terminal.Rows == rows) return;
            _terminal.Resize(columns, rows);
        }
        Sender?.Resize(columns, rows, widthPixels, heightPixels);
        Changed?.Invoke(this);
    }

    /// <summary>终端获得键盘焦点：远端开启了焦点报告时通知它。</summary>
    public void FocusGained()
    {
        lock (_gate)
        {
            if (!_terminal.SendFocus) return;
        }
        Send("\x1b[I");
    }

    public void FocusLost()
    {
        lock (_gate)
        {
            if (!_terminal.SendFocus) return;
        }
        Send("\x1b[O");
    }

    // ------------------------------------------------------------ 回滚

    /// <summary>视口向上（负数）或向下（正数）滚动若干行。用户滚动后新输出不再自动把视口拉到底部，直到回到最底部。</summary>
    public void ScrollLines(int lines)
    {
        lock (_gate)
        {
            var buffer = _terminal.Buffer;
            int before = buffer.ViewportY;
            int after = Math.Max(0, Math.Min(buffer.ScrollbackCount, before + lines));
            if (after == before) return;
            _terminal.ScrollLines(after - before, suppressScrollEvent: true);
        }
        Changed?.Invoke(this);
    }

    /// <summary>滚动到回滚缓冲区的最顶部。</summary>
    public void ScrollToTop()
    {
        lock (_gate)
        {
            int above = _terminal.Buffer.ViewportY;
            if (above == 0) return;
            _terminal.ScrollLines(-above, suppressScrollEvent: true);
        }
        Changed?.Invoke(this);
    }

    /// <summary>滚动到最底部，跟随新输出。</summary>
    public void ScrollToBottom()
    {
        lock (_gate)
        {
            var buffer = _terminal.Buffer;
            if (buffer.ViewportY == buffer.ScrollbackCount) return;
            _terminal.ScrollLines(buffer.ScrollbackCount - buffer.ViewportY, suppressScrollEvent: true);
        }
        Changed?.Invoke(this);
    }

    /// <summary>当前是否滚离了最底部。</summary>
    public bool IsScrolledBack
    {
        get { lock (_gate) return _terminal.Buffer.ViewportY != _terminal.Buffer.ScrollbackCount; }
    }

    /// <summary>清除回滚缓冲区：屏幕上的内容留着，上面滚出去的行全部丢掉。</summary>
    public void ClearScrollback()
    {
        lock (_gate)
        {
            if (_terminal.Buffer.ScrollbackCount == 0) return;
            _selection.SelectNone();
            _terminal.Buffer.DiscardScrollback();
        }
        Changed?.Invoke(this);
    }

    /// <summary>清除屏幕与回滚缓冲区：终端恢复成什么都没有的样子（远端设置的各种模式不动）。</summary>
    public void ClearScreenAndScrollback()
    {
        lock (_gate)
        {
            _selection.SelectNone();
            if (_terminal.Buffer is XtermSharp.Net.Buffer buffer) buffer.Clear();
        }
        Changed?.Invoke(this);
    }

    // ------------------------------------------------------------ 引擎回调

    public override void Send(byte[] data) => Sender?.Send(data);

    public override void SetTerminalTitle(Terminal source, string title)
    {
        lock (_gate) _title = title;
        Changed?.Invoke(this);
    }

    public override void ShowCursor(Terminal source) => Changed?.Invoke(this);
}
