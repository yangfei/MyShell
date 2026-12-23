using System.Net;
using System.Net.Sockets;
using System.Text;
using MyShell.Core.Protocols;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.Core.Tests;

/// <summary>Telnet 协议状态机：选项协商、NAWS 窗口大小、终端类型子协商、0xFF 转义与反转义。</summary>
public sealed class TelnetProtocolTests
{
    static byte[] Bytes(params int[] values) => values.Select(v => (byte)v).ToArray();

    [Fact]
    public void 协商_同意远端回显与抑制继续_拒绝不支持的选项()
    {
        var protocol = new TelnetProtocol(80, 24);

        // 远端 WILL ECHO：同意（DO ECHO）
        var result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.Echo));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.Echo), result.Reply);
        Assert.Empty(result.Data);
        Assert.True(protocol.RemoteEcho);
        // 重复的 WILL 不再重复应答
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.Echo));
        Assert.Empty(result.Reply);

        // 远端 DO ECHO（要求本端回显）：终端不做本地回显，拒绝
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.Echo));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Wont, TelnetOptions.Echo), result.Reply);

        // 不支持：WILL 99 → DONT 99；DO 99 → WONT 99
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Will, 99));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Dont, 99), result.Reply);
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, 99));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Wont, 99), result.Reply);

        // 抑制继续（SGA）两个方向都同意
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.SuppressGoAhead));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.SuppressGoAhead), result.Reply);
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.SuppressGoAhead));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.SuppressGoAhead), result.Reply);

        // 远端 WONT ECHO：之前启用过，回 DONT 确认
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Wont, TelnetOptions.Echo));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Dont, TelnetOptions.Echo), result.Reply);
        Assert.False(protocol.RemoteEcho);
    }

    [Fact]
    public void 窗口大小协商_收到DO_NAWS回WILL与当前大小_变化时发NAWS字节()
    {
        var protocol = new TelnetProtocol(80, 24);
        // 还没协商时窗口变化不发字节，但会记下新的大小
        Assert.Empty(protocol.Resize(100, 30));

        var result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.WindowSize));
        Assert.True(protocol.WindowSizeEnabled);
        Assert.Equal(Bytes(
            TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.WindowSize,
            TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.WindowSize, 0, 100, 0, 30, TelnetCommands.Iac, TelnetCommands.Se), result.Reply);

        // 窗口变化：宽、高各 2 字节大端
        Assert.Equal(
            Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.WindowSize, 0, 132, 0, 43, TelnetCommands.Iac, TelnetCommands.Se),
            protocol.Resize(132, 43));

        // 大小里出现 0xFF 的字节要重复一次（255 = 0x00 0xFF）
        Assert.Equal(
            Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.WindowSize,
                0, 0xFF, 0xFF, 0, 0xFF, 0xFF, TelnetCommands.Iac, TelnetCommands.Se),
            protocol.Resize(255, 255));
    }

    [Fact]
    public void 终端类型子协商_收到DO与SEND后回IS与终端类型名()
    {
        var protocol = new TelnetProtocol(80, 24, "xterm-256color");

        var result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.TerminalType));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.TerminalType), result.Reply);

        // IAC SB TERMINAL-TYPE 1 IAC SE：1 是 SEND
        result = protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.TerminalType, 1, TelnetCommands.Iac, TelnetCommands.Se));
        byte[] expected =
        [
            TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.TerminalType, 0,
            .. Encoding.ASCII.GetBytes("xterm-256color"),
            TelnetCommands.Iac, TelnetCommands.Se,
        ];
        Assert.Equal(expected, result.Reply);
    }

    [Fact]
    public void 数据里的0xFF按规则转义与反转义()
    {
        var protocol = new TelnetProtocol(80, 24);

        // 收到的 IAC IAC 还原成一个 0xFF 字节送进终端
        var result = protocol.Process(Bytes(0x41, TelnetCommands.Iac, TelnetCommands.Iac, 0x42));
        Assert.Equal(Bytes(0x41, 0xFF, 0x42), result.Data);
        Assert.Empty(result.Reply);

        // 发出去的 0xFF 写成两个 0xFF
        Assert.Equal(Bytes(0x41, 0xFF, 0xFF, 0x42), TelnetProtocol.EscapeData(Bytes(0x41, 0xFF, 0x42)));
        Assert.Equal(Bytes(0x68, 0x69), TelnetProtocol.EscapeData(Bytes(0x68, 0x69)));

        // 普通数据原样送进终端
        result = protocol.Process(Encoding.UTF8.GetBytes("你好"));
        Assert.Equal(Encoding.UTF8.GetBytes("你好"), result.Data);
    }

    [Fact]
    public void 分片到达的协商与转义字节不会丢()
    {
        var protocol = new TelnetProtocol(80, 24, "vt100");

        Assert.Empty(protocol.Process(Bytes(TelnetCommands.Iac)).Reply);
        Assert.Empty(protocol.Process(Bytes(TelnetCommands.Will)).Reply);
        var result = protocol.Process(Bytes(TelnetOptions.Echo));
        Assert.Equal(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.Echo), result.Reply);

        var first = protocol.Process(Bytes(0x41, TelnetCommands.Iac));
        Assert.Equal(Bytes(0x41), first.Data);
        var second = protocol.Process(Bytes(TelnetCommands.Iac, 0x42));
        Assert.Equal(Bytes(0xFF, 0x42), second.Data);

        // 子协商也分片到达
        Assert.Equal(
            Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.TerminalType),
            protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.TerminalType)).Reply);
        Assert.Empty(protocol.Process(Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.TerminalType, 1, TelnetCommands.Iac)).Reply);
        var end = protocol.Process(Bytes(TelnetCommands.Se));
        byte[] expected = [TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.TerminalType, 0, (byte)'v', (byte)'t', (byte)'1', (byte)'0', (byte)'0', TelnetCommands.Iac, TelnetCommands.Se];
        Assert.Equal(expected, end.Reply);
    }
}

