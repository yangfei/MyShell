using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Core.Local;

/// <summary>
/// 本地终端（Xshell 的「新建终端」）：用 Windows 伪控制台（ConPTY）在本机启动一个命令行程序
/// （默认 cmd.exe，命令行与工作目录可以来自会话设置，例如 powershell.exe、wsl.exe），
/// 输出送进终端，按键写进伪控制台，窗口大小变化时通知伪控制台；关闭时结束进程并收掉句柄。
/// </summary>
public sealed class LocalShellConnection : ITerminalConnectionHost, ITerminalSender
{
    readonly SessionEntry _entry;
    readonly object _gate = new();
    ConPty? _pty;
    Task? _worker;
    TaskCompletionSource<ConnectionState>? _settled;
    int _commandVersion;   // 用户每断开一次加一：正在启动的流程据此知道自己过时了
    int _columns = 80, _rows = 24, _widthPixels, _heightPixels;
    bool _disposed;

    public LocalShellConnection(SessionEntry entry)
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
        // 一开始就接上：连接还没起来时按键被丢掉，不会出错
        Session.Sender = this;
    }

    public SessionEntry Entry => _entry;

    public TerminalSession Session { get; }

    public ConnectionState State { get; private set; } = ConnectionState.Idle;

    public string? Message { get; private set; }

    /// <summary>本地终端没有安全外壳协议连接。</summary>
    public SshConnection? Connection => null;

    public event Action<ITerminalConnectionHost>? Changed;

    /// <summary>要启动的命令行：会话里设了就用设的，空的时候用 cmd.exe。</summary>
    string CommandLine => string.IsNullOrWhiteSpace(_entry.LocalCommand) ? "cmd.exe" : _entry.LocalCommand.Trim();

    /// <summary>启动时的工作目录：会话里设了就用设的，空的时候用当前用户的主目录。</summary>
    string? WorkingDirectory
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_entry.LocalWorkingDirectory))
                return Environment.ExpandEnvironmentVariables(_entry.LocalWorkingDirectory.Trim());
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return profile.Length > 0 && Directory.Exists(profile) ? profile : null;
        }
    }

    public async Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        TaskCompletionSource<ConnectionState> settled;
        lock (_gate)
        {
            _columns = Math.Max(columns, 2);
            _rows = Math.Max(rows, 1);
            _widthPixels = Math.Max(widthPixels, 0);
            _heightPixels = Math.Max(heightPixels, 0);
            if (_disposed) return ConnectionState.Disconnected;
            if (_worker is { IsCompleted: false }) return State;
            settled = _settled = new TaskCompletionSource<ConnectionState>(TaskCreationOptions.RunContinuationsAsynchronously);
            int version = ++_commandVersion;
            _worker = Task.Run(() => RunAsync(version, settled));
        }
        return await settled.Task.ConfigureAwait(false);
    }

    public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        _columns = Math.Max(columns, 2);
        _rows = Math.Max(rows, 1);
        _widthPixels = Math.Max(widthPixels, 0);
        _heightPixels = Math.Max(heightPixels, 0);
        // 终端自己大小变了会经由 Sender.Resize 通知伪控制台
        Session.Resize(_columns, _rows, _widthPixels, _heightPixels);
    }

    public void Disconnect()
    {
        ConPty? pty;
        lock (_gate)
        {
            _commandVersion++;
            pty = _pty;
            _pty = null;
        }
        pty?.Dispose();
        Set(ConnectionState.Disconnected, null);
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
            if (version != _commandVersion || _disposed) return;
        }
        await ConnectAsync(_columns, _rows, _widthPixels, _heightPixels).ConfigureAwait(false);
    }

    public void Dispose()
    {
        ConPty? pty;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _commandVersion++;
            pty = _pty;
            _pty = null;
            State = ConnectionState.Disconnected;
            _settled?.TrySetResult(ConnectionState.Disconnected);
            _settled = null;
        }
        pty?.Dispose();
        // 标签关掉（或者程序退出）时把日志文件收尾
        Session.StopLogging();
        Session.Sender = null;
    }

    // ------------------------------------------------------------ 后台流程

    async Task RunAsync(int version, TaskCompletionSource<ConnectionState> settled)
    {
        int columns, rows;
        lock (_gate)
        {
            if (_disposed || version != _commandVersion) { settled.TrySetResult(ConnectionState.Disconnected); return; }
            columns = _columns;
            rows = _rows;
        }
        if (!SetIfCurrent(version, ConnectionState.Connecting, null))
        {
            settled.TrySetResult(ConnectionState.Disconnected);
            return;
        }

        ConPty pty;
        try
        {
            pty = ConPty.Start(CommandLine, WorkingDirectory, columns, rows, (data, length) => Session.Feed(data, length));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetIfCurrent(version, ConnectionState.Failed, "启动本地终端失败：" + error.Message);
            return;
        }

        lock (_gate)
        {
            if (_disposed || version != _commandVersion)
            {
                // 启动期间用户已经断开或关掉了标签：把刚起来的进程收掉
                _ = Task.Run(pty.Dispose);
                settled.TrySetResult(ConnectionState.Disconnected);
                return;
            }
            _pty = pty;
        }
        if (!SetIfCurrent(version, ConnectionState.Connected, null))
        {
            lock (_gate) { if (_pty == pty) _pty = null; }
            _ = Task.Run(pty.Dispose);
            return;
        }

        int exitCode = await pty.Completion.ConfigureAwait(false);
        ConPty? owned;
        lock (_gate)
        {
            // 用户主动断开或标签已关：状态已经设过了
            if (version != _commandVersion) return;
            owned = _pty == pty ? pty : null;
            if (owned is not null) _pty = null;
        }
        if (owned is null) return;
        owned.Dispose();
        SetIfCurrent(version, ConnectionState.Disconnected, exitCode == 0 ? "本地终端已退出" : $"本地终端已退出（退出码 {exitCode}）");
    }

    // ------------------------------------------------------------ 终端 → 伪控制台

    void ITerminalSender.Send(ReadOnlySpan<byte> data)
    {
        ConPty? pty;
        lock (_gate) pty = _pty;
        pty?.Write(data);
    }

    void ITerminalSender.Resize(int columns, int rows, int widthPixels, int heightPixels)
    {
        ConPty? pty;
        lock (_gate) pty = _pty;
        pty?.Resize(columns, rows);
    }

    // ------------------------------------------------------------ 状态通知

    void Set(ConnectionState state, string? message)
    {
        lock (_gate)
        {
            if (_disposed) return;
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
            if (_disposed || version != _commandVersion) return false;
            State = state;
            Message = message;
            if (state is ConnectionState.Connected or ConnectionState.Failed or ConnectionState.Disconnected or ConnectionState.Idle)
                _settled?.TrySetResult(state);
        }
        Changed?.Invoke(this);
        return true;
    }
}