using System.Net.Sockets;
using Renci.SshNet;
using MyShell.Core.Protocols;
using MyShell.Core.Security;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;
using ITerminalTransport = MyShell.Core.Protocols.ITerminalTransport;

namespace MyShell.Core.Sessions;

/// <summary>一条终端连接现在处于什么阶段。</summary>
public enum ConnectionState
{
    /// <summary>还没开始连。</summary>
    Idle,
    Connecting,
    Connected,
    /// <summary>连上过，断了，正在按节奏重连。</summary>
    Reconnecting,
    /// <summary>断开了，不再自动重连（用户关掉了自动重连，或重连次数用完）。</summary>
    Disconnected,
    /// <summary>第一次就没连上（登录失败、连不上、主机密钥被拒）。</summary>
    Failed,
}

/// <summary>
/// 一个会话条目跑起来之后的样子：一条活的连接加一个终端。
/// 负责把条目里的设置（凭据、跳板机、超时、保活、自动重连）变成连接参数，并在断了之后按节奏重连；
/// 重连前后用的是同一个 <see cref="Session"/>，所以屏幕上的内容留得住。
/// 状态变化在后台线程上通知，界面层要投递回界面线程。
/// </summary>
public sealed class TerminalConnection : ITerminalConnectionHost, ITunnelHost
{
    readonly SessionEntry _entry;
    readonly Func<string, SessionEntry?> _resolveSession;
    readonly ISecretProtector _protector;
    readonly IHostKeyVerifier _verifier;
    readonly IAuthenticationPrompter _prompter;
    readonly SshConnector _connector;
    readonly object _gate = new();
    readonly object _tunnelGate = new();
    readonly List<ActiveTunnel> _tunnels = [];
    CancellationTokenSource? _cancellation;
    int _commandVersion;   // 用户每断开一次加一：排队中的「重新连接」据此知道自己过时了
    Task? _worker;
    TaskCompletionSource<ConnectionState>? _settled;
    SshConnection? _connection;
    ITerminalTransport? _transport;
    int _columns = 80, _rows = 24, _widthPixels, _heightPixels;

    public TerminalConnection(SessionEntry entry, Func<string, SessionEntry?> resolveSession, ISecretProtector protector,
        IHostKeyVerifier verifier, IAuthenticationPrompter prompter)
    {
        _entry = entry;
        _resolveSession = resolveSession;
        _protector = protector;
        _verifier = verifier;
        _prompter = prompter;
        _connector = new SshConnector { TerminalName = entry.Terminal.TerminalType ?? "xterm-256color" };
        Session = new TerminalSession(new TerminalOptions
        {
            Cols = _columns, Rows = _rows,
            Scrollback = entry.Terminal.ScrollbackLines is { } lines and >= 0 ? lines : 1000,
            TermName = _connector.TerminalName,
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
    }

    public SessionEntry Entry => _entry;

    /// <summary>终端：远端输出进来、按键出去。界面层画的就是它。</summary>
    public TerminalSession Session { get; }

    public ConnectionState State { get; private set; } = ConnectionState.Idle;

    /// <summary>最近一次状态说明（失败原因、第几次重连……），给状态栏用。</summary>
    public string? Message { get; private set; }

    /// <summary>当前这条连接。连着的时候可以拿它开文件传输通道、端口转发。</summary>
    public SshConnection? Connection => _connection;

    /// <summary>状态变了（可能在后台线程上）。</summary>
    public event Action<ITerminalConnectionHost>? Changed;

    /// <summary>
    /// 开始连接，等到第一次连上（或确定连不上）为止，返回当时的状态；之后的自动重连在后台进行。
    /// 已经在连着就不重复连；断开或失败之后再调用就是重新连接，屏幕内容保留。
    /// </summary>
    public async Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        TaskCompletionSource<ConnectionState> settled;
        lock (_gate)
        {
            _columns = Math.Max(columns, 2);
            _rows = Math.Max(rows, 1);
            _widthPixels = Math.Max(widthPixels, 0);
            _heightPixels = Math.Max(heightPixels, 0);
            if (_worker is { IsCompleted: false }) return State;
            _cancellation?.Dispose();
            var cancellation = _cancellation = new CancellationTokenSource();
            settled = _settled = new TaskCompletionSource<ConnectionState>(TaskCreationOptions.RunContinuationsAsynchronously);
            _worker = Task.Run(() => RunAsync(cancellation.Token));
        }
        return await settled.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 断开或失败之后按原来的窗口大小重新连接，屏幕内容保留。
    /// 上一次连接的流程还没结束时（例如刚断开、或正在按节奏自动重连）先等它结束再连；
    /// 等的期间用户又断开了，就不再重连。
    /// </summary>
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
            if (version != _commandVersion) return;
        }
        await ConnectAsync(_columns, _rows, _widthPixels, _heightPixels).ConfigureAwait(false);
    }

