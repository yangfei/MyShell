using System.Net.Sockets;
using System.Text;
using MyShell.TermCore;

namespace MyShell.Core.Protocols;

/// <summary>
/// Rlogin（RFC 1282）终端传输：连上之后先发本地用户名、远端用户名、终端类型、终端速度 4 个零结尾字符串，
/// 再发初始窗口大小控制序列；之后读取线程把远端字节送进终端，按键原样写回远端。
/// 读取方向会去掉远端发来的窗口变化控制消息（0xFF 0xFF 's' 's' 加 8 字节），不会显示到屏幕上。
/// </summary>
public sealed class RloginClient : ITerminalTransport
{
    /// <summary>默认报给远端的终端速度。</summary>
    public const string DefaultTerminalSpeed = "38400";

    /// <summary>初始窗口大小控制序列的前缀字节。</summary>
    public const byte InitialWindowSizePrefix = 0x80;

    const byte Iac = 0xFF;

    readonly TcpClient _socket;
    readonly NetworkStream _stream;
    readonly TerminalSession _session;
    readonly RloginStreamParser _parser;
    readonly Thread _reader;
    readonly object _writeGate = new();
    readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long _sent, _received;
    int _closed;   // 0 未断开，1 已断开
    int _disposed;
    int _remoteColumns, _remoteRows, _remoteWidthPixels, _remoteHeightPixels;

    RloginClient(TcpClient socket, NetworkStream stream, TerminalSession session)
    {
        _socket = socket;
        _stream = stream;
        _session = session;
        _parser = new RloginStreamParser(OnRemoteWindowSize);
        _reader = new Thread(ReadLoop) { Name = "Rlogin 终端读取", IsBackground = true };
        _session.Sender = this;
        _reader.Start();
    }

    /// <summary>
    /// 连接远端并接上终端会话：连上后立刻发握手（4 个零结尾字符串加初始窗口大小控制序列）。
    /// 连不上或超时抛异常（超时抛 <see cref="TimeoutException"/>）。
    /// </summary>
    public static async Task<RloginClient> ConnectAsync(string host, int port, string localUserName, string remoteUserName,
        string terminalType, int columns, int rows, int widthPixels, int heightPixels, TimeSpan timeout,
        TerminalSession session, CancellationToken cancellationToken = default)
    {
        var socket = new TcpClient { NoDelay = true };
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            NetworkStream stream = socket.GetStream();
            byte[] handshake = BuildHandshake(localUserName, remoteUserName, terminalType, DefaultTerminalSpeed,
                columns, rows, widthPixels, heightPixels);
            await stream.WriteAsync(handshake, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return new RloginClient(socket, stream, session);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"连接 {host}:{port} 超时");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 构造 Rlogin 握手字节：4 个以 0 结尾的字符串（本地用户名、远端用户名、终端类型、终端速度），
    /// 后面紧跟初始窗口大小控制序列（<see cref="InitialWindowSizePrefix"/> 加 行、列、像素宽、像素高，各 2 字节大端）。
    /// </summary>
    public static byte[] BuildHandshake(string localUserName, string remoteUserName, string terminalType, string terminalSpeed,
        int columns, int rows, int widthPixels, int heightPixels)
    {
        var bytes = new List<byte>(64);
        AppendCString(bytes, localUserName);
        AppendCString(bytes, remoteUserName);
        AppendCString(bytes, terminalType);
        AppendCString(bytes, terminalSpeed);
        bytes.Add(InitialWindowSizePrefix);
        AppendSize(bytes, rows, columns, widthPixels, heightPixels);
        return bytes.ToArray();
    }

    /// <summary>窗口大小变化控制序列：0xFF 0xFF 's' 's' 加 行、列、像素宽、像素高，各 2 字节大端。</summary>
    public static byte[] BuildWindowSizeChange(int columns, int rows, int widthPixels, int heightPixels)
    {
        var bytes = new List<byte>(12) { Iac, Iac, (byte)'s', (byte)'s' };
        AppendSize(bytes, rows, columns, widthPixels, heightPixels);
        return bytes.ToArray();
    }

    static void AppendCString(List<byte> bytes, string? text)
    {
        if (!string.IsNullOrEmpty(text)) bytes.AddRange(Encoding.UTF8.GetBytes(text));
        bytes.Add(0);
    }

    static void AppendSize(List<byte> bytes, int rows, int columns, int widthPixels, int heightPixels)
    {
        AppendUInt16(bytes, rows);
        AppendUInt16(bytes, columns);
        AppendUInt16(bytes, widthPixels);
        AppendUInt16(bytes, heightPixels);
    }

    static void AppendUInt16(List<byte> bytes, int value)
    {
        int clamped = Math.Clamp(value, 0, ushort.MaxValue);
        bytes.Add((byte)(clamped >> 8));
        bytes.Add((byte)(clamped & 0xFF));
    }

    /// <summary>已经断开。参数是原因（正常关闭时为空）。</summary>
    public event Action<string?>? Closed;

    /// <summary>断开时（无论什么原因）完成，用来等这次会话结束。</summary>
    public Task Completion => _completion.Task;

    public long BytesSent => Interlocked.Read(ref _sent);
    public long BytesReceived => Interlocked.Read(ref _received);

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>最近一次从远端窗口变化控制消息里读到的窗口大小（列、行、像素宽、像素高）；没收到过时为空。</summary>
    public (int Columns, int Rows, int WidthPixels, int HeightPixels)? RemoteWindowSize
    {
        get
        {
            if (Volatile.Read(ref _remoteColumns) == 0 && Volatile.Read(ref _remoteRows) == 0) return null;
            return (Volatile.Read(ref _remoteColumns), Volatile.Read(ref _remoteRows),
                Volatile.Read(ref _remoteWidthPixels), Volatile.Read(ref _remoteHeightPixels));
        }
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        if (IsClosed || data.IsEmpty) return;
        Write(data.ToArray());
    }

    public void Resize(int columns, int rows, int widthPixels, int heightPixels)
    {
        if (IsClosed) return;
        Write(BuildWindowSizeChange(columns, rows, widthPixels, heightPixels));
    }

    void OnRemoteWindowSize(int columns, int rows, int widthPixels, int heightPixels)
    {
        Volatile.Write(ref _remoteColumns, columns);
        Volatile.Write(ref _remoteRows, rows);
        Volatile.Write(ref _remoteWidthPixels, widthPixels);
        Volatile.Write(ref _remoteHeightPixels, heightPixels);
    }

    void Write(byte[] data)
    {
        if (data.Length == 0 || IsClosed) return;
        lock (_writeGate)
        {
            if (IsClosed) return;
            try
            {
                _stream.Write(data, 0, data.Length);
                _stream.Flush();
                Interlocked.Add(ref _sent, data.Length);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Finish(error.Message);
            }
        }
    }

    void ReadLoop()
    {
        byte[] buffer = new byte[32 * 1024];
        try
        {
            while (!IsClosed)
            {
                int count = _stream.Read(buffer, 0, buffer.Length);
                if (count <= 0) break;
                Interlocked.Add(ref _received, count);
                byte[] data = _parser.Process(buffer.AsSpan(0, count));
                if (data.Length > 0) _session.Feed(data, data.Length);
            }
            byte[] tail = _parser.Flush();
            if (tail.Length > 0) _session.Feed(tail, tail.Length);
            Finish(null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Finish(error.Message);
        }
    }

    /// <summary>断开：只通知一次，把会话与这个传输分开。</summary>
    void Finish(string? reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        if (_session.Sender == this) _session.Sender = null;
        _session.Disconnected();
        Closed?.Invoke(reason);
        _completion.TrySetResult();
    }

    public void Dispose()
    {
        Finish(null);
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_writeGate)
        {
            try { _stream.Dispose(); } catch { }
            try { _socket.Dispose(); } catch { }
        }
    }
}

/// <summary>
/// 远端 Rlogin 数据流过滤：普通字节原样送出，窗口变化控制消息（0xFF 0xFF 's' 's' 加 8 字节）解析后去掉。
/// 控制消息可能被 TCP 拆成几段到达，所以缓存没凑齐的前缀字节，等下一段来了再判断。
/// </summary>
public sealed class RloginStreamParser
{
    static readonly byte[] Prefix = [0xFF, 0xFF, (byte)'s', (byte)'s'];

