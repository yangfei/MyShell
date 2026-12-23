namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// ZMODEM 用的两种校验：16 位 CRC（CRC-16/XMODEM，多项式 0x1021，初值 0）与
/// 32 位 CRC（CRC-32，反转多项式 0xEDB88320，初值全 1，结果取反）。
/// </summary>
public static class ZmodemCrc
{
    static readonly ushort[] Table16 = BuildTable16();
    static readonly uint[] Table32 = BuildTable32();

    /// <summary>计算 16 位校验（CRC-16/XMODEM），初值 0。校验向量 "123456789" 的结果是 0x31C3。</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte value in data) crc = UpdateCrc16(crc, value);
        return crc;
    }

    public static ushort UpdateCrc16(ushort crc, byte value) =>
        (ushort)((crc << 8) ^ Table16[((crc >> 8) ^ value) & 0xFF]);

    /// <summary>计算 32 位校验（CRC-32），校验向量 "123456789" 的结果是 0xCBF43926。</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data) crc = UpdateCrc32(crc, value);
        return ~crc;
    }

    public static uint UpdateCrc32(uint crc, byte value) => Table32[(crc ^ value) & 0xFF] ^ (crc >> 8);

    static ushort[] BuildTable16()
    {
        var table = new ushort[256];
        for (int i = 0; i < table.Length; i++)
        {
            ushort value = (ushort)(i << 8);
            for (int bit = 0; bit < 8; bit++)
                value = (value & 0x8000) != 0 ? (ushort)((value << 1) ^ 0x1021) : (ushort)(value << 1);
            table[i] = value;
        }
        return table;
    }

    static uint[] BuildTable32()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}