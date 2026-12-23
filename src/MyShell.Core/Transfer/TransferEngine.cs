using System.Globalization;

namespace MyShell.Core.Transfer;

/// <summary>
/// 传输队列：按并发上限依次把任务交给传输通道执行，支持上传、下载、取消、重试、清空已完成、覆盖策略和断点续传。
/// 任务在后台线程上跑；状态和（节流后的）进度变化通过 <see cref="Changed"/> / <see cref="TaskFinished"/> 通知（可能在后台线程上）。
/// </summary>
public sealed class TransferEngine : IDisposable
{
    /// <summary>进度上报的字节步长：两次上报之间不足这个数且没到时间间隔就不报。</summary>
    const int ProgressBytesStep = 64 * 1024;

    readonly object _gate = new();
    readonly List<Job> _jobs = [];
    readonly int _maxConcurrent;
    readonly CancellationTokenSource _shutdown = new();
    int _running;
    int _disposed;

    sealed class Job
    {
        public Job(TransferTask task, ITransferChannel channel)
        {
            Task = task;
            Channel = channel;
        }

        public TransferTask Task { get; }
        public ITransferChannel Channel { get; }
        public CancellationTokenSource? Cancellation { get; set; }
        public long LastReportedBytes { get; set; }
        public long LastReportedTick { get; set; }
    }

    /// <summary>建一个传输队列；<paramref name="maxConcurrent"/> 是最多同时传几个任务（默认 2，范围 1..16）。</summary>
    public TransferEngine(int maxConcurrent = 2) => _maxConcurrent = Math.Clamp(maxConcurrent, 1, 16);

    /// <summary>最多同时传几个任务。</summary>
    public int MaxConcurrent => _maxConcurrent;

    /// <summary>任务状态或进度（节流后）变了；可能在后台线程上触发。</summary>
    public event Action? Changed;

    /// <summary>一个任务到了最终状态（完成、失败、取消、跳过）后触发；可能在后台线程上触发。</summary>
    public event Action<TransferTask>? TaskFinished;

    /// <summary>当前所有任务的一份快照（按加入顺序）。</summary>
    public IReadOnlyList<TransferTask> Tasks
    {
        get { lock (_gate) return _jobs.Select(job => job.Task.Clone()).ToList(); }
    }

    /// <summary>按编号找一个任务的快照。</summary>
    public TransferTask? Find(string id)
    {
        lock (_gate) return _jobs.FirstOrDefault(job => job.Task.Id == id)?.Task.Clone();
    }

    /// <summary>加一个上传任务（本地文件 → 远端文件）；返回任务编号。</summary>
    public string EnqueueUpload(ITransferChannel channel, string localPath, string remotePath, TransferOptions? options = null, string? id = null) =>
        Enqueue(channel, TransferDirection.Upload, localPath, remotePath, options, id);

    /// <summary>加一个下载任务（远端文件 → 本地文件）；返回任务编号。</summary>
    public string EnqueueDownload(ITransferChannel channel, string localPath, string remotePath, TransferOptions? options = null, string? id = null) =>
        Enqueue(channel, TransferDirection.Download, localPath, remotePath, options, id);

