using MyShell.TermCore;
using Renci.SshNet;

namespace MyShell.Core.Ssh;

/// <summary>
/// 把终端会话接到一个已经打开的终端外壳上：后台线程持续读取远端的输出送进终端，按键写回远端，窗口大小变化时通知远端。
/// </summary>
public sealed class SshTerminalTransport : ITerminalSender, IDisposable
{
    readonly ShellStream _stream;
    readonly TerminalSession _session;
    readonly SshConnection? _connection;
    readonly Thread _reader;
    readonly object _writeGate = new();
    readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long _sent, _received;
    int _closed;   // 0 未断开，1 已断开

    SshTerminalTransport(ShellStream stream, TerminalSession session, SshConnection? connection)
    {
        _stream = stream;
        _session = session;
        _connection = connection;
        _reader = new Thread(ReadLoop) { Name = "SSH 终端读取", IsBackground = true };
        _stream.Closed += (_, _) => Finish("远端关闭了外壳");
        _stream.ErrorOccurred += (_, e) => Finish(e.Exception.Message);
        if (connection is not null) connection.Failed += OnConnectionFailed;
        _session.Sender = this;
        _reader.Start();
    }

    /// <summary>
    /// 在连接上打开终端外壳并接到会话上。
    /// </summary>
    public static SshTerminalTransport Attach(SshConnection connection, TerminalSession session, int columns, int rows,
        int widthPixels, int heightPixels, string terminalName = "xterm-256color") =>
        new(connection.OpenShell(columns, rows, widthPixels, heightPixels, terminalName), session, connection);

    /// <summary>已经断开。参数是原因（正常关闭时为空）。</summary>
    public event Action<SshTerminalTransport, string?>? Closed;

    /// <summary>断开时（无论什么原因）完成，用来等这次外壳结束。</summary>
    public Task Completion => _completion.Task;

    /// <summary>收到一段远端输出（已经送进终端）。参数：传输、缓冲区、有效字节数。在读取线程上触发，缓冲区用完即回收。</summary>
    public event Action<SshTerminalTransport, byte[], int>? Output;

    /// <summary>累计发出去与收到的字节数（状态栏显示速率用）。</summary>
    public long BytesSent => Interlocked.Read(ref _sent);
    public long BytesReceived => Interlocked.Read(ref _received);

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public void Send(ReadOnlySpan<byte> data)
    {
        if (IsClosed || data.IsEmpty) return;
        lock (_writeGate)
        {
            try
            {
                // 这个版本的外壳流写入是带缓冲的：不刷新，数据就一直压在本地，远端收不到（表现为敲键盘没反应）。
                // 终端每敲一个键都要立刻送到远端，所以写完马上刷新。
                byte[] array = data.ToArray();
                _stream.Write(array, 0, array.Length);
                _stream.Flush();
                Interlocked.Add(ref _sent, data.Length);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Finish(error.Message);
            }
        }
    }

    public void Resize(int columns, int rows, int widthPixels, int heightPixels)
    {
        if (IsClosed) return;
            try
            {
                _stream.ChangeWindowSize((uint)columns, (uint)rows, (uint)widthPixels, (uint)heightPixels);
                // 与写入同一个缓冲：不刷新的话这条通知也压在本地
                _stream.Flush();
            }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Finish(error.Message);
        }
    }

    void OnConnectionFailed(SshConnection connection, Exception error) => Finish(error.Message);

    void ReadLoop()
    {
        var buffer = new byte[32 * 1024];
        try
        {
            while (!IsClosed)
            {
                int count = _stream.Read(buffer);
                if (count <= 0) break;
                Interlocked.Add(ref _received, count);
                _session.Feed(buffer, count);
                Output?.Invoke(this, buffer, count);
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
        if (_connection is not null) _connection.Failed -= OnConnectionFailed;
        if (_session.Sender == this) _session.Sender = null;
        _session.Disconnected();
        _completion.TrySetResult();
        Closed?.Invoke(this, reason);
    }

    public void Dispose()
    {
        Finish(null);
        try { _stream.Dispose(); } catch { }
    }
}
