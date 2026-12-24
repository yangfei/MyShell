using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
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
/// 接管终端字节流的一方（ZMODEM 之类在终端字节流里跑的传输协议实现它）：
/// 远端输出先经过它过滤，需要时还可以拦住用户的按键输入。
/// </summary>
public interface ITerminalStreamFilter
{
    /// <summary>处理一段远端输出，返回应当照常送进终端的字节；返回空数组表示这段被全部接管（不会送进终端）。</summary>
    byte[] Filter(ReadOnlySpan<byte> data);

    /// <summary>为真时拦住用户的按键输入（接管期间按键不能混进传输流）。</summary>
    bool BlockInput { get; }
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
    string _currentDirectory = "";
    volatile ITerminalStreamFilter? _streamFilter;

    // 查找
    readonly List<SearchMatch> _matches = [];
    string _searchText = "";
    bool _searchCaseSensitive, _searchWholeWord, _searchRegex, _searchActive, _searchDirty;
    int _currentMatch = -1;
    string? _searchError;

    // 日志
    SessionLog? _log;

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

    /// <summary>
    /// 远端输出与按键的过滤器（ZMODEM 传输之类）。为空时输出照常送进终端、按键照常发给远端；
    /// 设置之后远端输出先经过它，它报告 <see cref="ITerminalStreamFilter.BlockInput"/> 为真时按键被拦住。任何线程都可以设置。
    /// </summary>
    public ITerminalStreamFilter? StreamFilter
    {
        get => _streamFilter;
        set => _streamFilter = value;
    }

    /// <summary>读写字幕缓冲时用的锁。</summary>
    public object Sync => _gate;

    /// <summary>窗口标题（远端通过操作系统命令设置的）。读之前先拿 <see cref="Sync"/>。</summary>
    public string Title
    {
        get { lock (_gate) return _title; }
    }

