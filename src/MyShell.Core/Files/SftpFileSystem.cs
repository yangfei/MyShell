using MyShell.Core.Ssh;
using MyShell.Core.Transfer;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace MyShell.Core.Files;

/// <summary>
/// 远端文件系统：用一条已经连上的安全外壳协议连接开文件传输通道（<see cref="SshConnection.OpenSftp"/>，优先共用同一条连接，不重新握手认证），
/// 用文件传输协议列目录、区分文件夹 / 文件 / 符号链接。
/// </summary>
public sealed class SftpFileSystem : IFileSystem, ITransferChannelProvider
{
    readonly SshConnection _connection;
    readonly object _gate = new();
    SftpClient? _client;
    string? _workingDirectory;

    public SftpFileSystem(SshConnection connection) => _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public char Separator => '/';

    public StringComparison PathComparison => StringComparison.Ordinal;

    /// <summary>文件传输协议可以读取和修改 POSIX 权限。</summary>
    public bool SupportsPermissions => true;

    SftpClient Client => Volatile.Read(ref _client) ?? throw new InvalidOperationException("文件传输通道还没有打开。");

    /// <summary>传输引擎用的通道（与列目录共用同一个远端文件传输客户端）；通道还没打开或已经关闭时为空。</summary>
    public ITransferChannel? TransferChannel =>
        Volatile.Read(ref _client) is { } client ? new SftpTransferChannel(client) : null;

    /// <summary>第一次用到时在后台打开文件传输通道；终端连接已经断开时抛异常。</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _client) is not null) return;
        await Task.Run(() =>
        {
            lock (_gate)
            {
                if (_client is not null) return;
                if (!_connection.IsConnected) throw new InvalidOperationException("终端连接已经断开，不能再打开文件传输。");
                _client = _connection.OpenSftp();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>远端起始目录：文件传输客户端的工作目录（规整后）；取不到时是根目录 <c>/</c>。</summary>
    public async Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        SftpClient client = Client;
        try
        {
            string working = await Task.Run(() => client.WorkingDirectory, cancellationToken).ConfigureAwait(false);
            string normalized = Normalize(working);
            _workingDirectory = normalized;
            return normalized;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        return "/";
    }

    public string Normalize(string path) => NormalizePath(path, _workingDirectory);

    /// <summary>
    /// 把远端路径规整成从根开始的写法：反斜杠换成斜杠，去掉 <c>.</c> 和多余的斜杠，处理 <c>..</c>，
    /// 开头的 <c>~</c> 换成工作目录；空路径是 <c>/</c>。
    /// </summary>
    public static string NormalizePath(string? path, string? workingDirectory = null) => PosixPath.Normalize(path, workingDirectory);

    public string? Parent(string path) => ParentPath(path, _workingDirectory);

    /// <summary>远端路径的上级目录；已经在根目录时返回空。</summary>
    public static string? ParentPath(string? path, string? workingDirectory = null) => PosixPath.Parent(path, workingDirectory);

    public string Combine(string directory, string name) => CombinePath(directory, name, _workingDirectory);

    /// <summary>把远端目录和里面的名称拼成完整路径。</summary>
    public static string CombinePath(string? directory, string name, string? workingDirectory = null) => PosixPath.Combine(directory, name, workingDirectory);

    /// <summary>用文件传输协议列目录（<see cref="SftpClient.ListDirectory(string)"/>）；跳过 <c>.</c> 和 <c>..</c>。</summary>
    public async Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        SftpClient client = Client;
        return await Task.Run<IReadOnlyList<FileSystemEntry>>(() =>
        {
            var result = new List<FileSystemEntry>();
            foreach (ISftpFile file in client.ListDirectory(normalized))
            {
                if (file.Name is "." or "..") continue;
                long size = file.IsDirectory ? 0 : file.Length;
                DateTime? modified = null;
                try { modified = file.LastWriteTimeUtc; }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                result.Add(new FileSystemEntry(file.Name, Combine(normalized, file.Name), file.IsDirectory, file.IsSymbolicLink, size, modified));
            }
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>查一个远端路径的属性；不存在时返回空。</summary>
    public async Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        SftpClient client = Client;
        return await Task.Run<FileSystemEntry?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SftpFileAttributes attributes = client.GetAttributes(normalized);
                bool isDirectory = attributes.IsDirectory;
                DateTime? modified = null;
                try { modified = attributes.LastWriteTimeUtc; }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                string name = PosixPath.NameOf(normalized);
                return new FileSystemEntry(name.Length > 0 ? name : "/", normalized, isDirectory, attributes.IsSymbolicLink,
                    isDirectory ? 0 : attributes.Size, modified);
            }
            catch (Renci.SshNet.Common.SftpPathNotFoundException)
            {
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        SftpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            client.CreateDirectory(normalized);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        SftpClient client = Client;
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
        SftpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            client.RenameFile(from, to);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Stream OpenRead(string path) => Client.Open(Normalize(path), FileMode.Open, FileAccess.Read);

    public Stream OpenWrite(string path) => Client.Open(Normalize(path), FileMode.Create, FileAccess.Write);

    /// <summary>读取远端文件的 POSIX 权限位（9 个 rwx 位加 setuid / setgid / sticky）。</summary>
    public async Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        SftpClient client = Client;
        return await Task.Run<int?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return PermissionsFromAttributes(client.GetAttributes(normalized));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>修改远端文件的权限；<paramref name="mode"/> 是 POSIX 权限位（例如 0o755）。</summary>
    public async Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken).ConfigureAwait(false);
        string normalized = Normalize(path);
        short wire = (short)UnixMode.ToChmodDigits(mode);
        SftpClient client = Client;
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            client.ChangePermissions(normalized, wire);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把文件属性里的权限标志合成为 POSIX 权限位（0x000..0xFFF）。</summary>
    public static int PermissionsFromAttributes(SftpFileAttributes attributes)
    {
        int mode = 0;
        if (attributes.OwnerCanRead) mode |= 0x100;     // 0400
        if (attributes.OwnerCanWrite) mode |= 0x80;     // 0200
        if (attributes.OwnerCanExecute) mode |= 0x40;   // 0100
        if (attributes.GroupCanRead) mode |= 0x20;      // 040
        if (attributes.GroupCanWrite) mode |= 0x10;     // 020
        if (attributes.GroupCanExecute) mode |= 0x8;    // 010
        if (attributes.OthersCanRead) mode |= 0x4;      // 04
        if (attributes.OthersCanWrite) mode |= 0x2;     // 02
        if (attributes.OthersCanExecute) mode |= 0x1;   // 01
        if (attributes.IsUIDBitSet) mode |= 0x800;      // 04000
        if (attributes.IsGroupIDBitSet) mode |= 0x400;  // 02000
        if (attributes.IsStickyBitSet) mode |= 0x200;   // 01000
        return mode;
    }

    /// <summary>断开文件传输通道但保留文件系统对象，下次使用时重新打开通道（共用连接时不影响终端）。</summary>
    public void CloseConnection() => Dispose();

    /// <summary>关掉文件传输通道（共用连接时只关自己的子系统通道，终端那条连接不受影响）。</summary>
    public void Dispose()
    {
        SftpClient? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
        }
        try { client?.Dispose(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}