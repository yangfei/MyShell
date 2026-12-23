using System.Net;
using System.Net.Sockets;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.Core.Tests;

/// <summary>终端连接的「重新连接」：上一次的流程没结束时排队等它，等的期间用户断开了就放弃。</summary>
public sealed class TerminalConnectionTests
{
    /// <summary>接受连接之后一个字都不回的服务端：握手会一直等到超时，这样连接流程能被控制在「正在连接」上。</summary>
    sealed class SilentServer : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        readonly List<TcpClient> _clients = [];

        public SilentServer()
        {
            _listener.Start();
            _ = AcceptLoop();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Accepted => _clients.Count;

        async Task AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch (Exception error) when (error is ObjectDisposedException or SocketException or InvalidOperationException) { return; }
                _clients.Add(client);
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients) client.Dispose();
        }
    }

    sealed class RejectKeys : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    static TerminalConnection New(int port, bool autoReconnect = false)
    {
        var entry = new SessionEntry
        {
            Name = "测试", Host = "127.0.0.1", Port = port, UserName = "tester",
            ConnectTimeoutSeconds = 1, AutoReconnect = autoReconnect,
        };
        return new TerminalConnection(entry, _ => null, new DpapiSecretProtector(), new RejectKeys(), SilentPrompter.Instance);
    }

    /// <summary>等到条件成立；超过时限还没有就说明出错了。</summary>
    static async Task WaitUntil(Func<bool> condition, string what, int milliseconds = 15000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("等不到：" + what);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task 上一次还没结束就要重连_等的期间用户又断开_就不再连()
    {
        using var server = new SilentServer();
        using var connection = New(server.Port);
        var states = new List<ConnectionState>();
        connection.Changed += c => { lock (states) states.Add(c.State); };

        var first = connection.ConnectAsync(80, 24);
        await WaitUntil(() => server.Accepted == 1 && connection.State == ConnectionState.Connecting, "第一次连到服务端");
        connection.Reconnect();
        connection.Disconnect();
        Assert.Equal(ConnectionState.Disconnected, await first);

        // 排队的那个重连要等第一次的流程彻底结束才醒：多等一会儿，确认它没有再连
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.Equal(1, server.Accepted);
        Assert.Equal(ConnectionState.Disconnected, connection.State);
        lock (states)
        {
            // 断开之后没有再出现过「正在连接」
            Assert.Equal(1, states.Count(s => s == ConnectionState.Connecting));
            Assert.Equal(ConnectionState.Disconnected, states[^1]);
        }
    }

    [Fact]
    public async Task 上一次还没结束就要重连_等它结束再连一次()
    {
        using var server = new SilentServer();
        using var connection = New(server.Port);
        var states = new List<ConnectionState>();
        connection.Changed += c => { lock (states) states.Add(c.State); };

        var first = connection.ConnectAsync(80, 24);
        await WaitUntil(() => server.Accepted == 1 && connection.State == ConnectionState.Connecting, "第一次连到服务端");
        connection.Reconnect();
        // 第一次的流程以握手超时告终（从来没连上，所以是失败）；排队的重连接着再连一次，同样超时
        Assert.Equal(ConnectionState.Failed, await first);
        await WaitUntil(() => Count(states, ConnectionState.Failed) == 2, "第二次也结束");

        Assert.Equal(2, server.Accepted);
        lock (states) Assert.Equal(2, states.Count(s => s == ConnectionState.Connecting));
        Assert.Equal(ConnectionState.Failed, connection.State);
        Assert.Contains("超时", connection.Message);
    }

    [Fact]
    public async Task 上一次已经结束了_重连就是再连一次()
    {
        using var server = new SilentServer();
        using var connection = New(server.Port);
        var states = new List<ConnectionState>();
        connection.Changed += c => { lock (states) states.Add(c.State); };

        Assert.Equal(ConnectionState.Failed, await connection.ConnectAsync(80, 24));
        connection.Reconnect();
        await WaitUntil(() => Count(states, ConnectionState.Failed) == 2, "重连的那一次结束");

        Assert.Equal(2, server.Accepted);
    }

    static int Count(List<ConnectionState> states, ConnectionState state)
    {
        lock (states) return states.Count(s => s == state);
    }
}
