using FluentFTP;
using MyShell.Core.Files;

namespace MyShell.Core.Transfer;

/// <summary>FTP / FTPS 的传输通道：把传输引擎的文件操作落到 FluentFTP 的 FtpClient 上。</summary>
public sealed class FtpTransferChannel : ITransferChannel
{
    readonly FtpClient _client;

    public FtpTransferChannel(FtpClient client) => _client = client ?? throw new ArgumentNullException(nameof(client));

    public long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long size = _client.GetFileSize(PosixPath.Normalize(remotePath), -1);
        return size >= 0 ? size : null;
    }

    public void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalized = PosixPath.Normalize(remotePath);
        if (_client.FileExists(normalized)) _client.DeleteFile(normalized);
    }

    public void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _client.Rename(PosixPath.Normalize(oldPath), PosixPath.Normalize(newPath));
    }

    /// <summary>从 <paramref name="offset"/> 开始读（FluentFTP 用 REST 命令定位）。</summary>
    public Stream OpenRemoteRead(string remotePath, long offset) =>
        _client.OpenRead(PosixPath.Normalize(remotePath), FtpDataType.Binary, offset, true);

    public Stream OpenRemoteWrite(string remotePath, long offset)
    {
        string normalized = PosixPath.Normalize(remotePath);
        // offset 为 0：STOR 覆盖；大于 0：APPE 追加到已有文件末尾（引擎保证续传位置就是远端已有大小）
        return offset == 0
            ? _client.OpenWrite(normalized, FtpDataType.Binary, false)
            : _client.OpenAppend(normalized, FtpDataType.Binary, false);
    }
}