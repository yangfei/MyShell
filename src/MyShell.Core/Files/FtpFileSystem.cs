using FluentFTP;
using MyShell.Core.Sessions;
using MyShell.Core.Transfer;

namespace MyShell.Core.Files;

/// <summary>
/// FTP / FTPS 远端文件系统：用 FluentFTP（<see cref="FtpClient"/>）连接服务器。
/// 列目录、查属性、建目录、删除、改名、读写流都走 FluentFTP；权限用 SITE CHMOD（服务器不支持时会报错）。
/// FTPS 在 990 端口用隐式加密（Implicit），其它端口用显式加密（Explicit，AUTH TLS）；不校验服务器证书，自签名证书也能连。
/// </summary>
public sealed class FtpFileSystem : IFileSystem, ITransferChannelProvider
{
    readonly string _host, _userName, _password;
    readonly int _port, _timeoutSeconds;
    readonly bool _secure;
    readonly object _gate = new();
    FtpClient? _client;
    string? _workingDirectory;

    public FtpFileSystem(string host, int port, string userName, string password, bool secure, int timeoutSeconds = 20)
    {
        _host = (host ?? "").Trim();
        _port = port;
        _userName = userName ?? "";
        _password = password ?? "";
        _secure = secure;
        _timeoutSeconds = Math.Max(timeoutSeconds, 1);
    }

    /// <summary>按会话条目建 FTP / FTPS 远端文件系统；<paramref name="password"/> 是解密后的登录密码。</summary>
    public static FtpFileSystem FromSession(SessionEntry entry, string password) =>
        new(entry.Host, entry.Port, entry.UserName, password, entry.Protocol == SessionProtocol.Ftps, entry.ConnectTimeoutSeconds);

    /// <summary>做一份 FluentFTP 的配置：加密方式、被动模式、超时、忽略自签名证书。</summary>
    public static FtpConfig CreateConfig(bool secure, int port, int timeoutSeconds)
    {
        int timeout = Math.Max(timeoutSeconds, 1) * 1000;
        var config = new FtpConfig
        {
            EncryptionMode = secure
                ? (port == 990 ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit)
                : FtpEncryptionMode.None,
            DataConnectionType = FtpDataConnectionType.AutoPassive,
            DataConnectionEncryption = secure,
            ConnectTimeout = timeout,
            ReadTimeout = timeout,
            WriteTimeout = timeout,
            DataConnectionConnectTimeout = timeout,
            DataConnectionReadTimeout = timeout,
            DataConnectionWriteTimeout = timeout,
            ValidateAnyCertificate = secure,
        };
        return config;
    }

    public char Separator => '/';

    public StringComparison PathComparison => StringComparison.Ordinal;

    /// <summary>FTP / FTPS 支持通过 SITE CHMOD 读取和修改权限（服务器没装 CHMOD 扩展时会报错）。</summary>
    public bool SupportsPermissions => true;

    FtpClient Client
    {
        get
        {
            lock (_gate)
            {
                if (_client is null) _client = ConnectCore();
                return _client;
            }
        }
    }

