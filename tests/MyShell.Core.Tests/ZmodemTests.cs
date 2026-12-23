using System.Text;
using System.Threading.Channels;
using MyShell.Core.Transfer.Zmodem;
using MyShell.TermCore;
using XtermSharp.Net;
using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Tests;

/// <summary>测试用的内存字节通道：写出去的字节记下来，也可以直接塞给读的一端；两个互相接上就是一对回环。</summary>
sealed class MemoryChannel : IZmodemChannel
{
    readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
    readonly List<byte> _written = [];
    readonly object _gate = new();

    public MemoryChannel? Peer { get; set; }

    public byte[] Written
    {
        get { lock (_gate) return _written.ToArray(); }
    }

    public void Push(byte[] data) => _incoming.Writer.TryWrite(data);

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] copy = data.ToArray();
        lock (_gate) _written.AddRange(copy);
        Peer?.Push(copy);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<byte[]> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_incoming.Reader.TryRead(out byte[]? chunk)) return chunk;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout <= TimeSpan.Zero) timeoutCts.Cancel();
        else timeoutCts.CancelAfter(timeout);
        try
        {
            if (!await _incoming.Reader.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false)) return [];
            return _incoming.Reader.TryRead(out chunk) ? chunk : [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }
}

/// <summary>ZMODEM 底层编码：CRC、帧头、ZDLE 转义、数据子包与 ZFILE 文件信息。</summary>
public sealed class ZmodemCodecTests
{
    static byte[] Bytes(params int[] values) => values.Select(value => (byte)value).ToArray();