/// <summary>Rlogin 握手字节、窗口大小控制序列与远端窗口变化消息解析。</summary>
public sealed class RloginProtocolTests
{
    [Fact]
    public void 握手字节_四个零结尾字符串与初始窗口大小()
    {
        byte[] handshake = RloginClient.BuildHandshake("alice", "bob", "xterm-256color", "38400", 100, 40, 800, 640);

        var expected = new List<byte>();
        expected.AddRange(Encoding.ASCII.GetBytes("alice"));
        expected.Add(0);
        expected.AddRange(Encoding.ASCII.GetBytes("bob"));
        expected.Add(0);
        expected.AddRange(Encoding.ASCII.GetBytes("xterm-256color"));
        expected.Add(0);
        expected.AddRange(Encoding.ASCII.GetBytes("38400"));
        expected.Add(0);
        // 初始窗口大小控制序列：0x80 + 行(40) + 列(100) + 像素宽(800) + 像素高(640)，大端
        expected.AddRange([0x80, 0x00, 0x28, 0x00, 0x64, 0x03, 0x20, 0x02, 0x80]);

        Assert.Equal(expected.ToArray(), handshake);
    }

    [Fact]
    public void 窗口变化控制序列_十二字节大端()
    {
        byte[] bytes = RloginClient.BuildWindowSizeChange(132, 43, 1056, 688);
        Assert.Equal(new byte[] { 0xFF, 0xFF, (byte)'s', (byte)'s', 0x00, 0x2B, 0x00, 0x84, 0x04, 0x20, 0x02, 0xB0 }, bytes);
    }

