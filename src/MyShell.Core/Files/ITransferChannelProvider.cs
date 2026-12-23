using MyShell.Core.Transfer;

namespace MyShell.Core.Files;

/// <summary>能给出文件传输通道的文件系统（远端的文件系统实现它；本地磁盘没有传输通道）。</summary>
public interface ITransferChannelProvider
{
    /// <summary>文件传输通道；通道还没打开（或已经关闭）时为空。</summary>
    ITransferChannel? TransferChannel { get; }
}