    [Fact]
    public void CRC校验_校验向量与逐字节计算一致()
    {
        byte[] check = Encoding.ASCII.GetBytes("123456789");
        Assert.Equal(0x31C3, ZmodemCrc.Crc16(check));
        Assert.Equal(0xCBF43926u, ZmodemCrc.Crc32(check));
        Assert.Equal(0, ZmodemCrc.Crc16([]));
        Assert.Equal(0u, ZmodemCrc.Crc32([]));

        byte[] data = Bytes(0x01, 0x02, 0xFF);
        ushort crc16 = 0;
        uint crc32 = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc16 = ZmodemCrc.UpdateCrc16(crc16, value);
            crc32 = ZmodemCrc.UpdateCrc32(crc32, value);
        }
        Assert.Equal(ZmodemCrc.Crc16(data), crc16);
        Assert.Equal(ZmodemCrc.Crc32(data), ~crc32);
    }

    [Fact]
    public async Task ZDLE转义_特殊字节按规则转义()
    {
        Assert.Equal(Bytes(ZDLE, 0x58), ZmodemEscape.Encode(Bytes(ZDLE)));
        Assert.Equal(Bytes(ZDLE, 0x51), ZmodemEscape.Encode(Bytes(XON)));
        Assert.Equal(Bytes(ZDLE, 0x53), ZmodemEscape.Encode(Bytes(XOFF)));
        Assert.Equal(Bytes(ZDLE, 0x4D), ZmodemEscape.Encode(Bytes(0x0D)));
        Assert.Equal(Bytes(0x41, 0x42), ZmodemEscape.Encode(Bytes(0x41, 0x42)));
        // 逐个字节往返（第 0 到 255 所有值）
        byte[] all = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        // 用数据子包编码再解码，确认转义与还原一致
        byte[] encoded = ZmodemFrames.EncodeDataChunk(all, ZCRCE);
        var decoder = new MemoryChannel();
        decoder.Push(encoded);
        var reader = new ZmodemStreamReader(decoder);
        var chunk = await reader.ReadDataChunkAsync(1024, false, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.NotNull(chunk);
        Assert.Equal(all, chunk!.Data);
        Assert.Equal(ZCRCE, chunk.FrameEnd);
    }

    [Fact]
    public async Task 十六进制帧_编码格式与解码往返()
    {
        // ZFIN（类型 08，位置 0）：CRC16 为 0x022D；ZFIN 后面不补 XON
        byte[] zfin = ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForPosition(ZFIN, 0));
        byte[] expected = [ZPAD, ZPAD, ZDLE, ZHEX, .. Encoding.ASCII.GetBytes("08" + "00000000" + "022d"), 0x0D, 0x8A];
        Assert.Equal(expected, zfin);

        // ZRINIT 后面会补一个 XON
        byte[] rinit = ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForFlags(ZRINIT, CANFDX | CANOVIO | CANFC32));
        Assert.Equal(XON, rinit[^1]);

        // 夹杂普通文字、连续两个帧：都能扫出来
        var channel = new MemoryChannel();
        var reader = new ZmodemStreamReader(channel);
        channel.Push([.. Encoding.ASCII.GetBytes("登录提示\r\n"), .. ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForPosition(ZRPOS, 0x01020304)),
            .. ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForFlags(ZRINIT, CANFDX | CANOVIO | CANFC32))]);
        var first = await reader.ReadHeaderAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.Equal(ZRPOS, first.Value.NormalizedType);
        Assert.Equal(0x01020304, first.Value.Position);
        Assert.False(first.Value.Crc32);

        var second = await reader.ReadHeaderAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.NotNull(second);
        Assert.Equal(ZRINIT, second.Value.NormalizedType);
        Assert.Equal((byte)(CANFDX | CANOVIO | CANFC32), second.Value.Zf0);
    }

    [Fact]
    public async Task 十六进制帧_校验不对时报错()
    {
        byte[] wire = ZmodemFrames.EncodeHexHeader(ZmodemHeader.ForPosition(ZACK, 0));
        // 改坏一个类型字符（'03' 的 '0' 改成 '9'）
        wire[4] = (byte)'9';
        var channel = new MemoryChannel();
        channel.Push(wire);
        var reader = new ZmodemStreamReader(channel);
        await Assert.ThrowsAsync<ZmodemProtocolException>(async () =>
            await reader.ReadHeaderAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task 二进制帧_十六位与三十二位校验编码解码往返()
    {
        // 数据里故意带上需要转义的字节
        var header = new ZmodemHeader(ZFILE, Bytes(ZDLE, XON, 0x0D, ZF1_ZMCLOB));
        foreach (bool crc32 in new[] { false, true })
        {
            byte[] wire = ZmodemFrames.EncodeBinaryHeader(header, crc32);
            Assert.Equal(ZPAD, wire[0]);
            Assert.Equal(ZDLE, wire[1]);
            Assert.Equal(crc32 ? ZBIN32 : ZBIN, wire[2]);

            var channel = new MemoryChannel();
            channel.Push(wire);
            var reader = new ZmodemStreamReader(channel);
            var decoded = await reader.ReadHeaderAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
            Assert.NotNull(decoded);
            Assert.Equal(ZFILE, decoded.Value.NormalizedType);
            Assert.Equal(header.Data, decoded.Value.Data);
            Assert.Equal(crc32, decoded.Value.Crc32);
        }
    }

    [Fact]
    public async Task 数据子包_十六位与三十二位校验与各种结束标记往返()
    {
        byte[] data = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        foreach (bool crc32 in new[] { false, true })
        {
            foreach (byte frameEnd in new byte[] { ZCRCE, ZCRCG, ZCRCQ, ZCRCW })
            {
                byte[] wire = ZmodemFrames.EncodeDataChunk(data, frameEnd, crc32);
                var channel = new MemoryChannel();
                channel.Push(wire);
                var reader = new ZmodemStreamReader(channel);
                var chunk = await reader.ReadDataChunkAsync(1024, crc32, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
                Assert.NotNull(chunk);
                Assert.Equal(data, chunk!.Data);
                Assert.Equal(frameEnd, chunk.FrameEnd);
            }
        }
    }

    [Fact]
    public async Task 数据子包_校验不对时报错()
    {
        byte[] wire = ZmodemFrames.EncodeDataChunk(Encoding.ASCII.GetBytes("hello"), ZCRCE);
        // 改坏数据里的一个字符（'h' 改成 'j'）
        int index = Array.IndexOf(wire, (byte)'h');
        wire[index] = (byte)'j';
        var channel = new MemoryChannel();
        channel.Push(wire);
        var reader = new ZmodemStreamReader(channel);
        await Assert.ThrowsAsync<ZmodemProtocolException>(async () =>
            await reader.ReadDataChunkAsync(1024, false, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ZFILE文件信息_生成与解析往返()
    {
        var info = new ZmodemFileInfo
        {
            FileName = "报告-data.bin",
            Size = 12345,
            ModificationTime = 12345,
            Mode = Convert.ToInt32("100644", 8),
            FilesLeft = 1,
            TotalLeft = 0,
        };
        byte[] payload = info.BuildPayload();
        int nul = Array.IndexOf(payload, (byte)0);
        Assert.True(nul > 0);
        Assert.Equal("报告-data.bin", Encoding.UTF8.GetString(payload, 0, nul));
        Assert.Equal("12345 30071 100644 0 1 0", Encoding.ASCII.GetString(payload, nul + 1, payload.Length - nul - 1));

        ZmodemFileInfo? parsed = ZmodemFileInfo.TryParse(payload);
        Assert.NotNull(parsed);
        Assert.Equal("报告-data.bin", parsed!.FileName);
        Assert.Equal(12345, parsed.Size);
        Assert.Equal(12345, parsed.ModificationTime);
        Assert.Equal(0x81A4, parsed.Mode);

        // 只有文件名的 CP/M 风格
        ZmodemFileInfo? cpm = ZmodemFileInfo.TryParse(Encoding.ASCII.GetBytes("hello.txt\0"));
        Assert.NotNull(cpm);
        Assert.Equal("hello.txt", cpm!.FileName);
        Assert.Equal(0, cpm.Size);

        // 不合法的内容
        Assert.Null(ZmodemFileInfo.TryParse([]));
        Assert.Null(ZmodemFileInfo.TryParse(Bytes(0)));
    }

    [Fact]
    public void ZFILE文件名清理_去掉路径和非法字符()
    {
        Assert.Equal("passwd", ZmodemFileInfo.SanitizeFileName("/etc/passwd"));
        Assert.Equal("evil.txt", ZmodemFileInfo.SanitizeFileName("..\\..\\evil.txt"));
        Assert.Equal("a_b_c", ZmodemFileInfo.SanitizeFileName("a:b*c"));
        Assert.Equal("未命名", ZmodemFileInfo.SanitizeFileName(".."));
        Assert.Equal("未命名", ZmodemFileInfo.SanitizeFileName(""));
        Assert.Equal("名字", ZmodemFileInfo.SanitizeFileName("名字."));
    }
}

/// <summary>ZMODEM 接收与发送引擎：用内存通道让两个引擎对着跑一遍，验证握手、文件传输与冲突策略。</summary>
public sealed class ZmodemEngineTests
{
    static (MemoryChannel Sender, MemoryChannel Receiver) Connect()
    {
        var sender = new MemoryChannel();
        var receiver = new MemoryChannel();
        sender.Peer = receiver;
        receiver.Peer = sender;
        return (sender, receiver);
    }

    static async Task<(ZmodemSessionResult Sent, ZmodemSessionResult Received)> TransferAsync(string source, string directory,
        ZmodemExistingFilePolicy policy, List<ZmodemProgress>? sentProgress = null, List<ZmodemProgress>? receivedProgress = null)
    {
        var (senderChannel, receiverChannel) = Connect();
        // 发送方等 ZRINIT 超时比接收方短：发送方先发 ZRQINIT，接收方据此回 ZRINIT
        var sendOptions = new ZmodemSendOptions
        {
            RemoteReceiveCommand = "",
            HandshakeTimeout = TimeSpan.FromMilliseconds(200),
            DataTimeout = TimeSpan.FromSeconds(5),
            BlockSize = 1024,
        };
        var receiveOptions = new ZmodemReceiveOptions
        {
            ExistingFilePolicy = policy,
            HandshakeTimeout = TimeSpan.FromSeconds(2),
            DataTimeout = TimeSpan.FromSeconds(5),
            BlockSize = 1024,
        };
        var sender = new ZmodemSender(senderChannel, sendOptions, progress =>
        {
            if (sentProgress is not null) { lock (sentProgress) sentProgress.Add(progress); }
        });
        var receiver = new ZmodemReceiver(receiverChannel, receiveOptions, progress =>
        {
            if (receivedProgress is not null) { lock (receivedProgress) receivedProgress.Add(progress); }
        });
        var sendTask = sender.SendAsync([source], TestContext.Current.CancellationToken);
        var receiveTask = receiver.ReceiveAsync(directory, TestContext.Current.CancellationToken);
        var results = await Task.WhenAll(sendTask, receiveTask);
        return (results[0], results[1]);
    }

    [Fact]
    public async Task 内存回环传输_握手成功文件内容一致并有进度回调()
    {
        using var scratch = new Scratch();
        string source = scratch.File("发送数据.bin");
        byte[] content = new byte[20_000];
        new Random(12345).NextBytes(content);
        await File.WriteAllBytesAsync(source, content, TestContext.Current.CancellationToken);
        string download = Path.Combine(scratch.Directory, "downloads");

        var sentProgress = new List<ZmodemProgress>();
        var receivedProgress = new List<ZmodemProgress>();
        var (sent, received) = await TransferAsync(source, download, ZmodemExistingFilePolicy.Rename, sentProgress, receivedProgress);

        Assert.True(sent.Success, sent.Message);
        Assert.True(received.Success, received.Message);
        Assert.Single(sent.Files);
        string receivedFile = Assert.Single(received.Files);
        Assert.Equal(Path.Combine(download, "发送数据.bin"), receivedFile);
        Assert.Equal(content, await File.ReadAllBytesAsync(received.Files[0], TestContext.Current.CancellationToken));
        Assert.Equal(content.Length, sent.BytesTransferred);
        Assert.Equal(content.Length, received.BytesTransferred);
        lock (receivedProgress) Assert.Contains(receivedProgress, item => item.BytesDone == content.Length);
        lock (sentProgress) Assert.Contains(sentProgress, item => item.BytesDone == content.Length);
    }

    [Theory]
    [InlineData(ZmodemExistingFilePolicy.Overwrite)]
    [InlineData(ZmodemExistingFilePolicy.Skip)]
    [InlineData(ZmodemExistingFilePolicy.Rename)]
    public async Task 同名文件_按覆盖跳过改名策略处理(ZmodemExistingFilePolicy policy)
    {
        using var scratch = new Scratch();
        string source = scratch.File("同名文件.txt");
        await File.WriteAllTextAsync(source, "新的内容", TestContext.Current.CancellationToken);
        string download = Path.Combine(scratch.Directory, "downloads");
        Directory.CreateDirectory(download);
        string existing = Path.Combine(download, "同名文件.txt");
        await File.WriteAllTextAsync(existing, "旧的内容", TestContext.Current.CancellationToken);

        var (sent, received) = await TransferAsync(source, download, policy);
        Assert.True(sent.Success, sent.Message);
        Assert.True(received.Success, received.Message);
        switch (policy)
        {
            case ZmodemExistingFilePolicy.Overwrite:
                Assert.Equal("新的内容", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
                Assert.Equal(existing, received.Files[0]);
                break;
            case ZmodemExistingFilePolicy.Skip:
                Assert.Equal("旧的内容", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
                Assert.Empty(received.Files);
                Assert.Empty(sent.Files);
                break;
            default:
                Assert.Equal("旧的内容", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
                Assert.Equal(existing + ".0", received.Files[0]);
                Assert.Equal("新的内容", await File.ReadAllTextAsync(received.Files[0], TestContext.Current.CancellationToken));
                break;
        }
    }

    [Fact]
    public async Task 接收方还没等到发送方就取消_返回已取消且不往远端写字节()
    {
        var channel = new MemoryChannel();
        var receiver = new ZmodemReceiver(channel, new ZmodemReceiveOptions { HandshakeTimeout = TimeSpan.FromSeconds(5) });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var result = await receiver.ReceiveAsync(Path.GetTempPath(), cancellation.Token);
        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.Empty(channel.Written);
    }
}

/// <summary>终端与 ZMODEM 流过滤器的衔接：等待触发序列、接管字节、拦住按键、摘掉后恢复。</summary>
public sealed class ZmodemTerminalChannelTests
{
    sealed class RecordingSender : ITerminalSender
    {
        public List<byte> Sent { get; } = [];

        public void Send(ReadOnlySpan<byte> data)
        {
            lock (Sent) Sent.AddRange(data.ToArray());
        }

        public void Resize(int columns, int rows, int widthPixels, int heightPixels) { }
    }

    [Fact]
    public async Task 终端流过滤器_等待触发序列后接管并恢复()
    {
        var session = new TerminalSession(new TerminalOptions { Cols = 80, Rows = 24, Scrollback = 100 });
        var sender = new RecordingSender();
        session.Sender = sender;
        var channel = new ZmodemTerminalChannel(session);
        channel.Attach();

        // 触发序列之前：输出照常送进终端，按键照常发出去
        session.Feed(Encoding.ASCII.GetBytes("hello *"));
        session.Send("a");
        Assert.Equal("a", Encoding.ASCII.GetString(sender.Sent.ToArray()));
        Assert.Contains("hello", session.ScreenText);
        Assert.False(channel.IsCapturing);
        Assert.False(channel.BlockInput);

        // 触发序列 "**\x18" 被拆在几段里到达也能认出
        session.Feed(Encoding.ASCII.GetBytes("*"));
        session.Feed(new byte[] { ZPAD, ZPAD, ZDLE, ZHEX, 0x30, 0x30 });
        Assert.True(channel.IsCapturing);
        Assert.True(channel.BlockInput);

        // 接管之后按键被拦住，触发序列与后面的字节不送进终端
        session.Send("b");
        Assert.Equal("a", Encoding.ASCII.GetString(sender.Sent.ToArray()));
        Assert.DoesNotContain("B00", session.ScreenText);
        byte[] first = await channel.ReadAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        byte[] second = await channel.ReadAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        byte[] captured = [.. first, .. second];
        Assert.Equal(new byte[] { ZPAD, ZPAD, ZDLE, ZHEX, 0x30, 0x30 }, captured);

        // 摘掉过滤器之后输入恢复
        channel.Detach();
        Assert.Null(session.StreamFilter);
        session.Send("c");
        Assert.Equal("ac", Encoding.ASCII.GetString(sender.Sent.ToArray()));
    }

    [Fact]
    public void 发送模式_一开始就接管并拦住按键()
    {
        var session = new TerminalSession(new TerminalOptions { Cols = 80, Rows = 24, Scrollback = 100 });
        var sender = new RecordingSender();
        session.Sender = sender;
        var channel = new ZmodemTerminalChannel(session, captureImmediately: true);
        channel.Attach();
        Assert.True(channel.BlockInput);
        session.Send("x");
        Assert.Empty(sender.Sent);
        session.Feed(Encoding.ASCII.GetBytes("rz output"));
        Assert.Equal("", session.ScreenText.Trim());
        channel.Detach();
    }
}