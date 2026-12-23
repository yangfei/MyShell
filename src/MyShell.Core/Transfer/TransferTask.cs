namespace MyShell.Core.Transfer;

/// <summary>传输方向。</summary>
public enum TransferDirection
{
    /// <summary>上传：本地 → 远端。</summary>
    Upload,
    /// <summary>下载：远端 → 本地。</summary>
    Download,
}

/// <summary>传输任务现在处于什么状态。</summary>
public enum TransferStatus
{
    Queued,
    Running,
    Done,
    Failed,
    Cancelled,
}

/// <summary>目标位置已经有同名文件时的处理办法。</summary>
public enum OverwritePolicy
{
    /// <summary>覆盖。</summary>
    Overwrite,
    /// <summary>跳过（不传，直接算完成）。</summary>
    Skip,
    /// <summary>自动改名，例如「文件名 (1).扩展名」。</summary>
    Rename,
}

/// <summary>一次传输的选项。</summary>
public sealed class TransferOptions
{
    /// <summary>目标已存在时怎么办，默认覆盖。</summary>
    public OverwritePolicy Overwrite { get; set; } = OverwritePolicy.Overwrite;

    /// <summary>按已经传过的部分接着传（上传看远端已有大小，下载看本地已有大小）。</summary>
    public bool Resume { get; set; }

    /// <summary>进度上报的最小间隔（毫秒）；不到间隔也要每传 64 KB 报一次。</summary>
    public int ProgressIntervalMilliseconds { get; set; } = 100;

    /// <summary>每次读写多少字节。</summary>
    public int BufferSize { get; set; } = 64 * 1024;

    public TransferOptions Clone() => (TransferOptions)MemberwiseClone();
}

/// <summary>传输队列里的一个任务：要传什么、传了多少、现在什么状态。</summary>
public sealed class TransferTask
{
    public required string Id { get; init; }

    public TransferDirection Direction { get; init; }

    /// <summary>本地文件路径。</summary>
    public string LocalPath { get; set; } = "";

    /// <summary>远端文件路径（改过名之后是实际用的路径）。</summary>
    public string RemotePath { get; set; } = "";

    /// <summary>总共多少字节；还没查出来时是 0。</summary>
    public long TotalBytes { get; set; }

    /// <summary>已经传了多少字节（断点续传时从续传位置开始算）。</summary>
    public long TransferredBytes { get; set; }

    public TransferStatus Status { get; set; } = TransferStatus.Queued;

    /// <summary>失败原因；其它状态为空。</summary>
    public string? Error { get; set; }

    /// <summary>目标已经存在、按「跳过」策略没有传。</summary>
    public bool Skipped { get; set; }

    public TransferOptions Options { get; set; } = new();

    public DateTime EnqueuedAt { get; init; } = DateTime.Now;

    /// <summary>列表里显示的文件名：上传用本地文件名，下载用远端文件名。</summary>
    public string FileName
    {
        get
        {
            if (Direction == TransferDirection.Upload)
            {
                string name = Path.GetFileName(LocalPath);
                return name.Length > 0 ? name : LocalPath;
            }
            int slash = RemotePath.LastIndexOf('/');
            string remoteName = slash >= 0 ? RemotePath[(slash + 1)..] : RemotePath;
            return remoteName.Length > 0 ? remoteName : Path.GetFileName(LocalPath);
        }
    }

    /// <summary>进度（0 到 1）；总量还不知道时是 0，已完成但跳过时也是 0。</summary>
    public double Progress
    {
        get
        {
            if (Skipped) return 0;
            if (TotalBytes <= 0) return Status == TransferStatus.Done ? 1 : 0;
            return Math.Clamp((double)TransferredBytes / TotalBytes, 0, 1);
        }
    }

    /// <summary>复制一份（队列对外的快照，防止读到正在被后台线程改的对象）。</summary>
    public TransferTask Clone() => new()
    {
        Id = Id,
        Direction = Direction,
        LocalPath = LocalPath,
        RemotePath = RemotePath,
        TotalBytes = TotalBytes,
        TransferredBytes = TransferredBytes,
        Status = Status,
        Error = Error,
        Skipped = Skipped,
        Options = Options.Clone(),
        EnqueuedAt = EnqueuedAt,
    };
}