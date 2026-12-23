using MyShell.Core.Local;
using MyShell.Core.Security;
using MyShell.Core.Serial;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.Core.Tests;

/// <summary>串口终端：串口设置的默认值、校验、序列化与克隆；打不开端口时的失败状态；按协议创建连接宿主。</summary>
public sealed class SerialConnectionTests
{
    sealed class RejectKeys : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    [Fact]
    public void 串口设置默认值与校验()
    {
        var settings = new SerialSettings();
        Assert.Equal("", settings.PortName);
        Assert.Equal(9600, settings.BaudRate);
        Assert.Equal(8, settings.DataBits);
        Assert.Equal(SerialParity.None, settings.Parity);
        Assert.Equal(SerialStopBits.One, settings.StopBits);
        Assert.Equal(SerialHandshake.None, settings.Handshake);
        Assert.Contains("串口名", settings.Validate());

        settings.PortName = "COM3";
        Assert.Null(settings.Validate());

        settings.PortName = "  ";
        Assert.NotNull(settings.Validate());

        settings.PortName = "COM3";
        settings.BaudRate = 0;
        Assert.NotNull(settings.Validate());
        settings.BaudRate = 9600;

        settings.DataBits = 4;
        Assert.NotNull(settings.Validate());
        settings.DataBits = 9;
        Assert.NotNull(settings.Validate());
        settings.DataBits = 7;
        Assert.Null(settings.Validate());

        settings.Parity = (SerialParity)99;
        Assert.NotNull(settings.Validate());
        settings.Parity = SerialParity.Even;

        settings.StopBits = (SerialStopBits)99;
        Assert.NotNull(settings.Validate());
        settings.StopBits = SerialStopBits.Two;

        settings.Handshake = (SerialHandshake)99;
        Assert.NotNull(settings.Validate());
        settings.Handshake = SerialHandshake.RequestToSendXOnXOff;
        Assert.Null(settings.Validate());
    }

    [Fact]
    public void 串口设置写出再读回_克隆是独立的()
    {
        using var scratch = new Scratch();
        var entry = new SessionEntry
        {
            Name = "串口设备",
            Protocol = SessionProtocol.Serial,
            Serial = new SerialSettings
            {
                PortName = "COM7",
                BaudRate = 115200,
                DataBits = 7,
                Parity = SerialParity.Even,
                StopBits = SerialStopBits.Two,
                Handshake = SerialHandshake.RequestToSend,
            },
        };
        string path = scratch.File(SessionFile.FileNameFor(entry.Name));
        SessionFile.Write(path, entry);

        SessionEntry loaded = SessionFile.Read(path);
        Assert.Equal(SessionProtocol.Serial, loaded.Protocol);
        Assert.Equal("COM7", loaded.Serial.PortName);
        Assert.Equal(115200, loaded.Serial.BaudRate);
        Assert.Equal(7, loaded.Serial.DataBits);
        Assert.Equal(SerialParity.Even, loaded.Serial.Parity);
        Assert.Equal(SerialStopBits.Two, loaded.Serial.StopBits);
        Assert.Equal(SerialHandshake.RequestToSend, loaded.Serial.Handshake);

        SessionEntry cloned = entry.Clone();
        Assert.NotSame(entry.Serial, cloned.Serial);
        cloned.Serial.PortName = "COM8";
        Assert.Equal("COM7", entry.Serial.PortName);
    }

    [Fact]
    public async Task 串口打不开时报失败状态并带出端口名()
    {
        // 一个几乎不可能存在的端口名：不依赖本机有没有真实串口
        const string missingPort = "COM254";
        var entry = new SessionEntry
        {
            Name = "不存在的串口",
            Protocol = SessionProtocol.Serial,
            AutoReconnect = false,
            Serial = new SerialSettings { PortName = missingPort },
        };
        using var connection = new SerialConnection(entry);
        ITerminalConnectionHost host = connection;

        ConnectionState state = await connection.ConnectAsync(80, 24);
        Assert.Equal(ConnectionState.Failed, state);
        Assert.Equal(ConnectionState.Failed, host.State);
        Assert.Contains("打不开串口", connection.Message);
        Assert.Contains(missingPort, connection.Message);
        Assert.Null(host.Connection);
    }

    [Fact]
    public async Task 串口设置不合法时直接报失败_不去打开端口()
    {
        var entry = new SessionEntry
        {
            Name = "空串口设置",
            Protocol = SessionProtocol.Serial,
            AutoReconnect = false,
            Serial = new SerialSettings { PortName = "" },
        };
        using var connection = new SerialConnection(entry);
        ConnectionState state = await connection.ConnectAsync(80, 24);
        Assert.Equal(ConnectionState.Failed, state);
        Assert.Contains("打不开串口", connection.Message);
        Assert.Contains("串口名", connection.Message);
    }

    [Fact]
    public async Task 协议分派_按会话协议创建对应的连接宿主()
    {
        var protector = new DpapiSecretProtector();
        var verifier = new RejectKeys();

        using (var ssh = TerminalConnectionHosts.Create(new SessionEntry { Name = "甲", Protocol = SessionProtocol.Ssh }, _ => null, protector, verifier, SilentPrompter.Instance))
            Assert.IsType<TerminalConnection>(ssh);
        using (var telnet = TerminalConnectionHosts.Create(new SessionEntry { Name = "乙", Protocol = SessionProtocol.Telnet }, _ => null, protector, verifier, SilentPrompter.Instance))
            Assert.IsType<TerminalConnection>(telnet);
        using (var rlogin = TerminalConnectionHosts.Create(new SessionEntry { Name = "丙", Protocol = SessionProtocol.Rlogin }, _ => null, protector, verifier, SilentPrompter.Instance))
            Assert.IsType<TerminalConnection>(rlogin);
        using (var local = TerminalConnectionHosts.Create(new SessionEntry { Name = "丁", Protocol = SessionProtocol.LocalShell }, _ => null, protector, verifier, SilentPrompter.Instance))
            Assert.IsType<LocalShellConnection>(local);
        using (var serial = TerminalConnectionHosts.Create(new SessionEntry { Name = "戊", Protocol = SessionProtocol.Serial }, _ => null, protector, verifier, SilentPrompter.Instance))
            Assert.IsType<SerialConnection>(serial);
    }

    [Fact]
    public async Task 释放之后的串口连接不再启动()
    {
        var connection = new SerialConnection(new SessionEntry
        {
            Name = "释放后的串口",
            Protocol = SessionProtocol.Serial,
            AutoReconnect = false,
            Serial = new SerialSettings { PortName = "COM254" },
        });
        connection.Dispose();
        connection.Dispose();
        Assert.Equal(ConnectionState.Disconnected, await connection.ConnectAsync(80, 24));
    }
}