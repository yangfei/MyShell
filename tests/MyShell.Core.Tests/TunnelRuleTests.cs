using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.Core.Tests;

/// <summary>端口转发规则：默认值、校验、序列化往返、克隆，以及没连上时不能添加转发。</summary>
public sealed class TunnelRuleTests
{
    sealed class RejectKeys : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    [Fact]
    public void 默认值_本地转发监听本机回环且启用()
    {
        var rule = new TunnelRule();
        Assert.Equal(TunnelKind.Local, rule.Kind);
        Assert.True(rule.Enabled);
        Assert.Equal("127.0.0.1", rule.LocalHost);
        Assert.Equal("", rule.RemoteHost);
    }

    [Fact]
    public void 校验_端口范围与空主机()
    {
        var local = new TunnelRule { Kind = TunnelKind.Local, LocalHost = "127.0.0.1", LocalPort = 8080, RemoteHost = "10.0.0.5", RemotePort = 80 };
        Assert.Null(local.Validate());

        local.LocalHost = "";
        Assert.Contains("本地监听主机", local.Validate());
        local.LocalHost = "   ";
        Assert.Contains("本地监听主机", local.Validate());
        local.LocalHost = "127.0.0.1";

        local.RemoteHost = "";
        Assert.Contains("远端目标主机", local.Validate());
        local.RemoteHost = "  ";
        Assert.Contains("远端目标主机", local.Validate());
        local.RemoteHost = "10.0.0.5";

        local.LocalPort = 0;
        Assert.Contains("本地监听端口", local.Validate());
        local.LocalPort = 65536;
        Assert.Contains("本地监听端口", local.Validate());
        local.LocalPort = 8080;

        local.RemotePort = 0;
        Assert.Contains("远端目标端口", local.Validate());
        local.RemotePort = 65536;
        Assert.Contains("远端目标端口", local.Validate());
        local.RemotePort = 80;
        Assert.Null(local.Validate());

        var remote = new TunnelRule { Kind = TunnelKind.Remote, RemoteHost = "0.0.0.0", RemotePort = 2222, LocalHost = "127.0.0.1", LocalPort = 22 };
        Assert.Null(remote.Validate());
        remote.RemoteHost = "";
        Assert.Contains("远端监听主机", remote.Validate());
        remote.RemoteHost = "0.0.0.0";
        remote.LocalHost = "";
        Assert.Contains("本地目标主机", remote.Validate());
        remote.LocalHost = "127.0.0.1";
        remote.RemotePort = 70000;
        Assert.Contains("远端监听端口", remote.Validate());

        var dynamicTunnel = new TunnelRule { Kind = TunnelKind.Dynamic, LocalHost = "127.0.0.1", LocalPort = 1080, RemoteHost = "", RemotePort = 0 };
        Assert.Null(dynamicTunnel.Validate());
        dynamicTunnel.LocalPort = 0;
        Assert.Contains("本地监听端口", dynamicTunnel.Validate());
        dynamicTunnel.LocalPort = 1080;
        dynamicTunnel.LocalHost = "";
        Assert.Contains("本地监听主机", dynamicTunnel.Validate());

        var invalid = new TunnelRule { Kind = (TunnelKind)99, LocalPort = 1080 };
        Assert.NotNull(invalid.Validate());
    }

    [Fact]
    public void 序列化往返_克隆会复制隧道列表和保活设置()
    {
        using var scratch = new Scratch();
        var entry = new SessionEntry
        {
            Name = "带隧道的会话",
            KeepAliveSeconds = 30,
            Tunnels =
            [
                new TunnelRule { Kind = TunnelKind.Local, Enabled = true, LocalHost = "127.0.0.1", LocalPort = 8080, RemoteHost = "10.0.0.5", RemotePort = 80 },
                new TunnelRule { Kind = TunnelKind.Remote, Enabled = false, LocalHost = "127.0.0.1", LocalPort = 22, RemoteHost = "0.0.0.0", RemotePort = 2222 },
                new TunnelRule { Kind = TunnelKind.Dynamic, Enabled = true, LocalHost = "127.0.0.1", LocalPort = 1080, RemoteHost = "", RemotePort = 0 },
            ],
        };
        string path = scratch.File(SessionFile.FileNameFor(entry.Name));
        SessionFile.Write(path, entry);
        SessionEntry loaded = SessionFile.Read(path);

        Assert.Equal(30, loaded.KeepAliveSeconds);
        Assert.Equal(3, loaded.Tunnels.Count);
        Assert.Equal(TunnelKind.Local, loaded.Tunnels[0].Kind);
        Assert.True(loaded.Tunnels[0].Enabled);
        Assert.Equal("127.0.0.1", loaded.Tunnels[0].LocalHost);
        Assert.Equal(8080, loaded.Tunnels[0].LocalPort);
        Assert.Equal("10.0.0.5", loaded.Tunnels[0].RemoteHost);
        Assert.Equal(80, loaded.Tunnels[0].RemotePort);
        Assert.Equal(TunnelKind.Remote, loaded.Tunnels[1].Kind);
        Assert.False(loaded.Tunnels[1].Enabled);
        Assert.Equal(2222, loaded.Tunnels[1].RemotePort);
        Assert.Equal(TunnelKind.Dynamic, loaded.Tunnels[2].Kind);
        Assert.Equal(1080, loaded.Tunnels[2].LocalPort);

        SessionEntry cloned = entry.Clone();
        Assert.NotSame(entry.Tunnels, cloned.Tunnels);
        Assert.NotSame(entry.Tunnels[0], cloned.Tunnels[0]);
        cloned.Tunnels[0].LocalPort = 9090;
        Assert.Equal(8080, entry.Tunnels[0].LocalPort);
        Assert.Equal(30, cloned.KeepAliveSeconds);

        // 说明文字
        Assert.Equal("本地 127.0.0.1:8080 → 10.0.0.5:80", entry.Tunnels[0].Describe());
        Assert.Equal("远程 0.0.0.0:2222 → 127.0.0.1:22", entry.Tunnels[1].Describe());
        Assert.Equal("动态 127.0.0.1:1080 → SOCKS 代理", entry.Tunnels[2].Describe());
    }

    [Fact]
    public void 没连上时不能添加临时转发_规则不合法先报错()
    {
        var entry = new SessionEntry { Name = "未连接", Host = "example.invalid" };
        using var connection = new TerminalConnection(entry, _ => null, new DpapiSecretProtector(), new RejectKeys(), SilentPrompter.Instance);
        ITunnelHost host = connection;
        Assert.Empty(host.Tunnels);
        Assert.Throws<InvalidOperationException>(() => host.AddTunnel(new TunnelRule
        {
            Kind = TunnelKind.Local, LocalHost = "127.0.0.1", LocalPort = 8080, RemoteHost = "127.0.0.1", RemotePort = 80,
        }));
        Assert.Throws<ArgumentException>(() => host.AddTunnel(new TunnelRule
        {
            Kind = TunnelKind.Local, LocalHost = "127.0.0.1", LocalPort = 0, RemoteHost = "127.0.0.1", RemotePort = 80,
        }));
    }
}