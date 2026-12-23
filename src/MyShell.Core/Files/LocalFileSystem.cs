namespace MyShell.Core.Files;

/// <summary>本地磁盘上的文件系统：起始目录是当前用户的主目录，路径按操作系统的规则规整。</summary>
public sealed class LocalFileSystem : IFileSystem
{
    public char Separator => Path.DirectorySeparatorChar;

    public StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>本地磁盘不提供 POSIX 权限编辑（Windows 上也没有对应的权限位）。</summary>
    public bool SupportsPermissions => false;

    public Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default) => Task.FromResult(DefaultDirectory());

    /// <summary>本地起始目录：当前用户的主目录；取不到时用当前盘的根目录，再取不到就用当前目录。</summary>
    public static string DefaultDirectory()
    {
        foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Personal })
        {
            string path = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) return Path.GetFullPath(path);
        }
        string? root = Path.GetPathRoot(Environment.CurrentDirectory);
        return !string.IsNullOrEmpty(root) && Directory.Exists(root) ? root! : Environment.CurrentDirectory;
    }

    /// <summary>把输入的路径规整成绝对路径：去掉两头的空白和引号、展开 <c>~</c>、给只有盘符的路径补上分隔符。</summary>
    public string Normalize(string path)
    {
        string text = (path ?? "").Trim().Trim('"');
        if (text.Length == 0) return DefaultDirectory();
        if (text == "~" || text.StartsWith("~\\", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal))
        {
            string home = DefaultDirectory();
            text = text.Length == 1 ? home : Path.Combine(home, text[2..]);
        }
        if (text.Length == 2 && char.IsAsciiLetter(text[0]) && text[1] == ':') text += Path.DirectorySeparatorChar;
        return Path.GetFullPath(text);
    }

    /// <summary>上级目录；已经在盘符根目录时返回空。</summary>
    public string? Parent(string path)
    {
        string normalized = Normalize(path);
        DirectoryInfo? parent = Directory.GetParent(normalized);
        return parent?.FullName;
    }

    public string Combine(string directory, string name) => Path.Combine(Normalize(directory), name);

    /// <summary>列出文件夹里的内容；文件夹不存在或没权限时抛出异常，由调用方（导航状态）记下来给界面显示。</summary>
    public async Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        string normalized = Normalize(path);
        return await Task.Run<IReadOnlyList<FileSystemEntry>>(() =>
        {
            var directory = new DirectoryInfo(normalized);
            if (!directory.Exists) throw new DirectoryNotFoundException("找不到文件夹「" + normalized + "」");
            var result = new List<FileSystemEntry>();
            foreach (FileSystemInfo info in directory.EnumerateFileSystemInfos())
            {
                bool isDirectory = info is DirectoryInfo;
                bool isLink = false;
                try { isLink = info.LinkTarget is not null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                long size = 0;
                if (!isDirectory && info is FileInfo file)
                {
                    try { size = file.Length; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                DateTime? modified = null;
                try { modified = info.LastWriteTimeUtc; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                result.Add(new FileSystemEntry(info.Name, info.FullName, isDirectory, isLink, size, modified));
            }
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>查一个本地文件或文件夹的属性；不存在时返回空。</summary>
    public Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalized = Normalize(path);
        FileSystemInfo? info = null;
        if (Directory.Exists(normalized)) info = new DirectoryInfo(normalized);
        else if (File.Exists(normalized)) info = new FileInfo(normalized);
        if (info is null) return Task.FromResult<FileSystemEntry?>(null);
        bool isDirectory = info is DirectoryInfo;
        bool isLink = false;
        try { isLink = info.LinkTarget is not null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        long size = 0;
        if (!isDirectory && info is FileInfo file)
        {
            try { size = file.Length; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        DateTime? modified = null;
        try { modified = info.LastWriteTimeUtc; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return Task.FromResult<FileSystemEntry?>(new FileSystemEntry(info.Name, info.FullName, isDirectory, isLink, size, modified));
    }

    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Normalize(path));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalized = Normalize(path);
        if (directory) Directory.Delete(normalized, recursive: true);
        else File.Delete(normalized);
        return Task.CompletedTask;
    }

    public Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string from = Normalize(path);
        string to = Normalize(newPath);
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
        return Task.CompletedTask;
    }

    public Stream OpenRead(string path) => new FileStream(Normalize(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    public Stream OpenWrite(string path) => new FileStream(Normalize(path), FileMode.Create, FileAccess.Write, FileShare.Read);

    public Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<int?>(null);

    public Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("本地文件系统不支持修改权限。"));

    public void Dispose()
    {
    }
}