    FtpClient ConnectCore()
    {
        if (_host.Length == 0) throw new InvalidOperationException("FTP 主机不能是空的。");
        var client = new FtpClient(_host, _userName, _password, _port, CreateConfig(_secure, _port, _timeoutSeconds));
        try
        {
            client.Connect();
            return client;
        }
        catch
        {
            try { client.Dispose(); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            throw;
        }
    }

    /// <summary>第一次用到时在后台连接 FTP 服务器。</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _client) is not null) return;
        await Task.Run(() => { _ = Client; }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>远端起始目录：服务器的工作目录（规整后）；取不到时是根目录 <c>/</c>。</summary>
    public async Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        FtpClient client = Client;
        try
        {
            string? working = await Task.Run(() => client.GetWorkingDirectory(), cancellationToken).ConfigureAwait(false);
            string normalized = Normalize(working ?? "/");
            _workingDirectory = normalized;
            return normalized;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        return "/";
    }

    /// <summary>传输引擎用的通道；还没连接时为空。</summary>
    public ITransferChannel? TransferChannel => Volatile.Read(ref _client) is { } client ? new FtpTransferChannel(client) : null;

    public string Normalize(string path) => PosixPath.Normalize(path, _workingDirectory);

    public string? Parent(string path) => PosixPath.Parent(path, _workingDirectory);

    public string Combine(string directory, string name) => PosixPath.Combine(directory, name, _workingDirectory);

    /// <summary>列目录（FluentFTP 的 GetListing）；跳过 <c>.</c> 和 <c>..</c>。</summary>
    public async Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        FtpClient client = Client;
        return await Task.Run<IReadOnlyList<FileSystemEntry>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return MapListing(client.GetListing(normalized), normalized);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把 FluentFTP 的目录列表换成文件浏览器的条目（区分文件夹 / 文件 / 符号链接）。</summary>
    public static IReadOnlyList<FileSystemEntry> MapListing(IEnumerable<FtpListItem> items, string directory)
    {
        var result = new List<FileSystemEntry>();
        foreach (FtpListItem item in items)
        {
            string name = item.Name ?? "";
            if (name.Length == 0 || name is "." or "..") continue;
            bool isDirectory = item.Type == FtpObjectType.Directory;
            bool isLink = item.Type == FtpObjectType.Link;
            long size = isDirectory ? 0 : Math.Max(item.Size, 0);
            result.Add(new FileSystemEntry(name, PosixPath.Combine(directory, name), isDirectory, isLink, size, ModifiedOf(item.Modified)));
        }
        return result;
    }

    static DateTime? ModifiedOf(DateTime modified) =>
        modified == default || modified.Year < 1900 ? null : DateTime.SpecifyKind(modified, DateTimeKind.Utc);

    /// <summary>查一个远端路径的属性；不存在时返回空。</summary>
    public async Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        FtpClient client = Client;
        return await Task.Run<FileSystemEntry?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            FtpListItem? item = client.GetObjectInfo(normalized, dateModified: true);
            if (item is null) return null;
            string name = item.Name.Length > 0 ? item.Name : PosixPath.NameOf(normalized);
            bool isDirectory = item.Type == FtpObjectType.Directory;
            bool isLink = item.Type == FtpObjectType.Link;
            return new FileSystemEntry(name, normalized, isDirectory, isLink,
                isDirectory ? 0 : Math.Max(item.Size, 0), ModifiedOf(item.Modified));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        FtpClient client = Client;
        bool created = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return client.CreateDirectory(normalized);
        }, cancellationToken).ConfigureAwait(false);
        if (!created) throw new IOException("创建文件夹失败：" + normalized);
    }

    public async Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        FtpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directory) client.DeleteDirectory(normalized);
            else client.DeleteFile(normalized);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string from = Normalize(path);
        string to = Normalize(newPath);
        FtpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            client.Rename(from, to);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Stream OpenRead(string path) => Client.OpenRead(Normalize(path), FtpDataType.Binary, 0, true);

    public Stream OpenWrite(string path) => Client.OpenWrite(Normalize(path), FtpDataType.Binary, false);

    /// <summary>用 SITE CHMOD 的状态（CHMOD 数字）查权限；读不到时返回空。</summary>
    public async Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        FtpClient client = Client;
        return await Task.Run<int?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            int chmod = client.GetChmod(normalized);
            return chmod > 0 ? UnixMode.FromChmodDigits(chmod) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>用 SITE CHMOD 修改权限；<paramref name="mode"/> 是 POSIX 权限位（例如 0o755）。</summary>
    public async Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        int chmod = UnixMode.ToChmodDigits(mode);
        FtpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            client.SetFilePermissions(normalized, chmod);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>断开 FTP 连接但保留文件系统对象，下次使用时重新连接。</summary>
    public void CloseConnection() => Dispose();

    public void Dispose()
    {
        FtpClient? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
        }
        if (client is null) return;
        try { if (client.IsConnected) client.Disconnect(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { client.Dispose(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}