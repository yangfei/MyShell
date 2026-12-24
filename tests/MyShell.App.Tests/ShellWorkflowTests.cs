using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.App.Sessions;
using MyShell.App.Terminals;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Transfer;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.App.Tests;

/// <summary>主窗口的交互规则：标签关闭保护与确认、能力灰显、编码勾选、地址栏按会话名打开、右键与菜单结构。</summary>
public sealed class ShellWorkflowTests
{
    static WorkspaceStore CreateWorkspace(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "myshell-flow-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
        return new WorkspaceStore(paths);
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    sealed class FakeHost : ITerminalConnectionHost
    {
        public FakeHost(SessionEntry entry, ConnectionState state = ConnectionState.Connected)
        {
            Entry = entry;
            State = state;
            Session = new TerminalSession(new TerminalOptions { Cols = 80, Rows = 24, Scrollback = 100 });
        }

        public SessionEntry Entry { get; }
        public TerminalSession Session { get; }
        public ConnectionState State { get; }
        public string? Message => null;
        public MyShell.Core.Ssh.SshConnection? Connection => null;
        public event Action<ITerminalConnectionHost>? Changed { add { } remove { } }
        public Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0) => Task.FromResult(State);
        public void Reconnect() { }
        public void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0) { }
        public void Disconnect() { }
        public void Dispose() { }
    }

    sealed class BlockingChannel : ITransferChannel
    {
        readonly ManualResetEventSlim _gate;
        public BlockingChannel(ManualResetEventSlim gate) => _gate = gate;
        public long? GetRemoteLength(string remotePath, CancellationToken cancellationToken = default) => null;
        public void DeleteRemoteFile(string remotePath, CancellationToken cancellationToken = default) { }
        public void RenameRemoteFile(string oldPath, string newPath, CancellationToken cancellationToken = default) { }
        public Stream OpenRemoteRead(string remotePath, long offset) => Stream.Null;
        public Stream OpenRemoteWrite(string remotePath, long offset)
        {
            _gate.Wait();
            return new MemoryStream();
        }
    }

    static async Task WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds = 5000)
    {
        long deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("等待条件超时");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task 文件页关闭其他选项卡_保留当前文件页和它依赖的来源终端()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localRoot = Path.Combine(root, "local");
            string remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(remoteRoot);
            var entry = new SessionEntry { Name = "甲", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var source = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            var files = new FilesTabState(workspace, localRoot, remoteRoot, new LocalFileSystem(), new LocalFileSystem());
            var fileTab = WorkspaceTab.Files(source, files);
            var otherEntry = new SessionEntry { Name = "乙", Host = "127.0.0.2", Port = 22, UserName = "u" };
            var other = WorkspaceTab.Terminal(otherEntry, new FakeHost(otherEntry));
            workspace.Tabs.Value = [source, fileTab, other];
            workspace.ActiveIndex.Value = 1;

            workspace.CloseOtherTabs(fileTab.Id);
            Assert.Equal([source, fileTab], workspace.Tabs.Value);
            Assert.False(files.IsDisposed);
            Assert.NotNull(source.Connection);
            Assert.Equal(1, workspace.ActiveIndex.Value);

            // 普通关闭文件页不影响来源终端
            workspace.CloseTab(fileTab.Id);
            Assert.Equal([source], workspace.Tabs.Value);
            Assert.True(files.IsDisposed);
            Assert.NotNull(source.Connection);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 关闭来源终端会连带关闭它的文件页()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "甲", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var source = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            var files = new FilesTabState(workspace, root, root, new LocalFileSystem(), new LocalFileSystem());
            var fileTab = WorkspaceTab.Files(source, files);
            workspace.Tabs.Value = [source, fileTab];
            workspace.ActiveIndex.Value = 0;

            workspace.CloseTab(source.Id);
            Assert.Empty(workspace.Tabs.Value);
            Assert.True(files.IsDisposed);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 有进行中传输时关闭来源终端先确认_取消后标签和任务不变_确认后一起关闭()
    {
        var ct = TestContext.Current.CancellationToken;
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            string localFile = Path.Combine(root, "a.txt");
            File.WriteAllText(localFile, "内容");
            var entry = new SessionEntry { Name = "甲", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var source = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            using var gate = new ManualResetEventSlim();
            var files = new FilesTabState(workspace, root, root, new LocalFileSystem(), new LocalFileSystem());
            var fileTab = WorkspaceTab.Files(source, files);
            workspace.Tabs.Value = [source, fileTab];
            workspace.ActiveIndex.Value = 0;

            files.Transfer.EnqueueUpload(new BlockingChannel(gate), localFile, "/blocked.txt");
            await WaitUntilAsync(() => files.Transfer.Tasks.Value.Any(task => task.Status == TransferStatus.Running));

            workspace.CloseTab(source.Id);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is ConfirmDialog);
            var confirm = (ConfirmDialog)workspace.Dialogs.Current.Peek()!;
            Assert.Contains("1 个文件页", confirm.Description);
            Assert.Contains("1 个正在进行", confirm.Description);

            // 取消：标签、目录、传输都还在
            confirm.Submit(false);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is null);
            Assert.Equal([source, fileTab], workspace.Tabs.Value);
            Assert.False(files.IsDisposed);
            Assert.Contains(files.Transfer.Tasks.Value, task => task.Status == TransferStatus.Running);

            // 再关一次并确认：来源终端和依赖它的文件页一起关掉
            workspace.CloseTab(source.Id);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is ConfirmDialog);
            ((ConfirmDialog)workspace.Dialogs.Current.Peek()!).Submit(true);
            await WaitUntilAsync(() => workspace.Dialogs.Current.Peek() is null);
            await WaitUntilAsync(() => workspace.Tabs.Value.Count == 0);
            Assert.Empty(workspace.Tabs.Value);
            Assert.True(files.IsDisposed);
            gate.Set();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 能力灰显_无会话和本地终端不能新建文件传输_独立FTP没有终端()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            Assert.False(workspace.CanNewTerminal);
            Assert.False(workspace.CanNewFileTransfer);

            // 本地终端：能按本地终端再开一个，不能打开文件传输
            workspace.OpenLocalTerminal();
            Assert.True(workspace.CanNewTerminal);
            Assert.False(workspace.CanNewFileTransfer);
            Assert.True(workspace.RunCommand(ShellCommands.NewFileTransfer));
            Assert.True(workspace.NoticeIsError.Value);

            // 独立的 FTP 文件页：没有对应的终端
            var ftp = new SessionEntry { Name = "ftp", Protocol = SessionProtocol.Ftp, Host = "127.0.0.1", Port = 21, UserName = "u" };
            ftp.Password = workspace.Protector.Protect("p");
            var ftpTab = workspace.OpenEntry(ftp);
            Assert.NotNull(ftpTab);
            Assert.False(workspace.CanNewTerminal);
            Assert.True(workspace.RunCommand(ShellCommands.NewTerminal));
            Assert.Contains("没有对应的终端", workspace.Notice.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 标签连接状态决定断开和重连的可用性()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "会话", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var tab = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            workspace.Tabs.Value = [tab];
            workspace.ActiveIndex.Value = 0;

            tab.State.Value = ConnectionState.Connected;
            Assert.True(workspace.CanDisconnect(tab));
            Assert.False(workspace.CanReconnect(tab));

            tab.State.Value = ConnectionState.Connecting;
            Assert.True(workspace.CanDisconnect(tab));
            Assert.False(workspace.CanReconnect(tab));

            tab.State.Value = ConnectionState.Disconnected;
            Assert.False(workspace.CanDisconnect(tab));
            Assert.True(workspace.CanReconnect(tab));

            tab.State.Value = ConnectionState.Failed;
            Assert.False(workspace.CanDisconnect(tab));
            Assert.True(workspace.CanReconnect(tab));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 编码菜单的勾选与当前生效值一致()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "会话", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var tab = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            workspace.Tabs.Value = [tab];
            workspace.ActiveIndex.Value = 0;

            var items = ToolBar.EncodingMenu(workspace);
            Assert.True(items.First(item => item.Header.StartsWith("默认语言")).IsChecked);
            Assert.False(items.First(item => item.Header.StartsWith("其他")).IsChecked);

            tab.Entry.Terminal.Encoding = "gbk";
            items = ToolBar.EncodingMenu(workspace);
            Assert.False(items.First(item => item.Header.StartsWith("默认语言")).IsChecked);
            var other = items.First(item => item.Header.StartsWith("其他"));
            Assert.True(other.IsChecked);
            Assert.True(other.Children!.First(child => child.Header.Contains("GBK")).IsChecked);
            Assert.False(other.Children!.First(child => child.Header.Contains("Big5")).IsChecked);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task 地址栏输入已保存的会话名直接打开该会话_不当作新主机再问用户名()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "probe-cred", Host = "127.0.0.1", Port = 22, UserName = "tester" };
            workspace.Sessions.Save(entry);
            workspace.ReloadCatalog();

            await workspace.ConnectAddressAsync("probe-cred");
            Assert.Null(workspace.Dialogs.Current.Peek());
            Assert.NotNull(workspace.ActiveTab);
            Assert.Equal("probe-cred", workspace.ActiveTab!.Entry.Name);
            Assert.Equal(entry.Id, workspace.ActiveTab.Entry.Id);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 文件页菜单与终端页菜单整组切换_同一层助记字母不重复()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var terminal = MenuBar.CreateMenuTree(workspace);
            Assert.Equal(["文件(F)", "编辑(E)", "查看(V)", "工具(T)", "选项卡(B)", "窗口(W)", "帮助(H)"], terminal.Select(menu => menu.Header));

            workspace.OpenLocalFilesTab();
            var files = MenuBar.CreateMenuTree(workspace);
            Assert.Equal(["文件(F)", "编辑(E)", "查看(V)", "命令(C)", "工具(T)", "窗口(W)", "帮助(H)"], files.Select(menu => menu.Header));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 各处的右键菜单同一层助记字母不重复()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "会话", Host = "127.0.0.1", Port = 22, UserName = "u" };
            var terminal = WorkspaceTab.Terminal(entry, new FakeHost(entry));
            workspace.Tabs.Value = [terminal];
            workspace.ActiveIndex.Value = 0;
            CheckContextMenu(TerminalTab.Menu(workspace, terminal), "终端右键");
            CheckContextMenu(TabItemView.TabMenu(workspace, terminal), "终端标签右键");
            CheckContextMenu(TabBar.TabBarMenu(workspace), "标签栏空白右键");
            CheckContextMenu(ToolBar.ToolBarBlankMenu(workspace), "工具栏空白右键");
            CheckContextMenu(SessionMenus.Session(workspace, entry), "会话右键");
            CheckContextMenu(SessionMenus.Folder(workspace, "分组"), "分组右键");
            CheckContextMenu(SessionMenus.Blank(workspace, ""), "会话树空白右键");

            var filesTab = workspace.OpenLocalFilesTab();
            var files = filesTab.FilesState!;
            var directory = new FileSystemEntry("folder", Path.Combine(root, "folder"), true, false, 0, null);
            var file = new FileSystemEntry("a.txt", Path.Combine(root, "a.txt"), false, false, 1, null);
            CheckContextMenu(TabItemView.TabMenu(workspace, filesTab), "文件标签右键");
            CheckContextMenu(FilePaneView.RowMenu(workspace, files, files.Local, directory, false, FileSide.Local), "本地目录右键");
            CheckContextMenu(FilePaneView.RowMenu(workspace, files, files.Local, file, false, FileSide.Local), "本地文件右键");
            CheckContextMenu(FilePaneView.RowMenu(workspace, files, files.Remote, directory, true, FileSide.Remote), "远端目录右键");
            CheckContextMenu(FilePaneView.RowMenu(workspace, files, files.Remote, file, true, FileSide.Remote), "远端文件右键");
            CheckContextMenu(FilePaneView.BlankMenu(workspace, files, files.Remote, FileSide.Remote, true), "远端排序空白右键");
            CheckContextMenu(FilePaneView.BlankMenu(workspace, files, files.Local, FileSide.Local, false), "本地空白右键");
        }
        finally
        {
            Cleanup(root);
        }
    }

    static void CheckContextMenu(IReadOnlyList<ContextMenuItem> items, string path)
    {
        var seen = new Dictionary<char, string>();
        foreach (var item in items)
        {
            if (item.IsSeparator) continue;
            char? key = MenuMnemonic.Parse(item.Header);
            if (key is { } letter)
            {
                if (seen.TryGetValue(letter, out string? previous))
                {
                    // 同一层重复的助记字母会让键盘选择有歧义
                    Assert.Fail($"{path} 里助记字母 {letter} 重复：「{previous}」和「{item.Header}」");
                }
                seen[letter] = item.Header;
            }
            if (item.Children is { Count: > 0 } children) CheckContextMenu(children, path + " / " + item.Header);
        }
    }

    [Fact]
    public void 无会话和本地终端时菜单与工具栏的能力项同步禁用()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var tree = MenuBar.CreateMenuTree(workspace);
            var windowItems = MenuConvert.FromNodes(tree[5].Items, workspace);
            Assert.False(windowItems.First(item => item.Header.StartsWith("新建终端")).IsEnabled);
            Assert.False(windowItems.First(item => item.Header.StartsWith("新建文件传输")).IsEnabled);
            var fileItems = MenuConvert.FromNodes(tree[0].Items, workspace);
            Assert.False(fileItems.First(item => item.Header.StartsWith("当前会话属性")).IsEnabled);
            Assert.False(fileItems.First(item => item.Header.StartsWith("断开")).IsEnabled);
            Assert.False(fileItems.First(item => item.Header.StartsWith("重新连接")).IsEnabled);
            var toolsItems = MenuConvert.FromNodes(tree[3].Items, workspace);
            Assert.False(toolsItems.First(item => item.Header.StartsWith("隧道")).IsEnabled);

            workspace.OpenLocalTerminal();
            tree = MenuBar.CreateMenuTree(workspace);
            windowItems = MenuConvert.FromNodes(tree[5].Items, workspace);
            Assert.True(windowItems.First(item => item.Header.StartsWith("新建终端")).IsEnabled);
            Assert.False(windowItems.First(item => item.Header.StartsWith("新建文件传输")).IsEnabled);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 文件页查看菜单的传输队列勾选跟随底部折叠状态()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var tab = workspace.OpenLocalFilesTab();
            var files = tab.FilesState!;
            var tree = MenuBar.CreateMenuTree(workspace);
            var view = tree.First(menu => menu.Header.StartsWith("查看"));
            var queueItem = FlattenNodes(view.Items).OfType<MenuCheck>().First(check => check.Header.StartsWith("传输队列"));
            Assert.True(queueItem.IsChecked);
            files.Transfer.Expanded.Value = false;
            tree = MenuBar.CreateMenuTree(workspace);
            view = tree.First(menu => menu.Header.StartsWith("查看"));
            queueItem = FlattenNodes(view.Items).OfType<MenuCheck>().First(check => check.Header.StartsWith("传输队列"));
            Assert.False(queueItem.IsChecked);
        }
        finally
        {
            Cleanup(root);
        }
    }

    static IEnumerable<MenuNode> FlattenNodes(IReadOnlyList<MenuNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node is MenuGroup group)
                foreach (var child in FlattenNodes(group.Items)) yield return child;
        }
    }
}