    [Fact]
    public void 远端窗口变化控制消息被解析并去掉_拆包也不影响()
    {
        (int Columns, int Rows, int WidthPixels, int HeightPixels)? reported = null;
        var parser = new RloginStreamParser((columns, rows, width, height) => reported = (columns, rows, width, height));
        byte[] control = RloginClient.BuildWindowSizeChange(120, 30, 960, 720);
        byte[] input = [.. Encoding.ASCII.GetBytes("before"), .. control, .. Encoding.ASCII.GetBytes("after")];

        var output = new List<byte>();
        output.AddRange(parser.Process(input.AsSpan(0, 7)));
        output.AddRange(parser.Process(input.AsSpan(7, 5)));
        output.AddRange(parser.Process(input.AsSpan(12)));

        Assert.Equal(Encoding.ASCII.GetBytes("beforeafter"), output.ToArray());
        Assert.Equal((120, 30, 960, 720), reported);

        // 没凑成控制消息的 0xFF 在数据流结束时按普通数据交出来
        Assert.Equal(new byte[] { 0x41 }, parser.Process(new byte[] { 0x41, 0xFF }));
        Assert.Equal(new byte[] { 0xFF }, parser.Flush());
        Assert.Empty(parser.Flush());
    }
}

/// <summary>TerminalConnection 按协议分派：用本机的假服务端验证 Telnet / Rlogin 能连上并收发数据。</summary>
public sealed class ProtocolConnectionTests
{
    static byte[] Bytes(params int[] values) => values.Select(v => (byte)v).ToArray();

    sealed class RejectKeys : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    static bool ContainsSequence(byte[] data, byte[] sequence)
    {
        if (sequence.Length == 0) return true;
        for (int i = 0; i + sequence.Length <= data.Length; i++)
        {
            bool same = true;
            for (int j = 0; j < sequence.Length; j++)
                if (data[i + j] != sequence[j]) { same = false; break; }
            if (same) return true;
        }
        return false;
    }

