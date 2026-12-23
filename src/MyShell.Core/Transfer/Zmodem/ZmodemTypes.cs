namespace MyShell.Core.Transfer.Zmodem;

/// <summary>接收文件时本机已有同名文件怎么办：覆盖、跳过还是改名保存。</summary>
public enum ZmodemExistingFilePolicy
{
    /// <summary>覆盖已有文件。</summary>
    Overwrite,
    /// <summary>跳过这个文件（通知发送方 ZSKIP）。</summary>
    Skip,
    /// <summary>在文件名后面加 .0、.1… 另存一份。</summary>
    Rename,
}

/// <summary>传输进度（在后台线程上回调）。</summary>
/// <param name="Sending">为真表示本机在发送，为假表示本机在接收。</param>
/// <param name="FileName">正在传的文件名。</param>
/// <param name="BytesDone">这个文件已经传了多少字节。</param>
/// <param name="TotalBytes">这个文件总共多少字节（未知时为 0）。</param>
public readonly record struct ZmodemProgress(bool Sending, string FileName, long BytesDone, long TotalBytes);

/// <summary>接收（远端运行 sz 时本机收）的选项。</summary>
public sealed class ZmodemReceiveOptions
{
    /// <summary>本机已有同名文件时的处理方式，默认改名保存。</summary>
    public ZmodemExistingFilePolicy ExistingFilePolicy { get; set; } = ZmodemExistingFilePolicy.Rename;

    /// <summary>握手时等一帧的时间。</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>传输数据时等下一段数据的时间。</summary>
    public TimeSpan DataTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>单个数据子包的最大长度。</summary>
    public int BlockSize { get; set; } = ZmodemConstants.DefaultBlockSize;
}

/// <summary>发送（本机发 sz，远端运行 rz 接收）的选项。</summary>
public sealed class ZmodemSendOptions
{
    /// <summary>先发给远端的启动接收命令（默认 "rz" 加回车）；留空表示远端已经手动启动了接收。</summary>
    public string RemoteReceiveCommand { get; set; } = "rz\r";

    /// <summary>握手时等一帧的时间。</summary>
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>传输数据时等下一段数据的时间。</summary>
    public TimeSpan DataTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>每个数据子包读取／发送的最大字节数。</summary>
    public int BlockSize { get; set; } = ZmodemConstants.DefaultBlockSize;
}

/// <summary>一次 ZMODEM 传输的结果。</summary>
public sealed class ZmodemSessionResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string Message { get; init; } = "";

    /// <summary>接收时是本机保存的文件路径；发送时是发出去的文件路径。</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>实际传输的字节数。</summary>
    public long BytesTransferred { get; init; }

    public static ZmodemSessionResult Failed(string message) => new() { Success = false, Message = message };

    public static ZmodemSessionResult CancelledResult() => new() { Success = false, Cancelled = true, Message = "已取消 ZMODEM 传输" };
}