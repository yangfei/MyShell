namespace MyShell.Core.Files;

/// <summary>
/// 文件浏览器用的一个文件系统：本地磁盘（<see cref="LocalFileSystem"/>）或远端的文件传输后端
/// （安全外壳协议的文件传输 <see cref="SftpFileSystem"/>、FTP / FTPS 的 <see cref="FtpFileSystem"/>）。
/// 路径怎么规整、怎么拼、上级目录是谁，都由各自实现决定（本地用反斜杠和盘符，远端用斜杠和根目录）。
/// 除 <see cref="OpenRead"/>、<see cref="OpenWrite"/> 外都可能做网络读写，可以在后台线程上调用。
/// </summary>
public interface IFileSystem : IDisposable
{
    /// <summary>路径分隔符。</summary>
    char Separator { get; }

    /// <summary>比较两个路径时用的大小写规则（Windows 本地路径不分大小写，远端路径区分大小写）。</summary>
    StringComparison PathComparison { get; }

    /// <summary>能不能读取和修改权限（远端 SFTP / FTP 支持，本地磁盘不支持）。</summary>
    bool SupportsPermissions { get; }

    /// <summary>用之前先准备好通道（远端在这里连上服务器；本地直接返回）。</summary>
    Task PrepareAsync(CancellationToken cancellationToken = default);

    /// <summary>默认的起始目录：本地是用户主目录，远端是文件传输客户端的工作目录（取不到时是 <c>/</c>）。</summary>
    Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default);

    /// <summary>把用户输入的路径规整成绝对路径（空路径给默认起始目录）。</summary>
    string Normalize(string path);

    /// <summary>上级目录；已经是根目录时返回空。</summary>
    string? Parent(string path);

    /// <summary>把目录和里面的名称拼成完整路径。</summary>
    string Combine(string directory, string name);

    /// <summary>列出目录里的内容（不含 <c>.</c> 与 <c>..</c>）。</summary>
    Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>查一个路径的属性（文件夹 / 文件 / 符号链接、大小、修改时间）；不存在时返回空。</summary>
    Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>新建文件夹。</summary>
    Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>删除文件或文件夹。</summary>
    Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default);

    /// <summary>改名或移动（远端是同一个文件系统内的改名）。</summary>
    Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default);

    /// <summary>打开文件读（调用方负责释放流；远端读写请在后台线程上做）。</summary>
    Stream OpenRead(string path);

    /// <summary>打开文件写（新建或清空；调用方负责释放流）。</summary>
    Stream OpenWrite(string path);

    /// <summary>读取权限（POSIX 权限位，例如 0o755）；文件系统不支持或读不到时返回空。</summary>
    Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>修改权限（POSIX 权限位，例如 0o755）。</summary>
    Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default);
}