namespace MyShell.Core.Transfer.Zmodem;

/// <summary>ZMODEM 协议常量（参考 lrzsz 的 zmodem.h 与 ZMODEM 规范）。</summary>
public static class ZmodemConstants
{
    /// <summary>帧头填充字符 '*'。</summary>
    public const byte ZPAD = 0x2A;

    /// <summary>转义字符（Ctrl-X，0x18）。</summary>
    public const byte ZDLE = 0x18;

    /// <summary>转义后的 ZDLE（ZDLE ^ 0x40）。</summary>
    public const byte ZDLEE = ZDLE ^ 0x40;

    /// <summary>二进制帧头（16 位校验）。</summary>
    public const byte ZBIN = 0x41;   // 'A'

    /// <summary>十六进制帧头（16 位校验）。</summary>
    public const byte ZHEX = 0x42;   // 'B'

    /// <summary>二进制帧头（32 位校验）。</summary>
    public const byte ZBIN32 = 0x43; // 'C'

    /// <summary>取消字符（与 ZDLE 同一个字节值；连续 5 个表示取消）。</summary>
    public const byte CAN = 0x18;

    public const byte XON = 0x11;
    public const byte XOFF = 0x13;

    // ------------------------------------------------------------ 帧类型

    public const byte ZRQINIT = 0;
    public const byte ZRINIT = 1;
    public const byte ZSINIT = 2;
    public const byte ZACK = 3;
    public const byte ZFILE = 4;
    public const byte ZSKIP = 5;
    public const byte ZNAK = 6;
    public const byte ZABORT = 7;
    public const byte ZFIN = 8;
    public const byte ZRPOS = 9;
    public const byte ZDATA = 10;
    public const byte ZEOF = 11;
    public const byte ZFERR = 12;
    public const byte ZCRC = 13;
    public const byte ZCHALLENGE = 14;
    public const byte ZCOMPL = 15;
    public const byte ZCAN = 16;
    public const byte ZFREECNT = 17;
    public const byte ZCOMMAND = 18;
    public const byte ZSTDERR = 19;

    // ------------------------------------------------------------ 数据子包结束标记（跟在 ZDLE 后面）

    /// <summary>帧结束，后面跟下一帧头。</summary>
    public const byte ZCRCE = 0x68; // 'h'

    /// <summary>继续下一个子包，不等待应答。</summary>
    public const byte ZCRCG = 0x69; // 'i'

    /// <summary>继续下一个子包，期待 ZACK。</summary>
    public const byte ZCRCQ = 0x6A; // 'j'

    /// <summary>帧结束，期待 ZACK。</summary>
    public const byte ZCRCW = 0x6B; // 'k'

    /// <summary>转义成 0x7F。</summary>
    public const byte ZRUB0 = 0x6C; // 'l'

    /// <summary>转义成 0xFF。</summary>
    public const byte ZRUB1 = 0x6D; // 'm'

    // ------------------------------------------------------------ 帧头数据字节位置（线上顺序）

    /// <summary>位置的最低字节。</summary>
    public const int ZP0 = 0;

    /// <summary>位置的最高字节。</summary>
    public const int ZP3 = 3;

    /// <summary>第一个标志字节（如 ZRINIT 能力标志）。</summary>
    public const int ZF0 = 3;

    public const int ZF1 = 2;
    public const int ZF2 = 1;
    public const int ZF3 = 0;

    // ------------------------------------------------------------ ZRINIT 能力标志（ZF0）

    /// <summary>接收方可以同时收发（全双工）。</summary>
    public const byte CANFDX = 0x01;

    /// <summary>接收方在写盘时也能接收数据。</summary>
    public const byte CANOVIO = 0x02;

    public const byte CANBRK = 0x04;
    public const byte CANCRY = 0x08;
    public const byte CANLZW = 0x10;

    /// <summary>接收方支持 32 位校验。</summary>
    public const byte CANFC32 = 0x20;

