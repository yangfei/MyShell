using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>ZMODEM 帧与数据子包的编码（十六进制帧头、二进制帧头、ZDLE 转义的数据子包）。</summary>
public static class ZmodemFrames
{
    const string HexDigits = "0123456789abcdef";

    /// <summary>
    /// 编码十六进制帧头：<c>* * ZDLE B</c> + 14 个十六进制字符（类型 2 位、数据 8 位、CRC-16 4 位）+ CR LF(0x8A)，
    /// 除 ZFIN、ZACK 外再补一个 XON（与 lrzsz 一致）。
    /// </summary>
    public static byte[] EncodeHexHeader(ZmodemHeader header)
    {
        byte type = header.NormalizedType;
        byte[] data = PadData(header.Data);
        var bytes = new List<byte>(24) { ZPAD, ZPAD, ZDLE, ZHEX };
        AppendHex(bytes, type);
        foreach (byte value in data) AppendHex(bytes, value);
        ushort crc = ZmodemCrc.Crc16(HeaderCrcInput(type, data));
        AppendHex(bytes, (byte)(crc >> 8));
        AppendHex(bytes, (byte)crc);
        bytes.Add(0x0D);
        bytes.Add(0x8A);   // 带高位的换行，防止被终端翻译成普通换行
        if (type is not (ZFIN or ZACK)) bytes.Add(XON);
        return bytes.ToArray();
    }

    /// <summary>
    /// 编码二进制帧头：<c>* ZDLE A</c>（16 位校验）或 <c>* ZDLE C</c>（32 位校验），
    /// 后面是转义过的类型、4 字节数据、校验字节（16 位按高位在前，32 位按低位在前）。
    /// </summary>
    public static byte[] EncodeBinaryHeader(ZmodemHeader header, bool crc32 = false)
    {
        byte type = header.NormalizedType;
        byte[] data = PadData(header.Data);
        var bytes = new List<byte>(24) { ZPAD, ZDLE, crc32 ? ZBIN32 : ZBIN };
        byte[] input = HeaderCrcInput(type, data);
        ZmodemEscape.AppendEscaped(bytes, input);
        if (crc32)
        {
            uint crc = ZmodemCrc.Crc32(input);
            for (int i = 0; i < 4; i++) AppendEscapedByte(bytes, (byte)(crc >> (8 * i)));
        }
        else
        {
            ushort crc = ZmodemCrc.Crc16(input);
            AppendEscapedByte(bytes, (byte)(crc >> 8));
            AppendEscapedByte(bytes, (byte)crc);
        }
        return bytes.ToArray();
    }

    /// <summary>
    /// 编码一个数据子包：转义的字节 + <c>ZDLE 结束标记</c> + 校验（覆盖数据与结束标记）。
    /// 帧以 ZCRCW 结束时在最后补一个 XON（与 lrzsz 一致）。
    /// </summary>
    public static byte[] EncodeDataChunk(ReadOnlySpan<byte> data, byte frameEnd, bool crc32 = false)
    {
        var bytes = new List<byte>(data.Length + 16);
        ZmodemEscape.AppendEscaped(bytes, data);
        bytes.Add(ZDLE);
        bytes.Add(frameEnd);

        byte[] input = new byte[data.Length + 1];
        data.CopyTo(input);
        input[^1] = frameEnd;
        if (crc32)
        {
            uint crc = ZmodemCrc.Crc32(input);
            for (int i = 0; i < 4; i++) AppendEscapedByte(bytes, (byte)(crc >> (8 * i)));
        }
        else
        {
            ushort crc = ZmodemCrc.Crc16(input);
            AppendEscapedByte(bytes, (byte)(crc >> 8));
            AppendEscapedByte(bytes, (byte)crc);
        }
        if (frameEnd == ZCRCW) bytes.Add(XON);
        return bytes.ToArray();
    }

    static byte[] HeaderCrcInput(byte type, byte[] data) => [type, data[0], data[1], data[2], data[3]];

    static byte[] PadData(byte[] data)
    {
        if (data.Length == 4) return data;
        var padded = new byte[4];
        Array.Copy(data, padded, Math.Min(data.Length, 4));
        return padded;
    }

    static void AppendHex(List<byte> bytes, byte value)
    {
        bytes.Add((byte)HexDigits[value >> 4]);
        bytes.Add((byte)HexDigits[value & 0x0F]);
    }

    static void AppendEscapedByte(List<byte> bytes, byte value)
    {
        if (ZmodemEscape.NeedsEscape(value))
        {
            bytes.Add(ZDLE);
            bytes.Add((byte)(value ^ 0x40));
        }
        else
        {
            bytes.Add(value);
        }
    }
}