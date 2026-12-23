using System.IO.Ports;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Core.Serial;

/// <summary>
/// 串口终端：把终端接到本机的一个串口（COM 口）。打开串口后后台线程持续读取字节送进终端，
/// 按键写回串口；窗口缩放不通知串口。打开失败、串口被拔掉（读取报错）都会改状态并给出说明；
/// 断开、重连、自动重连的语义与安全外壳协议连接一致。
/// </summary>
public sealed class SerialConnection : ITerminalConnectionHost, ITerminalSender
{
    readonly SessionEntry _entry;
    readonly object _gate = new();
    readonly object _writeGate = new();
    SerialPort? _port;
    Task? _worker;
    TaskCompletionSource<ConnectionState>? _settled;
    CancellationTokenSource? _cancellation;
    int _commandVersion;   // 用户每断开一次加一：正在进行的流程据此知道自己过时了
    int _columns = 80, _rows = 24;
    int _disposed;

    public SerialConnection(SessionEntry entry)
    {
        _entry = entry;
        Session = new TerminalSession(new TerminalOptions
        {
            Cols = _columns,
            Rows = _rows,
            Scrollback = entry.Terminal.ScrollbackLines is { } lines and >= 0 ? lines : 1000,
            TermName = entry.Terminal.TerminalType ?? "xterm-256color",
            CursorBlink = entry.Terminal.CursorBlink ?? true,
            CursorStyle = (entry.Terminal.Cursor, entry.Terminal.CursorBlink ?? true) switch
            {
                (CursorShape.Underline, true) => CursorStyle.BlinkUnderline,
                (CursorShape.Underline, false) => CursorStyle.SteadyUnderline,
                (CursorShape.Bar, true) => CursorStyle.BlinkingBar,
                (CursorShape.Bar, false) => CursorStyle.SteadyBar,
                (_, true) => CursorStyle.BlinkBlock,
                _ => CursorStyle.SteadyBlock,
            },
        });
        // 一开始就接上：串口还没打开时按键被丢掉，不会出错
        Session.Sender = this;
    }

    public SessionEntry Entry => _entry;

    public TerminalSession Session { get; }

    public ConnectionState State { get; private set; } = ConnectionState.Idle;

    public string? Message { get; private set; }

    /// <summary>串口没有安全外壳协议连接。</summary>
    public SshConnection? Connection => null;

    public event Action<ITerminalConnectionHost>? Changed;

