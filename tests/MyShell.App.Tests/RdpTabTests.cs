using AwAUI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>
/// RDP 标签：打开会话得到 RDP 标签、标签内容显示出来以后自动连接、宿主写来的状态行、失败处理、与活动会话计数和关闭的关系。
/// 测试里拿不到主窗口句柄，也没有远程桌面宿主程序，所以不会真的启动进程。
/// </summary>
public sealed class RdpTabTests
{
    static WorkspaceStore CreateWorkspace(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "myshell-rdp-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
        return new WorkspaceStore(paths);
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>远程桌面那块位置的替身：固定的大小和缩放。</summary>
    static RdpView View(double width = 1120, double height = 700, double scale = 1.25) => new()
    {
        Bounds = () => new Rect(0, 80, (float)width, (float)height),
        Scale = () => scale,
        Covered = () => false,
    };

    [Fact]
    public void 打开RDP会话得到RDP标签_标签内容显示出来之前不连接()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "办公桌面", Protocol = SessionProtocol.Rdp, Host = "10.0.0.5", Port = 3389, UserName = "alice" };

            WorkspaceTab? tab = workspace.OpenEntry(entry);

            Assert.NotNull(tab);
            Assert.Equal(TabKind.Rdp, tab!.Kind);
            Assert.Equal("办公桌面", tab.Title.Value);
            Assert.Equal("办公桌面", tab.SessionName.Value);
            Assert.Equal(ConnectionState.Idle, tab.State.Value);
            Assert.Null(tab.Connection);
            Assert.NotNull(tab.RdpState);
            Assert.Same(tab, tab.RdpState!.Tab);
            Assert.Same(tab, workspace.ActiveTab);
            Assert.False(tab.RdpState.IsWindowOpen);
            Assert.Null(tab.RdpState.ProcessId);
            Assert.True(workspace.RdpAutoConnect);
            // 标签内容还没有显示出来（没有人把位置交给它）：不连接，不算活动会话
            Assert.Equal(0, workspace.ActiveSessionCount);
            Assert.False(workspace.IsRunning(entry));

            // 关标签时释放 RDP 状态
            workspace.CloseTab(tab.Id);
            Assert.Empty(workspace.Tabs.Value);
            Assert.Null(tab.RdpState);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 标签内容显示出来后自动连接_关掉自动连接就不连()
    {
        string root = "";
        string? savedHost = Environment.GetEnvironmentVariable(RdpHostLocator.EnvironmentVariable);
        try
        {
            // 测试目录里没有远程桌面宿主程序：自动连接走到「找不到宿主程序」这一步就失败，不会启动任何进程
            Environment.SetEnvironmentVariable(RdpHostLocator.EnvironmentVariable, null);
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "办公桌面", Protocol = SessionProtocol.Rdp, Host = "10.0.0.5", Port = 3389, UserName = "alice" };
            WorkspaceTab tab = workspace.OpenEntry(entry)!;
            var state = tab.RdpState!;

            // 标签内容一显示出来就自动连接：这里因为没有宿主程序而失败，原因写在标签上
            RdpView view = View();
            state.AttachView(view);
            Assert.Equal(ConnectionState.Failed, tab.State.Value);
            Assert.Contains("找不到远程桌面宿主程序", tab.Message.Value);
            Assert.Contains("找不到远程桌面宿主程序", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.Null(state.ProcessId);

            // 位置交还以后再交过来：失败过的标签不会自己再连
            state.DetachView(view);
            workspace.Notice.Value = null;
            state.AttachView(view);
            Assert.Null(workspace.Notice.Value);
            Assert.Equal(ConnectionState.Failed, tab.State.Value);

            // 关掉自动连接：新的标签内容显示出来也不连，要等用户点「连接」
            var manualWorkspace = CreateWorkspace(out string manualRoot);
            try
            {
                manualWorkspace.RdpAutoConnect = false;
                var manualEntry = new SessionEntry { Name = "手动桌面", Protocol = SessionProtocol.Rdp, Host = "10.0.0.6", Port = 3389 };
                WorkspaceTab manual = manualWorkspace.OpenEntry(manualEntry)!;
                manual.RdpState!.AttachView(View());
                Assert.Equal(ConnectionState.Idle, manual.State.Value);
                Assert.False(manual.RdpState.IsWindowOpen);
                Assert.Equal(0, manualWorkspace.ActiveSessionCount);
            }
            finally
            {
                Cleanup(manualRoot);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(RdpHostLocator.EnvironmentVariable, savedHost);
            Cleanup(root);
        }
    }

    [Fact]
    public void 宿主写来的状态行更新标签状态_失败和断开的原因留到进程退出时用()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "办公桌面", Protocol = SessionProtocol.Rdp, Host = "10.0.0.5", Port = 3389 };
            var state = new RdpTabState(workspace, entry);
            var tab = WorkspaceTab.Rdp(entry, state);
            workspace.Tabs.Value = [tab];
            tab.State.Value = ConnectionState.Connecting;
            tab.Message.Value = "正在连接远程桌面…";
            int revision = state.Revision.Value;

