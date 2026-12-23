using MyShell.Core.Local;
using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

/// <summary>本地终端（Windows 伪控制台 ConPTY）：启动命令行程序、输入输出往返、退出与重连、设置读写。</summary>
public sealed class LocalShellConnectionTests
{
    static LocalShellConnection New(string? command = null, string? workingDirectory = null)
    {
        var entry = new SessionEntry { Name = "本地终端", Protocol = SessionProtocol.LocalShell, LocalCommand = command, LocalWorkingDirectory = workingDirectory };
        return new LocalShellConnection(entry);
    }

    static async Task WaitUntil(Func<bool> condition, string what, int milliseconds = 15000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("等不到：" + what);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    [Fact]
    public async Task 启动本地终端_默认命令能出现提示符并回显输入的命令()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var connection = New();
        ITerminalConnectionHost host = connection;
        Assert.Equal(ConnectionState.Idle, host.State);
        Assert.Null(host.Connection);

        ConnectionState state = await connection.ConnectAsync(100, 30);
        Assert.Equal(ConnectionState.Connected, state);
        Assert.Equal(ConnectionState.Connected, host.State);
        Assert.NotNull(host.Session.Sender);

        // 等 cmd.exe 输出提示符（以 > 结尾）
        await WaitUntil(() => host.Session.ScreenText.Contains('>'), "本地终端的提示符");

        connection.Session.Send("echo 本地终端-成功\r");
        // 命令行一次（输入回显）、命令执行输出一次
        await WaitUntil(() => Occurrences(host.Session.ScreenText, "本地终端-成功") >= 2, "命令回显与输出");

        // 窗口大小变化不报错，之后输入照常
        connection.Resize(120, 40);
        host.Session.Send("echo 改变大小-成功\r");
        await WaitUntil(() => Occurrences(host.Session.ScreenText, "改变大小-成功") >= 2, "改变大小后的命令输出");
    }

    [Fact]
    public async Task 本地进程退出_状态变为已断开带有退出说明()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var connection = New();
        var states = new List<ConnectionState>();
        connection.Changed += source => { lock (states) states.Add(source.State); };

        Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(80, 24));
        await WaitUntil(() => connection.Session.ScreenText.Contains('>'), "本地终端的提示符");

        connection.Session.Send("exit\r");
        await WaitUntil(() => connection.State == ConnectionState.Disconnected, "进程退出后状态变成已断开");
        Assert.Contains("退出", connection.Message);
        lock (states)
        {
            Assert.Equal(ConnectionState.Connecting, states[0]);
            Assert.Contains(ConnectionState.Connected, states);
            Assert.Equal(ConnectionState.Disconnected, states[^1]);
        }

        // 退出之后再连一次：重新启动一个本地终端，屏幕内容保留
        Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(80, 24));
        await WaitUntil(() => connection.Session.ScreenText.Contains('>'), "重新启动后的提示符");
        connection.Session.Send("echo 再次启动-成功\r");
        await WaitUntil(() => Occurrences(connection.Session.ScreenText, "再次启动-成功") >= 2, "再次启动后的命令输出");
    }

    [Fact]
    public async Task 断开之后重新连接_启动新的本地终端()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var connection = New();
        Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(80, 24));
        await WaitUntil(() => connection.Session.ScreenText.Contains('>'), "本地终端的提示符");

        connection.Disconnect();
        Assert.Equal(ConnectionState.Disconnected, connection.State);
        Assert.Null(connection.Message);

        connection.Reconnect();
        await WaitUntil(() => connection.State == ConnectionState.Connected, "重新连接成功");
        connection.Session.Send("echo 重新连接-成功\r");
        await WaitUntil(() => Occurrences(connection.Session.ScreenText, "重新连接-成功") >= 2, "重新连接后的命令输出");
    }

    [Fact]
    public async Task 会话里的命令行与工作目录设置生效()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var connection = New("cmd.exe /c echo %CD%", Environment.SystemDirectory);
        Assert.Equal(ConnectionState.Connected, await connection.ConnectAsync(100, 30));
        await WaitUntil(() => connection.State == ConnectionState.Disconnected, "命令执行完进程退出");
        await WaitUntil(() => connection.Session.ScreenText.Contains(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase), "工作目录出现在输出里");
    }

    [Fact]
    public async Task 启动不存在的命令_状态变为失败并带有原因()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var connection = New("myshell-no-such-command-" + Guid.NewGuid().ToString("N"));
        ConnectionState state = await connection.ConnectAsync(80, 24);
        Assert.Equal(ConnectionState.Failed, state);
        Assert.Contains("启动本地终端失败", connection.Message);
    }

    [Fact]
    public void 本地终端设置写出再读回()
    {
        using var scratch = new Scratch();
        var entry = new SessionEntry
        {
            Name = "本地终端",
            Protocol = SessionProtocol.LocalShell,
            LocalCommand = "powershell.exe -NoLogo",
            LocalWorkingDirectory = @"D:\work",
        };
        string path = scratch.File(SessionFile.FileNameFor(entry.Name));
        SessionFile.Write(path, entry);

        SessionEntry loaded = SessionFile.Read(path);
        Assert.Equal(SessionProtocol.LocalShell, loaded.Protocol);
        Assert.Equal("powershell.exe -NoLogo", loaded.LocalCommand);
        Assert.Equal(@"D:\work", loaded.LocalWorkingDirectory);
    }
}