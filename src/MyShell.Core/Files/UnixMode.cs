using System.Globalization;

namespace MyShell.Core.Files;

/// <summary>
/// POSIX 权限位（9 个 rwx 位加 setuid / setgid / sticky 位，0x000..0xFFF）和八进制文字、CHMOD 数字之间的换算。
/// 例如 0o755 显示成「0755」，SITE CHMOD 和 SSH.NET 的 ChangePermissions 用十进制数字 755。
/// </summary>
public static class UnixMode
{
    const int PermissionMask = 0xFFF; // 0o7777

    /// <summary>显示成四位的八进制文字，例如 0o755 →「0755」、0o2755 →「2755」。</summary>
    public static string Format(int mode) => Convert.ToString(mode & PermissionMask, 8).PadLeft(4, '0');

    /// <summary>解析八进制权限文字（可以带前导 0 或 0o）；只接受 0 到 7777 之间的 1~4 位八进制数字。</summary>
    public static bool TryParse(string? text, out int mode)
    {
        mode = 0;
        string value = (text ?? "").Trim();
        if (value.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        if (value.Length == 0 || value.Length > 4) return false;
        foreach (char c in value)
            if (c is < '0' or > '7') return false;
        mode = Convert.ToInt32(value, 8);
        return true;
    }

    /// <summary>权限位转成 CHMOD 命令用的数字（0o755 → 755、0o4755 → 4755）。</summary>
    public static int ToChmodDigits(int mode)
    {
        int digits = 0, place = 1;
        for (int i = 0; i < 4; i++)
        {
            digits += (mode & 7) * place;
            place *= 10;
            mode >>= 3;
        }
        return digits;
    }

    /// <summary>CHMOD 命令里的数字转回权限位（755 → 0o755）；数字不是合法的八进制位时停止。</summary>
    public static int FromChmodDigits(int digits)
    {
        int mode = 0, place = 1;
        int value = Math.Abs(digits);
        for (int i = 0; i < 4 && value > 0; i++)
        {
            int digit = value % 10;
            if (digit > 7) return mode;
            mode |= digit * place;
            place <<= 3;
            value /= 10;
        }
        return mode;
    }
}