using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.Core.Transfer;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.App.Tests;

/// <summary>文件标签里的传输队列与上传下载操作：队列状态更新、提示条、失败重试、清空已完成，以及本地 / 远端面板的路径配合。</summary>
public sealed class TransferQueueTests
{
    /// <summary>把本地目录当作“远端”的假文件系统，供没网络的单元测试用。</summary>
    sealed class FakeRemoteFileSystem : IFileSystem, ITransferChannelProvider
    {
        readonly string _root;
        readonly Dictionary<string, int> _permissions = new(StringComparer.Ordinal);
        public int ChangePermissionCalls { get; private set; }

        public FakeRemoteFileSystem(string root) => _root = root;

        public ITransferChannel TransferChannel => new FakeChannel(this);

        public char Separator => '/';
        public StringComparison PathComparison => StringComparison.Ordinal;
        public bool SupportsPermissions => true;

        public Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string> GetInitialPathAsync(CancellationToken cancellationToken = default) => Task.FromResult("/");

        public string Normalize(string path) => SftpFileSystem.NormalizePath(path);

        public string? Parent(string path) => SftpFileSystem.ParentPath(path);

        public string Combine(string directory, string name) => SftpFileSystem.CombinePath(directory, name);

        public Task<IReadOnlyList<FileSystemEntry>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string normalized = Normalize(path);
            string local = ToLocal(normalized);
            if (!Directory.Exists(local))
                return Task.FromException<IReadOnlyList<FileSystemEntry>>(new DirectoryNotFoundException("找不到文件夹「" + normalized + "」"));
            var entries = new List<FileSystemEntry>();
            foreach (FileSystemInfo info in new DirectoryInfo(local).EnumerateFileSystemInfos())
            {
                bool isDirectory = info is DirectoryInfo;
                long size = isDirectory ? 0 : ((FileInfo)info).Length;
                entries.Add(new FileSystemEntry(info.Name, Combine(normalized, info.Name), isDirectory, false, size, info.LastWriteTimeUtc));
            }
            return Task.FromResult<IReadOnlyList<FileSystemEntry>>(entries);
        }

