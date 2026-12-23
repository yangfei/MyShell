using Renci.SshNet;

namespace MyShell.Core.Ssh;

/// <summary>一台主机与登录它用的凭据。</summary>
public sealed class SshHost
{
    public required string Host { get; init; }

    /// <summary>端口，默认 22。</summary>
    public int Port { get; init; } = 22;

    public required string UserName { get; init; }

    /// <summary>认证用的凭据。为空表示还没有（需要时向用户要）。</summary>
    public SshCredentials? Credentials { get; init; }
}

/// <summary>登录凭据。可以同时给密码与私钥，服务器接受哪一种就用哪一种。</summary>
public sealed class SshCredentials
{
    /// <summary>账户密码。也用来直接回答键盘交互式认证里像密码的问题。</summary>
    public string? Password { get; init; }

    /// <summary>私钥文件路径（OpenSSH、PuTTY、PKCS#8 等格式都可以）。</summary>
    public string? PrivateKeyPath { get; init; }

    /// <summary>私钥文件的口令（文件加了密时用）。它只用来解开私钥文件，不会发给服务器。</summary>
    public string? KeyPassphrase { get; init; }

    /// <summary>只走键盘交互式认证（服务器提问、我们回答），不主动发密码。</summary>
    public bool KeyboardInteractiveOnly { get; init; }

    public bool IsEmpty => Password is null && PrivateKeyPath is null;
}

/// <summary>要连到哪：终点主机，以及依次经过的跳板机。</summary>
public sealed class SshTarget
{
    public required SshHost Destination { get; init; }

    /// <summary>跳板机，按连接顺序：先连第一台，再经它连第二台……最后到终点。</summary>
    public IReadOnlyList<SshHost> JumpHosts { get; init; } = [];

    /// <summary>建立连接与认证的时间上限。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>连上之后每隔多久发一个保活消息，让中间设备不至于掐断空闲连接。</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>连接参数是否合法。返回第一条错误；合法时返回 null。</summary>
public static class SshTargetValidation
{
    public static string? Validate(this SshTarget target)
    {
        if (target.Destination.Host.Length == 0) return "没有填主机";
        if (!IsPort(target.Destination.Port)) return "终点主机的端口不对";
        if (target.Destination.UserName.Length == 0) return "没有填用户名";
        for (int i = 0; i < target.JumpHosts.Count; i++)
        {
            var jump = target.JumpHosts[i];
            if (jump.Host.Length == 0) return $"第 {i + 1} 台跳板机没有填主机";
            if (!IsPort(jump.Port)) return $"第 {i + 1} 台跳板机的端口不对";
            if (jump.UserName.Length == 0) return $"第 {i + 1} 台跳板机没有填用户名";
        }
        return null;
    }

    static bool IsPort(int port) => port is >= 1 and <= 65535;
}
