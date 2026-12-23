using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace MyShell.TermCore;

/// <summary>
/// 会话日志：把远端送来的输出写进文本文件。
/// 默认去掉终端控制序列（只留屏幕上看得见的字）；换行统一成 Windows 的回车换行；可以每行前面写上时间。
/// 跨数据块拆开的多字节字符（UTF-8 的一个字被分成两块送来）和没写完的转义序列都由它自己接上。
/// </summary>
public sealed class SessionLog : IDisposable
{
    readonly object _gate = new();
    readonly StreamWriter _writer;
    readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    readonly char[] _chars = new char[8192];
    readonly bool _includeCode, _withTimestamps;
    // 0 正常；1 刚收到 ESC；2 CSI（ESC [ ...）；3 OSC（ESC ] ...）；4 OSC 里收到 ESC；5 字符集选择（ESC ( B 之类）
    int _state;
    bool _lineStart = true;      // 下一个写出的字符在行首（要写时间戳）
    bool _pendingCr;             // 上一个字符是回车：等下一个字符来判断是不是回车换行
    bool _closed;

    public string Path { get; }

    /// <summary>
    /// 打开一个日志文件。<paramref name="append"/> 为假时覆盖已有文件；
    /// <paramref name="includeTerminalCode"/> 为真时把终端控制序列原样写进去；
    /// <paramref name="withTimestamps"/> 为真时每行前面写上当天的日期时间。
    /// </summary>
    public SessionLog(string path, bool append, bool includeTerminalCode, bool withTimestamps)
    {
        Path = System.IO.Path.GetFullPath(path);
        string? folder = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        // 允许别的程序（记事本、日志查看器）在记录期间读这个文件
        var stream = new FileStream(Path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
        _includeCode = includeTerminalCode;
        _withTimestamps = withTimestamps;
    }

    /// <summary>写一段远端输出。任何线程都可调用；写不进去（磁盘满了之类）不会往调用方抛。</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        lock (_gate)
        {
            if (_closed) return;
            try
            {
                int count = _decoder.GetChars(data, _chars, flush: false);
                if (_includeCode)
                {
                    _writer.Write(_chars, 0, count);
                }
                else
                {
                    for (int i = 0; i < count; i++) Process(_chars[i]);
                }
                _writer.Flush();
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                // 日志写不进去不能把会话带坏
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            try { _writer.Dispose(); } catch (Exception error) when (error is IOException) { }
        }
    }

    void Process(char c)
    {
        if (_pendingCr)
        {
            _pendingCr = false;
            if (c == '\n') { NewLine(); return; }
            NewLine();
            // 单独的「回车」也算换行；接着照常处理这个字符
        }
        switch (_state)
        {
            case 0:
                if (c == '\x1b') { _state = 1; return; }
                if (c == '\r') { _pendingCr = true; return; }
                if (c == '\n') { NewLine(); return; }
                if (c == '\t') { Put('\t'); return; }
                if (c < ' ' || c == '\x7f') return;   // 退格、响铃、换页这些控制字符不写
                Put(c);
                return;
            case 1:   // 刚收到 ESC
                if (c == '[') _state = 2;
                else if (c == ']') _state = 3;
                else if (c is '(' or ')' or '*' or '+' or '#' or '%') _state = 5;
                else _state = 0;    // 两字节的转义序列（ESC =、ESC > 之类）
                return;
            case 2:   // CSI：参数与中间字节在 0x20–0x3F，终止字节在 0x40–0x7E
                if (c >= '@' && c <= '~') _state = 0;
                return;
            case 3:   // OSC：字符串，直到 BEL 或 ESC \
                if (c == '\x07') _state = 0;
                else if (c == '\x1b') _state = 4;
                return;
            case 4:
                _state = c == '\\' ? 0 : c == '[' ? 2 : 3;
                return;
            case 5:
                _state = 0;
                return;
        }
    }

    void Put(char c)
    {
        if (_lineStart)
        {
            _lineStart = false;
            if (_withTimestamps) _writer.Write(DateTime.Now.ToString("[yyyy-MM-dd HH:mm:ss] ", CultureInfo.InvariantCulture));
        }
        _writer.Write(c);
    }

    void NewLine()
    {
        _writer.Write("\r\n");
        _lineStart = true;
    }
}