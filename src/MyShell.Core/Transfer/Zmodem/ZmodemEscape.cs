namespace MyShell.Core.Transfer.Zmodem;

/// <summary>ZMODEM 的 ZDLE 转义：控制字符、XON/XOFF、回车等写成 ZDLE 加 (字节 ^ 0x40)。</summary>
public static class ZmodemEscape
{
    /// <summary>这个字节发送前是否需要转义。</summary>
    public static bool NeedsEscape(byte value) =>
        value is ZmodemConstants.ZDLE or 0x10 or ZmodemConstants.XON or ZmodemConstants.XOFF
            or 0x90 or 0x91 or 0x93 or 0x0D or 0x8D;

    /// <summary>把一段字节做 ZDLE 转义。</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        int extra = 0;
        foreach (byte value in data)
            if (NeedsEscape(value)) extra++;
        if (extra == 0) return data.ToArray();
        byte[] result = new byte[data.Length + extra];
        int at = 0;
        foreach (byte value in data)
        {
            if (NeedsEscape(value))
            {
                result[at++] = ZmodemConstants.ZDLE;
                result[at++] = (byte)(value ^ 0x40);
            }
            else
            {
                result[at++] = value;
            }
        }
        return result;
    }

    /// <summary>把一段字节做 ZDLE 转义并追加到输出列表。</summary>
    public static void AppendEscaped(List<byte> output, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            if (NeedsEscape(value))
            {
                output.Add(ZmodemConstants.ZDLE);
                output.Add((byte)(value ^ 0x40));
            }
            else
            {
                output.Add(value);
            }
        }
    }
}