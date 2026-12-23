using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// ZMODEM 接收端（远端运行 sz 发文件时本机收）：收到 ZRQINIT 后发 ZRINIT，接收 ZSINIT/ZFILE，
/// 回 ZRPOS(0)，流式接收 ZDATA 的数据子包写进文件（不整读进内存），处理 ZEOF、ZFIN 并回 ZFIN。
/// 支持覆盖／跳过／改名策略、进度回调，取消或出错时发 ZABORT。
/// </summary>
public sealed class ZmodemReceiver
{
    readonly IZmodemChannel _channel;
    readonly ZmodemStreamReader _reader;
    readonly ZmodemReceiveOptions _options;
    readonly Action<ZmodemProgress>? _progress;

    public ZmodemReceiver(IZmodemChannel channel, ZmodemReceiveOptions? options = null, Action<ZmodemProgress>? progress = null)
    {
        _channel = channel;
        _reader = new ZmodemStreamReader(channel);
        _options = options ?? new ZmodemReceiveOptions();
        _progress = progress;
    }

    /// <summary>开始接收，文件保存到 <paramref name="directory"/>。</summary>
    public async Task<ZmodemSessionResult> ReceiveAsync(string directory, CancellationToken cancellationToken = default)
    {
        var files = new List<string>();
        long totalBytes = 0;
        bool started = false;
        try
        {
            Directory.CreateDirectory(directory);
            int idleRetries = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ZmodemHeader? header;
                try
                {
                    header = await _reader.ReadHeaderAsync(_options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (ZmodemProtocolException error)
                {
                    if (++idleRetries > 5) return ZmodemSessionResult.Failed("ZMODEM 握手失败：" + error.Message);
                    continue;
                }
                if (header is null)
                {
                    if (++idleRetries > 2) return ZmodemSessionResult.Failed("等待 ZMODEM 发送方超时");
                    await SendHeaderAsync(MakeRinit(), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                idleRetries = 0;
                started = true;
                switch (header.Value.NormalizedType)
                {
                    case ZRQINIT:
                    case ZRINIT:
                        await SendHeaderAsync(MakeRinit(), cancellationToken).ConfigureAwait(false);
                        break;
                    case ZSINIT:
                    {
                        var payload = await TryReadPayloadAsync(header.Value, cancellationToken).ConfigureAwait(false);
                        if (payload is null) await SendNakAsync(cancellationToken).ConfigureAwait(false);
                        else await SendHeaderAsync(ZmodemHeader.ForPosition(ZACK, 0), cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case ZFILE:
                    {
                        var fileResult = await ReceiveFileAsync(header.Value, directory, cancellationToken).ConfigureAwait(false);
                        if (fileResult.Outcome == FileReceiveOutcome.Aborted)
                            return ZmodemSessionResult.Failed(fileResult.Error ?? "接收文件失败");
                        if (fileResult.Outcome == FileReceiveOutcome.SessionFinished)
                        {
                            if (fileResult.Path is not null)
                            {
                                files.Add(fileResult.Path);
                                totalBytes += fileResult.Bytes;
                            }
                            return await FinishAsync(files, totalBytes, cancellationToken).ConfigureAwait(false);
                        }
                        if (fileResult.Path is not null)
                        {
                            files.Add(fileResult.Path);
                            totalBytes += fileResult.Bytes;
                        }
                        break;
                    }
                    case ZFIN:
                        return await FinishAsync(files, totalBytes, cancellationToken).ConfigureAwait(false);
                    case ZABORT:
                    case ZCAN:
                        return ZmodemSessionResult.Failed("发送方中止了传输");
                    default:
                        break;
                }
            }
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
            return ZmodemSessionResult.Failed("ZMODEM 接收失败：" + error.Message);
        }
    }

    enum FileReceiveOutcome
    {
        NextFile,
        SessionFinished,
        Aborted,
    }

    readonly record struct FileReceiveResult(FileReceiveOutcome Outcome, string? Path, long Bytes, string? Error = null);

    async Task<FileReceiveResult> ReceiveFileAsync(ZmodemHeader fileHeader, string directory, CancellationToken cancellationToken)
    {
        var payload = await TryReadPayloadAsync(fileHeader, cancellationToken).ConfigureAwait(false);
        if (payload is null)
        {
            await SendNakAsync(cancellationToken).ConfigureAwait(false);
            return new FileReceiveResult(FileReceiveOutcome.NextFile, null, 0);
        }
        ZmodemFileInfo? info = ZmodemFileInfo.TryParse(payload.Data);
        if (info is null)
        {
            await SendNakAsync(cancellationToken).ConfigureAwait(false);
            return new FileReceiveResult(FileReceiveOutcome.NextFile, null, 0);
        }
        string fileName = ZmodemFileInfo.SanitizeFileName(info.FileName);
        string? target = ResolveTarget(directory, fileName);
        if (target is null)
        {
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZSKIP, 0), cancellationToken).ConfigureAwait(false);
            return new FileReceiveResult(FileReceiveOutcome.NextFile, null, 0);
        }

        FileStream stream;
        try
        {
            stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZABORT, 0), cancellationToken).ConfigureAwait(false);
            return new FileReceiveResult(FileReceiveOutcome.Aborted, null, 0, $"创建文件 {target} 失败：{error.Message}");
        }

        long received = 0;
        int errors = 0;
        await using (stream)
        {
            await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, 0), cancellationToken).ConfigureAwait(false);
            _progress?.Invoke(new ZmodemProgress(false, Path.GetFileName(target), 0, info.Size));
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ZmodemHeader? header;
                try
                {
                    header = await _reader.ReadHeaderAsync(_options.DataTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (ZmodemProtocolException)
                {
                    if (++errors > 10) return Aborted("接收数据时帧校验错误太多");
                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (header is null)
                {
                    if (++errors > 5) return Aborted("等待发送方发来数据超时");
                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                switch (header.Value.NormalizedType)
                {
                    case ZDATA:
                    {
                        if (header.Value.Position != received)
                        {
                            // 位置对不上：把这个帧的数据读掉后，请发送方从当前位置重发
                            try { await DrainDataFrameAsync(header.Value, cancellationToken).ConfigureAwait(false); }
                            catch (ZmodemProtocolException) { }
                            await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                            break;
                        }
                        bool frameDone = false;
                        while (!frameDone)
                        {
                            ZmodemDataChunk? chunk;
                            try
                            {
                                chunk = await _reader.ReadDataChunkAsync(_options.BlockSize, header.Value.Crc32, _options.DataTimeout, cancellationToken).ConfigureAwait(false);
                            }
                            catch (ZmodemProtocolException)
                            {
                                errors++;
                                await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                                frameDone = true;
                                break;
                            }
                            if (chunk is null)
                            {
                                errors++;
                                await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                                frameDone = true;
                                break;
                            }
                            errors = 0;
                            if (chunk.Data.Length > 0)
                            {
                                await stream.WriteAsync(chunk.Data, cancellationToken).ConfigureAwait(false);
                                received += chunk.Data.Length;
                                _progress?.Invoke(new ZmodemProgress(false, Path.GetFileName(target), received, info.Size));
                            }
                            switch (chunk.FrameEnd)
                            {
                                case ZCRCG:
                                    break;
                                case ZCRCQ:
                                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZACK, received), cancellationToken).ConfigureAwait(false);
                                    break;
                                case ZCRCW:
                                    await SendHeaderAsync(ZmodemHeader.ForPosition(ZACK, received), cancellationToken).ConfigureAwait(false);
                                    frameDone = true;
                                    break;
                                default: // ZCRCE 或其他结束标记：这一帧到此结束
                                    frameDone = true;
                                    break;
                            }
                        }
                        if (errors > 10) return Aborted("接收数据时校验错误太多");
                        break;
                    }
                    case ZEOF:
                        if (header.Value.Position != received)
                        {
                            await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                            break;
                        }
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                        _progress?.Invoke(new ZmodemProgress(false, Path.GetFileName(target), received, info.Size));
                        // 告诉发送方：可以发下一个文件，或者结束传输
                        await SendHeaderAsync(MakeRinit(), cancellationToken).ConfigureAwait(false);
                        return new FileReceiveResult(FileReceiveOutcome.NextFile, target, received);
                    case ZFILE:
                        await TryReadPayloadAsync(header.Value, cancellationToken).ConfigureAwait(false);
                        await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                        break;
                    case ZFIN:
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                        return new FileReceiveResult(FileReceiveOutcome.SessionFinished, received > 0 ? target : null, received);
                    case ZABORT:
                    case ZCAN:
                        return Aborted("发送方中止了传输");
                    case ZNAK:
                    case ZRPOS:
                        await SendHeaderAsync(ZmodemHeader.ForPosition(ZRPOS, received), cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        break;
                }
            }
        }

        static FileReceiveResult Aborted(string error) => new(FileReceiveOutcome.Aborted, null, 0, error);
    }

    string? ResolveTarget(string directory, string fileName)
    {
        string path = Path.Combine(directory, fileName);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        return _options.ExistingFilePolicy switch
        {
            ZmodemExistingFilePolicy.Overwrite => path,
            ZmodemExistingFilePolicy.Skip => null,
            _ => FindFreeName(directory, fileName),
        };
    }

    static string FindFreeName(string directory, string fileName)
    {
        for (int i = 0; i < 10000; i++)
        {
            string candidate = Path.Combine(directory, $"{fileName}.{i}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{fileName}.{Environment.TickCount64}");
    }

    async Task<ZmodemDataChunk?> TryReadPayloadAsync(ZmodemHeader header, CancellationToken cancellationToken)
    {
        try
        {
            return await _reader.ReadDataChunkAsync(64 * 1024, header.Crc32, _options.DataTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ZmodemProtocolException)
        {
            return null;
        }
    }

    async Task DrainDataFrameAsync(ZmodemHeader header, CancellationToken cancellationToken)
    {
        while (true)
        {
            var chunk = await _reader.ReadDataChunkAsync(_options.BlockSize, header.Crc32, _options.DataTimeout, cancellationToken).ConfigureAwait(false);
            if (chunk is null) return;
            if (chunk.FrameEnd is ZCRCE or ZCRCW) return;
        }
    }

    async Task<ZmodemSessionResult> FinishAsync(List<string> files, long totalBytes, CancellationToken cancellationToken)
    {
        await SendHeaderAsync(ZmodemHeader.ForPosition(ZFIN, 0), cancellationToken).ConfigureAwait(false);
        // 发送方收到 ZFIN 后会发两个 'O'，读掉它们，免得留在终端上
        for (int i = 0; i < 2; i++)
        {
            try
            {
                int value = await _reader.ReadRawByteAsync(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
                if (value < 0) break;
            }
            catch (Exception error) when (error is IOException or TimeoutException)
            {
                break;
            }
        }
        string message = files.Count > 0 ? $"已接收 {files.Count} 个文件，共 {totalBytes} 字节" : "传输结束";
        return new ZmodemSessionResult { Success = true, Files = files.ToArray(), BytesTransferred = totalBytes, Message = message };
    }

    static ZmodemHeader MakeRinit() => ZmodemHeader.ForFlags(ZRINIT, CANFDX | CANOVIO | CANFC32);

    ValueTask SendHeaderAsync(ZmodemHeader header, CancellationToken cancellationToken) =>
        _channel.WriteAsync(ZmodemFrames.EncodeHexHeader(header), cancellationToken);

    ValueTask SendNakAsync(CancellationToken cancellationToken) =>
        SendHeaderAsync(ZmodemHeader.ForPosition(ZNAK, 0), cancellationToken);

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