namespace MyShell.Core.Transfer;

/// <summary>
/// 传输引擎用的远端文件通道。引擎只认这个接口（查长度、删除、改名、打开读写流），不依赖具体协议；
/// 现在的实现是文件传输协议（SFTP）的 <see cref="SftpTransferChannel"/>。
/// 所有方法都在传输引擎的后台线程上调用，可以阻塞；<paramref name="cancellationToken"/> 要尽量及时响应。
/// </summary>
public interface ITransferChannel
{
    /// <summary>远端文件的大小；文件不存在时返回空。</summary>
    long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default);

    /// <summary>删除远端文件；文件不存在时什么也不做。</summary>
    void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default);

    /// <summary>把远端文件改名。</summary>
    void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default);

    /// <summary>打开远端文件读；<paramref name="offset"/> 是开始读的位置（断点续传用）。</summary>
    Stream OpenRemoteRead(string remotePath, long offset);

    /// <summary>
    /// 打开远端文件写：<paramref name="offset"/> 为 0 时新建或清空，大于 0 时从那个位置接着写（断点续传用）。
    /// </summary>
    Stream OpenRemoteWrite(string remotePath, long offset);
}