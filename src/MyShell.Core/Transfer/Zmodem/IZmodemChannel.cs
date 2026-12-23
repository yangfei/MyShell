namespace MyShell.Core.Transfer.Zmodem;

/// <summary>ZMODEM 会话收发的原始字节通道（终端连接或测试里的内存通道都实现它）。</summary>
public interface IZmodemChannel
{
    /// <summary>把一段原始字节写到远端。</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>
    /// 读一段远端送来的原始字节。超时返回空数组；连接断开抛 <see cref="IOException"/>；
    /// 调用方取消时抛 <see cref="OperationCanceledException"/>。
    /// </summary>
    ValueTask<byte[]> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>数据子包</summary>
public sealed record ZmodemDataChunk(byte[] Data, byte FrameEnd);