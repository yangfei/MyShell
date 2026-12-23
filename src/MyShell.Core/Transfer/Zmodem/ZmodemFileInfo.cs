using System.Globalization;
using System.Text;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// ZMODEM 的 ZFILE 帧里的文件信息：文件名（0 结尾），后面跟着 ASCII 的
/// 「大小（十进制） 修改时间（八进制） 权限（八进制） 0 剩余文件数 剩余总字节」。
/// </summary>
public sealed class ZmodemFileInfo
{
    public string FileName { get; set; } = "";
    public long Size { get; set; }

    /// <summary>修改时间（Unix 秒）。</summary>
    public long ModificationTime { get; set; }

    /// <summary>文件权限（Unix 的 mode，例如 0x81A4 表示普通文件 0644）。</summary>
    public int Mode { get; set; }

    public int FilesLeft { get; set; } = 1;
    public long TotalLeft { get; set; }

    /// <summary>从 ZFILE 数据子包里解析文件信息；内容不合法时返回空。</summary>
    public static ZmodemFileInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty) return null;
        int nul = payload.IndexOf((byte)0);
        string name;
        ReadOnlySpan<byte> rest;
        if (nul < 0)
        {
            name = Encoding.UTF8.GetString(payload);
            rest = [];
        }
        else
        {
            name = Encoding.UTF8.GetString(payload[..nul]);
            rest = payload[(nul + 1)..];
        }
        if (string.IsNullOrWhiteSpace(name)) return null;

        var info = new ZmodemFileInfo { FileName = name };
        string meta = Encoding.ASCII.GetString(rest).Trim('\0', ' ', '\r', '\n');
        if (meta.Length == 0) return info;   // CP/M 风格：只有文件名

        string[] parts = meta.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long size) && size >= 0)
            info.Size = size;
        if (parts.Length > 1 && TryParseOctal(parts[1], out long mtime))
            info.ModificationTime = mtime;
        if (parts.Length > 2 && TryParseOctal(parts[2], out long mode))
            info.Mode = (int)mode;
        if (parts.Length > 4 && int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int filesLeft))
            info.FilesLeft = filesLeft;
        if (parts.Length > 5 && long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long totalLeft))
            info.TotalLeft = totalLeft;
        return info;
    }

    /// <summary>生成 ZFILE 数据子包的内容（文件名 0 结尾加 ASCII 元数据）。</summary>
    public byte[] BuildPayload()
    {
        string meta = $"{Size} {Convert.ToString(ModificationTime, 8)} {Convert.ToString(Mode, 8)} 0 {FilesLeft} {TotalLeft}";
        byte[] name = Encoding.UTF8.GetBytes(FileName);
        byte[] metaBytes = Encoding.ASCII.GetBytes(meta);
        byte[] payload = new byte[name.Length + 1 + metaBytes.Length];
        name.CopyTo(payload, 0);
        payload[name.Length] = 0;
        metaBytes.CopyTo(payload, name.Length + 1);
        return payload;
    }

    static bool TryParseOctal(string text, out long value)
    {
        try
        {
            value = Convert.ToInt64(text, 8);
            return true;
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
        {
            value = 0;
            return false;
        }
    }

    /// <summary>
    /// 把远端发来的文件名清成只在目标目录里的一层文件名：去掉路径部分，把不能做文件名的字符换成下划线，
    /// 空名字或「.」「..」换成「未命名」。
    /// </summary>
    public static string SanitizeFileName(string name)
    {
        string baseName = name.Replace('\\', '/');
        int slash = baseName.LastIndexOf('/');
        if (slash >= 0) baseName = baseName[(slash + 1)..];
        var text = new StringBuilder(baseName.Length);
        foreach (char c in baseName)
        {
            if (c is ':' or '*' or '?' or '"' or '<' or '>' or '|' or '/' or '\\' || char.IsControl(c))
                text.Append('_');
            else
                text.Append(c);
        }
        string cleaned = text.ToString().Trim().TrimEnd('.');
        if (cleaned.Length == 0 || cleaned is "." or "..") cleaned = "未命名";
        return cleaned;
    }
}