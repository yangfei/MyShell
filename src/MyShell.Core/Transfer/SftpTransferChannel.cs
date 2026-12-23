using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace MyShell.Core.Transfer;

/// <summary>文件传输协议（SFTP）通道：把传输引擎的文件操作落到 SftpClient 上。</summary>
public sealed class SftpTransferChannel : ITransferChannel
{
    readonly SftpClient _client;

    public SftpTransferChannel(SftpClient client) => _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>远端文件的大小；不存在时返回空（用 GetAttributes 查，找不到算不存在）。</summary>
    public long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            SftpFileAttributes attributes = _client.GetAttributes(remotePath);
            return attributes.Size;
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    public void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { _client.DeleteFile(remotePath); }
        catch (SftpPathNotFoundException) { }
    }

    public void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _client.RenameFile(oldPath, newPath);
    }

    public Stream OpenRemoteRead(string remotePath, long offset)
    {
        SftpFileStream stream = _client.Open(remotePath, FileMode.Open, FileAccess.Read);
        try
        {
            if (offset > 0)
            {
                if (stream.CanSeek)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                }
                else
                {
                    // 流不支持定位（例如服务端对打开后的文件不回答状态查询）：把前面的字节读掉，从续传位置开始交给调用方
                    byte[] discard = new byte[(int)Math.Min(offset, 64 * 1024)];
                    long remaining = offset;
                    while (remaining > 0)
                    {
                        int read = stream.Read(discard, 0, (int)Math.Min(remaining, discard.Length));
                        if (read <= 0) throw new EndOfStreamException("远端文件比要续传的位置短：" + remotePath);
                        remaining -= read;
                    }
                }
            }
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public Stream OpenRemoteWrite(string remotePath, long offset)
    {
        // offset 为 0：新建或清空
        if (offset == 0) return _client.Open(remotePath, FileMode.Create, FileAccess.Write);
        // 续传：能定位的流直接定位到续传位置；定位不了就用追加模式写到文件末尾
        SftpFileStream stream = _client.Open(remotePath, FileMode.Open, FileAccess.Write);
        if (stream.CanSeek)
        {
            try
            {
                stream.Seek(offset, SeekOrigin.Begin);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        stream.Dispose();
        return _client.Open(remotePath, FileMode.Append, FileAccess.Write);
    }
}