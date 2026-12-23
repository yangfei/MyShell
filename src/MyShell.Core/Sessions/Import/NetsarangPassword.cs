using System.Security.Cryptography;
using System.Text;

namespace MyShell.Core.Sessions.Import;

/// <summary>解开的一条密码：明文，以及用的是哪一代算法。</summary>
public readonly record struct NetsarangPassword(string Plain, string Algorithm)
{
    /// <summary>Xshell 7 起、Xftp 7 起的算法名。</summary>
    public const string Modern = "Xshell/Xftp 7+";

    /// <summary>Xftp 5/6 时代的算法名。</summary>
    public const string XftpOld = "Xftp 5/6";

    /// <summary>Xshell 5/6 的算法名。</summary>
    public const string Legacy = "Xshell 5/6";
}

/// <summary>
/// 解开 Xshell / Xftp 会话文件里保存的密码。
/// 密钥由当前 Windows 用户的安全标识与登录用户名派生，所以只有「保存密码时的那个 Windows 用户在同一台机器上」才解得开。
/// 共三代算法，都是「RC4 数据 + 末尾或开头的明文摘要」，只是密钥与摘要不同：
///   Xshell/Xftp 7 起：文本是 Base64；密钥 = SHA256(安全标识逐字符反转 + 登录用户名)；末尾 32 字节是明文的 SHA256。
///   Xftp 5/6：        文本是 Base64；密钥 = SHA256(安全标识)；末尾 32 字节是明文的 SHA256。（拿真实的旧格式会话文件验证过）
///   Xshell 5/6：      文本是十六进制；密钥 = MD5(安全标识 + 登录用户名)；开头 16 字节是明文的 MD5。（照公开资料整理，没有拿真实文件验证过）
/// 「没有保存密码」有时也会写一个只有摘要的占位：这时明文是空的。
/// 算法出处：HyperSine《How does Xmanager encrypt password》与开源工具 Xpass 的公开实现。
/// </summary>
public static class NetsarangPasswordCodec
{
    /// <summary>三代算法依次试。都解不开（换了机器或用户、文件损坏）时返回空。</summary>
    public static NetsarangPassword? Decode(string stored, string sid, string windowsUserName)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        // 十六进制文本恰好也是合法的 Base64 字符：先按十六进制试，免得被按 Base64 解出来的垃圾干扰
        if (TryHex(stored) is { } hex && DecodeLegacy(hex, sid, windowsUserName) is { } legacy) return legacy;
        if (TryBase64(stored) is { } cipher)
        {
            if (DecodeModern(cipher, sid, windowsUserName) is { } modern) return modern;
            if (DecodeXftpOld(cipher, sid) is { } old) return old;
        }
        return null;
    }

    // ------------------------------------------------------------ 生成测试夹具

    /// <summary>按 Xshell/Xftp 7 起的算法加密。</summary>
    public static string EncodeModern(string plain, string sid, string windowsUserName) =>
        Convert.ToBase64String(Seal(Sha256Key(sid.Reverse().Concat(windowsUserName).ToArray()), plain));

    /// <summary>按 Xftp 5/6 的算法加密。</summary>
    public static string EncodeXftpOld(string plain, string sid) =>
        Convert.ToBase64String(Seal(Sha256Key(sid), plain));

    /// <summary>按 Xshell 5/6 的算法加密。</summary>
    public static string EncodeLegacy(string plain, string sid, string windowsUserName)
    {
        byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[plainBytes.Length + 16];
        MD5.HashData(plainBytes).CopyTo(cipher, 0);
        Rc4(MD5.HashData(Encoding.ASCII.GetBytes(sid + windowsUserName)), plainBytes).CopyTo(cipher, 16);
        return Convert.ToHexString(cipher);
    }

    // ------------------------------------------------------------ 解开

    static NetsarangPassword? DecodeModern(byte[] cipher, string sid, string windowsUserName) =>
        Open(cipher, Sha256Key(sid.Reverse().Concat(windowsUserName).ToArray()), NetsarangPassword.Modern);

    static NetsarangPassword? DecodeXftpOld(byte[] cipher, string sid) =>
        Open(cipher, Sha256Key(sid), NetsarangPassword.XftpOld);

    static NetsarangPassword? DecodeLegacy(byte[] cipher, string sid, string windowsUserName)
    {
        if (cipher.Length < 16) return null;
        byte[] plain = Rc4(MD5.HashData(Encoding.ASCII.GetBytes(sid + windowsUserName)), cipher.AsSpan(16));
        return cipher.AsSpan(0, 16).SequenceEqual(MD5.HashData(plain))
            ? new NetsarangPassword(Encoding.UTF8.GetString(plain), NetsarangPassword.Legacy)
            : null;
    }

    /// <summary>SHA256 系的两代：前面是 RC4 数据，末尾 32 字节是明文的 SHA256。只有摘要没有数据的占位算「明文为空」。</summary>
    static NetsarangPassword? Open(byte[] cipher, byte[] key, string algorithm)
    {
        if (cipher.Length < 32) return null;
        int length = cipher.Length - 32;
        byte[] plain = Rc4(key, cipher.AsSpan(0, length));
        return cipher.AsSpan(length).SequenceEqual(SHA256.HashData(plain))
            ? new NetsarangPassword(Encoding.UTF8.GetString(plain), algorithm)
            : null;
    }

    // ------------------------------------------------------------ 零件

    /// <summary>RC4 加密，末尾附上明文的 SHA256。</summary>
    static byte[] Seal(byte[] key, string plain)
    {
        byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[plainBytes.Length + 32];
        Rc4(key, plainBytes).CopyTo(cipher, 0);
        SHA256.HashData(plainBytes).CopyTo(cipher, plainBytes.Length);
        return cipher;
    }

    static byte[] Sha256Key(IEnumerable<char> material) => SHA256.HashData(Encoding.ASCII.GetBytes(material.ToArray()));

    /// <summary>RC4 流密码（加密与解密是同一个运算）。</summary>
    static byte[] Rc4(byte[] key, ReadOnlySpan<byte> data)
    {
        var table = new byte[256];
        for (int i = 0; i < 256; i++) table[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + table[i] + key[i % key.Length]) & 0xFF;
            (table[i], table[j]) = (table[j], table[i]);
        }
        var output = new byte[data.Length];
        for (int i = 0, j = 0, n = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + table[i]) & 0xFF;
            (table[i], table[j]) = (table[j], table[i]);
            output[n] = (byte)(data[n] ^ table[(table[i] + table[j]) & 0xFF]);
        }
        return output;
    }

    static byte[]? TryBase64(string text)
    {
        try { return Convert.FromBase64String(text.Trim()); }
        catch (FormatException) { return null; }
    }

    static byte[]? TryHex(string text)
    {
        text = text.Trim();
        return text.Length > 0 && text.Length % 2 == 0 && text.All(Uri.IsHexDigit) ? Convert.FromHexString(text) : null;
    }
}
