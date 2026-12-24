using System.Text;
using MyShell.Core.Transfer;

namespace MyShell.Core.Tests;

/// <summary>传输引擎：队列调度与并发、状态转换、覆盖策略、断点续传、取消 / 重试、清空已完成、进度节流。</summary>
public sealed class TransferEngineTests
{
    /// <summary>内存里的假传输通道：远端文件放在字典里，不连网络；可以卡住写入、让下一次打开写失败。</summary>
    sealed class MemoryTransferChannel : ITransferChannel
    {
        readonly object _gate = new();
        readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        public readonly List<(string Path, long Offset)> Reads = [];
        public readonly List<(string Path, long Offset)> Writes = [];
        public int FailNextOpenWrites;
        public ManualResetEventSlim? WriteEntered;
        public ManualResetEventSlim? WriteGate;

        public void Put(string remotePath, string text) => Put(remotePath, Encoding.UTF8.GetBytes(text));

        public void Put(string remotePath, byte[] data)
        {
            lock (_gate) _files[remotePath] = data.ToArray();
        }

        public byte[] GetBytes(string remotePath)
        {
            lock (_gate) return _files.TryGetValue(remotePath, out byte[]? data) ? data.ToArray() : [];
        }

        public string GetText(string remotePath) => Encoding.UTF8.GetString(GetBytes(remotePath));

        public bool Has(string remotePath)
        {
            lock (_gate) return _files.ContainsKey(remotePath);
        }

