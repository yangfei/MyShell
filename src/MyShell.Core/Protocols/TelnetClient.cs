using System.Net.Sockets;
using MyShell.TermCore;

namespace MyShell.Core.Protocols;

/// <summary>
/// Telnet 终端传输：TcpClient 连上远端，读取线程把远端字节交给 <see cref="TelnetProtocol"/> 解析
/// （IAC 协商与子协商、0xFF 反转义），普通数据送进终端、应答写回远端；
/// 发送方向做 0xFF 转义；窗口大小变化时按已经协商打开的 NAWS 发窗口大小子协商。
/// </summary>
public sealed class TelnetClient : ITerminalTransport
{
    readonly TcpClient _socket;
    readonly NetworkStream _stream;
    readonly TerminalSession _session;
    readonly TelnetProtocol _protocol;
    readonly Thread _reader;
    readonly object _writeGate = new();
    readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long _sent, _received;
    int _closed;   // 0 未断开，1 已断开
    int _disposed;

    TelnetClient(TcpClient socket, NetworkStream stream, TerminalSession session, TelnetProtocol protocol)
    {
        _socket = socket;
        _stream = stream;
        _session = session;
        _protocol = protocol;
        _reader = new Thread(ReadLoop) { Name = "Telnet 终端读取", IsBackground = true };
        _session.Sender = this;
        _reader.Start();
    }

    /// <summary>连接远端并接上终端会话。连不上或超时抛异常（超时抛 <see cref="TimeoutException"/>）。</summary>
    public static async Task<TelnetClient> ConnectAsync(string host, int port, int columns, int rows, string terminalType,
        TimeSpan timeout, TerminalSession session, CancellationToken cancellationToken = default)
    {
        var socket = new TcpClient { NoDelay = true };
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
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
        return new TelnetClient(socket, socket.GetStream(), session, new TelnetProtocol(columns, rows, terminalType));
    }

    /// <summary>已经断开。参数是原因（正常关闭时为空）。</summary>
    public event Action<string?>? Closed;

    /// <summary>断开时（无论什么原因）完成，用来等这次会话结束。</summary>
    public Task Completion => _completion.Task;

    public long BytesSent => Interlocked.Read(ref _sent);
    public long BytesReceived => Interlocked.Read(ref _received);

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public void Send(ReadOnlySpan<byte> data)
    {
        if (IsClosed || data.IsEmpty) return;
        Write(TelnetProtocol.EscapeData(data));
    }

    public void Resize(int columns, int rows, int widthPixels, int heightPixels)
    {
        if (IsClosed) return;
        byte[] window = _protocol.Resize(columns, rows);
        if (window.Length > 0) Write(window);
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
                var result = _protocol.Process(buffer.AsSpan(0, count));
                if (result.Reply.Length > 0) Write(result.Reply);
                if (result.Data.Length > 0) _session.Feed(result.Data, result.Data.Length);
            }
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