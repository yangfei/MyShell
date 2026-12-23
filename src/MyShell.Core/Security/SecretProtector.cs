using System.Security.Cryptography;
using System.Text;

namespace MyShell.Core.Security;

/// <summary>
/// 写进会话文件的一条密文：<see cref="Scheme"/> 说明用的是哪种保护方案，<see cref="Data"/> 是密文（Base64）。
/// 换保护方案时旧密文照样能认出来、照样解得开。
/// </summary>
public sealed record Secret(string Scheme, string Data)
{
    public static readonly Secret Empty = new("", "");

    /// <summary>没有保存任何秘密。</summary>
    public bool IsEmpty => Data.Length == 0;
}

/// <summary>把密码、口令这类秘密变成可以写进文件的密文，再变回来。</summary>
public interface ISecretProtector
{
    Secret Protect(string plain);

    /// <summary>解不开（换了机器或 Windows 用户、方案不对、文件被改过）时返回空，不抛异常。</summary>
    string? Unprotect(Secret secret);

    /// <summary>这种方案现在能不能解开（主密码方案要先解锁）。</summary>
    bool CanUnprotect(string scheme);
}

/// <summary>
/// 默认方案：Windows 数据保护接口（DPAPI），按「当前 Windows 用户」加密。
/// 密文只有保存时的那个 Windows 用户在同一台机器上才能解开；换机器或重装系统后解不开，那时重新输一次密码即可。
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    public const string SchemeName = "dpapi";

    // 附加的用途标记：别处产生的密文挪到这里来解不开
    static readonly byte[] Entropy = "MyShell session secret v1"u8.ToArray();

    public Secret Protect(string plain)
    {
        byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return new Secret(SchemeName, Convert.ToBase64String(cipher));
    }

    public string? Unprotect(Secret secret)
    {
        if (secret.Scheme != SchemeName || secret.IsEmpty) return null;
        try
        {
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(secret.Data), Entropy, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public bool CanUnprotect(string scheme) => scheme == SchemeName;
}
