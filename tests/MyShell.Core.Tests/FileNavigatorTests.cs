using MyShell.Core.Files;

namespace MyShell.Core.Tests;

/// <summary>文件浏览器的目录导航：排序、进入目录、后退/前进/上级、出错保留原内容、起始目录回退。</summary>
public sealed class FileNavigatorTests
{
    /// <summary>内存里的假文件系统，只放几个固定目录。</summary>
    sealed class FakeFileSystem : IFileSystem
    {
        readonly Dictionary<string, IReadOnlyList<FileSystemEntry>> _directories = new(StringComparer.Ordinal);
        public string DefaultPath = "/home/tester";
        public int PrepareCount;
        public Exception? PrepareError;

        public char Separator => '/';
        public StringComparison PathComparison => StringComparison.Ordinal;
        public bool SupportsPermissions => false;

        public Task PrepareAsync(CancellationToken cancellationToken = default)
        {
            PrepareCount++;
            return PrepareError is null ? Task.CompletedTask : Task.FromException(PrepareError);
        }

        public Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default) => Task.FromResult(DefaultPath);

        public string Normalize(string path)
        {
            string text = (path ?? "").Trim().Replace('\\', '/');
            if (text.Length == 0) return DefaultPath;
            var parts = new List<string>();
            foreach (string segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".") continue;
                if (segment == "..")
                {
                    if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                parts.Add(segment);
            }
            return "/" + string.Join('/', parts);
        }

        public string? Parent(string path)
        {
            string normalized = Normalize(path);
            if (normalized == "/") return null;
            int slash = normalized.LastIndexOf('/');
            return slash <= 0 ? "/" : normalized[..slash];
        }

        public string Combine(string directory, string name)
        {
            string normalized = Normalize(directory);
            return normalized == "/" ? "/" + name : normalized + "/" + name;
        }