    /// <summary>Shell 通过 OSC 7 报告的当前目录；不知道时为空。</summary>
    public string CurrentDirectory
    {
        get { lock (_gate) return _currentDirectory; }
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

    // ------------------------------------------------------------ 查找

    /// <summary>查找文字、选项、当前匹配或高亮变了。可能在后台线程触发，界面层应投递到界面线程再重画。</summary>
    public event Action<TerminalSession>? SearchChanged;

    /// <summary>这次在找什么（最近一次查找的文字）；没有在查找时为空。</summary>
    public string SearchText { get { lock (_gate) return _searchActive ? _searchText : ""; } }
    public bool SearchCaseSensitive { get { lock (_gate) return _searchCaseSensitive; } }
    public bool SearchWholeWord { get { lock (_gate) return _searchWholeWord; } }
    public bool SearchRegex { get { lock (_gate) return _searchRegex; } }

    /// <summary>最近一次查找出的问题（正则表达式写法有误）；没有问题或没有在查找时为空。</summary>
    public string? SearchError { get { lock (_gate) { EnsureSearchFresh(); return _searchError; } } }

    /// <summary>当前匹配的序号（从 1 起，没有匹配时为 0）与匹配总数。</summary>
    public (int Current, int Total) SearchState
    {
        get { lock (_gate) { EnsureSearchFresh(); return (_currentMatch + 1, _matches.Count); } }
    }

    /// <summary>
    /// 按新的文字（或新的选项）在整个缓冲区（含回滚区）里查找，返回匹配数。
    /// 当前匹配定在视口里（或视口之后）的第一个匹配上，没有就绕回第一个；匹配不在视口里时把视口滚过去。
    /// </summary>
    public int Search(string text, bool caseSensitive = false, bool wholeWord = false, bool useRegex = false)
    {
        int count;
        lock (_gate)
        {
            _searchText = text;
            _searchCaseSensitive = caseSensitive;
            _searchWholeWord = wholeWord;
            _searchRegex = useRegex;
            _searchActive = text.Length > 0;
            _searchDirty = false;
            _currentMatch = -1;
            RecomputeMatches();
            if (_matches.Count > 0)
            {
                int top = _terminal.Buffer.ViewportY;
                int index = _matches.FindIndex(m => m.Line >= top);
                _currentMatch = index >= 0 ? index : 0;
                RevealMatch(_matches[_currentMatch]);
            }
            count = _matches.Count;
        }
        SearchChanged?.Invoke(this);
        return count;
    }

    /// <summary>
    /// 找下一个（<paramref name="direction"/> 为正）或上一个（为负）匹配，到两端时绕回去；把视口滚到匹配处。
    /// 返回当前匹配的序号（从 0 起）；没有匹配时为 -1。
    /// </summary>
    public int SearchNext(int direction)
    {
        int index;
        lock (_gate)
        {
            EnsureSearchFresh();
            if (_matches.Count == 0) return -1;
            int step = direction < 0 ? -1 : 1;
            _currentMatch = _currentMatch < 0 || _currentMatch >= _matches.Count
                ? (step > 0 ? 0 : _matches.Count - 1)
                : (_currentMatch + step + _matches.Count) % _matches.Count;
            RevealMatch(_matches[_currentMatch]);
            index = _currentMatch;
        }
        SearchChanged?.Invoke(this);
        return index;
    }

    /// <summary>停止查找：匹配、高亮一起清掉。</summary>
    public void ClearSearch()
    {
        bool had;
        lock (_gate)
        {
            had = _searchActive || _matches.Count > 0 || _searchError is not null;
            _searchActive = false;
            _searchText = "";
            _searchDirty = false;
            _searchError = null;
            _matches.Clear();
            _currentMatch = -1;
        }
        if (had) SearchChanged?.Invoke(this);
    }

    /// <summary>
    /// 缓冲区第 <paramref name="bufferRow"/> 行（含回滚的绝对行号）上被查找命中的列区间；当前匹配也标出来。
    /// 渲染高亮用。调用前先拿 <see cref="Sync"/>。
    /// </summary>
    public IReadOnlyList<SearchRange> SearchRanges(int bufferRow)
    {
        EnsureSearchFresh();
        if (!_searchActive || _matches.Count == 0) return [];
        // 匹配按行排好了：二分找到这一行的开头
        int lo = 0, hi = _matches.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_matches[mid].Line < bufferRow) lo = mid + 1;
            else hi = mid;
        }
        if (lo >= _matches.Count || _matches[lo].Line != bufferRow) return [];
        List<SearchRange> ranges = [];
        for (int i = lo; i < _matches.Count && _matches[i].Line == bufferRow; i++)
            ranges.Add(new SearchRange(_matches[i].StartColumn, _matches[i].EndColumn, i == _currentMatch));
        return ranges;
    }

    /// <summary>缓冲区内容变过之后（新输出、缩放重排、清屏）才比较脏：在下次用到匹配时再重算。</summary>
    void EnsureSearchFresh()
    {
        if (!_searchDirty) return;
        _searchDirty = false;
        var previous = _currentMatch >= 0 && _currentMatch < _matches.Count ? _matches[_currentMatch] : (SearchMatch?)null;
        RecomputeMatches();
        if (_matches.Count == 0) { _currentMatch = -1; return; }
        if (previous is { } old)
        {
            // 尽量还停在原来那个匹配（或者它后面最近的一个）上
            int index = _matches.FindIndex(m => m.Line == old.Line && m.StartColumn == old.StartColumn);
            if (index < 0) index = _matches.FindIndex(m => m.Line >= old.Line);
            _currentMatch = index >= 0 ? index : _matches.Count - 1;
        }
        else if (_currentMatch < 0) _currentMatch = 0;
        else if (_currentMatch >= _matches.Count) _currentMatch = _matches.Count - 1;
    }

    /// <summary>把整块缓冲区重新扫一遍。调用前先拿锁。</summary>
    void RecomputeMatches()
    {
        _matches.Clear();
        _searchError = null;
        if (!_searchActive) { _currentMatch = -1; return; }

        Regex? regex = null;
        if (_searchRegex)
        {
            try
            {
                // 「全字匹配」与正则一起用：把整段包成词的边界
                string pattern = _searchWholeWord ? @"\b(?:" + _searchText + @")\b" : _searchText;
                regex = new Regex(pattern, RegexOptions.CultureInvariant | (_searchCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase));
            }
            catch (ArgumentException error)
            {
                _searchError = "正则表达式写法有误：" + error.Message;
                _currentMatch = -1;
                return;
            }
        }
        StringComparison comparison = _searchCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        var buffer = _terminal.Buffer;
        int total = buffer.ScrollbackCount + buffer.Rows;
        var text = new StringBuilder(256);
        var columns = new List<int>(256);
        for (int line = 0; line < total; line++)
        {
            var row = buffer.GetLine(line);
            if (row is null) continue;
            LineText(row, text, columns);
            if (text.Length == 0) continue;
            string content = text.ToString();
            if (regex is not null)
            {
                foreach (Match match in regex.Matches(content))
                {
                    if (match.Length == 0) continue;   // 空匹配（例如 `a*`）不当作命中
                    AddMatch(_matches, line, columns, match.Index, match.Length);
                }
            }
            else
            {
                int at = 0;
                int step = Math.Max(1, _searchText.Length);
                while (at <= content.Length - _searchText.Length)
                {
                    int found = content.IndexOf(_searchText, at, comparison);
                    if (found < 0) break;
                    if (_searchWholeWord && !IsWholeWord(content, found, _searchText.Length)) { at = found + 1; continue; }
                    AddMatch(_matches, line, columns, found, _searchText.Length);
                    at = found + step;
                }
            }
        }
    }

    static void AddMatch(List<SearchMatch> matches, int line, List<int> columns, int index, int length)
    {
        if (index < 0 || length <= 0 || index + length >= columns.Count) return;
        matches.Add(new SearchMatch(line, columns[index], columns[index + length]));
    }

    static bool IsWholeWord(string text, int index, int length)
    {
        static bool WordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        bool before = index > 0 && WordChar(text[index - 1]);
        bool after = index + length < text.Length && WordChar(text[index + length]);
        return !before && !after;
    }

    /// <summary>
    /// 把一行缓冲区变成文字（行尾空白去掉），并给出每个 UTF-16 字符所在的起始列；
    /// <c>columns[文字长度]</c> 是最后一个字符的终点列。与 <see cref="ScreenText"/> 的口径一致。
    /// </summary>
    static void LineText(IBufferLine line, StringBuilder text, List<int> columns)
    {
        text.Clear();
        columns.Clear();
        int length = line.Length;
        int endColumn = 0;
        for (int col = 0; col < length; col++)
        {
            var cell = line[col];
            if (cell.Width == 0) continue;   // 宽字符的续格
            int code = cell.Code <= 0 ? 32 : cell.Code;
            if (code < 0x10000)
            {
                text.Append((char)code);
                columns.Add(col);
            }
            else
            {
                text.Append(char.ConvertFromUtf32(code));
                columns.Add(col);
                columns.Add(col);
            }
            endColumn = col + cell.Width;
        }
        columns.Add(endColumn);
        // 行尾的空白（没写过的格子当空格）去掉
        int end = text.Length;
        while (end > 0 && text[end - 1] == ' ') end--;
        if (end == text.Length) return;
        text.Length = end;
        // columns 原来有「原长度 + 1」项：留到第 end 项（文字长度是 end 时，它的终点列就是第 end 项）
        columns.RemoveRange(end + 1, columns.Count - end - 1);
    }

    /// <summary>把视口滚到某个匹配那里（已经看得见就不动）。调用前先拿锁。</summary>
    void RevealMatch(SearchMatch match)
    {
        var buffer = _terminal.Buffer;
        int rows = _terminal.Rows;
        int top = buffer.ViewportY;
        if (match.Line >= top && match.Line < top + rows) return;
        int desired = Math.Clamp(match.Line - rows / 2, 0, buffer.ScrollbackCount);
        int delta = desired - top;
        if (delta != 0) _terminal.ScrollLines(delta, suppressScrollEvent: true);
    }

    // ------------------------------------------------------------ 日志

    /// <summary>正在写日志时写的是哪个文件；没有在写日志时为空。</summary>
    public string? LogFilePath { get { lock (_gate) return _log?.Path; } }

    /// <summary>
    /// 开始把远端输出写进日志文件。<paramref name="append"/> 为假时覆盖已有文件；
    /// <paramref name="includeTerminalCode"/> 为真时把终端控制序列原样写进去；<paramref name="withTimestamps"/> 为真时每行前面写时间。
    /// 已经在写别的日志文件的话，先停掉原来那个。
    /// </summary>
    public void StartLogging(string path, bool append = true, bool includeTerminalCode = false, bool withTimestamps = false)
    {
        lock (_gate)
        {
            _log?.Dispose();
            _log = new SessionLog(path, append, includeTerminalCode, withTimestamps);
        }
        Changed?.Invoke(this);
    }

    /// <summary>停止写日志（没有在写时什么也不做）。</summary>
    public void StopLogging()
    {
        SessionLog? log;
        lock (_gate)
        {
            log = _log;
            _log = null;
        }
        if (log is null) return;
        log.Dispose();
        Changed?.Invoke(this);
    }

    // ------------------------------------------------------------ 远端 → 终端

    /// <summary>送入一段远端输出。任何线程都可调用。</summary>
    public void Feed(byte[] data, int length)
    {
        if (length <= 0) return;
        if (_streamFilter is { } filter)
        {
            byte[] filtered = filter.Filter(data.AsSpan(0, length));
            if (filtered.Length == 0) return;
            data = filtered;
            length = filtered.Length;
        }
        bool searching;
        lock (_gate)
        {
            _terminal.Feed(data, length);
            _log?.Write(data.AsSpan(0, length));
            searching = _searchActive;
            if (searching) _searchDirty = true;
        }
        Changed?.Invoke(this);
        if (searching) SearchChanged?.Invoke(this);
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        Feed(data.ToArray(), data.Length);
    }

    /// <summary>连接断开了：以后不再有输出。</summary>
    public void Disconnected() => Changed?.Invoke(this);

    // ------------------------------------------------------------ 终端 → 远端

    /// <summary>发送键盘输入的一个字符序列（按键已按终端协议换算好）。</summary>
    public void Send(string sequence) => Send(Encoding.UTF8.GetBytes(sequence));

    public void Send(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        if (_streamFilter is { BlockInput: true }) return;
        byte[] copy = data.ToArray();
        _inputLog?.Invoke(copy);
        Sender?.Send(copy);
        // 用户一有输入就回到最底部，与新输出保持同步
        ScrollToBottom();
    }

    /// <summary>
    /// 发送中断信号（Xshell 的「发送中断信号」）：发送中断字符（Ctrl+C，0x03）。
    /// 安全外壳协议库（SSH.NET）的通道对象有 SSH「break」请求，但外壳流（ShellStream）没有公开底层通道，
    /// 拿不到真正的 break 请求入口，所以这里按终端的通用约定发送 0x03。
    /// </summary>
    public void SendBreak() => Send("\x03");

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
        bool searching;
        lock (_gate)
        {
            if (_terminal.Cols == columns && _terminal.Rows == rows) return;
            _terminal.Resize(columns, rows);
            // 缩放会重排换行：原来记下的匹配位置不作数了
            searching = _searchActive;
            if (searching) _searchDirty = true;
        }
        Sender?.Resize(columns, rows, widthPixels, heightPixels);
        Changed?.Invoke(this);
        if (searching) SearchChanged?.Invoke(this);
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
        bool searching;
        lock (_gate)
        {
            if (_terminal.Buffer.ScrollbackCount == 0) return;
            _selection.SelectNone();
            _terminal.Buffer.DiscardScrollback();
            // 回滚区的行没了，匹配的行号都要重算
            searching = _searchActive;
            if (searching) _searchDirty = true;
        }
        Changed?.Invoke(this);
        if (searching) SearchChanged?.Invoke(this);
    }

    /// <summary>清除屏幕与回滚缓冲区：终端恢复成什么都没有的样子（远端设置的各种模式不动）。</summary>
    public void ClearScreenAndScrollback()
    {
        bool searching;
        lock (_gate)
        {
            _selection.SelectNone();
            if (_terminal.Buffer is XtermSharp.Net.Buffer buffer) buffer.Clear();
            searching = _searchActive;
            if (searching) _searchDirty = true;
        }
        Changed?.Invoke(this);
        if (searching) SearchChanged?.Invoke(this);
    }

    // ------------------------------------------------------------ 引擎回调

    public override void Send(byte[] data)
    {
        if (_streamFilter is { BlockInput: true }) return;
        Sender?.Send(data);
    }

    public override void SetTerminalTitle(Terminal source, string title)
    {
        lock (_gate) _title = title;
        Changed?.Invoke(this);
    }

    public override void SetCurrentDirectory(Terminal source, string path)
    {
        lock (_gate) _currentDirectory = path;
        Changed?.Invoke(this);
    }

    public override void ShowCursor(Terminal source) => Changed?.Invoke(this);
}