    static async Task WaitUntil(Func<bool> condition, string what, int milliseconds = 10000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("等不到：" + what);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    static TerminalConnection NewConnection(SessionEntry entry) =>
        new(entry, _ => null, new DpapiSecretProtector(), new RejectKeys(), SilentPrompter.Instance);

    [Fact]
    public async Task TerminalConnection用Telnet连上假服务端_收到数据并把输入送回()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var token = TestContext.Current.CancellationToken;
            var received = new List<byte>();
            byte[] Received() { lock (received) return received.ToArray(); }
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                using var stream = client.GetStream();
                // 先发欢迎文字，再发 DO NAWS（要求客户端报告窗口大小）
                await stream.WriteAsync(Encoding.UTF8.GetBytes("欢迎使用假 Telnet 服务端\r\n"), token);
                await stream.WriteAsync(Bytes(TelnetCommands.Iac, TelnetCommands.Do, TelnetOptions.WindowSize), token);
                byte[] buffer = new byte[1024];
                while (true)
                {
                    int count;
                    try { count = await stream.ReadAsync(buffer, token); }
                    catch (Exception error) when (error is IOException or ObjectDisposedException or SocketException or OperationCanceledException) { break; }
                    if (count <= 0) break;
                    lock (received) received.AddRange(buffer.AsSpan(0, count).ToArray());
                }
            }, token);

            var entry = new SessionEntry
            {
                Name = "Telnet 测试", Protocol = SessionProtocol.Telnet, Host = "127.0.0.1", Port = port,
                AutoReconnect = false, ConnectTimeoutSeconds = 5,
            };
            using var connection = NewConnection(entry);
            Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(80, 24));

            await WaitUntil(() => connection.Session.ScreenText.Contains("欢迎使用假 Telnet 服务端"), "收到假服务端的数据");
            await WaitUntil(() => ContainsSequence(Received(), Bytes(TelnetCommands.Iac, TelnetCommands.Will, TelnetOptions.WindowSize)), "回复 WILL NAWS");
            await WaitUntil(() => ContainsSequence(Received(),
                Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.WindowSize, 0, 80, 0, 24, TelnetCommands.Iac, TelnetCommands.Se)), "发送初始 NAWS 字节");

            // 窗口大小变化：客户端发新的 NAWS
            connection.Resize(132, 43);
            await WaitUntil(() => ContainsSequence(Received(),
                Bytes(TelnetCommands.Iac, TelnetCommands.Sb, TelnetOptions.WindowSize, 0, 132, 0, 43, TelnetCommands.Iac, TelnetCommands.Se)), "窗口变化后的 NAWS 字节");

            // 键盘输入写回假服务端
            connection.Session.Send("hello\r");
            await WaitUntil(() => ContainsSequence(Received(), Encoding.ASCII.GetBytes("hello\r")), "输入送到假服务端");
            // 输入里的 0xFF 按规则转义成两个 0xFF
            connection.Session.Send(new byte[] { 0x41, 0xFF, 0x42 });
            await WaitUntil(() => ContainsSequence(Received(), new byte[] { 0x41, 0xFF, 0xFF, 0x42 }), "0xFF 转义后送到假服务端");

            connection.Disconnect();
            Assert.Equal(ConnectionState.Disconnected, connection.State);
            await server.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task TerminalConnection用Rlogin连上假服务端_握手字节正确并收发数据()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var token = TestContext.Current.CancellationToken;
            var handshake = new List<byte>();
            var received = new List<byte>();
            byte[] Handshake() { lock (handshake) return handshake.ToArray(); }
            byte[] Received() { lock (received) return received.ToArray(); }
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                using var stream = client.GetStream();
                // 读 4 个零结尾字符串与 9 字节初始窗口大小控制序列
                var bytes = new List<byte>();
                byte[] one = new byte[1];
                int zeros = 0;
                while (zeros < 4)
                {
                    int count = await stream.ReadAsync(one, token);
                    if (count <= 0) return;
                    bytes.Add(one[0]);
                    if (one[0] == 0) zeros++;
                }
                for (int i = 0; i < 9; i++)
                {
                    int count = await stream.ReadAsync(one, token);
                    if (count <= 0) return;
                    bytes.Add(one[0]);
                }
                lock (handshake) handshake.AddRange(bytes);
                // 先发一个远端窗口变化控制消息（不应上屏），再发普通数据
                await stream.WriteAsync(RloginClient.BuildWindowSizeChange(100, 30, 0, 0), token);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("rlogin 假服务端\r\n"), token);
                byte[] buffer = new byte[1024];
                while (true)
                {
                    int count;
                    try { count = await stream.ReadAsync(buffer, token); }
                    catch (Exception error) when (error is IOException or ObjectDisposedException or SocketException or OperationCanceledException) { break; }
                    if (count <= 0) break;
                    lock (received) received.AddRange(buffer.AsSpan(0, count).ToArray());
                }
            }, token);

            var entry = new SessionEntry
            {
                Name = "Rlogin 测试", Protocol = SessionProtocol.Rlogin, Host = "127.0.0.1", Port = port, UserName = "alice",
                AutoReconnect = false, ConnectTimeoutSeconds = 5,
            };
            using var connection = NewConnection(entry);
            Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(100, 40, 800, 640));

            await WaitUntil(() => Handshake().Length > 0, "服务端收到 Rlogin 握手");
            string localUser = Environment.UserName.Length > 0 ? Environment.UserName : "unknown";
            Assert.Equal(
                RloginClient.BuildHandshake(localUser, "alice", "xterm-256color", RloginClient.DefaultTerminalSpeed, 100, 40, 800, 640),
                Handshake());

            await WaitUntil(() => connection.Session.ScreenText.Contains("rlogin 假服务端"), "收到假服务端的数据");
            // 控制消息没有跑到屏幕上
            Assert.DoesNotContain("\u00FF", connection.Session.ScreenText);

            connection.Session.Send("whoami\r");
            await WaitUntil(() => ContainsSequence(Received(), Encoding.ASCII.GetBytes("whoami\r")), "输入原样送到假服务端");
            connection.Resize(120, 30, 960, 720);
            await WaitUntil(() => ContainsSequence(Received(), RloginClient.BuildWindowSizeChange(120, 30, 960, 720)), "窗口变化控制序列送到假服务端");

            connection.Disconnect();
            Assert.Equal(ConnectionState.Disconnected, connection.State);
            await server.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        finally
        {
            listener.Stop();
        }
    }
}