    string Enqueue(ITransferChannel channel, TransferDirection direction, string localPath, string remotePath, TransferOptions? options, string? id)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        var task = new TransferTask
        {
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
            Direction = direction,
            LocalPath = localPath,
            RemotePath = remotePath,
            Status = TransferStatus.Queued,
            Options = (options ?? new TransferOptions()).Clone(),
        };
        if (direction == TransferDirection.Upload)
        {
            try { if (File.Exists(localPath)) task.TotalBytes = new FileInfo(localPath).Length; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(TransferEngine));
            if (_jobs.Any(job => job.Task.Id == task.Id)) throw new ArgumentException("任务编号重复：" + task.Id, nameof(id));
            _jobs.Add(new Job(task, channel));
        }
        RaiseChanged();
        Schedule();
        return task.Id;
    }

    /// <summary>取消一个排队中或正在传的任务；任务不存在或已经结束时返回 false。</summary>
    public bool Cancel(string id)
    {
        CancellationTokenSource? cancellation = null;
        TransferTask? finished = null;
        lock (_gate)
        {
            Job? job = _jobs.FirstOrDefault(item => item.Task.Id == id);
            if (job is null) return false;
            if (job.Task.Status == TransferStatus.Queued)
            {
                job.Task.Status = TransferStatus.Cancelled;
                job.Task.Error = null;
                finished = job.Task.Clone();
            }
            else if (job.Task.Status == TransferStatus.Running)
            {
                cancellation = job.Cancellation;
            }
            else return false;
        }
        if (finished is not null)
        {
            RaiseChanged();
            TaskFinished?.Invoke(finished);
            return true;
        }
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
        return true;
    }

    /// <summary>把失败或取消的任务重新放进队列再试一次；任务不存在或不是失败 / 取消状态时返回 false。</summary>
    public bool Retry(string id)
    {
        lock (_gate)
        {
            Job? job = _jobs.FirstOrDefault(item => item.Task.Id == id);
            if (job is null) return false;
            if (job.Task.Status is not (TransferStatus.Failed or TransferStatus.Cancelled)) return false;
            job.Task.Status = TransferStatus.Queued;
            job.Task.Error = null;
            job.Task.Skipped = false;
            job.Task.TransferredBytes = 0;
            job.Cancellation?.Dispose();
            job.Cancellation = null;
            job.LastReportedBytes = 0;
            job.LastReportedTick = Environment.TickCount64;
        }
        RaiseChanged();
        Schedule();
        return true;
    }

    /// <summary>清掉已经结束（完成、失败、取消）的任务；返回清掉几个。</summary>
    public int ClearFinished()
    {
        int removed;
        lock (_gate)
        {
            removed = _jobs.RemoveAll(job => job.Task.Status is TransferStatus.Done or TransferStatus.Failed or TransferStatus.Cancelled);
        }
        if (removed > 0) RaiseChanged();
        return removed;
    }

    void Schedule()
    {
        var starting = new List<Job>();
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            while (_running < _maxConcurrent)
            {
                Job? next = _jobs.FirstOrDefault(job => job.Task.Status == TransferStatus.Queued && job.Cancellation is null);
                if (next is null) break;
                next.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                next.Task.Status = TransferStatus.Running;
                next.Task.Error = null;
                next.Task.Skipped = false;
                next.Task.TransferredBytes = 0;
                next.LastReportedBytes = 0;
                next.LastReportedTick = Environment.TickCount64;
                _running++;
                starting.Add(next);
            }
        }
        foreach (Job job in starting)
        {
            RaiseChanged();
            _ = Task.Run(() => Run(job));
        }
    }

    void Run(Job job)
    {
        TransferTask task = job.Task;
        CancellationToken token = job.Cancellation?.Token ?? CancellationToken.None;
        try
        {
            token.ThrowIfCancellationRequested();
            if (task.Direction == TransferDirection.Upload) ExecuteUpload(job, token);
            else ExecuteDownload(job, token);
        }
        catch (OperationCanceledException)
        {
            Finish(job, TransferStatus.Cancelled, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (token.IsCancellationRequested) Finish(job, TransferStatus.Cancelled, null);
            else Finish(job, TransferStatus.Failed, Describe(error));
        }
    }

    void ExecuteUpload(Job job, CancellationToken token)
    {
        TransferTask task = job.Task;
        TransferOptions options = task.Options;
        string localPath = task.LocalPath;
        string remotePath = task.RemotePath;
        if (!File.Exists(localPath)) throw new FileNotFoundException("找不到本地文件：" + localPath, localPath);
        long localSize = new FileInfo(localPath).Length;
        SetTotal(job, localSize);
        token.ThrowIfCancellationRequested();
        long? remoteSize = job.Channel.GetRemoteLength(remotePath, token);
        long offset = 0;
        if (options.Resume && remoteSize is not null && remoteSize.Value <= localSize)
        {
            offset = remoteSize.Value;
            if (offset == localSize)
            {
                lock (_gate) job.Task.TransferredBytes = localSize;
                ReportProgress(job, localSize, force: true);
                Finish(job, TransferStatus.Done, null);
                return;
            }
        }
        else if (remoteSize is not null)
        {
            switch (options.Overwrite)
            {
                case OverwritePolicy.Skip:
                    lock (_gate)
                    {
                        job.Task.Skipped = true;
                        job.Task.TransferredBytes = 0;
                    }
                    Finish(job, TransferStatus.Done, null);
                    return;
                case OverwritePolicy.Rename:
                    remotePath = UniqueRemotePath(job.Channel, remotePath, token);
                    lock (_gate) job.Task.RemotePath = remotePath;
                    RaiseChanged();
                    offset = 0;
                    break;
                default:
                    offset = 0;
                    break;
            }
        }
        token.ThrowIfCancellationRequested();
        long done;
        // 先把本地与远端流都关掉，再报告完成：完成事件触发后调用方可能马上读取或改写文件
        using (FileStream local = new(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
        using (Stream remote = job.Channel.OpenRemoteWrite(remotePath, offset))
        {
            if (offset > 0) local.Seek(offset, SeekOrigin.Begin);
            done = Copy(job, local, remote, offset, token);
        }
        lock (_gate) job.Task.TransferredBytes = done;
        ReportProgress(job, done, force: true);
        Finish(job, TransferStatus.Done, null);
    }

    void ExecuteDownload(Job job, CancellationToken token)
    {
        TransferTask task = job.Task;
        TransferOptions options = task.Options;
        string remotePath = task.RemotePath;
        string localPath = task.LocalPath;
        token.ThrowIfCancellationRequested();
        long? remoteSize = job.Channel.GetRemoteLength(remotePath, token);
        if (remoteSize is null) throw new FileNotFoundException("找不到远端文件：" + remotePath);
        long total = remoteSize.Value;
        SetTotal(job, total);
        bool localExists = File.Exists(localPath);
        long localSize = localExists ? new FileInfo(localPath).Length : 0;
        long offset = 0;
        if (options.Resume && localExists && localSize <= total)
        {
            offset = localSize;
            if (offset == total)
            {
                lock (_gate) job.Task.TransferredBytes = total;
                ReportProgress(job, total, force: true);
                Finish(job, TransferStatus.Done, null);
                return;
            }
        }
        else if (localExists)
        {
            switch (options.Overwrite)
            {
                case OverwritePolicy.Skip:
                    lock (_gate)
                    {
                        job.Task.Skipped = true;
                        job.Task.TransferredBytes = 0;
                    }
                    Finish(job, TransferStatus.Done, null);
                    return;
                case OverwritePolicy.Rename:
                    localPath = UniqueLocalPath(localPath);
                    lock (_gate) job.Task.LocalPath = localPath;
                    RaiseChanged();
                    offset = 0;
                    break;
                default:
                    offset = 0;
                    break;
            }
        }
        string fullPath = Path.GetFullPath(localPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        token.ThrowIfCancellationRequested();
        long done;
        // 先把文件流都关掉，再报告完成：完成事件触发后调用方可能马上读取下载好的文件
        using (Stream remote = job.Channel.OpenRemoteRead(remotePath, offset))
        using (FileStream local = offset == 0
            ? new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan)
            : new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
        {
            if (offset > 0)
            {
                local.SetLength(offset);
                local.Seek(offset, SeekOrigin.Begin);
            }
            done = Copy(job, remote, local, offset, token);
        }
        lock (_gate) job.Task.TransferredBytes = done;
        ReportProgress(job, done, force: true);
        Finish(job, TransferStatus.Done, null);
    }

    long Copy(Job job, Stream source, Stream destination, long offset, CancellationToken token)
    {
        int bufferSize = Math.Clamp(job.Task.Options.BufferSize, 1024, 4 * 1024 * 1024);
        byte[] buffer = new byte[bufferSize];
        long done = offset;
        ReportProgress(job, done, force: true);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = source.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            destination.Write(buffer, 0, read);
            done += read;
            ReportProgress(job, done, force: false);
        }
        destination.Flush();
        token.ThrowIfCancellationRequested();
        return done;
    }

    void SetTotal(Job job, long total)
    {
        lock (_gate)
        {
            if (job.Task.TotalBytes == total) return;
            job.Task.TotalBytes = total;
        }
        RaiseChanged();
    }

    void ReportProgress(Job job, long bytes, bool force)
    {
        long now = Environment.TickCount64;
        bool raise;
        lock (_gate)
        {
            job.Task.TransferredBytes = bytes;
            long interval = Math.Max(job.Task.Options.ProgressIntervalMilliseconds, 1);
            raise = force || bytes - job.LastReportedBytes >= ProgressBytesStep || now - job.LastReportedTick >= interval;
            if (raise)
            {
                job.LastReportedBytes = bytes;
                job.LastReportedTick = now;
            }
        }
        if (raise) RaiseChanged();
    }

    void Finish(Job job, TransferStatus status, string? error)
    {
        TransferTask snapshot;
        lock (_gate)
        {
            job.Task.Status = status;
            job.Task.Error = error;
            job.Cancellation?.Dispose();
            job.Cancellation = null;
            _running = Math.Max(_running - 1, 0);
            snapshot = job.Task.Clone();
        }
        RaiseChanged();
        TaskFinished?.Invoke(snapshot);
        Schedule();
    }

    static string UniqueRemotePath(ITransferChannel channel, string remotePath, CancellationToken token)
    {
        int slash = remotePath.LastIndexOf('/');
        string directory = slash >= 0 ? remotePath[..(slash + 1)] : "";
        string name = slash >= 0 ? remotePath[(slash + 1)..] : remotePath;
        string stem = name, extension = "";
        int dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            stem = name[..dot];
            extension = name[dot..];
        }
        for (int index = 1; index < 10000; index++)
        {
            string candidate = directory + stem + " (" + index.ToString(CultureInfo.InvariantCulture) + ")" + extension;
            if (channel.GetRemoteLength(candidate, token) is null) return candidate;
        }
        throw new IOException("找不到可用的远端文件名：" + remotePath);
    }

    static string UniqueLocalPath(string localPath)
    {
        string? directory = Path.GetDirectoryName(localPath);
        string name = Path.GetFileName(localPath);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int index = 1; index < 10000; index++)
        {
            string candidate = Path.Combine(directory ?? "", stem + " (" + index.ToString(CultureInfo.InvariantCulture) + ")" + extension);
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException("找不到可用的本地文件名：" + localPath);
    }

    static string Describe(Exception error) => error switch
    {
        FileNotFoundException => error.Message,
        DirectoryNotFoundException => error.Message,
        UnauthorizedAccessException => "没有权限：" + error.Message,
        _ => error.Message.Length > 0 ? error.Message : error.GetType().Name,
    };

    void RaiseChanged() => Changed?.Invoke();

    /// <summary>关掉队列：正在传的取消，排队中的标成已取消；不等待后台线程收尾。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var cancelled = new List<TransferTask>();
        var running = new List<CancellationTokenSource>();
        lock (_gate)
        {
            foreach (Job job in _jobs)
            {
                if (job.Task.Status == TransferStatus.Queued)
                {
                    job.Task.Status = TransferStatus.Cancelled;
                    job.Task.Error = null;
                    cancelled.Add(job.Task.Clone());
                }
                else if (job.Task.Status == TransferStatus.Running && job.Cancellation is { } cts)
                {
                    running.Add(cts);
                }
            }
        }
        try { _shutdown.Cancel(); }
        catch (ObjectDisposedException) { }
        foreach (CancellationTokenSource cts in running)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        foreach (TransferTask task in cancelled) TaskFinished?.Invoke(task);
        RaiseChanged();
    }
}