    public const byte ESCCTL = 0x40;
    public const byte ESC8 = 0x80;

    // ------------------------------------------------------------ ZFILE 转换选项（ZF0）

    public const byte ZCBIN = 1;
    public const byte ZCNL = 2;
    public const byte ZCRESUM = 3;

    // ------------------------------------------------------------ ZFILE 管理选项（ZF1）

    public const byte ZF1_ZMMASK = 0x1F;
    public const byte ZF1_ZMNEWL = 1;
    public const byte ZF1_ZMCRC = 2;
    public const byte ZF1_ZMAPND = 3;
    public const byte ZF1_ZMCLOB = 4;
    public const byte ZF1_ZMNEW = 5;
    public const byte ZF1_ZMDIFF = 6;
    public const byte ZF1_ZMPROT = 7;
    public const byte ZF1_ZMCHNG = 8;
    public const byte ZF1_ZMSKNOLOC = 0x80;

    // ------------------------------------------------------------ ZSINIT 标志（ZF0）

    public const byte TESCCTL = ESCCTL;
    public const byte TESC8 = ESC8;

    /// <summary>常规数据子包的最大长度。</summary>
    public const int DefaultBlockSize = 4096;
}

/// <summary>ZMODEM 帧头：帧类型加 4 字节数据（位置或标志），以及用 16 位还是 32 位校验。</summary>
public readonly record struct ZmodemHeader(byte Type, byte[] Data, bool Crc32 = false)
{
    /// <summary>第一个标志字节（ZF0，数据数组下标 3）。</summary>
    public byte Zf0 => Data.Length > 3 ? Data[3] : (byte)0;

    /// <summary>第二个标志字节（ZF1，数据数组下标 2）。</summary>
    public byte Zf1 => Data.Length > 2 ? Data[2] : (byte)0;

    /// <summary>第三个标志字节（ZF2，数据数组下标 1）。</summary>
    public byte Zf2 => Data.Length > 1 ? Data[1] : (byte)0;

    /// <summary>第四个标志字节（ZF3，数据数组下标 0）。</summary>
    public byte Zf3 => Data.Length > 0 ? Data[0] : (byte)0;

    /// <summary>4 字节位置值，小端（最低字节在数据数组下标 0）。</summary>
    public long Position
    {
        get
        {
            long value = 0;
            for (int i = Math.Min(Data.Length, 4) - 1; i >= 0; i--) value = (value << 8) | Data[i];
            return value;
        }
    }

    /// <summary>去掉最高位（lrzsz 的十六进制帧类型只表示低 7 位）。</summary>
    public byte NormalizedType => (byte)(Type & 0x7F);

    /// <summary>构造位置帧头（ZRPOS、ZDATA、ZEOF、ZACK 等）。</summary>
    public static ZmodemHeader ForPosition(byte type, long position) => new(type,
    [
        (byte)(position & 0xFF),
        (byte)((position >> 8) & 0xFF),
        (byte)((position >> 16) & 0xFF),
        (byte)((position >> 24) & 0xFF),
    ]);

    /// <summary>构造标志帧头（ZRINIT、ZFILE、ZSINIT 等）。数据数组的线上顺序是 ZF3、ZF2、ZF1、ZF0。</summary>
    public static ZmodemHeader ForFlags(byte type, byte zf0 = 0, byte zf1 = 0, byte zf2 = 0, byte zf3 = 0) =>
        new(type, [zf3, zf2, zf1, zf0]);
}

/// <summary>ZMODEM 帧格式、转义或校验不对。</summary>
public sealed class ZmodemProtocolException : Exception
{
    public ZmodemProtocolException(string message) : base(message) { }
}

/// <summary>对端发来取消序列（CAN 连发或 ZDLE ZDLE），或者协议决定中止。</summary>
public sealed class ZmodemAbortedException : Exception
{
    public ZmodemAbortedException(string message) : base(message) { }
}