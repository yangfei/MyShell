using MyShell.App.Files;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.App.Tests;

/// <summary>文件标签（Xftp 双栏文件浏览器）：入口、标签模型、面板导航状态、标签关闭、双栏界面状态。</summary>
public sealed class FileTransferTests
{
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
        public bool Disposed { get; private set; }

        public event Action<ITerminalConnectionHost>? Changed { add { } remove { } }

        public Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0) => Task.FromResult(State);
        public void Reconnect() { }
        public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0) { }
        public void Disconnect() { }
        public void Dispose() => Disposed = true;
    }

    static WorkspaceStore CreateWorkspace(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "myshell-files-app-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
        return new WorkspaceStore(paths);
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void 新建文件传输命令_没有终端标签时给出提示_窗口菜单有这一项()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var windowMenu = MenuBar.CreateMenuTree(workspace).First(menu => menu.Header.StartsWith("窗口", StringComparison.Ordinal));
            Assert.Contains(windowMenu.Items, node => node is MenuAction action
                && action.CommandId == ShellCommands.NewFileTransfer && action.Header == "新建文件传输(F)");

            Assert.True(workspace.RunCommand(ShellCommands.NewFileTransfer));
            Assert.Null(workspace.OpenFileTransfer());
            Assert.Contains("没有打开的终端标签", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.Empty(workspace.Tabs.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 会话管理器打开FTP会话_没有密码时提示_有密码时用FluentFTP打开文件标签_SSH照常打开终端标签()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var ftp = new SessionEntry { Name = "Xftp 会话", Protocol = SessionProtocol.Ftp, Host = "127.0.0.1", Port = 21, UserName = "u" };
            Assert.Null(workspace.OpenEntry(ftp));
            Assert.Contains("还没有保存密码", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.Empty(workspace.Tabs.Value);

            var ftps = new SessionEntry { Name = "Xftp 安全会话", Protocol = SessionProtocol.Ftps, Host = "127.0.0.1", Port = 990, UserName = "u" };
            Assert.Null(workspace.OpenEntry(ftps));
            Assert.Contains("还没有保存密码", workspace.Notice.Value);

            // 保存了密码的 FTP 会话：打开文件标签，远端后端是 FluentFTP 实现（没有对应的终端标签）
            ftp.Password = workspace.Protector.Protect("pw");
            WorkspaceTab? ftpTab = workspace.OpenEntry(ftp);
            Assert.NotNull(ftpTab);
            Assert.Equal(TabKind.Files, ftpTab!.Kind);
            Assert.Null(ftpTab.SourceTab);
            Assert.Equal("Xftp 会话 - 文件传输", ftpTab.Title.Value);
            Assert.IsType<FtpFileSystem>(ftpTab.FilesState?.Remote.FileSystem);
            workspace.CloseTab(ftpTab.Id);
            Assert.Empty(workspace.Tabs.Value);

            var ssh = new SessionEntry { Name = "SSH 会话", Protocol = SessionProtocol.Ssh, Host = "127.0.0.1", Port = 22, UserName = "u" };
            WorkspaceTab? opened = workspace.OpenEntry(ssh);
            Assert.NotNull(opened);
            Assert.Equal(TabKind.Terminal, opened!.Kind);
            Assert.Single(workspace.Tabs.Value);
            opened.Connection?.Dispose();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 文件标签工厂_标题带会话名与文件传输_来源指向终端标签且不算另一个活动会话()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "演示会话", Host = "127.0.0.1", Port = 22, UserName = "tester" };
            var host = new FakeTerminalHost(entry);
            var source = WorkspaceTab.Terminal(entry, host);
            using var files = new FilesTabState(workspace, null, null, new LocalFileSystem(), new LocalFileSystem());
            var filesTab = WorkspaceTab.Files(source, files);

            Assert.Equal(TabKind.Files, filesTab.Kind);
            Assert.Equal(WorkspaceTab.FileTabTitle("演示会话"), filesTab.Title.Value);
            Assert.Equal("演示会话 - 文件传输", filesTab.Title.Value);
            Assert.Equal("演示会话", filesTab.SessionName.Value);
            Assert.Equal(entry, filesTab.Entry);
            Assert.Same(source, filesTab.SourceTab);
            Assert.Equal(ConnectionState.Idle, filesTab.State.Value);   // 还没读目录前不算已连接
            Assert.Null(filesTab.Connection);

            workspace.Tabs.Value = [source, filesTab];
            workspace.ActiveIndex.Value = 1;
            // 终端标签算一个会话，文件标签复用它的连接、不算第二个
            Assert.Equal(1, workspace.ActiveSessionCount);
            Assert.True(workspace.IsRunning(entry));
            Assert.NotNull(workspace.ActiveTab);
            Assert.Equal(TabKind.Files, workspace.ActiveTab!.Kind);

            // 关掉终端标签时，复用它的连接的文件标签一起关掉，文件状态被释放
            workspace.CloseTab(source.Id);
            Assert.Empty(workspace.Tabs.Value);
            Assert.Equal(-1, workspace.ActiveIndex.Value);
            Assert.True(files.IsDisposed);
            Assert.Null(filesTab.FilesState);
            Assert.True(host.Disposed);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 文件面板导航_初始化_选中_双击进入_后退_刷新与错误()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "本地");
            string subDirectory = Path.Combine(localRoot, "子目录");
            Directory.CreateDirectory(subDirectory);
            File.WriteAllText(Path.Combine(localRoot, "file0.txt"), "0");
            File.WriteAllText(Path.Combine(localRoot, "file1.txt"), "11");

            var pane = new FilePaneState(workspace, new LocalFileSystem(), localRoot);
            int changes = 0;
            pane.Changed += () => changes++;
            await pane.InitializeAsync(ct);
            Assert.Equal(Path.GetFullPath(localRoot), pane.Navigator.CurrentPath);
            Assert.Equal(Path.GetFullPath(localRoot), pane.InputPath);
            Assert.Equal(["子目录", "file0.txt", "file1.txt"], pane.Navigator.Entries.Select(entry => entry.Name));
            Assert.False(pane.IsLoading);
            Assert.Null(pane.Navigator.Error);
            Assert.True(changes > 0);

            // 单击选中
            pane.Select("file0.txt");
            Assert.Equal("file0.txt", pane.SelectedName);
            Assert.Equal("file0.txt", pane.SelectedEntry?.Name);
            Assert.True(changes > 0);

            // 双击文件夹进入：选中清掉，路径输入框跟着新路径
            FileSystemEntry directory = pane.Navigator.Entries.First(entry => entry.Name == "子目录");
            await pane.OpenAsync(directory, ct);
            Assert.Equal(Path.GetFullPath(subDirectory), pane.Navigator.CurrentPath);
            Assert.Equal(Path.GetFullPath(subDirectory), pane.InputPath);
            Assert.Null(pane.SelectedName);
            Assert.Empty(pane.Navigator.Entries);

            // 后退回到原来的目录
            Assert.True(await pane.GoBackAsync(ct));
            Assert.Equal(Path.GetFullPath(localRoot), pane.Navigator.CurrentPath);
            Assert.True(pane.Navigator.CanGoForward);
            Assert.Equal(3, pane.Navigator.Entries.Count);

            // 刷新保留选中（文件还在）
            pane.Select("file0.txt");
            Assert.True(await pane.RefreshAsync(ct));
            Assert.Equal("file0.txt", pane.SelectedName);
            Assert.Equal(3, pane.Navigator.Entries.Count);

            // 打开不存在的目录：输入框保留用户输入，列表和当前目录不变，错误显示出来
            string missing = Path.Combine(localRoot, "没有这个目录");
            Assert.False(await pane.NavigateAsync(missing, ct));
            Assert.Equal(missing, pane.InputPath);
            Assert.Equal(Path.GetFullPath(localRoot), pane.Navigator.CurrentPath);
            Assert.Equal(3, pane.Navigator.Entries.Count);
            Assert.Contains("找不到文件夹", pane.Navigator.Error);
            Assert.Equal("file0.txt", pane.SelectedName);

            // 再跳到正确的目录：错误清掉，选中清掉
            Assert.True(await pane.NavigateAsync(localRoot, ct));
            Assert.Null(pane.Navigator.Error);
            Assert.Null(pane.SelectedName);
            Assert.Equal(Path.GetFullPath(localRoot), pane.InputPath);
            pane.Dispose();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 双栏文件状态_两边各自初始化_版本号随变化递增_释放后不再变化()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "本地");
            string remoteRoot = Path.Combine(root, "远端");
            string remoteSub = Path.Combine(remoteRoot, "子目录");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteSub);
            File.WriteAllText(Path.Combine(localRoot, "a.txt"), "a");
            File.WriteAllText(Path.Combine(remoteRoot, "file0.txt"), "0");

            var state = new FilesTabState(workspace, localRoot, remoteRoot, new LocalFileSystem(), new LocalFileSystem());
            Assert.Equal(0, state.Revision.Value);
            await state.InitializeAsync();
            Assert.Equal(Path.GetFullPath(localRoot), state.Local.Navigator.CurrentPath);
            Assert.Equal(Path.GetFullPath(remoteRoot), state.Remote.Navigator.CurrentPath);
            Assert.Equal(["子目录", "file0.txt"], state.Remote.Navigator.Entries.Select(entry => entry.Name));
            Assert.True(state.Revision.Value > 0);

            // 远端栏进入子目录、再后退：版本号跟着涨
            int before = state.Revision.Value;
            await state.Remote.OpenAsync(state.Remote.Navigator.Entries.First(entry => entry.Name == "子目录"), ct);
            Assert.Equal(Path.GetFullPath(remoteSub), state.Remote.Navigator.CurrentPath);
            Assert.True(state.Revision.Value > before);
            before = state.Revision.Value;
            Assert.True(await state.Remote.GoBackAsync(ct));
            Assert.Equal(Path.GetFullPath(remoteRoot), state.Remote.Navigator.CurrentPath);
            Assert.True(state.Revision.Value > before);

            // 释放后导航不再变状态
            state.Dispose();
            Assert.True(state.IsDisposed);
            int final = state.Revision.Value;
            Assert.False(await state.Remote.GoBackAsync(ct));
            Assert.Equal(final, state.Revision.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 文件列表里的大小与修改时间格式()
    {
        Assert.Equal("0 B", FilePaneView.FormatSize(0));
        Assert.Equal("1023 B", FilePaneView.FormatSize(1023));
        Assert.Equal("1 KB", FilePaneView.FormatSize(1024));
        Assert.Equal("1.5 KB", FilePaneView.FormatSize(1536));
        Assert.Equal("1 MB", FilePaneView.FormatSize(1024 * 1024));
        Assert.Equal("2 GB", FilePaneView.FormatSize(2L * 1024 * 1024 * 1024));
        Assert.Equal("", FilePaneView.FormatSize(-1));

        var utc = new DateTime(2026, 12, 23, 1, 30, 0, DateTimeKind.Utc);
        Assert.Equal(utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), FilePaneView.FormatTime(utc));
        Assert.Equal("—", FilePaneView.FormatTime(null));
    }
}