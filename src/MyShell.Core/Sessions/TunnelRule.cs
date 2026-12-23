using Renci.SshNet;

namespace MyShell.Core.Sessions;

/// <summary>端口转发的类型。</summary>
public enum TunnelKind
{
    /// <summary>本地转发（-L）：监听本机，经安全外壳协议连接转到远端目标。</summary>
    Local,
    /// <summary>远程转发（-R）：在远端监听，经连接转到本机目标。</summary>
    Remote,
    /// <summary>动态转发（-D）：在本机开一个 SOCKS 代理，经连接出去。</summary>
    Dynamic,
}

/// <summary>一条端口转发规则（会话里保存的配置，或者临时添加的转发）。</summary>
public sealed class TunnelRule
{
    public TunnelKind Kind { get; set; } = TunnelKind.Local;

    public bool Enabled { get; set; } = true;

    /// <summary>本地监听地址（本地转发、动态转发）或本地目标地址（远程转发）；默认 127.0.0.1。</summary>
    public string LocalHost { get; set; } = "127.0.0.1";

    /// <summary>本地监听端口（本地转发、动态转发）或本地目标端口（远程转发）。</summary>
    public int LocalPort { get; set; }

    /// <summary>远端目标地址（本地转发）或远端监听地址（远程转发）。</summary>
    public string RemoteHost { get; set; } = "";

    /// <summary>远端目标端口（本地转发）或远端监听端口（远程转发）。</summary>
    public int RemotePort { get; set; }

    /// <summary>复制出一份独立的规则。</summary>
    public TunnelRule Clone() => (TunnelRule)MemberwiseClone();

    /// <summary>转发类型的中文名。</summary>
    public string KindName => Kind switch
    {
        TunnelKind.Local => "本地",
        TunnelKind.Remote => "远程",
        TunnelKind.Dynamic => "动态",
        _ => Kind.ToString(),
    };

    /// <summary>这一条在哪边监听（本地转发/动态转发是本机，远程转发是远端）。</summary>
    public string ListenAddress => Kind switch
    {
        TunnelKind.Remote => $"{RemoteHost}:{RemotePort}",
        _ => $"{LocalHost}:{LocalPort}",
    };

    /// <summary>这一条转到哪里（动态转发是 SOCKS 代理，没有固定目标）。</summary>
    public string TargetAddress => Kind switch
    {
        TunnelKind.Remote => $"{LocalHost}:{LocalPort}",
        TunnelKind.Dynamic => "SOCKS 代理",
        _ => $"{RemoteHost}:{RemotePort}",
    };

    /// <summary>给人看的一行说明。</summary>
    public string Describe() => $"{KindName} {ListenAddress} → {TargetAddress}";

    /// <summary>检查规则是否合法，返回第一条问题；合法时为空。</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(typeof(TunnelKind), Kind)) return "转发类型不认识";
        if (Kind == TunnelKind.Dynamic)
        {
            if (string.IsNullOrWhiteSpace(LocalHost)) return "本地监听主机不能是空的";
            if (LocalPort is < 1 or > 65535) return "本地监听端口要在 1 到 65535 之间";
            return null;
        }
        if (Kind == TunnelKind.Local)
        {
            if (string.IsNullOrWhiteSpace(LocalHost)) return "本地监听主机不能是空的";
            if (LocalPort is < 1 or > 65535) return "本地监听端口要在 1 到 65535 之间";
            if (string.IsNullOrWhiteSpace(RemoteHost)) return "远端目标主机不能是空的";
            if (RemotePort is < 1 or > 65535) return "远端目标端口要在 1 到 65535 之间";
            return null;
        }
        // 远程转发：远端监听，转到本机目标
        if (string.IsNullOrWhiteSpace(RemoteHost)) return "远端监听主机不能是空的";
        if (RemotePort is < 1 or > 65535) return "远端监听端口要在 1 到 65535 之间";
        if (string.IsNullOrWhiteSpace(LocalHost)) return "本地目标主机不能是空的";
        if (LocalPort is < 1 or > 65535) return "本地目标端口要在 1 到 65535 之间";
        return null;
    }
}

/// <summary>一条正在跟踪的端口转发：规则、底层的转发对象和状态（启动失败的没有底层对象，只有错误说明）。</summary>
public sealed class ActiveTunnel
{
    /// <summary>运行期编号，用来停止这一条转发。</summary>
    public string Id { get; init; } = SessionEntry.NewId();

    public TunnelRule Rule { get; init; } = new();

    /// <summary>底层的转发对象；启动失败时为空。</summary>
    public ForwardedPort? Port { get; init; }

    /// <summary>启动失败的原因；正常时为空。</summary>
    public string? Error { get; init; }

    public bool IsRunning => Error is null && Port is { IsStarted: true };

    /// <summary>给界面显示的状态文字。</summary>
    public string Status => Error is not null ? "启动失败：" + Error : Port is { IsStarted: true } ? "运行中" : "已停止";

    public string ListenAddress => Rule.ListenAddress;
    public string TargetAddress => Rule.TargetAddress;
    public string KindName => Rule.KindName;
}

/// <summary>
/// 能管理端口转发的终端连接（安全外壳协议连接实现它）：会话里配置的转发加上临时添加的。
/// 事件可能在后台线程上触发，界面层要投递回界面线程。
/// </summary>
public interface ITunnelHost
{
    /// <summary>当前跟踪的所有转发（包括启动失败的）。</summary>
    IReadOnlyList<ActiveTunnel> Tunnels { get; }

    /// <summary>转发列表或某条转发的状态变了。</summary>
    event Action? TunnelsChanged;

    /// <summary>会话里配置的一条转发启动失败（参数是说明文字）。</summary>
    event Action<string>? TunnelFailed;

    /// <summary>添加一条临时转发并立刻启动；规则不合法、会话没连上或启动失败时抛异常。</summary>
    ActiveTunnel AddTunnel(TunnelRule rule);

    /// <summary>停止并移除一条转发。</summary>
    void StopTunnel(string tunnelId);
}