    public async Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        TaskCompletionSource<ConnectionState> settled;
        lock (_gate)
        {
            _columns = Math.Max(columns, 2);
            _rows = Math.Max(rows, 1);
            if (Volatile.Read(ref _disposed) != 0) return ConnectionState.Disconnected;
            if (_worker is { IsCompleted: false }) return State;
            _cancellation?.Dispose();
            var cancellation = _cancellation = new CancellationTokenSource();
            settled = _settled = new TaskCompletionSource<ConnectionState>(TaskCreationOptions.RunContinuationsAsynchronously);
            int version = ++_commandVersion;
            _worker = Task.Run(() => RunAsync(version, settled, cancellation.Token));
        }
        return await settled.Task.ConfigureAwait(false);
    }

    public void Reconnect()
    {
        Task? worker;
        int version;
        lock (_gate) { worker = _worker; version = _commandVersion; }
        _ = WaitForPreviousAndReconnectAsync(worker, version);
    }

    async Task WaitForPreviousAndReconnectAsync(Task? worker, int version)
    {
        if (worker is not null)
        {
            try { await worker.ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException) { /* 上一次流程的失败已经报告过了 */ }
        }
        lock (_gate)
        {
            if (version != _commandVersion || Volatile.Read(ref _disposed) != 0) return;
        }
        await ConnectAsync(_columns, _rows).ConfigureAwait(false);
    }

    /// <summary>窗口大小变了：串口不通知窗口大小，只调整终端网格。</summary>
    public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        _columns = Math.Max(columns, 2);
        _rows = Math.Max(rows, 1);
        Session.Resize(_columns, _rows, widthPixels, heightPixels);
    }

    public void Disconnect()
    {
        SerialPort? port;
        bool notify;
        lock (_gate)
        {
            notify = _settled is not null
                || State is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting
                || (State == ConnectionState.Disconnected && Message is not null);
            _commandVersion++;
            _cancellation?.Cancel();
            port = _port;
            _port = null;
        }
        ClosePort(port);
        // 主动断开之后显示的都是「已断开」（说明为空）
        if (notify) Set(ConnectionState.Disconnected, null);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        SerialPort? port;
        lock (_gate)
        {
            _commandVersion++;
            _cancellation?.Cancel();
            port = _port;
            _port = null;
            State = ConnectionState.Disconnected;
            Message = null;
            _settled?.TrySetResult(ConnectionState.Disconnected);
            _settled = null;
        }
        ClosePort(port);
        // 标签关掉（或者程序退出）时把日志文件收尾
        Session.StopLogging();
        Session.Sender = null;
    }

    // ------------------------------------------------------------ 后台流程

    async Task RunAsync(int version, TaskCompletionSource<ConnectionState> settled, CancellationToken cancellationToken)
    {
        if (!SetIfCurrent(version, ConnectionState.Connecting, null))
        {
            settled.TrySetResult(ConnectionState.Disconnected);
            return;
        }
        bool everConnected = false;
        int failures = 0;
        var policy = new RetryPolicy(maxAttempts: 0,
            initialDelay: TimeSpan.FromSeconds(Math.Max(_entry.ReconnectIntervalSeconds, 1)), maxDelay: TimeSpan.FromSeconds(60));
        while (true)
        {
            string? reason = null;
            SerialPort? port = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                SerialSettings settings = _entry.Serial;
                if (settings.Validate() is { } problem) throw new InvalidOperationException(problem);
                port = OpenPort(settings);

                var lost = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                {
                    if (Volatile.Read(ref _disposed) != 0 || version != _commandVersion)
                    {
                        ClosePort(port);
                        settled.TrySetResult(ConnectionState.Disconnected);
                        return;
                    }
                    _port = port;
                }
                var reader = new Thread(() => ReadLoop(port, version, lost)) { Name = "串口读取", IsBackground = true };
                reader.Start();
                everConnected = true;
                failures = 0;
                if (!SetIfCurrent(version, ConnectionState.Connected, null))
                {
                    lock (_gate) { if (_port == port) _port = null; }
                    ClosePort(port);
                    return;
                }

                string? lostReason = await lost.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate) { if (_port == port) _port = null; }
                ClosePort(port);
                port = null;
                reason = string.IsNullOrWhiteSpace(lostReason) ? "串口关闭了" : lostReason;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SerialPort? stale;
                lock (_gate) { stale = _port; _port = null; }
                ClosePort(stale ?? port);
                if (State != ConnectionState.Disconnected) Set(ConnectionState.Disconnected, "已取消连接");
                return;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                SerialPort? stale;
                lock (_gate) { stale = _port; _port = null; }
                ClosePort(stale ?? port);
                lock (_gate) { if (version != _commandVersion) return; }
                if (!everConnected)
                {
                    string portLabel = string.IsNullOrWhiteSpace(_entry.Serial.PortName) ? "串口" : $"串口 {_entry.Serial.PortName.Trim()}";
                    Set(ConnectionState.Failed, $"打不开{portLabel}：{error.Message}");
                    return;
                }
                reason = error.Message;
            }

            // 走到这里说明连上过又断了
            if (cancellationToken.IsCancellationRequested) { Set(ConnectionState.Disconnected, null); return; }
            if (!_entry.AutoReconnect) { Set(ConnectionState.Disconnected, reason ?? "串口已断开"); return; }
            failures++;
            if (_entry.ReconnectLimit > 0 && failures > _entry.ReconnectLimit)
            {
                Set(ConnectionState.Disconnected, $"串口断了，重连 {_entry.ReconnectLimit} 次仍然失败：{reason}");
                return;
            }
            TimeSpan delay = policy.Delay(failures - 1);
            Set(ConnectionState.Reconnecting, $"串口断了（{reason ?? "串口关闭了"}），{delay.TotalSeconds:0.#} 秒后第 {failures} 次重连");
            try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { Set(ConnectionState.Disconnected, null); return; }
            if (!SetIfCurrent(version, ConnectionState.Connecting, $"第 {failures} 次重连"))
            {
                settled.TrySetResult(ConnectionState.Disconnected);
                return;
            }
        }
    }

    static SerialPort OpenPort(SerialSettings settings)
    {
        var port = new SerialPort(settings.PortName.Trim(), settings.BaudRate, ToParity(settings.Parity), settings.DataBits, ToStopBits(settings.StopBits))
        {
            Handshake = ToHandshake(settings.Handshake),
            ReadTimeout = 200,
            WriteTimeout = 2000,
        };
        try
        {
            port.Open();
            return port;
        }
        catch
        {
            ClosePort(port);
            throw;
        }
    }

    void ReadLoop(SerialPort port, int version, TaskCompletionSource<string?> lost)
    {
        byte[] buffer = new byte[4096];
        string? reason = null;
        try
        {
            while (true)
            {
                int count;
                try
                {
                    count = port.Read(buffer, 0, buffer.Length);
                }
                catch (TimeoutException)
                {
                    lock (_gate)
                    {
                        if (Volatile.Read(ref _disposed) != 0 || version != _commandVersion) break;
                    }
                    continue;
                }
                if (count <= 0) break;
                Session.Feed(buffer, count);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            reason = error.Message;
        }
        lock (_gate)
        {
            // 用户主动断开或关掉标签：版本号已经变过，不算意外掉线
            if (version != _commandVersion) reason = null;
        }
        lost.TrySetResult(reason);
    }

    static void ClosePort(SerialPort? port)
    {
        if (port is null) return;
        try { port.Close(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { port.Dispose(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    // ------------------------------------------------------------ 终端 → 串口

    void ITerminalSender.Send(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        SerialPort? port;
        lock (_gate) port = _port;
        if (port is null) return;
        byte[] bytes = data.ToArray();
        lock (_writeGate)
        {
            try
            {
                port.Write(bytes, 0, bytes.Length);
            }
            catch (Exception error) when (error is TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // 写失败（拔掉了或端口已经关了）：读取线程同样会发现并走断开流程
            }
        }
    }

    void ITerminalSender.Resize(int columns, int rows, int widthPixels, int heightPixels)
    {
        // 串口没有窗口大小协商
    }

    // ------------------------------------------------------------ 设置映射

    static Parity ToParity(SerialParity parity) => parity switch
    {
        SerialParity.Odd => Parity.Odd,
        SerialParity.Even => Parity.Even,
        SerialParity.Mark => Parity.Mark,
        SerialParity.Space => Parity.Space,
        _ => Parity.None,
    };

    static StopBits ToStopBits(SerialStopBits stopBits) => stopBits switch
    {
        SerialStopBits.OnePointFive => StopBits.OnePointFive,
        SerialStopBits.Two => StopBits.Two,
        _ => StopBits.One,
    };

    static Handshake ToHandshake(SerialHandshake handshake) => handshake switch
    {
        SerialHandshake.XOnXOff => Handshake.XOnXOff,
        SerialHandshake.RequestToSend => Handshake.RequestToSend,
        SerialHandshake.RequestToSendXOnXOff => Handshake.RequestToSendXOnXOff,
        _ => Handshake.None,
    };

    // ------------------------------------------------------------ 状态通知

    void Set(ConnectionState state, string? message)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            State = state;
            Message = message;
            if (state is ConnectionState.Connected or ConnectionState.Failed or ConnectionState.Disconnected or ConnectionState.Idle)
                _settled?.TrySetResult(state);
        }
        Changed?.Invoke(this);
    }

    /// <summary>只在这次启动流程还是最新的时候改状态（被断开或关掉的旧流程不能把状态改回去）。</summary>
    bool SetIfCurrent(int version, ConnectionState state, string? message)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || version != _commandVersion) return false;
            State = state;
            Message = message;
            if (state is ConnectionState.Connected or ConnectionState.Failed or ConnectionState.Disconnected or ConnectionState.Idle)
                _settled?.TrySetResult(state);
        }
        Changed?.Invoke(this);
        return true;
    }
}