    /// <summary>窗口大小变了：终端跟着变，连着的话通知远端。</summary>
    public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0)
    {
        _columns = Math.Max(columns, 2);
        _rows = Math.Max(rows, 1);
        _widthPixels = Math.Max(widthPixels, 0);
        _heightPixels = Math.Max(heightPixels, 0);
        Session.Resize(_columns, _rows, _widthPixels, _heightPixels);
    }

    /// <summary>用户主动断开：停止重连。</summary>
    public void Disconnect()
    {
        SshConnection? connection;
        ITerminalTransport? transport;
        lock (_gate)
        {
            _commandVersion++;
            _cancellation?.Cancel();
            connection = _connection;
            _connection = null;
            transport = _transport;
            _transport = null;
        }
        connection?.Dispose();
        transport?.Dispose();
        ClearTunnels();
        // 主动断开之后显示的都是「已断开」（说明为空）。后台线程如果先收到取消，会先设成「已断开」并带一句「已取消连接」：
        // 这里要把它抹掉，不然用户点了断开之后看到的说明还不一样
        if (State is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting
            || (State == ConnectionState.Disconnected && Message is not null))
            Set(ConnectionState.Disconnected, null);
    }

    public void Dispose()
    {
        Disconnect();
        // 标签关掉（或者程序退出）时把日志文件收尾
        Session.StopLogging();
        _cancellation?.Dispose();
        lock (_gate) _cancellation = null;
    }

    // ------------------------------------------------------------ 后台流程

    async Task RunAsync(CancellationToken cancellationToken)
    {
        bool everConnected = false;
        int failures = 0;
        var policy = new RetryPolicy(maxAttempts: 0, initialDelay: TimeSpan.FromSeconds(Math.Max(_entry.ReconnectIntervalSeconds, 1)), maxDelay: TimeSpan.FromSeconds(60));
        Set(ConnectionState.Connecting, null);
        while (true)
        {
            string? reason = null;
            SshConnection? connection = null;
            ITerminalTransport? transport = null;
            try
            {
                (transport, connection) = await OpenTransportAsync(cancellationToken).ConfigureAwait(false);
                ITerminalTransport active = transport;
                transport.Closed += why => reason = why;
                lock (_gate)
                {
                    _connection = connection;
                    _transport = active;
                }
                everConnected = true;
                failures = 0;
                // 连上安全外壳协议会话之后按会话设置启动启用的端口转发；单条失败只记下来发事件，不影响终端
                if (connection is not null) StartConfiguredTunnels(connection);
                Set(ConnectionState.Connected, connection?.ServerVersion);
                await transport.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_connection == connection) _connection = null;
                    if (_transport == active) _transport = null;
                }
                transport.Dispose();
                transport = null;
                connection?.Dispose();
                connection = null;
                ClearTunnels();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SshConnection? staleConnection;
                ITerminalTransport? staleTransport;
                lock (_gate)
                {
                    staleConnection = _connection;
                    _connection = null;
                    staleTransport = _transport;
                    _transport = null;
                }
                staleConnection?.Dispose();
                staleTransport?.Dispose();
                transport?.Dispose();
                connection?.Dispose();
                ClearTunnels();
                // 取消只有两个来源：用户断了，或者标签要关了。两种情况状态都已经设成「已断开」，这里不用再动
                // （以前这里会设成「空闲」，和断开那一下抢着写，结果时而是空闲、时而是已断开）
                if (State != ConnectionState.Disconnected) Set(ConnectionState.Disconnected, "已取消连接");
                return;
            }
            catch (SshConnectException error)
            {
                transport?.Dispose();
                connection?.Dispose();
                ClearTunnels();
                if (!everConnected) { Set(ConnectionState.Failed, Describe(error)); return; }
                reason = Describe(error);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                transport?.Dispose();
                connection?.Dispose();
                ClearTunnels();
                if (!everConnected) { Set(ConnectionState.Failed, error.Message); return; }
                reason = error.Message;
            }

            // 走到这里说明连上过又断了
            if (cancellationToken.IsCancellationRequested) { Set(ConnectionState.Disconnected, null); return; }
            if (!_entry.AutoReconnect) { Set(ConnectionState.Disconnected, reason ?? "连接已断开"); return; }
            failures++;
            if (_entry.ReconnectLimit > 0 && failures > _entry.ReconnectLimit)
            {
                Set(ConnectionState.Disconnected, $"连接断了，重连 {_entry.ReconnectLimit} 次仍然失败：{reason}");
                return;
            }
            TimeSpan delay = policy.Delay(failures - 1);
            Set(ConnectionState.Reconnecting, $"连接断了（{reason ?? "远端关闭了连接"}），{delay.TotalSeconds:0.#} 秒后第 {failures} 次重连");
            try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { Set(ConnectionState.Disconnected, null); return; }
            Set(ConnectionState.Connecting, $"第 {failures} 次重连");
        }
    }

    /// <summary>
    /// 按会话的协议建立终端传输：SSH 走安全外壳协议连接（含跳板机、主机密钥、认证），
    /// Telnet / Rlogin 直接连 TCP（登录提示在终端里交互，不经过 SSH 的对话框）。
    /// </summary>
    async Task<(ITerminalTransport Transport, SshConnection? Connection)> OpenTransportAsync(CancellationToken cancellationToken)
    {
        string terminalType = _entry.Terminal.TerminalType ?? "xterm-256color";
        switch (_entry.Protocol)
        {
            case SessionProtocol.Ssh:
            {
                SshTarget target = BuildTarget();
                var connection = await _connector.ConnectAsync(target, _verifier, _prompter, cancellationToken).ConfigureAwait(false);
                try
                {
                    var shell = SshTerminalTransport.Attach(connection, Session, _columns, _rows, _widthPixels, _heightPixels, _connector.TerminalName);
                    return (new SshTerminalTransportAdapter(shell), connection);
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            }
            case SessionProtocol.Telnet:
            {
                CheckPlainTarget();
                try
                {
                    var client = await TelnetClient.ConnectAsync(_entry.Host, _entry.Port, _columns, _rows, terminalType,
                        ConnectTimeout(), Session, cancellationToken).ConfigureAwait(false);
                    return (client, null);
                }
                catch (SocketException error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SshConnectException(SshConnectFailure.Unreachable, _entry.Host, _entry.Port, error.Message, error);
                }
                catch (TimeoutException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SshConnectException(SshConnectFailure.TimedOut, _entry.Host, _entry.Port, "连接超时");
                }
            }
            case SessionProtocol.Rlogin:
            {
                CheckPlainTarget();
                string localUser = Environment.UserName;
                if (string.IsNullOrEmpty(localUser)) localUser = "unknown";
                try
                {
                    var client = await RloginClient.ConnectAsync(_entry.Host, _entry.Port, localUser, _entry.UserName, terminalType,
                        _columns, _rows, _widthPixels, _heightPixels, ConnectTimeout(), Session, cancellationToken).ConfigureAwait(false);
                    return (client, null);
                }
                catch (SocketException error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SshConnectException(SshConnectFailure.Unreachable, _entry.Host, _entry.Port, error.Message, error);
                }
                catch (TimeoutException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SshConnectException(SshConnectFailure.TimedOut, _entry.Host, _entry.Port, "连接超时");
                }
            }
            default:
                throw new SshConnectException(SshConnectFailure.InvalidTarget, _entry.Host, _entry.Port,
                    "这个协议（" + _entry.Protocol + "）要到后面的版本才能连");
        }
    }

    // ------------------------------------------------------------ 端口转发

    public IReadOnlyList<ActiveTunnel> Tunnels
    {
        get { lock (_tunnelGate) return [.. _tunnels]; }
    }

    /// <summary>转发列表或某条转发的状态变了（可能在后台线程上）。</summary>
    public event Action? TunnelsChanged;

    /// <summary>会话里配置的一条转发启动失败（可能在后台线程上）。</summary>
    public event Action<string>? TunnelFailed;

    public ActiveTunnel AddTunnel(TunnelRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Validate() is { } problem) throw new ArgumentException(problem, nameof(rule));
        SshConnection? connection;
        lock (_gate) connection = _connection;
        if (connection is null || !connection.IsConnected)
            throw new InvalidOperationException("会话还没有连上，不能添加端口转发");
        TunnelRule copy = Normalize(rule);
        ForwardedPort port = StartForward(connection, copy);
        var tunnel = new ActiveTunnel { Rule = copy, Port = port };
        lock (_tunnelGate) _tunnels.Add(tunnel);
        TunnelsChanged?.Invoke();
        return tunnel;
    }

    public void StopTunnel(string tunnelId)
    {
        ActiveTunnel? tunnel = null;
        lock (_tunnelGate)
        {
            int index = _tunnels.FindIndex(item => item.Id == tunnelId);
            if (index < 0) return;
            tunnel = _tunnels[index];
            _tunnels.RemoveAt(index);
        }
        if (tunnel.Port is { } port)
        {
            SshConnection? connection;
            lock (_gate) connection = _connection;
            if (connection is not null) connection.StopForward(port);
            else try { port.Dispose(); } catch (Exception error) when (error is not OutOfMemoryException) { }
        }
        TunnelsChanged?.Invoke();
    }

    static TunnelRule Normalize(TunnelRule rule)
    {
        var copy = rule.Clone();
        copy.LocalHost = (copy.LocalHost ?? "").Trim();
        copy.RemoteHost = (copy.RemoteHost ?? "").Trim();
        return copy;
    }

    static ForwardedPort StartForward(SshConnection connection, TunnelRule rule) => rule.Kind switch
    {
        TunnelKind.Local => connection.ForwardLocal(rule.LocalHost, (uint)rule.LocalPort, rule.RemoteHost, (uint)rule.RemotePort),
        TunnelKind.Remote => connection.ForwardRemote(rule.RemoteHost, (uint)rule.RemotePort, rule.LocalHost, (uint)rule.LocalPort),
        _ => connection.ForwardDynamic(rule.LocalHost, (uint)rule.LocalPort),
    };

    void StartConfiguredTunnels(SshConnection connection)
    {
        var results = new List<ActiveTunnel>();
        var failures = new List<string>();
        foreach (TunnelRule rule in _entry.Tunnels)
        {
            if (!rule.Enabled) continue;
            TunnelRule copy = Normalize(rule);
            if (copy.Validate() is { } problem)
            {
                results.Add(new ActiveTunnel { Rule = copy, Error = problem });
                failures.Add($"{copy.Describe()}：{problem}");
                continue;
            }
            try
            {
                ForwardedPort port = StartForward(connection, copy);
                results.Add(new ActiveTunnel { Rule = copy, Port = port });
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                results.Add(new ActiveTunnel { Rule = copy, Error = error.Message });
                failures.Add($"{copy.Describe()}：{error.Message}");
            }
        }
        lock (_tunnelGate)
        {
            _tunnels.Clear();
            _tunnels.AddRange(results);
        }
        TunnelsChanged?.Invoke();
        foreach (string failure in failures) TunnelFailed?.Invoke(failure);
    }

    void ClearTunnels()
    {
        bool had;
        lock (_tunnelGate)
        {
            had = _tunnels.Count > 0;
            _tunnels.Clear();
        }
        if (had) TunnelsChanged?.Invoke();
    }

    TimeSpan ConnectTimeout() => TimeSpan.FromSeconds(Math.Max(_entry.ConnectTimeoutSeconds, 1));

    void CheckPlainTarget()
    {
        if (string.IsNullOrWhiteSpace(_entry.Host))
            throw new SshConnectException(SshConnectFailure.InvalidTarget, _entry.Host, _entry.Port, "主机不能是空的");
        if (_entry.Port is < 1 or > 65535)
            throw new SshConnectException(SshConnectFailure.InvalidTarget, _entry.Host, _entry.Port, "端口要在 1 到 65535 之间");
    }

    /// <summary>
    /// 把会话条目变成连接参数。跳板机可以自己再经过别的跳板机：从外往里逐层展开（先连最外层的那台）。
    /// </summary>
    SshTarget BuildTarget()
    {
        var jumps = new List<SshHost>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { _entry.Id };
        ExpandJumps(_entry);
        return new SshTarget
        {
            Destination = ToHost(_entry),
            JumpHosts = jumps,
            Timeout = TimeSpan.FromSeconds(Math.Max(_entry.ConnectTimeoutSeconds, 1)),
            KeepAliveInterval = _entry.KeepAliveSeconds > 0 ? TimeSpan.FromSeconds(_entry.KeepAliveSeconds) : Timeout.InfiniteTimeSpan,
        };

        void ExpandJumps(SessionEntry entry)
        {
            foreach (string id in entry.JumpSessionIds)
            {
                var jump = _resolveSession(id) ?? throw new SshConnectException(SshConnectFailure.InvalidTarget, _entry.Host, _entry.Port, "用作跳板机的会话不存在了（请在会话属性里重新选择）");
                if (!seen.Add(jump.Id)) throw new SshConnectException(SshConnectFailure.InvalidTarget, _entry.Host, _entry.Port, "跳板机的设置成了循环");
                ExpandJumps(jump);
                jumps.Add(ToHost(jump));
            }
        }
    }

    SshHost ToHost(SessionEntry entry) => new()
    {
        Host = entry.Host,
        Port = entry.Port,
        UserName = entry.UserName,
        Credentials = new SshCredentials
        {
            // 解不开的密文当作没有保存：连接时会向用户要
            Password = _protector.Unprotect(entry.Password),
            PrivateKeyPath = entry.PrivateKeyPath,
            KeyPassphrase = _protector.Unprotect(entry.KeyPassphrase),
            KeyboardInteractiveOnly = entry.AuthMethod == AuthMethod.KeyboardInteractive,
        },
    };

    static string Describe(SshConnectException error) => error.Failure switch
    {
        SshConnectFailure.InvalidTarget => error.Message,
        SshConnectFailure.HostKeyRejected => "主机密钥没有被接受",
        SshConnectFailure.AuthenticationFailed => "登录失败：" + error.Message,
        SshConnectFailure.TimedOut => $"连接 {error.Host}:{error.Port} 超时",
        SshConnectFailure.Unreachable => $"连不上 {error.Host}:{error.Port}：" + error.Message,
        SshConnectFailure.Cancelled => "已取消",
        _ => error.Message,
    };

    void Set(ConnectionState state, string? message)
    {
        State = state;
        Message = message;
        // 第一次有了确定的结果：让等着的 ConnectAsync 返回
        if (state is ConnectionState.Connected or ConnectionState.Failed or ConnectionState.Disconnected or ConnectionState.Idle)
            _settled?.TrySetResult(state);
        Changed?.Invoke(this);
    }
}
