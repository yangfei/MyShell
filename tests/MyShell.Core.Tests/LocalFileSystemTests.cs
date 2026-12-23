using MyShell.Core.Files;

namespace MyShell.Core.Tests;

/// <summary>本地文件系统：列目录（区分文件夹 / 文件）、路径规整、上级目录、起始目录、出错交给导航状态显示。</summary>
public sealed class LocalFileSystemTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "myshell-files-" + Guid.NewGuid().ToString("N"));
    readonly LocalFileSystem _fileSystem = new();

    public LocalFileSystemTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "子目录"));
        File.WriteAllText(Path.Combine(_root, "file0.txt"), "测试文件 0");
        File.WriteAllText(Path.Combine(_root, "file1.txt"), "测试文件 1 内容");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task 列目录_区分文件夹和文件并带大小与修改时间()
    {
        var ct = TestContext.Current.CancellationToken;
        IReadOnlyList<FileSystemEntry> entries = await _fileSystem.ListAsync(_root, ct);
        var sorted = FileNavigator.Sort(entries);
        Assert.Equal(["子目录", "file0.txt", "file1.txt"], sorted.Select(entry => entry.Name));
        FileSystemEntry directory = sorted[0];
        Assert.True(directory.IsDirectory);
        Assert.False(directory.IsSymbolicLink);
        Assert.Equal(FileEntryKind.Directory, directory.Kind);
        Assert.Equal(Path.Combine(_root, "子目录"), directory.FullPath);

        FileSystemEntry file0 = sorted[1];
        Assert.False(file0.IsDirectory);
        Assert.Equal(FileEntryKind.File, file0.Kind);
        Assert.Equal(new FileInfo(Path.Combine(_root, "file0.txt")).Length, file0.Size);
        Assert.NotNull(file0.ModifiedUtc);
        Assert.Equal(new FileInfo(Path.Combine(_root, "file1.txt")).Length, sorted[2].Size);
        Assert.True(sorted[2].Size > file0.Size);
    }

    [Fact]
    public void 路径规整_去掉空白引号_展开用户目录_盘符补分隔符()
    {
        string home = LocalFileSystem.DefaultDirectory();
        Assert.True(Directory.Exists(home));
        Assert.Equal(home, _fileSystem.Normalize("~"));
        Assert.Equal(Path.Combine(home, "Documents"), _fileSystem.Normalize("~/Documents"));
        Assert.Equal(Path.GetFullPath(_root), _fileSystem.Normalize("  \"" + _root + "\"  "));
        Assert.Equal(home, _fileSystem.Normalize("   "));
        string root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        Assert.Equal(root, _fileSystem.Normalize(root.Length == 3 ? root[..2] : root));
    }

    [Fact]
    public void 上级目录_到盘符根目录就没有了()
    {
        string parent = Path.GetDirectoryName(_root.TrimEnd(Path.DirectorySeparatorChar))!;
        Assert.Equal(parent, _fileSystem.Parent(_root));
        string driveRoot = Path.GetPathRoot(_root)!;
        Assert.Null(_fileSystem.Parent(driveRoot));
        Assert.Equal(Path.Combine(_root, "子目录"), _fileSystem.Combine(_root, "子目录"));
    }

    [Fact]
    public async Task 不存在的目录抛出异常_导航状态把它显示成错误()
    {
        var ct = TestContext.Current.CancellationToken;
        string missing = Path.Combine(_root, "没有这个目录");
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => _fileSystem.ListAsync(missing, ct));
        var navigator = new FileNavigator(_fileSystem);
        Assert.True(await navigator.InitializeAsync(_root, ct));
        Assert.False(await navigator.NavigateAsync(missing, ct));
        Assert.Equal(Path.GetFullPath(_root), navigator.CurrentPath);
        Assert.Equal(["子目录", "file0.txt", "file1.txt"], navigator.Entries.Select(entry => entry.Name));
        Assert.Contains("找不到文件夹", navigator.Error);
    }

    [Fact]
    public async Task 新方法_查属性_建目录_改名_删除_读写流_权限()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.False(_fileSystem.SupportsPermissions);

        FileSystemEntry? directory = await _fileSystem.GetEntryAsync(_root, ct);
        Assert.NotNull(directory);
        Assert.True(directory!.IsDirectory);
        FileSystemEntry? file = await _fileSystem.GetEntryAsync(Path.Combine(_root, "file0.txt"), ct);
        Assert.NotNull(file);
        Assert.False(file!.IsDirectory);
        Assert.True(file.Size > 0);
        Assert.NotNull(file.ModifiedUtc);
        Assert.Null(await _fileSystem.GetEntryAsync(Path.Combine(_root, "没有这个.txt"), ct));

        string created = Path.Combine(_root, "新目录");
        await _fileSystem.CreateDirectoryAsync(created, ct);
        Assert.True(Directory.Exists(created));
        string renamed = Path.Combine(_root, "改名目录");
        await _fileSystem.RenameAsync(created, renamed, ct);
        Assert.True(Directory.Exists(renamed));
        await _fileSystem.DeleteAsync(renamed, directory: true, ct);
        Assert.False(Directory.Exists(renamed));

        string streamFile = Path.Combine(_root, "stream.txt");
        using (Stream write = _fileSystem.OpenWrite(streamFile))
        {
            byte[] data = System.Text.Encoding.UTF8.GetBytes("流内容");
            write.Write(data);
        }
        using (Stream read = _fileSystem.OpenRead(streamFile))
        {
            using var copy = new MemoryStream();
            read.CopyTo(copy);
            Assert.Equal("流内容", System.Text.Encoding.UTF8.GetString(copy.ToArray()));
        }
        await _fileSystem.DeleteAsync(streamFile, directory: false, ct);
        Assert.False(File.Exists(streamFile));

        Assert.Null(await _fileSystem.GetPermissionsAsync(_root, ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => _fileSystem.ChangePermissionsAsync(_root, Convert.ToInt32("755", 8), ct));
    }

    [Fact]
    public async Task 用本地文件系统走一遍_初始化_双击进入子目录_后退()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(_fileSystem);
        Assert.True(await navigator.InitializeAsync(_root, ct));
        Assert.Equal(Path.GetFullPath(_root), navigator.CurrentPath);
        Assert.True(navigator.CanGoUp);
        Assert.False(navigator.CanGoBack);
        FileSystemEntry directory = navigator.Entries.First(entry => entry.Name == "子目录");
        Assert.True(await navigator.NavigateAsync(_fileSystem.Combine(navigator.CurrentPath, directory.Name), ct));
        Assert.Equal(Path.Combine(Path.GetFullPath(_root), "子目录"), navigator.CurrentPath);
        Assert.Empty(navigator.Entries);
        Assert.True(await navigator.BackAsync(ct));
        Assert.Equal(Path.GetFullPath(_root), navigator.CurrentPath);
        Assert.Equal(3, navigator.Entries.Count);
    }
}