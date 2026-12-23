using System.Text;
using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// ZMODEM 发送端（本机发文件、远端运行 rz 接收）：先发启动接收命令（默认 "rz" 加回车）或 ZRQINIT，
/// 等远端 ZRINIT，发 ZSINIT 和 ZFILE，等 ZRPOS 后流式发 ZDATA 数据子包与 ZEOF，最后 ZFIN 握手。
/// </summary>
public sealed class ZmodemSender
{
    readonly IZmodemChannel _channel;
    readonly ZmodemStreamReader _reader;
    readonly ZmodemSendOptions _options;
    readonly Action<ZmodemProgress>? _progress;
    readonly List<string> _sentFiles = [];
    long _totalBytes;

    public ZmodemSender(IZmodemChannel channel, ZmodemSendOptions? options = null, Action<ZmodemProgress>? progress = null)
    {
        _channel = channel;
        _reader = new ZmodemStreamReader(channel);
        _options = options ?? new ZmodemSendOptions();
        _progress = progress;
    }

    /// <summary>把文件逐个发给远端。</summary>
    public async Task<ZmodemSessionResult> SendAsync(IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return ZmodemSessionResult.Failed("没有选择要发送的文件");
        foreach (string file in files)
            if (!File.Exists(file)) return ZmodemSessionResult.Failed("找不到要发送的文件：" + file);

        bool started = false;
        try
        {
            // 1. 先让远端启动 rz 接收（也可以由用户先在远端手动启动，这时把命令留空）
            if (!string.IsNullOrEmpty(_options.RemoteReceiveCommand))
                await _channel.WriteAsync(Encoding.ASCII.GetBytes(_options.RemoteReceiveCommand), cancellationToken).ConfigureAwait(false);
            started = true;

            await WaitForRinitAsync(cancellationToken).ConfigureAwait(false);
            await SendZsinitAsync(cancellationToken).ConfigureAwait(false);

            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await SendFileAsync(file, cancellationToken).ConfigureAwait(false);
            }

            await FinishAsync(cancellationToken).ConfigureAwait(false);
            string message = _sentFiles.Count > 0
                ? $"已发送 {_sentFiles.Count} 个文件，共 {_totalBytes} 字节"
                : "传输结束";
            return new ZmodemSessionResult { Success = true, Files = _sentFiles.ToArray(), BytesTransferred = _totalBytes, Message = message };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (started) await TrySendAbortAsync().ConfigureAwait(false);
            return ZmodemSessionResult.CancelledResult();
        }
        catch (ZmodemAbortedException error)
        {
            return ZmodemSessionResult.Failed(error.Message);
        }
        catch (ZmodemProtocolException error)
        {
            if (started) await TrySendAbortAsync().ConfigureAwait(false);
            return ZmodemSessionResult.Failed(error.Message);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            if (started) await TrySendAbortAsync().ConfigureAwait(false);
            return ZmodemSessionResult.Failed("ZMODEM 发送失败：" + error.Message);
        }
    }

    async Task WaitForRinitAsync(CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ZmodemHeader? header = await ReadHeaderOrNullAsync(_options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
            if (header is null)
            {
                if (++attempts > 4) throw new TimeoutException("等待远端接收方响应超时（请确认远端装有 rz 命令）");
                // 没等到 ZRINIT：发一个 ZRQINIT 再等
                await SendHeaderAsync(ZmodemHeader.ForPosition(ZRQINIT, 0), cancellationToken).ConfigureAwait(false);
                continue;
            }
            switch (header.Value.NormalizedType)
            {
                case ZRINIT:
                    return;
                case ZRQINIT:
                    break;
                case ZCAN:
                case ZABORT:
                    throw new ZmodemAbortedException("接收方中止了传输");
                case ZNAK:
                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZRQINIT, 0), cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    break;
            }
        }
    }

    async Task SendZsinitAsync(CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (true)
        {
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZSINIT, 0), cancellationToken).ConfigureAwait(false);
            // 空注意串（一个 0 字节），与 lrzsz 的 ZSINIT 数据子包格式一致
            await SendDataChunkAsync([0], ZCRCW, false, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                ZmodemHeader? answer = await ReadHeaderOrNullAsync(_options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
                if (answer is null) break;
                switch (answer.Value.NormalizedType)
                {
                    case ZACK:
                        return;
                    case ZCAN:
                    case ZABORT:
                        throw new ZmodemAbortedException("接收方中止了传输");
                    case ZNAK:
                    case ZRINIT:
                        break;
                    default:
                        continue;
                }
                break;
            }
            if (++attempts > 4) throw new TimeoutException("发送 ZSINIT 后没有收到接收方确认");
        }
    }

    async Task SendFileAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        long size = info.Length;
        var fileInfo = new ZmodemFileInfo
        {
            FileName = info.Name,
            Size = size,
            ModificationTime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds(),
            Mode = 0x81A4, // 普通文件 0644
            FilesLeft = 1,
            TotalLeft = 0,
        };
        byte[] payload = fileInfo.BuildPayload();

        long position = 0;
        int attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendHeaderAsync(ZmodemHeader.ForFlags(ZFILE, ZCBIN, ZF1_ZMCLOB), cancellationToken).ConfigureAwait(false);
            await SendDataChunkAsync(payload, ZCRCW, false, cancellationToken).ConfigureAwait(false);
            ZmodemHeader? answer = await ReadHeaderOrNullAsync(_options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
            if (answer is null)
            {
                if (++attempts > 4) throw new TimeoutException($"发送文件 {info.Name} 的文件头后没有收到接收方回应");
                continue;
            }
            switch (answer.Value.NormalizedType)
            {
                case ZRPOS:
                    position = Math.Clamp(answer.Value.Position, 0, size);
                    break;
                case ZSKIP:
                    return;
                case ZCAN:
                case ZABORT:
                    throw new ZmodemAbortedException("接收方中止了传输");
                default:
                    if (++attempts > 4) throw new TimeoutException($"发送文件 {info.Name} 的文件头后没有等到 ZRPOS");
                    continue;
            }
            break;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        byte[] buffer = new byte[Math.Max(_options.BlockSize, 1)];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZDATA, position), cancellationToken).ConfigureAwait(false);
            stream.Seek(position, SeekOrigin.Begin);
            long sent = position;
            while (sent < size)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int want = (int)Math.Min(buffer.Length, size - sent);
                int read = await stream.ReadAsync(buffer.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
                if (read <= 0) throw new IOException($"读取文件提前结束：{path}");
                bool last = sent + read >= size;
                await SendDataChunkAsync(buffer.AsSpan(0, read), last ? ZCRCE : ZCRCG, false, cancellationToken).ConfigureAwait(false);
                sent += read;
                _progress?.Invoke(new ZmodemProgress(true, info.Name, sent, size));
            }
            if (sent == position)
            {
                // 空文件，或从文件末尾续传：也要发一个空的结束子包
                await SendDataChunkAsync([], ZCRCE, false, cancellationToken).ConfigureAwait(false);
            }
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZEOF, size), cancellationToken).ConfigureAwait(false);

            int eofAttempts = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ZmodemHeader? reply = await ReadHeaderOrNullAsync(_options.DataTimeout, cancellationToken).ConfigureAwait(false);
                if (reply is null)
                {
                    if (++eofAttempts > 3) throw new TimeoutException($"发送文件 {info.Name} 的结束标记后没有收到接收方回应");
                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZEOF, size), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                switch (reply.Value.NormalizedType)
                {
                    case ZRINIT:
                    case ZACK:
                    case ZSKIP:
                        _sentFiles.Add(path);
                        _totalBytes += size;
                        return;
                    case ZRPOS:
                        position = Math.Clamp(reply.Value.Position, 0, size);
                        eofAttempts = 0;
                        break;
                    case ZCAN:
                    case ZABORT:
                        throw new ZmodemAbortedException("接收方中止了传输");
                    case ZNAK:
                        if (++eofAttempts > 3) throw new TimeoutException($"发送文件 {info.Name} 的结束标记后没有收到确认");
                        await SendHeaderAsync(ZmodemHeader.ForPosition(ZEOF, size), cancellationToken).ConfigureAwait(false);
                        continue;
                    default:
                        continue;
                }
                break;
            }
            // 收到 ZRPOS：从新位置重发整个数据帧
        }
    }

    async Task FinishAsync(CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZFIN, 0), cancellationToken).ConfigureAwait(false);
            ZmodemHeader? answer = await ReadHeaderOrNullAsync(_options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
            if (answer is null)
            {
                if (++attempts > 3) return; // 文件已经发完，结束握手没收到确认就不再等
                continue;
            }
            switch (answer.Value.NormalizedType)
            {
                case ZFIN:
                    await _channel.WriteAsync(new byte[] { (byte)'O', (byte)'O' }, cancellationToken).ConfigureAwait(false);
                    return;
                case ZCAN:
                case ZABORT:
                    throw new ZmodemAbortedException("接收方中止了传输");
                default:
                    if (++attempts > 3) return;
                    continue;
            }
        }
    }

    async Task<ZmodemHeader?> ReadHeaderOrNullAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await _reader.ReadHeaderAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ZmodemProtocolException)
        {
            return null;
        }
    }

    ValueTask SendHeaderAsync(ZmodemHeader header, CancellationToken cancellationToken) =>
        _channel.WriteAsync(ZmodemFrames.EncodeHexHeader(header), cancellationToken);

    ValueTask SendDataChunkAsync(ReadOnlySpan<byte> data, byte frameEnd, bool crc32, CancellationToken cancellationToken) =>
        _channel.WriteAsync(ZmodemFrames.EncodeDataChunk(data, frameEnd, crc32), cancellationToken);

    async Task TrySendAbortAsync()
    {
        try
        {
            await _channel.WriteAsync(ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForPosition(ZABORT, 0)), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
        }
    }
}