        public string ToLocal(string remotePath)
        {
            string relative = Normalize(remotePath).TrimStart('/');
            return relative.Length == 0 ? _root : Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        public Task<FileSystemEntry?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string normalized = Normalize(path);
            string local = ToLocal(normalized);
            if (Directory.Exists(local))
                return Task.FromResult<FileSystemEntry?>(new FileSystemEntry(PosixPath.NameOf(normalized), normalized, true, false, 0, Directory.GetLastWriteTimeUtc(local)));
            if (File.Exists(local))
                return Task.FromResult<FileSystemEntry?>(new FileSystemEntry(PosixPath.NameOf(normalized), normalized, false, false, new FileInfo(local).Length, File.GetLastWriteTimeUtc(local)));
            return Task.FromResult<FileSystemEntry?>(null);
        }

        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(ToLocal(Normalize(path)));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, bool directory, CancellationToken cancellationToken = default)
        {
            string local = ToLocal(Normalize(path));
            if (directory) Directory.Delete(local, recursive: true);
            else File.Delete(local);
            return Task.CompletedTask;
        }

        public Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default)
        {
            string from = ToLocal(Normalize(path));
            string to = ToLocal(Normalize(newPath));
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
            return Task.CompletedTask;
        }

        public Stream OpenRead(string path) => new FileStream(ToLocal(Normalize(path)), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        public Stream OpenWrite(string path)
        {
            string local = ToLocal(Normalize(path));
            string? directory = Path.GetDirectoryName(local);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            return new FileStream(local, FileMode.Create, FileAccess.Write, FileShare.Read);
        }

        public Task<int?> GetPermissionsAsync(string path, CancellationToken cancellationToken = default)
        {
            string normalized = Normalize(path);
            lock (_permissions) return Task.FromResult<int?>(_permissions.TryGetValue(normalized, out int mode) ? mode : 0x1A4); // 0644
        }

        public Task ChangePermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
        {
            string normalized = Normalize(path);
            lock (_permissions) _permissions[normalized] = mode;
            ChangePermissionCalls++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    sealed class FakeChannel : ITransferChannel
    {
        readonly FakeRemoteFileSystem _fileSystem;
        public int FailNextOpenWrites;

        public FakeChannel(FakeRemoteFileSystem fileSystem) => _fileSystem = fileSystem;

        public long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string local = _fileSystem.ToLocal(remotePath);
            return File.Exists(local) ? new FileInfo(local).Length : null;
        }

        public void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string local = _fileSystem.ToLocal(remotePath);
            if (File.Exists(local)) File.Delete(local);
        }

        public void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(_fileSystem.ToLocal(oldPath), _fileSystem.ToLocal(newPath), overwrite: true);
        }

        public Stream OpenRemoteRead(string remotePath, long offset)
        {
            var stream = new FileStream(_fileSystem.ToLocal(remotePath), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (offset > 0) stream.Seek(offset, SeekOrigin.Begin);
            return stream;
        }

        public Stream OpenRemoteWrite(string remotePath, long offset)
        {
            if (FailNextOpenWrites > 0)
            {
                FailNextOpenWrites--;
                throw new IOException("模拟失败");
            }
            string local = _fileSystem.ToLocal(remotePath);
            string? directory = Path.GetDirectoryName(local);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var stream = offset == 0
                ? new FileStream(local, FileMode.Create, FileAccess.Write, FileShare.None)
                : new FileStream(local, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            if (offset > 0)
            {
                stream.SetLength(offset);
                stream.Seek(offset, SeekOrigin.Begin);
            }
            return stream;
        }
    }

    sealed class CaptureSender : ITerminalSender
    {
        public readonly List<byte> Bytes = [];

        public void Send(ReadOnlySpan<byte> data)
        {
            foreach (byte value in data) Bytes.Add(value);
        }

        public void Resize(int columns, int rows, int widthPixels, int heightPixels)
        {
        }

        public string Text => System.Text.Encoding.UTF8.GetString([.. Bytes]);
    }

    sealed class FakeTerminalHost : ITerminalConnectionHost
    {
        public FakeTerminalHost(SessionEntry entry)
        {
            Entry = entry;
            Session = new TerminalSession(new TerminalOptions { Cols = 80, Rows = 24, Scrollback = 100 });
        }

        public SessionEntry Entry { get; }
        public TerminalSession Session { get; }
        public ConnectionState State => ConnectionState.Connected;
        public string? Message => null;
        public SshConnection? Connection => null;

        public event Action<ITerminalConnectionHost>? Changed { add { } remove { } }

        public Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0) => Task.FromResult(State);
        public void Reconnect() { }
        public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0) { }
        public void Disconnect() { }
        public void Dispose() { }
    }

    static WorkspaceStore CreateWorkspace(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "myshell-transfer-app-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
        return new WorkspaceStore(paths);
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken, int milliseconds = 5000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("等条件成立超时");
            await Task.Delay(10, cancellationToken);
        }
    }

    [Fact]
    public async Task 文件标签_上传选中文件_下载选中文件_经传输队列完成并刷新列表与提示()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            File.WriteAllText(Path.Combine(localRoot, "报告.txt"), "文件标签上传下载内容", new System.Text.UTF8Encoding(false));

            var state = new FilesTabState(workspace, localRoot, "/", new LocalFileSystem(), new FakeRemoteFileSystem(remoteRoot));
            await state.InitializeAsync();
            Assert.Equal(["报告.txt"], state.Local.Navigator.Entries.Select(entry => entry.Name));
            Assert.Empty(state.Remote.Navigator.Entries);
            Assert.NotNull(state.TransferChannel);

            // 没选中文件时：按钮不可用，点了只给提示
            Assert.False(state.CanUpload);
            Assert.Null(await state.UploadSelectedAsync(ct));
            Assert.Contains("先在本地一栏选中一个文件", workspace.Notice.Value);

            // 选中本地文件：可以上传；把队列面板先收起来，入队后应当自动展开
            state.Local.Select("报告.txt");
            Assert.True(state.CanUpload);
            state.Transfer.Expanded.Value = false;
            var uploaded = new TaskCompletionSource<TransferTask>(TaskCreationOptions.RunContinuationsAsynchronously);
            state.Transfer.Finished += task => { if (task.Direction == TransferDirection.Upload) uploaded.TrySetResult(task); };
            string? uploadId = await state.UploadSelectedAsync(ct);
            Assert.NotNull(uploadId);
            Assert.True(state.Transfer.Expanded.Value);
            TransferTask uploadTask = await uploaded.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(TransferStatus.Done, uploadTask.Status);
            Assert.Equal("报告.txt", uploadTask.FileName);
            Assert.Equal("/报告.txt", uploadTask.RemotePath);
            Assert.Equal("文件标签上传下载内容", File.ReadAllText(Path.Combine(remoteRoot, "报告.txt")));
            Assert.Contains("传输完成：报告.txt", workspace.Notice.Value);
            Assert.Contains(state.Transfer.Tasks.Value, task => task.Id == uploadId && task.Status == TransferStatus.Done);
            // 上传完成后远端一栏自动刷新，出现新文件
            await WaitUntilAsync(() => state.Remote.Navigator.Entries.Any(entry => entry.Name == "报告.txt"), ct);

            // 删掉本地文件并刷新，选中远端文件下载
            File.Delete(Path.Combine(localRoot, "报告.txt"));
            await state.Local.RefreshAsync(ct);
            Assert.Empty(state.Local.Navigator.Entries);
            state.Remote.Select("报告.txt");
            Assert.True(state.CanDownload);
            var downloaded = new TaskCompletionSource<TransferTask>(TaskCreationOptions.RunContinuationsAsynchronously);
            state.Transfer.Finished += task => { if (task.Direction == TransferDirection.Download) downloaded.TrySetResult(task); };
            string? downloadId = await state.DownloadSelectedAsync(ct);
            Assert.NotNull(downloadId);
            TransferTask downloadTask = await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(TransferStatus.Done, downloadTask.Status);
            Assert.Equal("报告.txt", downloadTask.FileName);
            Assert.Equal(Path.GetFullPath(Path.Combine(localRoot, "报告.txt")), Path.GetFullPath(downloadTask.LocalPath));
            Assert.Equal("文件标签上传下载内容", File.ReadAllText(Path.Combine(localRoot, "报告.txt")));
            await WaitUntilAsync(() => state.Local.Navigator.Entries.Any(entry => entry.Name == "报告.txt"), ct);

            Assert.Equal(2, state.Transfer.Tasks.Value.Count);
            Assert.Equal(2, state.Transfer.ClearFinished());
            Assert.Empty(state.Transfer.Tasks.Value);
            state.Dispose();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 传输队列状态_失败提示并重试成功_清空已完成()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            string localFile = Path.Combine(localRoot, "a.txt");
            File.WriteAllText(localFile, "队列内容");
            var remote = new FakeRemoteFileSystem(remoteRoot);
            var channel = (FakeChannel)remote.TransferChannel;
            channel.FailNextOpenWrites = 1;

            using var queue = new TransferQueueState(workspace);
            Assert.True(queue.Expanded.Value);
            Assert.Empty(queue.Tasks.Value);
            Assert.False(queue.Cancel("不存在"));

            var failed = new TaskCompletionSource<TransferTask>(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = new TaskCompletionSource<TransferTask>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Finished += task =>
            {
                if (task.Status == TransferStatus.Failed) failed.TrySetResult(task);
                else if (task.Status == TransferStatus.Done) done.TrySetResult(task);
            };
            string id = queue.EnqueueUpload(channel, localFile, "/a.txt");
            TransferTask failedTask = await failed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(id, failedTask.Id);
            Assert.Contains("模拟失败", failedTask.Error);
            Assert.Contains("传输失败：a.txt", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.Contains(queue.Tasks.Value, task => task.Id == id && task.Status == TransferStatus.Failed);

            Assert.True(queue.Retry(id));
            TransferTask doneTask = await done.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(TransferStatus.Done, doneTask.Status);
            Assert.Null(doneTask.Error);
            Assert.Equal("队列内容", File.ReadAllText(Path.Combine(remoteRoot, "a.txt")));
            Assert.Contains("传输完成：a.txt", workspace.Notice.Value);
            Assert.False(workspace.NoticeIsError.Value);
            Assert.Contains(queue.Tasks.Value, task => task.Id == id && task.Status == TransferStatus.Done);

            Assert.Equal(1, queue.ClearFinished());
            Assert.Empty(queue.Tasks.Value);
            Assert.Equal(0, queue.ClearFinished());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 目录书签_添加重复忽略_删除_保存到bookmarks文件并能重新读出()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            Bookmark? remote = workspace.AddBookmark(BookmarkSide.Remote, "/docs");
            Assert.NotNull(remote);
            Assert.Equal("docs", remote!.Name);
            Assert.Equal(BookmarkSide.Remote, remote.Side);
            Assert.Single(workspace.Bookmarks.Value);
            // 同一个目录再加一次：返回原来的书签，不重复
            Bookmark? again = workspace.AddBookmark(BookmarkSide.Remote, "/docs");
            Assert.Same(remote, again);
            Assert.Single(workspace.Bookmarks.Value);

            string localPath = Path.Combine(root, "本地目录");
            Bookmark? local = workspace.AddBookmark(BookmarkSide.Local, localPath);
            Assert.NotNull(local);
            Assert.Equal("本地目录", local!.Name);
            Assert.Equal(2, workspace.Bookmarks.Value.Count);
            Assert.True(File.Exists(workspace.Paths.Bookmarks));
            string saved = File.ReadAllText(workspace.Paths.Bookmarks);
            Assert.Contains("/docs", saved);
            Assert.Contains("\"side\": \"remote\"", saved);

            // 重新建一个工作区能读出已经保存的书签
            var reloaded = new WorkspaceStore(new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local")));
            Assert.Equal(2, reloaded.Bookmarks.Value.Count);
            Assert.Contains(reloaded.Bookmarks.Value, bookmark => bookmark.Side == BookmarkSide.Remote && bookmark.Path == "/docs");

            Assert.True(workspace.RemoveBookmark(BookmarkSide.Remote, "/docs"));
            Assert.False(workspace.RemoveBookmark(BookmarkSide.Remote, "/docs"));
            Bookmark remaining = Assert.Single(workspace.Bookmarks.Value);
            Assert.Equal(localPath, remaining.Path);
            List<Bookmark> fromDisk = new BookmarkStore(workspace.Paths.Bookmarks).Load();
            Assert.Equal(localPath, Assert.Single(fromDisk).Path);
            Assert.Null(workspace.AddBookmark(BookmarkSide.Remote, "   "));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 权限对话框_取消不改权限_确定后改权限并提示()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            File.WriteAllText(Path.Combine(remoteRoot, "a.txt"), "内容");
            var remote = new FakeRemoteFileSystem(remoteRoot);
            using var state = new FilesTabState(workspace, localRoot, "/", new LocalFileSystem(), remote);
            await state.InitializeAsync();
            FileSystemEntry entry = state.Remote.Navigator.Entries.Single(item => item.Name == "a.txt");

            // 打开对话框后点取消：权限不变
            Task cancelled = state.EditPermissionsAsync(entry);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is PermissionsDialog, ct);
            var cancelDialog = (PermissionsDialog)workspace.Dialogs.Current.Peek()!;
            Assert.Equal("/a.txt", cancelDialog.Path);
            Assert.Equal(0x1A4, cancelDialog.Mode); // 0644
            cancelDialog.Cancel();
            await cancelled.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(0, remote.ChangePermissionCalls);

            // 再打开、提交 0750：写入文件系统并提示
            Task edited = state.EditPermissionsAsync(entry);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is PermissionsDialog, ct);
            var editDialog = (PermissionsDialog)workspace.Dialogs.Current.Peek()!;
            editDialog.Submit(Convert.ToInt32("750", 8));
            await edited.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(1, remote.ChangePermissionCalls);
            Assert.Equal(Convert.ToInt32("750", 8), await remote.GetPermissionsAsync("/a.txt", ct));
            Assert.Contains("已修改权限：a.txt → 0750", workspace.Notice.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 用记事本编辑_下载到临时目录_修改后上传回远端()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        string? tempPath = null;
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            File.WriteAllText(Path.Combine(remoteRoot, "note.txt"), "原始内容");
            var remote = new FakeRemoteFileSystem(remoteRoot);
            using var state = new FilesTabState(workspace, localRoot, "/", new LocalFileSystem(), remote);
            await state.InitializeAsync();
            FileSystemEntry entry = state.Remote.Navigator.Entries.Single(item => item.Name == "note.txt");

            // 没有读过就没有待上传的临时副本
            Assert.False(state.HasEditedCopy(entry));
            await state.UploadEditedAsync(entry);
            Assert.Contains("还没有用「用记事本编辑」打开过这个文件", workspace.Notice.Value);

            // 下载到临时目录
            tempPath = await state.DownloadForEditAsync(entry);
            Assert.NotNull(tempPath);
            Assert.True(File.Exists(tempPath!));
            Assert.Equal("原始内容", File.ReadAllText(tempPath!));
            Assert.True(state.HasEditedCopy(entry));

            // 模拟编辑器改了内容，再上传回去
            File.WriteAllText(tempPath!, "修改后的内容");
            await state.UploadEditedAsync(entry);
            Assert.Equal("修改后的内容", File.ReadAllText(Path.Combine(remoteRoot, "note.txt")));
            Assert.Contains("已上传修改后的文件：note.txt", workspace.Notice.Value);
            await WaitUntilAsync(() => state.Remote.Navigator.Entries.Any(item => item.Name == "note.txt"), ct);
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    string? directory = Path.GetDirectoryName(tempPath);
                    if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 在终端中打开_向复用的终端标签发送cd命令_没有对应终端时提示()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            var entry = new SessionEntry { Name = "会话", Protocol = SessionProtocol.Ssh, Host = "127.0.0.1", Port = 22, UserName = "tester" };
            var host = new FakeTerminalHost(entry);
            var sender = new CaptureSender();
            host.Session.Sender = sender;
            WorkspaceTab source = WorkspaceTab.Terminal(entry, host);

            using var state = new FilesTabState(workspace, localRoot, "/", new LocalFileSystem(), new FakeRemoteFileSystem(remoteRoot));
            await state.InitializeAsync();
            // 没有对应终端：只提示，不发命令
            state.OpenInTerminal("/docs");
            Assert.Contains("没有对应的终端会话", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.Equal("", sender.Text);

            // 有复用的终端标签：发送 cd '路径' 加回车（路径里的单引号按 shell 规则转义）
            state.SourceTab = source;
            state.OpenInTerminal("/docs/子 目录");
            Assert.Equal("cd '/docs/子 目录'\r", sender.Text);
            Assert.Contains("cd '/docs/子 目录'", workspace.Notice.Value);

            sender.Bytes.Clear();
            state.OpenInTerminal("/it's");
            Assert.Equal("cd '/it'\\''s'\r", sender.Text);
            // 终端最后一行不是命令提示符（看起来正在运行程序）：只切焦点，不盲发按键
            sender.Bytes.Clear();
            host.Session.Feed(System.Text.Encoding.UTF8.GetBytes("\x1b[2J\x1b[Hstill running"));
            state.OpenInTerminal("/docs");
            Assert.Equal("", sender.Text);
            Assert.Contains("没有发送", workspace.Notice.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }
}