        public long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate) return _files.TryGetValue(remotePath, out byte[]? data) ? data.Length : (long?)null;
        }

        public void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate) _files.Remove(remotePath);
        }

        public void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_files.TryGetValue(oldPath, out byte[]? data)) throw new FileNotFoundException("找不到远端文件：" + oldPath);
                _files[newPath] = data;
                _files.Remove(oldPath);
            }
        }

        public Stream OpenRemoteRead(string remotePath, long offset)
        {
            lock (_gate)
            {
                Reads.Add((remotePath, offset));
                if (!_files.TryGetValue(remotePath, out byte[]? data)) throw new FileNotFoundException("找不到远端文件：" + remotePath);
                var stream = new MemoryStream(data, writable: false);
                if (offset > 0) stream.Seek(offset, SeekOrigin.Begin);
                return stream;
            }
        }

        public Stream OpenRemoteWrite(string remotePath, long offset)
        {
            lock (_gate)
            {
                if (FailNextOpenWrites > 0)
                {
                    FailNextOpenWrites--;
                    throw new IOException("模拟失败");
                }
                Writes.Add((remotePath, offset));
                byte[] initial = [];
                if (offset > 0 && _files.TryGetValue(remotePath, out byte[]? existing))
                {
                    initial = new byte[Math.Min(offset, existing.Length)];
                    Array.Copy(existing, initial, initial.Length);
                }
                return new WriteStream(this, remotePath, initial);
            }
        }

        sealed class WriteStream : Stream
        {
            readonly MemoryTransferChannel _channel;
            readonly string _path;
            readonly MemoryStream _buffer = new();

            public WriteStream(MemoryTransferChannel channel, string path, byte[] initial)
            {
                _channel = channel;
                _path = path;
                if (initial.Length > 0) _buffer.Write(initial, 0, initial.Length);
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _buffer.Length;
            public override long Position { get => _buffer.Position; set => throw new NotSupportedException(); }

            public override void Flush() => Commit();

            public override void Write(byte[] buffer, int offset, int count)
            {
                _channel.WriteEntered?.Set();
                _channel.WriteGate?.Wait(TimeSpan.FromSeconds(10));
                _buffer.Write(buffer, offset, count);
            }

            void Commit()
            {
                lock (_channel._gate) _channel._files[_path] = _buffer.ToArray();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Commit();
                    _buffer.Dispose();
                }
                base.Dispose(disposing);
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }

    static string CreateTempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "myshell-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    static async Task<bool> WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken, int milliseconds = 5000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (true)
        {
            if (condition()) return true;
            if (Environment.TickCount64 >= deadline) return false;
            await Task.Delay(10, cancellationToken);
        }
    }

    [Fact]
    public void 默认并发上限在一到二之间_任务文件名与进度属性()
    {
        using var engine = new TransferEngine();
        Assert.InRange(engine.MaxConcurrent, 1, 2);
        var upload = new TransferTask { Id = "u", Direction = TransferDirection.Upload, LocalPath = "/tmp/报告.txt", RemotePath = "/reports/报告.txt", TotalBytes = 100, TransferredBytes = 25 };
        Assert.Equal("报告.txt", upload.FileName);
        Assert.Equal(0.25, upload.Progress, 3);
        var download = new TransferTask { Id = "d", Direction = TransferDirection.Download, LocalPath = "C:\\tmp\\a.bin", RemotePath = "/data/a.bin", TotalBytes = 100, TransferredBytes = 100, Status = TransferStatus.Done };
        Assert.Equal("a.bin", download.FileName);
        Assert.Equal(1.0, download.Progress);
        var skipped = new TransferTask { Id = "s", Direction = TransferDirection.Upload, LocalPath = "/tmp/a.bin", RemotePath = "/a.bin", Skipped = true, Status = TransferStatus.Done };
        Assert.Equal(0.0, skipped.Progress);
    }

    [Fact]
    public async Task 队列按并发上限调度_状态从排队到运行到完成()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(maxConcurrent: 1);
        Assert.Equal(1, engine.MaxConcurrent);
        string root = CreateTempRoot();
        try
        {
            string local = Path.Combine(root, "a.txt");
            File.WriteAllText(local, "上传内容");
            var firstChannel = new MemoryTransferChannel { WriteEntered = new ManualResetEventSlim(), WriteGate = new ManualResetEventSlim() };
            var secondChannel = new MemoryTransferChannel();
            int finishedCount = 0;
            int changedCount = 0;
            engine.Changed += () => Interlocked.Increment(ref changedCount);
            engine.TaskFinished += _ => Interlocked.Increment(ref finishedCount);

            string firstId = engine.EnqueueUpload(firstChannel, local, "/a.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(firstId)?.Status == TransferStatus.Running, ct));
            string secondId = engine.EnqueueUpload(secondChannel, local, "/b.txt");
            Assert.Equal(TransferStatus.Queued, engine.Find(secondId)!.Status);
            Assert.True(await WaitUntilAsync(() => firstChannel.WriteEntered!.IsSet, ct));
            await Task.Delay(50, ct);
            // 并发上限是 1：第一个还在跑，第二个只能排队
            Assert.Equal(TransferStatus.Running, engine.Find(firstId)!.Status);
            Assert.Equal(TransferStatus.Queued, engine.Find(secondId)!.Status);
            Assert.Empty(secondChannel.Writes);

            firstChannel.WriteGate!.Set();
            Assert.True(await WaitUntilAsync(() => engine.Find(firstId)?.Status == TransferStatus.Done && engine.Find(secondId)?.Status == TransferStatus.Done, ct));
            Assert.Equal("上传内容", firstChannel.GetText("/a.txt"));
            Assert.Equal("上传内容", secondChannel.GetText("/b.txt"));
            Assert.Equal(2, finishedCount);
            Assert.True(Volatile.Read(ref changedCount) >= 2);
            Assert.Equal(2, engine.Tasks.Count);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 两个任务可以同时运行_第三个排队等待()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(maxConcurrent: 2);
        string root = CreateTempRoot();
        try
        {
            string localA = Path.Combine(root, "a.txt");
            string localB = Path.Combine(root, "b.txt");
            File.WriteAllText(localA, "aaa");
            File.WriteAllText(localB, "bbb");
            var channelA = new MemoryTransferChannel { WriteEntered = new ManualResetEventSlim(), WriteGate = new ManualResetEventSlim() };
            var channelB = new MemoryTransferChannel { WriteEntered = new ManualResetEventSlim(), WriteGate = new ManualResetEventSlim() };
            string idA = engine.EnqueueUpload(channelA, localA, "/a.txt");
            string idB = engine.EnqueueUpload(channelB, localB, "/b.txt");
            Assert.True(await WaitUntilAsync(() => channelA.WriteEntered!.IsSet && channelB.WriteEntered!.IsSet, ct));
            Assert.Equal(TransferStatus.Running, engine.Find(idA)!.Status);
            Assert.Equal(TransferStatus.Running, engine.Find(idB)!.Status);

            string idC = engine.EnqueueUpload(new MemoryTransferChannel(), localA, "/c.txt");
            await Task.Delay(50, ct);
            Assert.Equal(TransferStatus.Queued, engine.Find(idC)!.Status);
            Assert.Equal(3, engine.Tasks.Count);

            channelA.WriteGate!.Set();
            channelB.WriteGate!.Set();
            Assert.True(await WaitUntilAsync(() => engine.Tasks.All(task => task.Status == TransferStatus.Done), ct));
            Assert.Equal("aaa", channelA.GetText("/a.txt"));
            Assert.Equal("bbb", channelB.GetText("/b.txt"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 覆盖策略_上传_覆盖_跳过_改名()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            string local = Path.Combine(root, "src.txt");
            File.WriteAllText(local, "新的内容");
            var channel = new MemoryTransferChannel();
            channel.Put("/target.txt", "旧的内容");

            // 覆盖
            string overwriteId = engine.EnqueueUpload(channel, local, "/target.txt", new TransferOptions { Overwrite = OverwritePolicy.Overwrite });
            Assert.True(await WaitUntilAsync(() => engine.Find(overwriteId)?.Status == TransferStatus.Done, ct));
            Assert.Equal("新的内容", channel.GetText("/target.txt"));
            Assert.False(engine.Find(overwriteId)!.Skipped);

            // 跳过：不传、不改远端文件，任务直接完成并标成跳过
            channel.Put("/skip.txt", "保留旧内容");
            string skipId = engine.EnqueueUpload(channel, local, "/skip.txt", new TransferOptions { Overwrite = OverwritePolicy.Skip });
            Assert.True(await WaitUntilAsync(() => engine.Find(skipId)?.Status == TransferStatus.Done, ct));
            TransferTask skipTask = engine.Find(skipId)!;
            Assert.True(skipTask.Skipped);
            Assert.Equal(0, skipTask.TransferredBytes);
            Assert.Equal("保留旧内容", channel.GetText("/skip.txt"));
            Assert.DoesNotContain(channel.Writes, write => write.Path == "/skip.txt");

            // 改名：已有 /rename.txt 和 /rename (1).txt，新文件叫 /rename (2).txt
            channel.Put("/rename.txt", "旧1");
            channel.Put("/rename (1).txt", "旧2");
            string renameId = engine.EnqueueUpload(channel, local, "/rename.txt", new TransferOptions { Overwrite = OverwritePolicy.Rename });
            Assert.True(await WaitUntilAsync(() => engine.Find(renameId)?.Status == TransferStatus.Done, ct));
            TransferTask renameTask = engine.Find(renameId)!;
            Assert.Equal("/rename (2).txt", renameTask.RemotePath);
            Assert.Equal("旧1", channel.GetText("/rename.txt"));
            Assert.Equal("旧2", channel.GetText("/rename (1).txt"));
            Assert.Equal("新的内容", channel.GetText("/rename (2).txt"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 下载_覆盖策略_跳过_改名_与字节统计()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            var channel = new MemoryTransferChannel();
            byte[] payload = Encoding.UTF8.GetBytes("远端下载内容 hello");
            channel.Put("/remote.txt", payload);

            // 基本下载：字节统计和内容
            string localA = Path.Combine(root, "a.txt");
            string basicId = engine.EnqueueDownload(channel, localA, "/remote.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(basicId)?.Status == TransferStatus.Done, ct));
            TransferTask basic = engine.Find(basicId)!;
            Assert.Equal(TransferStatus.Done, basic.Status);
            Assert.Equal(payload.Length, basic.TotalBytes);
            Assert.Equal(payload.Length, basic.TransferredBytes);
            Assert.Equal(1.0, basic.Progress);
            Assert.Equal("远端下载内容 hello", File.ReadAllText(localA));

            // 跳过：本地已有文件，不改本地文件
            string localSkip = Path.Combine(root, "skip.txt");
            File.WriteAllText(localSkip, "本地旧内容");
            int readsBefore = channel.Reads.Count;
            string skipId = engine.EnqueueDownload(channel, localSkip, "/remote.txt", new TransferOptions { Overwrite = OverwritePolicy.Skip });
            Assert.True(await WaitUntilAsync(() => engine.Find(skipId)?.Status == TransferStatus.Done, ct));
            Assert.True(engine.Find(skipId)!.Skipped);
            Assert.Equal("本地旧内容", File.ReadAllText(localSkip));
            Assert.Equal(readsBefore, channel.Reads.Count);

            // 改名：本地已有 rename.txt 和 rename (1).txt，下载成 rename (2).txt
            string localRename = Path.Combine(root, "rename.txt");
            File.WriteAllText(localRename, "旧1");
            File.WriteAllText(Path.Combine(root, "rename (1).txt"), "旧2");
            string renameId = engine.EnqueueDownload(channel, localRename, "/remote.txt", new TransferOptions { Overwrite = OverwritePolicy.Rename });
            Assert.True(await WaitUntilAsync(() => engine.Find(renameId)?.Status == TransferStatus.Done, ct));
            string renamedLocal = engine.Find(renameId)!.LocalPath;
            Assert.Equal(Path.Combine(root, "rename (2).txt"), renamedLocal);
            Assert.Equal("旧1", File.ReadAllText(localRename));
            Assert.Equal("旧2", File.ReadAllText(Path.Combine(root, "rename (1).txt")));
            Assert.Equal("远端下载内容 hello", File.ReadAllText(renamedLocal));

            // 覆盖：本地已有文件被覆盖
            string localOverwrite = Path.Combine(root, "overwrite.txt");
            File.WriteAllText(localOverwrite, "本地旧内容");
            string overwriteId = engine.EnqueueDownload(channel, localOverwrite, "/remote.txt", new TransferOptions { Overwrite = OverwritePolicy.Overwrite });
            Assert.True(await WaitUntilAsync(() => engine.Find(overwriteId)?.Status == TransferStatus.Done, ct));
            Assert.Equal("远端下载内容 hello", File.ReadAllText(localOverwrite));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 断点续传_上传按远端已有大小_下载按本地已有大小()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            byte[] payload = Enumerable.Range(0, 100).Select(index => (byte)(index * 2 % 256)).ToArray();
            string local = Path.Combine(root, "part.bin");
            File.WriteAllBytes(local, payload);
            var channel = new MemoryTransferChannel();
            channel.Put("/part.bin", payload[..40]);

            // 上传续传：远端已有 40 字节，从 40 接着写
            string uploadId = engine.EnqueueUpload(channel, local, "/part.bin", new TransferOptions { Resume = true });
            Assert.True(await WaitUntilAsync(() => engine.Find(uploadId)?.Status == TransferStatus.Done, ct));
            Assert.Equal(40, channel.Writes.Single().Offset);
            Assert.Equal(payload, channel.GetBytes("/part.bin"));
            TransferTask uploadTask = engine.Find(uploadId)!;
            Assert.Equal(payload.Length, uploadTask.TotalBytes);
            Assert.Equal(payload.Length, uploadTask.TransferredBytes);

            // 上传已经完整：不再打开写，直接完成
            channel.Writes.Clear();
            string completeId = engine.EnqueueUpload(channel, local, "/part.bin", new TransferOptions { Resume = true });
            Assert.True(await WaitUntilAsync(() => engine.Find(completeId)?.Status == TransferStatus.Done, ct));
            Assert.Empty(channel.Writes);
            Assert.Equal(payload.Length, engine.Find(completeId)!.TransferredBytes);

            // 下载续传：本地已有 30 字节，从 30 接着读
            string downloadLocal = Path.Combine(root, "download.bin");
            File.WriteAllBytes(downloadLocal, payload[..30]);
            channel.Reads.Clear();
            string downloadId = engine.EnqueueDownload(channel, downloadLocal, "/part.bin", new TransferOptions { Resume = true });
            Assert.True(await WaitUntilAsync(() => engine.Find(downloadId)?.Status == TransferStatus.Done, ct));
            Assert.Equal(30, channel.Reads.Single().Offset);
            Assert.Equal(payload, File.ReadAllBytes(downloadLocal));
            Assert.Equal(payload.Length, engine.Find(downloadId)!.TransferredBytes);

            // 下载已经完整：不再打开读
            channel.Reads.Clear();
            string downloadCompleteId = engine.EnqueueDownload(channel, downloadLocal, "/part.bin", new TransferOptions { Resume = true });
            Assert.True(await WaitUntilAsync(() => engine.Find(downloadCompleteId)?.Status == TransferStatus.Done, ct));
            Assert.Empty(channel.Reads);
            Assert.Equal(payload.Length, engine.Find(downloadCompleteId)!.TransferredBytes);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 取消运行中的任务和排队中的任务_并能重试()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            string local = Path.Combine(root, "a.txt");
            File.WriteAllText(local, "内容");
            var blocking = new MemoryTransferChannel { WriteEntered = new ManualResetEventSlim(), WriteGate = new ManualResetEventSlim() };
            string runningId = engine.EnqueueUpload(blocking, local, "/running.txt");
            Assert.True(await WaitUntilAsync(() => blocking.WriteEntered!.IsSet, ct));
            var queuedChannel = new MemoryTransferChannel();
            string queuedId = engine.EnqueueUpload(queuedChannel, local, "/queued.txt");
            Assert.Equal(TransferStatus.Queued, engine.Find(queuedId)!.Status);

            // 取消排队中的任务：立刻变成已取消，不会再运行
            Assert.True(engine.Cancel(queuedId));
            Assert.Equal(TransferStatus.Cancelled, engine.Find(queuedId)!.Status);
            Assert.False(engine.Cancel(queuedId));
            Assert.False(engine.Cancel("不存在"));

            // 取消正在传的任务：放行当前这一块，之后检查取消标记并结束
            Assert.True(engine.Cancel(runningId));
            blocking.WriteGate!.Set();
            Assert.True(await WaitUntilAsync(() => engine.Find(runningId)?.Status == TransferStatus.Cancelled, ct));
            Assert.Null(engine.Find(runningId)!.Error);
            Assert.Empty(queuedChannel.Writes);

            // 重试：取消的任务重新排队并完成；已完成的任务不能再重试
            Assert.True(engine.Retry(queuedId));
            Assert.True(await WaitUntilAsync(() => engine.Find(queuedId)?.Status == TransferStatus.Done, ct));
            Assert.True(engine.Retry(runningId));
            Assert.True(await WaitUntilAsync(() => engine.Find(runningId)?.Status == TransferStatus.Done, ct));
            Assert.False(engine.Retry(runningId));
            Assert.Equal("内容", queuedChannel.GetText("/queued.txt"));
            Assert.Equal("内容", blocking.GetText("/running.txt"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 失败后给出原因_重试成功()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            string local = Path.Combine(root, "a.txt");
            File.WriteAllText(local, "重试的内容");
            var channel = new MemoryTransferChannel { FailNextOpenWrites = 1 };
            string id = engine.EnqueueUpload(channel, local, "/maybe.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(id)?.Status == TransferStatus.Failed, ct));
            TransferTask failed = engine.Find(id)!;
            Assert.Contains("模拟失败", failed.Error);
            Assert.True(engine.Retry(id));
            Assert.True(await WaitUntilAsync(() => engine.Find(id)?.Status == TransferStatus.Done, ct));
            TransferTask done = engine.Find(id)!;
            Assert.Null(done.Error);
            Assert.Equal("重试的内容", channel.GetText("/maybe.txt"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 找不到文件时任务失败并说明原因()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            var channel = new MemoryTransferChannel();
            string uploadId = engine.EnqueueUpload(channel, Path.Combine(root, "没有这个文件.txt"), "/missing.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(uploadId)?.Status == TransferStatus.Failed, ct));
            Assert.Contains("找不到本地文件", engine.Find(uploadId)!.Error);

            string downloadId = engine.EnqueueDownload(channel, Path.Combine(root, "download.txt"), "/远端没有.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(downloadId)?.Status == TransferStatus.Failed, ct));
            Assert.Contains("找不到远端文件", engine.Find(downloadId)!.Error);
            Assert.False(File.Exists(Path.Combine(root, "download.txt")));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 清空已完成_保留排队和运行中的任务()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            string local = Path.Combine(root, "a.txt");
            File.WriteAllText(local, "内容");
            string doneId = engine.EnqueueUpload(new MemoryTransferChannel(), local, "/done.txt");
            Assert.True(await WaitUntilAsync(() => engine.Find(doneId)?.Status == TransferStatus.Done, ct));

            var blocking = new MemoryTransferChannel { WriteEntered = new ManualResetEventSlim(), WriteGate = new ManualResetEventSlim() };
            string runningId = engine.EnqueueUpload(blocking, local, "/running.txt");
            Assert.True(await WaitUntilAsync(() => blocking.WriteEntered!.IsSet, ct));
            string queuedId = engine.EnqueueUpload(new MemoryTransferChannel(), local, "/queued.txt");
            Assert.Equal(TransferStatus.Queued, engine.Find(queuedId)!.Status);

            Assert.Equal(1, engine.ClearFinished());
            Assert.Null(engine.Find(doneId));
            Assert.NotNull(engine.Find(runningId));
            Assert.NotNull(engine.Find(queuedId));

            // 已取消（以及失败）的记录保留下来，方便重试；清空已完成只移除完成项
            Assert.True(engine.Cancel(queuedId));
            Assert.Equal(0, engine.ClearFinished());
            Assert.NotNull(engine.Find(queuedId));
            Assert.NotNull(engine.Find(runningId));

            blocking.WriteGate!.Set();
            Assert.True(await WaitUntilAsync(() => engine.Find(runningId)?.Status == TransferStatus.Done, ct));
            Assert.Equal(1, engine.ClearFinished());
            Assert.DoesNotContain(engine.Tasks, task => task.Status == TransferStatus.Done);
            Assert.NotNull(engine.Find(queuedId));
            Assert.Equal(0, engine.ClearFinished());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 进度上报按间隔和块大小节流_完成时进度等于总字节()
    {
        var ct = TestContext.Current.CancellationToken;
        using var engine = new TransferEngine(1);
        string root = CreateTempRoot();
        try
        {
            byte[] payload = Enumerable.Range(0, 8192).Select(index => (byte)(index % 251)).ToArray();
            string local = Path.Combine(root, "throttle.bin");
            File.WriteAllBytes(local, payload);
            var channel = new MemoryTransferChannel();
            int changes = 0;
            engine.Changed += () => Interlocked.Increment(ref changes);
            var options = new TransferOptions { BufferSize = 1024, ProgressIntervalMilliseconds = 60_000 };
            string id = engine.EnqueueUpload(channel, local, "/throttle.bin", options);
            Assert.True(await WaitUntilAsync(() => engine.Find(id)?.Status == TransferStatus.Done, ct));
            TransferTask task = engine.Find(id)!;
            Assert.Equal(payload.Length, task.TotalBytes);
            Assert.Equal(payload.Length, task.TransferredBytes);
            Assert.Equal(1.0, task.Progress);
            Assert.Equal(payload, channel.GetBytes("/throttle.bin"));
            // 8 KB 分成 8 次 1 KB 写；间隔 60 秒、每块不到 64 KB，真正的进度事件只有开始和结束（加上入队 / 运行 / 完成的状态变化也到不了 6 次）
            Assert.InRange(Volatile.Read(ref changes), 1, 6);
        }
        finally
        {
            Cleanup(root);
        }
    }
}