            state.ApplyStatus("connecting");
            Assert.Equal(ConnectionState.Connecting, tab.State.Value);

            state.ApplyStatus("resized\t1400x800");
            Assert.Equal(ConnectionState.Connecting, tab.State.Value);

            state.ApplyStatus("connected");
            Assert.Equal(ConnectionState.Connected, tab.State.Value);
            Assert.Null(tab.Message.Value);
            Assert.Equal(1, workspace.ActiveSessionCount);
            Assert.True(workspace.IsRunning(entry));
            Assert.True(revision < state.Revision.Value);
            // 嵌入的子窗口还没有挂上来
            Assert.Equal(IntPtr.Zero, state.ChildWindow);
            Assert.False(state.IsEmbedded);

            // 连上以后断开：原因带着，标签要等进程退出了才改状态
            state.ApplyStatus("disconnected\t服务器因为空闲时间太长结束了会话。");
            Assert.Equal(ConnectionState.Connected, tab.State.Value);

            state.ApplyStatus("");
            state.ApplyStatus("failed\t连接远程桌面失败：等待连接超时（30 秒）。");
            Assert.Equal(ConnectionState.Connected, tab.State.Value);

            workspace.CloseTab(tab.Id);
            Assert.Equal(0, workspace.ActiveSessionCount);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 主机为空的RDP会话打不开_提示错误()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "空主机", Protocol = SessionProtocol.Rdp, Host = "  " };

            Assert.Null(workspace.OpenEntry(entry));
            Assert.Empty(workspace.Tabs.Value);
            Assert.Contains("RDP 会话的主机不能是空的", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 参数不合法时连接失败_标签进入失败状态不启动进程()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "坏会话", Protocol = SessionProtocol.Rdp, Host = "" };
            var state = new RdpTabState(workspace, entry);
            var tab = WorkspaceTab.Rdp(entry, state);
            workspace.Tabs.Value = [tab];
            workspace.ActiveIndex.Value = 0;

            Assert.False(state.Open());
            Assert.Equal(ConnectionState.Failed, tab.State.Value);
            Assert.Contains("缺少服务器地址", tab.Message.Value);
            Assert.Contains("不能打开远程桌面", workspace.Notice.Value);
            Assert.True(workspace.NoticeIsError.Value);
            Assert.False(state.IsWindowOpen);
            Assert.Null(state.ProcessId);

            // 没有在连接时断开只提示一句
            Assert.False(state.Disconnect());
            Assert.Contains("没有打开的远程桌面", workspace.Notice.Value);

            workspace.CloseTab(tab.Id);
            Assert.Empty(workspace.Tabs.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void RDP标签连上后计入活动会话数_复制会再开一个RDP标签()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var entry = new SessionEntry { Name = "办公桌面", Protocol = SessionProtocol.Rdp, Host = "10.0.0.5", Port = 3389, UserName = "alice" };
            var tab = workspace.OpenEntry(entry)!;
            // 连着的时候标签状态是「已连接」（这里不真的启动进程，直接设状态核对计数与复制的分类）
            tab.State.Value = ConnectionState.Connected;

            Assert.Equal(1, workspace.ActiveSessionCount);
            Assert.True(workspace.IsRunning(entry));

            workspace.Duplicate(tab);
            Assert.Equal(2, workspace.Tabs.Value.Count);
            Assert.Equal(TabKind.Rdp, workspace.Tabs.Value[1].Kind);
            Assert.Equal(1, workspace.ActiveSessionCount);   // 新标签还没连上，不算活动会话

            workspace.CloseTabsToRight(tab.Id);
            Assert.Single(workspace.Tabs.Value);
            workspace.CloseTab(tab.Id);
            Assert.Empty(workspace.Tabs.Value);
            Assert.Equal(0, workspace.ActiveSessionCount);
        }
        finally
        {
            Cleanup(root);
        }
    }
}
