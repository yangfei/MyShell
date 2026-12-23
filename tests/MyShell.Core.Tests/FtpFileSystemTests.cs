using FluentFTP;
using MyShell.Core.Files;
using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

/// <summary>FTP / FTPS 远端文件系统：FluentFTP 配置（加密方式、被动模式、超时）和目录列表映射（不连网络）。</summary>
public sealed class FtpFileSystemTests
{
    [Fact]
    public void 配置_FTP不加密_FTPS按端口显式或隐式加密_超时按秒换算毫秒()
    {
        FtpConfig plain = FtpFileSystem.CreateConfig(secure: false, port: 21, timeoutSeconds: 15);
        Assert.Equal(FtpEncryptionMode.None, plain.EncryptionMode);
        Assert.False(plain.DataConnectionEncryption);
        Assert.Equal(FtpDataConnectionType.AutoPassive, plain.DataConnectionType);
        Assert.Equal(15000, plain.ConnectTimeout);
        Assert.Equal(15000, plain.ReadTimeout);
        Assert.Equal(15000, plain.WriteTimeout);
        Assert.Equal(15000, plain.DataConnectionConnectTimeout);
        Assert.Equal(15000, plain.DataConnectionReadTimeout);
        Assert.Equal(15000, plain.DataConnectionWriteTimeout);
        Assert.False(plain.ValidateAnyCertificate);

        FtpConfig explicitTls = FtpFileSystem.CreateConfig(secure: true, port: 21, timeoutSeconds: 5);
        Assert.Equal(FtpEncryptionMode.Explicit, explicitTls.EncryptionMode);
        Assert.True(explicitTls.DataConnectionEncryption);
        Assert.True(explicitTls.ValidateAnyCertificate);
        Assert.Equal(5000, explicitTls.ConnectTimeout);

        FtpConfig implicitTls = FtpFileSystem.CreateConfig(secure: true, port: 990, timeoutSeconds: 5);
        Assert.Equal(FtpEncryptionMode.Implicit, implicitTls.EncryptionMode);
        Assert.True(implicitTls.DataConnectionEncryption);
        Assert.True(implicitTls.ValidateAnyCertificate);

        // 超时最少 1 秒
        Assert.Equal(1000, FtpFileSystem.CreateConfig(false, 21, 0).ConnectTimeout);
    }

    [Fact]
    public void 按会话条目建FTP或FTPS文件系统_路径按远端斜杠路径规整()
    {
        var ftpEntry = new SessionEntry { Name = "FTP", Protocol = SessionProtocol.Ftp, Host = "ftp.example.com", Port = 21, UserName = "u", ConnectTimeoutSeconds = 7 };
        using FtpFileSystem ftp = FtpFileSystem.FromSession(ftpEntry, "pw");
        Assert.Equal('/', ftp.Separator);
        Assert.Equal(StringComparison.Ordinal, ftp.PathComparison);
        Assert.True(ftp.SupportsPermissions);
        Assert.Equal("/docs/a.txt", ftp.Normalize("/docs/./a.txt"));
        Assert.Equal("/docs", ftp.Parent("/docs/子目录"));
        Assert.Null(ftp.Parent("/"));
        Assert.Equal("/docs/子目录", ftp.Combine("/docs", "子目录"));
        Assert.Null(ftp.TransferChannel); // 还没连接

        var ftpsEntry = new SessionEntry { Name = "FTPS", Protocol = SessionProtocol.Ftps, Host = "ftp.example.com", Port = 990, UserName = "u" };
        using FtpFileSystem ftps = FtpFileSystem.FromSession(ftpsEntry, "pw");
        Assert.True(ftps.SupportsPermissions);
    }

    [Fact]
    public void 列表映射_区分文件夹文件链接_跳过当前目录和上级目录()
    {
        var modified = new DateTime(2026, 1, 2, 3, 4, 5);
        var items = new[]
        {
            new FtpListItem("file0.txt", 16, FtpObjectType.File, modified),
            new FtpListItem("docs", 0, FtpObjectType.Directory, default),
            new FtpListItem("shortcut", 0, FtpObjectType.Link, default),
            new FtpListItem(".", 0, FtpObjectType.Directory, default),
            new FtpListItem("..", 0, FtpObjectType.Directory, default),
            new FtpListItem("", 0, FtpObjectType.File, default),
        };
        IReadOnlyList<FileSystemEntry> entries = FtpFileSystem.MapListing(items, "/data");
        Assert.Equal(["file0.txt", "docs", "shortcut"], entries.Select(entry => entry.Name));

        FileSystemEntry file = entries[0];
        Assert.False(file.IsDirectory);
        Assert.False(file.IsSymbolicLink);
        Assert.Equal(FileEntryKind.File, file.Kind);
        Assert.Equal(16, file.Size);
        Assert.Equal("/data/file0.txt", file.FullPath);
        Assert.Equal(DateTime.SpecifyKind(modified, DateTimeKind.Utc), file.ModifiedUtc);

        FileSystemEntry directory = entries[1];
        Assert.True(directory.IsDirectory);
        Assert.Equal(FileEntryKind.Directory, directory.Kind);
        Assert.Equal("/data/docs", directory.FullPath);
        Assert.Equal(0, directory.Size);
        Assert.Null(directory.ModifiedUtc);

        FileSystemEntry link = entries[2];
        Assert.True(link.IsSymbolicLink);
        Assert.Equal(FileEntryKind.SymbolicLink, link.Kind);
        Assert.Equal("/data/shortcut", link.FullPath);
    }
}