    readonly List<byte> _pending = [];
    readonly Action<int, int, int, int>? _windowSizeChanged;

    /// <param name="windowSizeChanged">解析到窗口变化控制消息时回调，参数：列、行、像素宽、像素高。</param>
    public RloginStreamParser(Action<int, int, int, int>? windowSizeChanged = null)
    {
        _windowSizeChanged = windowSizeChanged;
    }

    /// <summary>喂入一段远端字节，返回应当送进终端的普通数据（控制消息被去掉）。</summary>
    public byte[] Process(ReadOnlySpan<byte> input)
    {
        _pending.AddRange(input.ToArray());
        var output = new List<byte>(_pending.Count);
        int at = 0;
        while (at < _pending.Count)
        {
            if (_pending[at] != 0xFF)
            {
                output.Add(_pending[at++]);
                continue;
            }
            int remaining = _pending.Count - at;
            if (remaining < 12)
            {
                if (CanBeControlPrefix(_pending, at)) break;   // 可能是控制消息的开头，等后面的字节
                output.Add(_pending[at++]);
                continue;
            }
            if (_pending[at + 1] == 0xFF && _pending[at + 2] == (byte)'s' && _pending[at + 3] == (byte)'s')
            {
                int rows = (_pending[at + 4] << 8) | _pending[at + 5];
                int columns = (_pending[at + 6] << 8) | _pending[at + 7];
                int widthPixels = (_pending[at + 8] << 8) | _pending[at + 9];
                int heightPixels = (_pending[at + 10] << 8) | _pending[at + 11];
                _windowSizeChanged?.Invoke(columns, rows, widthPixels, heightPixels);
                at += 12;
                continue;
            }
            output.Add(_pending[at++]);
        }
        if (at > 0) _pending.RemoveRange(0, at);
        return output.ToArray();
    }

    /// <summary>数据流结束时把还没凑成控制消息的尾部字节当作普通数据交出来。</summary>
    public byte[] Flush()
    {
        byte[] rest = _pending.ToArray();
        _pending.Clear();
        return rest;
    }

    static bool CanBeControlPrefix(List<byte> bytes, int start)
    {
        int count = bytes.Count - start;
        int compare = Math.Min(count, Prefix.Length);
        for (int i = 1; i < compare; i++)
            if (bytes[start + i] != Prefix[i]) return false;
        return true;
    }
}