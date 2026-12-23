using System.Diagnostics;
using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// ZMODEM 字节流读取器：按超时从通道取字节，在字节流里扫描帧头（十六进制帧、二进制帧、32 位校验二进制帧），
/// 解析 ZDLE 转义并读取数据子包。远端可能在帧之间夹杂普通终端文字或 XON/XOFF，扫描时都会跳过。
/// </summary>
public sealed class ZmodemStreamReader
{
    readonly IZmodemChannel _channel;
    readonly Stack<byte> _pushback = new();
    byte[] _chunk = [];
    int _position, _length;

    public ZmodemStreamReader(IZmodemChannel channel) => _channel = channel;

    /// <summary>读一个原始字节；超时返回 -1。</summary>
    public async ValueTask<int> ReadRawByteAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_pushback.Count > 0) return _pushback.Pop();
        if (_position >= _length)
        {
            byte[] chunk = await _channel.ReadAsync(timeout, cancellationToken).ConfigureAwait(false);
            if (chunk.Length == 0) return -1;
            _chunk = chunk;
            _position = 0;
            _length = chunk.Length;
        }
        return _chunk[_position++];
    }

    void PushBack(byte value) => _pushback.Push(value);

    static TimeSpan Remaining(Stopwatch watch, TimeSpan timeout)
    {
        TimeSpan left = timeout - watch.Elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
    }

    async ValueTask<int> ReadRawRequiredAsync(Stopwatch watch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        int value = await ReadRawByteAsync(Remaining(watch, timeout), cancellationToken).ConfigureAwait(false);
        if (value < 0) throw new TimeoutException("等待 ZMODEM 数据超时");
        return value;
    }

    /// <summary>读一个 ZMODEM 帧头；在超时时间内没有帧头时返回空。</summary>
    public async ValueTask<ZmodemHeader?> ReadHeaderAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        int canRun = 0;
        while (true)
        {
            int value = await ReadRawByteAsync(Remaining(watch, timeout), cancellationToken).ConfigureAwait(false);
            if (value < 0) return null;
            if (value == ZPAD)
            {
                canRun = 0;
                // 帧头前面是一个或多个 ZPAD，后面必须是 ZDLE
                bool gotZdle = false;
                while (true)
                {
                    int next = await ReadRawByteAsync(Remaining(watch, timeout), cancellationToken).ConfigureAwait(false);
                    if (next < 0) return null;
                    if (next == ZPAD) continue;
                    if (next == ZDLE)
                    {
                        gotZdle = true;
                        break;
                    }
                    break;
                }
                if (!gotZdle) continue;
                int indicator = await ReadRawByteAsync(Remaining(watch, timeout), cancellationToken).ConfigureAwait(false);
                if (indicator < 0) return null;
                switch (indicator)
                {
                    case ZHEX:
                        return await ReadHexHeaderAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
                    case ZBIN:
                        return await ReadBinaryHeaderAsync(watch, timeout, false, cancellationToken).ConfigureAwait(false);
                    case ZBIN32:
                        return await ReadBinaryHeaderAsync(watch, timeout, true, cancellationToken).ConfigureAwait(false);
                    default:
                        continue;
                }
            }
            if (value == CAN)
            {
                // 连续 5 个 CAN（0x18）表示对端取消
                if (++canRun >= 5) throw new ZmodemAbortedException("对端取消了传输");
                continue;
            }
            canRun = 0;
        }
    }

    async ValueTask<ZmodemHeader> ReadHexHeaderAsync(Stopwatch watch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        int type = await ReadHexByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        var data = new byte[4];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)await ReadHexByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        int high = await ReadHexByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        int low = await ReadHexByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        ushort expected = (ushort)((high << 8) | low);
        ushort actual = ZmodemCrc.Crc16(HeaderCrcInput((byte)type, data));
        if (actual != expected)
            throw new ZmodemProtocolException($"ZMODEM 十六进制帧校验不对（收到 {expected:X4}，算出来 {actual:X4}）");

        // 帧尾的 CR（可能是 0x0D 或 0x8D）和 LF（0x0A 或 0x8A），最多等一小会儿
        TimeSpan tailTimeout = Remaining(watch, timeout);
        if (tailTimeout > TimeSpan.FromMilliseconds(250)) tailTimeout = TimeSpan.FromMilliseconds(250);
        int tail = await ReadRawByteAsync(tailTimeout, cancellationToken).ConfigureAwait(false);
        if (tail == 0x0D || tail == 0x8D)
        {
            int lineFeed = await ReadRawByteAsync(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
            if (lineFeed >= 0 && lineFeed is not (0x0A or 0x8A)) PushBack((byte)lineFeed);
        }
        else if (tail >= 0)
        {
            PushBack((byte)tail);
        }
        return new ZmodemHeader((byte)type, data, false);
    }

    async ValueTask<int> ReadHexByteAsync(Stopwatch watch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        int high = await ReadHexDigitAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        int low = await ReadHexDigitAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        return (high << 4) | low;
    }

    async ValueTask<int> ReadHexDigitAsync(Stopwatch watch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        int value = await ReadRawRequiredAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        if (value >= '0' && value <= '9') return value - '0';
        if (value >= 'a' && value <= 'f') return value - 'a' + 10;
        if (value >= 'A' && value <= 'F') return value - 'A' + 10;
        throw new ZmodemProtocolException($"ZMODEM 十六进制帧里出现了不是十六进制的字符 0x{value:X2}");
    }

    async ValueTask<ZmodemHeader> ReadBinaryHeaderAsync(Stopwatch watch, TimeSpan timeout, bool crc32, CancellationToken cancellationToken)
    {
        int type = await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        var data = new byte[4];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        byte[] input = HeaderCrcInput((byte)type, data);
        if (crc32)
        {
            uint expected = 0;
            for (int i = 0; i < 4; i++) expected |= (uint)await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false) << (8 * i);
            uint actual = ZmodemCrc.Crc32(input);
            if (actual != expected)
                throw new ZmodemProtocolException($"ZMODEM 二进制帧（32 位校验）不对（收到 {expected:X8}，算出来 {actual:X8}）");
        }
        else
        {
            int high = await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
            int low = await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
            ushort expected = (ushort)((high << 8) | low);
            ushort actual = ZmodemCrc.Crc16(input);
            if (actual != expected)
                throw new ZmodemProtocolException($"ZMODEM 二进制帧校验不对（收到 {expected:X4}，算出来 {actual:X4}）");
        }
        return new ZmodemHeader((byte)type, data, crc32);
    }

    /// <summary>读一个 ZDLE 转义过的字节（用于帧头和数据子包的校验字节）。</summary>
    async ValueTask<int> ReadEscapedByteAsync(Stopwatch watch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        while (true)
        {
            int value = await ReadRawRequiredAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
            if (value == ZDLE)
            {
                int escaped = await ReadRawRequiredAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
                if (escaped == ZDLE) throw new ZmodemAbortedException("对端取消了传输");
                int? decoded = DecodeEscaped(escaped);
                if (decoded is null) continue;
                return decoded.Value;
            }
            if (IsFlowControlNoise(value)) continue;
            return value;
        }
    }

    /// <summary>
    /// 读一个数据子包（ZDATA / ZFILE / ZSINIT 后面的数据）。返回的数据已经去掉 ZDLE 转义并校验过；
    /// 开头还没读到字节就超时返回空（可能在重试），读到一半出错抛异常。
    /// </summary>
    public async ValueTask<ZmodemDataChunk?> ReadDataChunkAsync(int maxLength, bool crc32, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        int first = await ReadRawByteAsync(Remaining(watch, timeout), cancellationToken).ConfigureAwait(false);
        if (first < 0) return null;
        var data = new List<byte>(Math.Min(Math.Max(maxLength, 0), 4096));
        int current = first;
        int frameEnd;
        while (true)
        {
            if (current == ZDLE)
            {
                int escaped = await ReadRawRequiredAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
                if (escaped is ZCRCE or ZCRCG or ZCRCQ or ZCRCW)
                {
                    frameEnd = escaped;
                    break;
                }
                if (escaped == ZDLE) throw new ZmodemAbortedException("对端取消了传输");
                int? decoded = DecodeEscaped(escaped);
                if (decoded is not null) AddData(data, (byte)decoded.Value, maxLength);
            }
            else if (!IsFlowControlNoise(current))
            {
                AddData(data, (byte)current, maxLength);
            }
            current = await ReadRawRequiredAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
        }

        byte[] input = new byte[data.Count + 1];
        data.CopyTo(input);
        input[^1] = (byte)frameEnd;
        if (crc32)
        {
            uint expected = 0;
            for (int i = 0; i < 4; i++)
                expected |= (uint)await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false) << (8 * i);
            uint actual = ZmodemCrc.Crc32(input);
            if (actual != expected)
                throw new ZmodemProtocolException($"ZMODEM 数据子包校验不对（32 位：收到 {expected:X8}，算出来 {actual:X8}）");
        }
        else
        {
            int high = await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
            int low = await ReadEscapedByteAsync(watch, timeout, cancellationToken).ConfigureAwait(false);
            ushort expected = (ushort)((high << 8) | low);
            ushort actual = ZmodemCrc.Crc16(input);
            if (actual != expected)
                throw new ZmodemProtocolException($"ZMODEM 数据子包校验不对（收到 {expected:X4}，算出来 {actual:X4}）");
        }
        return new ZmodemDataChunk(data.ToArray(), (byte)frameEnd);
    }

    static void AddData(List<byte> data, byte value, int maxLength)
    {
        if (data.Count >= maxLength) throw new ZmodemProtocolException($"ZMODEM 数据子包超过最大长度 {maxLength}");
        data.Add(value);
    }

    static byte[] HeaderCrcInput(byte type, byte[] data) => [type, data[0], data[1], data[2], data[3]];

    static bool IsFlowControlNoise(int value) => value is XON or XOFF or 0x91 or 0x93;

    static int? DecodeEscaped(int escaped)
    {
        switch (escaped)
        {
            case ZRUB0:
                return 0x7F;
            case ZRUB1:
                return 0xFF;
        }
        if (IsFlowControlNoise(escaped)) return null;
        if ((escaped & 0x60) == 0x40) return escaped ^ 0x40;
        throw new ZmodemProtocolException($"ZMODEM 转义序列不对（ZDLE 后面是 0x{escaped:X2}）");
    }
}