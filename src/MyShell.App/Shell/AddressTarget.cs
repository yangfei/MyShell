using System.Globalization;
using System.Net;

namespace MyShell.App.Shell;

/// <summary>地址栏里写的一个连接目标。</summary>
public sealed record AddressTarget(string Host, int Port, string? UserName)
{
    const int DefaultSshPort = 22;

    /// <summary>
    /// 解析地址栏的文字：<c>主机</c>、<c>主机:端口</c>、<c>用户名@主机:端口</c>、<c>ssh://用户名@主机:端口</c>，
    /// IPv6 字面量写成 <c>[2001:db8::1]:22</c>。没有写用户名时 <see cref="UserName"/> 为空，由调用方再问。
    /// </summary>
    public static bool TryParse(string? text, out AddressTarget target)
    {
        target = new AddressTarget("", DefaultSshPort, null);
        if (text is null) return false;
        string rest = text.Trim();
        if (rest.Length == 0) return false;
        foreach (string scheme in new[] { "ssh://", "sftp://" })
        {
            if (rest.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                rest = rest[scheme.Length..];
                break;
            }
        }
        // 结尾的斜杠和路径不认
        int slash = rest.IndexOf('/');
        if (slash >= 0) rest = rest[..slash];

        string? user = null;
        int at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            user = at == 0 ? null : rest[..at];
            rest = rest[(at + 1)..];
        }

        string host;
        int port = DefaultSshPort;
        if (rest.StartsWith('['))
        {
            int close = rest.IndexOf(']');
            if (close < 0) return false;
            host = rest[1..close];
            rest = rest[(close + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':' || !TryPort(rest[1..], out port)) return false;
            }
            if (!IPAddress.TryParse(host, out _)) return false;
        }
        else
        {
            int colon = rest.IndexOf(':');
            if (colon >= 0)
            {
                // 不带方括号的 IPv6 里有多个冒号，认不出端口
                if (rest.IndexOf(':', colon + 1) >= 0) return false;
                if (!TryPort(rest[(colon + 1)..], out port)) return false;
                rest = rest[..colon];
            }
            host = rest;
        }
        if (!IsHost(host)) return false;
        target = new AddressTarget(host, port, user);
        return true;
    }

    static bool TryPort(string text, out int port) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    /// <summary>主机名、IPv4 或 IPv6 字面量；允许的字符足以覆盖这些写法。</summary>
    static bool IsHost(string host) =>
        host.Length is > 0 and <= 253 && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':');

    /// <summary>写成地址栏里的样子；IPv6 字面量加方括号，这样再解析一次还能认得。</summary>
    public override string ToString()
    {
        string host = Host.Contains(':') ? $"[{Host}]" : Host;
        return UserName is { } user ? $"{user}@{host}:{Port}" : $"{host}:{Port}";
    }
}
