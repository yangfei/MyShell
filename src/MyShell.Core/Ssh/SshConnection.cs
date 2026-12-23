using Renci.SshNet;
using Renci.SshNet.Common;

namespace MyShell.Core.Ssh;

/// <summary>
/// 一条已经认证通过的安全外壳协议连接（可能经过若干跳板机）。
/// 同一条连接上可以同时开终端外壳、文件传输和端口转发；用完要释放，跳板机上的连接与转发一起关掉。
/// </summary>
public sealed class SshConnection : IDisposable
{
    readonly SshClient[] _clients;
    readonly ForwardedPortLocal[] _forwards;
    readonly List<ForwardedPort> _userForwards = new();
    readonly List<SftpClient> _separateSftps = new();
    readonly object _gate = new();
    int _disposed;

    internal SshConnection(SshClient[] clients, ForwardedPortLocal[] forwards, SshTarget target)
    {
        _clients = clients;
        _forwards = forwards;
        Target = target;
        foreach (var client in clients) client.ErrorOccurred += OnError;
    }

    /// <summary>连接的目标（终点与跳板链）。</summary>
    public SshTarget Target { get; }

    /// <summary>终点主机上的那个客户端。</summary>
    public SshClient Client => _clients[^1];

    public bool IsConnected
    {
        get { lock (_gate) return _disposed == 0 && Client.IsConnected; }
    }

    /// <summary>服务器报告的软件版本。</summary>
    public string ServerVersion => Client.ConnectionInfo.ServerVersion ?? "";

    /// <summary>连接出错了（通常是网络断了）。之后 <see cref="IsConnected"/> 会变成假。</summary>
    public event Action<SshConnection, Exception>? Failed;

    /// <summary>
    /// 开一个交互式终端外壳。
    /// </summary>
    /// <param name="columns">列数。</param>
    /// <param name="rows">行数。</param>
    /// <param name="widthPixels">终端区域的像素宽度。</param>
    /// <param name="heightPixels">终端区域的像素高度。</param>
    /// <param name="terminalName">终端类型，远端程序据此决定能发哪些转义序列。</param>
    public ShellStream OpenShell(int columns, int rows, int widthPixels, int heightPixels, string terminalName = "xterm-256color") =>
        Client.CreateShellStream(terminalName, (uint)columns, (uint)rows, (uint)widthPixels, (uint)heightPixels, 8192);

    /// <summary>
    /// 开一个文件传输通道。优先在同一条连接上开（不重新握手、不重新认证，双因素与跳板机都只走一遍）；
    /// 底层库的内部结构对不上时退回另开一条连接，凭据已在连接信息里，不必再问用户。
    /// 返回的客户端由调用方释放；释放它不会影响终端。
    /// </summary>
    public SftpClient OpenSftp()
    {
        lock (_gate)
        {
            if (_disposed != 0) throw new ObjectDisposedException(nameof(SshConnection));
        }
        if (SharedSftp.TryOpen(Client) is { } shared)
        {
            shared.OperationTimeout = TimeSpan.FromSeconds(30);
            return shared;
        }
        var separate = new SftpClient(Client.ConnectionInfo) { OperationTimeout = TimeSpan.FromSeconds(30) };
        separate.Connect();
        lock (_gate) _separateSftps.Add(separate);
        return separate;
    }

    /// <summary>
    /// 开一条本地端口转发：连到本机 <paramref name="boundHost"/>:<paramref name="boundPort"/> 的连接，经服务器转到 <paramref name="remoteHost"/>:<paramref name="remotePort"/>。
    /// 端口给 0 时由系统分配，实际端口见返回值的 <c>BoundPort</c>。
    /// </summary>
    public ForwardedPortLocal ForwardLocal(string boundHost, uint boundPort, string remoteHost, uint remotePort) =>
        StartForward(new ForwardedPortLocal(boundHost, boundPort, remoteHost, remotePort));

    /// <summary>
    /// 开一条远程端口转发：让服务器在 <paramref name="remoteHost"/>:<paramref name="remotePort"/> 上监听，连接转到本机 <paramref name="localHost"/>:<paramref name="localPort"/>。
    /// </summary>
    public ForwardedPortRemote ForwardRemote(string remoteHost, uint remotePort, string localHost, uint localPort) =>
        StartForward(new ForwardedPortRemote(remoteHost, remotePort, localHost, localPort));

    /// <summary>
    /// 开一条动态端口转发：在本机 <paramref name="boundHost"/>:<paramref name="boundPort"/> 上开 SOCKS 代理，经服务器出去。
    /// </summary>
    public ForwardedPortDynamic ForwardDynamic(string boundHost, uint boundPort) =>
        StartForward(new ForwardedPortDynamic(boundHost, boundPort));

    /// <summary>把转发加到连接上并启动；启动失败时从连接上摘掉并释放，再把异常抛给调用方。</summary>
    T StartForward<T>(T forward) where T : ForwardedPort
    {
        Client.AddForwardedPort(forward);
        try
        {
            forward.Start();
        }
        catch
        {
            try { Client.RemoveForwardedPort(forward); } catch (Exception error) when (error is not OutOfMemoryException) { }
            try { forward.Dispose(); } catch (Exception error) when (error is not OutOfMemoryException) { }
            throw;
        }
        lock (_gate)
        {
            if (_disposed != 0)
            {
                try { forward.Stop(); } catch (Exception error) when (error is not OutOfMemoryException) { }
                try { forward.Dispose(); } catch (Exception error) when (error is not OutOfMemoryException) { }
                throw new ObjectDisposedException(nameof(SshConnection));
            }
            _userForwards.Add(forward);
        }
        return forward;
    }

    /// <summary>停止一条端口转发（重复调用或转发已经被清理时什么也不做）。</summary>
    public void StopForward(ForwardedPort forward)
    {
        lock (_gate)
        {
            if (!_userForwards.Remove(forward)) return;
        }
        try { forward.Stop(); } catch (Exception error) when (error is not OutOfMemoryException) { }
        try { Client.RemoveForwardedPort(forward); } catch (Exception error) when (error is not OutOfMemoryException) { }
        try { forward.Dispose(); } catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    /// <summary>主动断开。</summary>
    public void Disconnect() => Dispose();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed != 0) return;
            _disposed = 1;
            foreach (var sftp in _separateSftps) sftp.Dispose();
            foreach (var forward in _userForwards) forward.Dispose();
            _userForwards.Clear();
            for (int i = _clients.Length - 1; i >= 0; i--) _clients[i].Dispose();
            for (int i = _forwards.Length - 1; i >= 0; i--) _forwards[i].Dispose();
        }
    }

    void OnError(object? sender, ExceptionEventArgs e)
    {
        Exception error = e.Exception;
        // 关闭过程中报的错不算
        if (_disposed != 0) return;
        Failed?.Invoke(this, error);
    }
}