        public Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            if (_directories.TryGetValue(path, out IReadOnlyList<FileSystemEntry>? entries)) return Task.FromResult(entries);
            return Task.FromException<IReadOnlyList<FileSystemEntry>>(new DirectoryNotFoundException("找不到文件夹「" + path + "」"));
        }

        public void Add(string path, params FileSystemEntry[] entries) => _directories[path] = entries;

        public Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<FileSystemEntry?>(null);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Stream OpenRead(string path) => Stream.Null;
        public Stream OpenWrite(string path) => Stream.Null;
        public Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<int?>(null);
        public Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    static FileSystemEntry Dir(string name) => new(name, "/" + name, true, false, 0, null);
    static FileSystemEntry File(string name, long size = 10) => new(name, "/" + name, false, false, size, null);

    static FakeFileSystem SampleTree()
    {
        var fileSystem = new FakeFileSystem();
        fileSystem.Add("/", Dir("zeta"), Dir("etc"), File("readme.txt"), Dir("home"), File("Z.txt"), Dir("alpha"), File("a.txt"));
        fileSystem.Add("/etc", File("hosts", 42), Dir("conf.d"));
        fileSystem.Add("/home", Dir("tester"), Dir("other"));
        fileSystem.Add("/home/tester", File("notes.txt", 7));
        return fileSystem;
    }

    [Fact]
    public void 排序_文件夹在前且按名称排_不区分大小写()
    {
        var entries = new[]
        {
            File("b.txt"), Dir("zeta"), File("A.txt"), new FileSystemEntry("link", "/link", false, true, 0, null),
            Dir("Beta"), Dir("alpha"), File("c.txt"),
        };
        var sorted = FileNavigator.Sort(entries);
        Assert.Equal(["alpha", "Beta", "zeta", "A.txt", "b.txt", "c.txt", "link"], sorted.Select(entry => entry.Name));
        // 文件夹、普通文件、符号链接分得开
        Assert.Equal(FileEntryKind.Directory, sorted[0].Kind);
        Assert.Equal(FileEntryKind.File, sorted[3].Kind);
        Assert.Equal(FileEntryKind.SymbolicLink, sorted[6].Kind);
    }

    [Fact]
    public async Task 进入子目录_上级目录_后退_前进()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(SampleTree());
        Assert.True(await navigator.InitializeAsync(cancellationToken: ct));
        Assert.Equal("/home/tester", navigator.CurrentPath);
        Assert.Equal(["notes.txt"], navigator.Entries.Select(entry => entry.Name));
        Assert.False(navigator.CanGoBack);
        Assert.False(navigator.CanGoForward);
        Assert.True(navigator.CanGoUp);

        // 跳到 /etc：原来的目录进后退历史
        Assert.True(await navigator.NavigateAsync("/etc", ct));
        Assert.Equal("/etc", navigator.CurrentPath);
        Assert.Equal(["conf.d", "hosts"], navigator.Entries.Select(entry => entry.Name));
        Assert.True(navigator.CanGoBack);
        Assert.False(navigator.CanGoForward);

        // 上级目录到 /：记历史；根目录不能再上
        Assert.True(await navigator.UpAsync(ct));
        Assert.Equal("/", navigator.CurrentPath);
        Assert.False(navigator.CanGoUp);
        Assert.False(await navigator.UpAsync(ct));
        Assert.Equal(["alpha", "etc", "home", "zeta"], navigator.Entries.Where(entry => entry.IsDirectory).Select(entry => entry.Name));

        // 后退两次：/etc → /home/tester；前进两次：/etc → /
        Assert.True(await navigator.BackAsync(ct));
        Assert.Equal("/etc", navigator.CurrentPath);
        Assert.True(navigator.CanGoForward);
        Assert.True(await navigator.BackAsync(ct));
        Assert.Equal("/home/tester", navigator.CurrentPath);
        Assert.False(navigator.CanGoBack);
        Assert.True(navigator.CanGoForward);
        Assert.True(await navigator.ForwardAsync(ct));
        Assert.Equal("/etc", navigator.CurrentPath);
        Assert.True(await navigator.ForwardAsync(ct));
        Assert.Equal("/", navigator.CurrentPath);
        Assert.False(navigator.CanGoForward);
        Assert.False(await navigator.ForwardAsync(ct));
    }

    [Fact]
    public async Task 新开一个目录会清空前进历史()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(SampleTree());
        Assert.True(await navigator.InitializeAsync("/etc", ct));
        Assert.True(await navigator.NavigateAsync("/", ct));
        Assert.True(await navigator.BackAsync(ct));
        Assert.True(navigator.CanGoForward);
        Assert.True(await navigator.NavigateAsync("/home", ct));
        Assert.False(navigator.CanGoForward);
        Assert.True(navigator.CanGoBack);
        Assert.Equal("/home", navigator.CurrentPath);
    }

    [Fact]
    public async Task 刷新不产生重复历史()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(SampleTree());
        Assert.True(await navigator.InitializeAsync("/home/tester", ct));
        Assert.True(await navigator.NavigateAsync("/etc", ct));
        Assert.True(await navigator.RefreshAsync(ct));
        Assert.Equal("/etc", navigator.CurrentPath);
        Assert.True(await navigator.BackAsync(ct));
        Assert.Equal("/home/tester", navigator.CurrentPath);
        Assert.False(navigator.CanGoBack);
        Assert.True(await navigator.ForwardAsync(ct));
        Assert.Equal("/etc", navigator.CurrentPath);
    }

    [Fact]
    public async Task 打不开的目录保留原来的列表和历史并给出错误()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(SampleTree());
        Assert.True(await navigator.InitializeAsync("/home/tester", ct));
        string[] before = navigator.Entries.Select(entry => entry.Name).ToArray();

        Assert.False(await navigator.NavigateAsync("/missing", ct));
        Assert.Equal("/home/tester", navigator.CurrentPath);
        Assert.Equal(before, navigator.Entries.Select(entry => entry.Name));
        Assert.Contains("找不到文件夹", navigator.Error);
        Assert.Contains("/missing", navigator.Error);
        Assert.False(navigator.CanGoBack);
        Assert.False(navigator.CanGoForward);

        // 再打开一个正常目录：错误清掉
        Assert.True(await navigator.NavigateAsync("/etc", ct));
        Assert.Null(navigator.Error);
    }

    [Fact]
    public async Task 起始目录打不开时退回默认目录()
    {
        var ct = TestContext.Current.CancellationToken;
        var navigator = new FileNavigator(SampleTree());
        Assert.True(await navigator.InitializeAsync("/no-such-place", ct));
        Assert.Equal("/home/tester", navigator.CurrentPath);
        Assert.Null(navigator.Error);
        Assert.False(navigator.CanGoBack);
    }

    [Fact]
    public async Task 准备通道失败时给出错误说明()
    {
        var ct = TestContext.Current.CancellationToken;
        var fileSystem = SampleTree();
        fileSystem.PrepareError = new UnauthorizedAccessException("拒绝访问");
        var navigator = new FileNavigator(fileSystem);
        Assert.False(await navigator.InitializeAsync(cancellationToken: ct));
        Assert.True(fileSystem.PrepareCount > 0);
        Assert.Contains("没有权限访问", navigator.Error);
        Assert.Contains("拒绝访问", navigator.Error);
        Assert.Equal("", navigator.CurrentPath);
    }
}