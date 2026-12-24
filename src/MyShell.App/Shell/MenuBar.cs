using AwAUI;
using AwAUI.UI;
using MyShell.App.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Transfer;

namespace MyShell.App.Shell;

/// <summary>菜单里的一个条目。</summary>
public abstract record MenuNode
{
    public abstract string Header { get; init; }
}

/// <summary>带子菜单的条目。</summary>
public sealed record MenuGroup(string Header, IReadOnlyList<MenuNode> Items, Func<bool>? Enabled = null) : MenuNode;

/// <summary>点了执行一个操作的条目（与快捷键是同一个操作）。</summary>
public sealed record MenuAction(string Header, string CommandId, int Argument = 0, Func<bool>? Enabled = null) : MenuNode;

/// <summary>点了在开与关之间切换的条目，右边有勾。<paramref name="CommandId"/> 是对应的操作（用来显示快捷键），可以没有。</summary>
public sealed record MenuCheck(string Header, bool IsChecked, Action<bool> Set, string? CommandId = null, Func<bool>? Enabled = null) : MenuNode;

/// <summary>点了执行一段给定的代码的条目。</summary>
public sealed record MenuCustom(string Header, Action Run, Func<bool>? Enabled = null) : MenuNode;

/// <summary>一条横线。</summary>
public sealed record MenuSeparator : MenuNode
{
    public static readonly MenuSeparator Instance = new();

    public override string Header { get; init; } = "-";
}

/// <summary>
/// 菜单栏：终端页按 Xshell 8、文件页按 Xftp 8 的七个顶级菜单分别排布，切换标签时整组切换。
/// 点顶级菜单或用 Alt+助记字母展开的下拉都交给统一的菜单画面（支持方向键、回车、退出键、子菜单、勾选和禁用）。
/// </summary>
public sealed partial class MenuBar : Component
{
    readonly Ref<Element> _bar = new();
    readonly List<Ref<Element>> _tops = [];

    /// <summary>当前挂载的菜单栏（按键处理按 Alt+字母时用它打开对应菜单）。</summary>
    public static MenuBar? Active { get; private set; }

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = workspace.ShortcutsVersion.Value;   // 快捷键映射改过以后重建
        _ = workspace.QuickCommands.Value;      // 快速命令的名字改了以后菜单跟着变
        _ = workspace.Tabs.Value;
        _ = workspace.ActiveIndex.Value;
        if (workspace.MenuBarVisible.Value is false) return new Div { Style = "display:none" };

        var tree = CreateMenuTree(workspace);
        var openPopup = workspace.ToolPopup.Value;
        bool mainMenuOpen = openPopup is { Kind: ToolPopupKind.MainMenu };
        while (_tops.Count < tree.Count) _tops.Add(new Ref<Element>());
        while (_tops.Count > tree.Count) _tops.RemoveAt(_tops.Count - 1);

        var bar = new Div { Class = "sh-menubar", Ref = _bar };
        for (int i = 0; i < tree.Count; i++)
        {
            int index = i;
            var item = new Div
            {
                Key = "top:" + index,
                Ref = _tops[index],
                Class = Cx("sh-menubar-item", ("is-open", mainMenuOpen && openPopup!.ActiveTop == index)),
                Role = Role.MenuItem,
                TabIndex = -1,
                AriaLabel = tree[index].Header,
                Children = { new Text(tree[index].Header) },
            };
            item.Attributes["title"] = tree[index].Header;
            item.OnClick = _ => OpenAt(workspace, index);
            item.OnPointerEnter = _ =>
            {
                if (workspace.ToolPopup.Peek() is { Kind: ToolPopupKind.MainMenu } popup && popup.ActiveTop != index)
                    OpenAt(workspace, index);
            };
            bar.Children.Add(item);
        }
        return bar;
    }

    protected override void OnMount()
    {
        base.OnMount();
        Active = this;
    }

    protected override void OnUnmount()
    {
        if (ReferenceEquals(Active, this)) Active = null;
        base.OnUnmount();
    }

    /// <summary>按 Alt+助记字母打开对应的顶级菜单；没有匹配时返回 false。</summary>
    public static bool OpenByMnemonic(WorkspaceStore workspace, char key)
    {
        if (Active is not { } menu || workspace.MenuBarVisible.Peek() == false) return false;
        var tree = CreateMenuTree(workspace);
        for (int i = 0; i < tree.Count; i++)
        {
            if (MenuMnemonic.Parse(tree[i].Header) != char.ToUpperInvariant(key)) continue;
            menu.OpenAt(workspace, i);
            return true;
        }
        return false;
    }

    void OpenAt(WorkspaceStore workspace, int index)
    {
        var tree = CreateMenuTree(workspace);
        if (index < 0 || index >= tree.Count) return;
        bool fileMode = workspace.IsFileMode;
        var tops = new List<MainMenuTop>(tree.Count);
        var barBox = _bar.Current?.BoundingRect ?? default;
        double fallbackX = barBox.Left > 0 ? barBox.Left : 4;
        double fallbackY = barBox.Bottom > 0 ? barBox.Bottom : 22;
        for (int i = 0; i < tree.Count; i++)
        {
            var box = i < _tops.Count ? _tops[i].Current?.BoundingRect ?? default : default;
            if (box.Width <= 0)
            {
                // 还没量到位置（极少见）：按宽度估一个
                double estimatedX = fallbackX + i * 48;
                box = new Rect((float)estimatedX, (float)(fallbackY - 20), 44, 20);
            }
            tops.Add(new MainMenuTop(tree[i].Header, MenuConvert.FromNodes(tree[i].Items, workspace, fileMode), box.Left, box.Bottom, box.Width));
        }
        workspace.ShowMainMenu(tops, index);
    }

    /// <summary>整棵菜单树（界面构建与单元测试共用）：终端页七个菜单按 Xshell 8，文件页七个菜单按 Xftp 8。</summary>
    public static IReadOnlyList<MenuGroup> CreateMenuTree(WorkspaceStore workspace) =>
        workspace.IsFileMode ? CreateFileMenuTree(workspace) : CreateTerminalMenuTree(workspace);

    // ------------------------------------------------------------ 终端菜单（Xshell 8）

    static IReadOnlyList<MenuGroup> CreateTerminalMenuTree(WorkspaceStore workspace)
    {
        var active = workspace.ActiveTab;
        var session = active?.Connection?.Session;
        bool terminalTab = active is { Kind: TabKind.Terminal };
        bool connected = terminalTab && active!.State.Value == ConnectionState.Connected;
        bool hasSelection = session?.HasSelection == true;
        bool canDisconnect = workspace.CanDisconnect(active);
        bool canReconnect = workspace.CanReconnect(active);
        bool hasSession = active is not null;
        bool canCompile = terminalTab;
        bool canFind = terminalTab;

        var moveItems = new List<MenuNode>();
        for (int i = 1; i <= 10; i++) moveItems.Add(new MenuAction($"第 {i} 个标签", ShellCommands.MoveSessionTab, i));

        var quickItems = new List<MenuNode>();
        var quickCommands = workspace.QuickCommands.Value;
        for (int i = 0; i < quickCommands.Count; i++)
        {
            int number = i + 1;
            string name = quickCommands[i].Name;
            string label = string.IsNullOrWhiteSpace(name) ? $"快速命令 {number}" : $"{number}. {name}";
            quickItems.Add(new MenuAction(label, ShellCommands.QuickCommand, number));
        }

        var file = new MenuGroup("文件(F)", new MenuNode[]
        {
            new MenuAction("新建(N)...", ShellCommands.NewSession),
            new MenuAction("打开(O)...", ShellCommands.OpenSession),
            MenuSeparator.Instance,
            new MenuAction("断开(D)", ShellCommands.Disconnect, Enabled: () => canDisconnect),
            new MenuAction("重新连接(C)", ShellCommands.Reconnect, Enabled: () => canReconnect),
            MenuSeparator.Instance,
            new MenuAction("导入(I)...", ShellCommands.ImportSessions),
            MenuSeparator.Instance,
            new MenuGroup("传输(T)", new MenuNode[]
            {
                new MenuGroup("ZMODEM(Z)", new MenuNode[]
                {
                    new MenuAction("发送(S)...", ShellCommands.ZmodemSend, Enabled: () => connected),
                    new MenuAction("接收(R)...", ShellCommands.ZmodemReceive, Enabled: () => connected),
                }, Enabled: () => connected),
            }, Enabled: () => connected),
            new MenuGroup("日志(G)", new MenuNode[]
            {
                new MenuAction("开始记录(S)...", ShellCommands.StartLogging, Enabled: () => workspace.CanStartLogging(active)),
                new MenuAction("停止记录(T)", ShellCommands.StopLogging, Enabled: () => workspace.CanStopLogging(active)),
                MenuSeparator.Instance,
                new MenuAction("打开日志文件(O)", ShellCommands.OpenLogFile, Enabled: () => workspace.CanStopLogging(active)),
                new MenuAction("打开日志文件夹(F)", ShellCommands.OpenLogFolder, Enabled: () => terminalTab),
                MenuSeparator.Instance,
                new MenuCheck("包括终端代码(C)", workspace.LogIncludeTerminalCode.Value, value =>
                {
                    workspace.LogIncludeTerminalCode.Value = value;
                    workspace.Settings.LogIncludeTerminalCode = value;
                    workspace.SaveSettings();
                }, ShellCommands.ToggleLogTerminalCode),
            }, Enabled: () => terminalTab),
            MenuSeparator.Instance,
            new MenuAction("当前会话属性(R)", ShellCommands.SessionProperties, Enabled: () => hasSession),
            new MenuAction("默认会话属性(F)...", ShellCommands.DefaultSessionProperties),
            MenuSeparator.Instance,
            new MenuAction("退出(X)", ShellCommands.ExitApp),
        });

        var edit = new MenuGroup("编辑(E)", new MenuNode[]
        {
            new MenuAction("复制(C)", ShellCommands.Copy, Enabled: () => hasSelection),
            new MenuAction("粘贴(P)", ShellCommands.Paste, Enabled: () => connected),
            new MenuAction("粘贴选择内容(E)", ShellCommands.PasteSelection, Enabled: () => hasSelection),
            MenuSeparator.Instance,
            new MenuAction("全选(A)", ShellCommands.SelectAll, Enabled: () => terminalTab),
            MenuSeparator.Instance,
            new MenuAction("查找(F)...", ShellCommands.Find, Enabled: () => canFind),
            new MenuAction("查找下一个(I)", ShellCommands.FindNext, Enabled: () => canFind),
            new MenuAction("查找上一个(V)", ShellCommands.FindPrevious, Enabled: () => canFind),
            MenuSeparator.Instance,
            new MenuAction("清屏(L)", ShellCommands.ClearScreen, Enabled: () => connected),
            new MenuAction("滚动缓冲区清除(O)", ShellCommands.ClearScrollback, Enabled: () => connected),
            new MenuAction("屏幕和滚动缓冲区清除(N)", ShellCommands.ClearScreenAndScrollback, Enabled: () => connected),
        });

        var view = new MenuGroup("查看(V)", new MenuNode[]
        {
            new MenuGroup("工具栏(T)", new MenuNode[]
            {
                new MenuCheck("菜单栏(M)", workspace.MenuBarVisible.Value, value => workspace.MenuBarVisible.Value = value),
                new MenuCheck("标准按钮(S)", workspace.ToolBarVisible.Value, value => workspace.ToolBarVisible.Value = value),
                new MenuCheck("地址栏(A)", workspace.AddressBarVisible.Value, value => workspace.AddressBarVisible.Value = value),
                new MenuCheck("链接栏(L)", workspace.LinkBarVisible.Value, value => workspace.LinkBarVisible.Value = value),
                new MenuCheck("查找栏(F)", workspace.FindBarVisible.Value, value => workspace.FindBarVisible.Value = value),
            }),
            MenuSeparator.Instance,
            new MenuGroup("会话选项卡(I)", new MenuNode[]
            {
                new MenuCheck("显示会话选项卡(S)", workspace.TabBarVisible.Value, value => workspace.TabBarVisible.Value = value),
                new MenuAction("焦点移到会话标签(T)", ShellCommands.FocusSessionTab, Enabled: () => hasSession),
            }),
            new MenuGroup("撰写(C)", new MenuNode[]
            {
                new MenuCheck("撰写栏(B)", workspace.ComposeBarVisible.Value, value => workspace.SetComposeBarVisible(value), ShellCommands.FocusComposeBar, Enabled: () => terminalTab),
            }),
            new MenuGroup("快速命令(Q)", new MenuNode[]
            {
                new MenuCheck("快速命令栏(B)", workspace.QuickCommandBarVisible.Value, value => workspace.QuickCommandBarVisible.Value = value),
                new MenuAction("快速命令管理器(Q)", ShellCommands.OpenQuickCommands),
                MenuSeparator.Instance,
            }.Concat(quickItems).ToArray()),
            new MenuCheck("隧道窗格(U)", workspace.TunnelPaneOpen.Value, value => workspace.TunnelPaneOpen.Value = value),
            new MenuCheck("会话管理器(E)", workspace.SessionPanelOpen.Value, value => workspace.SessionPanelOpen.Value = value, ShellCommands.FocusSessionManager),
            new MenuAction("标签管理器(N)", ShellCommands.OpenTabManager),
            new MenuAction("脚本管理器(P)", ShellCommands.ScriptManager),
            MenuSeparator.Instance,
            new MenuGroup("布局(L)", new MenuNode[]
            {
                new MenuAction("更改布局(L)", ShellCommands.ChangeLayout),
                new MenuAction("向上选择布局(U)", ShellCommands.ChooseLayoutUp),
            }),
            MenuSeparator.Instance,
            new MenuGroup("滚动(R)", new MenuNode[]
            {
                new MenuAction("向上滚动(U)", ShellCommands.ScrollUp),
                new MenuAction("向下滚动(D)", ShellCommands.ScrollDown),
                MenuSeparator.Instance,
                new MenuAction("向上翻页(P)", ShellCommands.PageUp),
                new MenuAction("向下翻页(N)", ShellCommands.PageDown),
                MenuSeparator.Instance,
                new MenuAction("滚动到开头(T)", ShellCommands.ScrollToTop),
                new MenuAction("滚动到末尾(B)", ShellCommands.ScrollToEnd),
            }),
            MenuSeparator.Instance,
            new MenuAction("增大字号", ShellCommands.IncreaseFontSize),
            new MenuAction("减小字号", ShellCommands.DecreaseFontSize),
            MenuSeparator.Instance,
            new MenuAction("地址栏输入(D)", ShellCommands.FocusAddressBar),
            new MenuCheck("简单(S)", workspace.SimpleLayout.Value, value =>
            {
                if (value != workspace.SimpleLayout.Value) workspace.ToggleSimpleLayout();
            }, ShellCommands.SimpleLayout),
            new MenuCheck("总在最前面(A)", workspace.AlwaysOnTop.Value, value => workspace.AlwaysOnTop.Value = value, ShellCommands.AlwaysOnTop),
            new MenuGroup("全屏(F)", new MenuNode[]
            {
                new MenuCheck("全屏(F)", workspace.FullScreen.Value, value => workspace.FullScreen.Value = value, ShellCommands.FullScreen),
                new MenuCheck("多窗格全屏(M)", workspace.MultipaneFullScreen.Value, value => workspace.MultipaneFullScreen.Value = value, ShellCommands.MultipaneFullScreen),
            }),
        });

        var tools = new MenuGroup("工具(T)", new MenuNode[]
        {
            new MenuAction("主机密钥管理者(H)...", ShellCommands.ManageHostKeys),
            new MenuAction("用户密钥管理者(U)...", ShellCommands.ManageUserKeys),
            MenuSeparator.Instance,
            new MenuAction("配色方案(C)...", ShellCommands.OpenColorSchemes),
            new MenuAction("按键对应(P)...", ShellCommands.OpenKeyMap),
            new MenuAction("突出显示集(L)...", ShellCommands.OpenHighlightSets),
            new MenuAction("快速命令管理器(Q)", ShellCommands.OpenQuickCommands),
            new MenuAction("隧道(T)...", ShellCommands.OpenTunnels, Enabled: () => active?.Connection?.Connection is not null),
            MenuSeparator.Instance,
            new MenuGroup("脚本(R)", new MenuNode[]
            {
                new MenuAction("运行脚本(R)...", ShellCommands.RunScript),
            }),
            MenuSeparator.Instance,
            new MenuAction("选项(O)...", ShellCommands.OpenOptions),
        });

        // Xshell 8 的「选项卡(B)」菜单：标签的新建、分组方向、排列、关闭和显示开关
        var tabMenu = new MenuGroup("选项卡(B)", new MenuNode[]
        {
            new MenuAction("新选项卡(N)", ShellCommands.OpenNewTab),
            new MenuGroup("新选项卡组(G)", new MenuNode[]
            {
                new MenuCustom("右(R)", () => workspace.NewTabGroup(0)),
                new MenuCustom("底部(B)", () => workspace.NewTabGroup(1)),
                new MenuCustom("顶(T)", () => workspace.NewTabGroup(2)),
                new MenuCustom("左(L)", () => workspace.NewTabGroup(3)),
            }),
            new MenuGroup("排列(A)", new MenuNode[]
            {
                new MenuCustom("垂直排列(V)", () => workspace.ArrangeTabs(0)),
                new MenuCustom("水平排列(H)", () => workspace.ArrangeTabs(1)),
                new MenuCustom("瓷砖排序(T)", () => workspace.ArrangeTabs(2)),
                MenuSeparator.Instance,
                new MenuCustom("合并所有选项卡组(M)", () => workspace.ArrangeTabs(3)),
            }),
            MenuSeparator.Instance,
            new MenuAction("关闭(C)", ShellCommands.CloseTab, Enabled: () => active is not null),
            MenuSeparator.Instance,
            new MenuCustom("关闭右侧标签页(R)", () =>
            {
                if (workspace.ActiveTab is { } activeTab) workspace.CloseTabsToRight(activeTab.Id);
            }, Enabled: () => active is not null),
            new MenuCustom("关闭其他选项卡(O)", () =>
            {
                if (workspace.ActiveTab is { } activeTab) workspace.CloseOtherTabs(activeTab.Id);
            }, Enabled: () => active is not null),
            new MenuCustom("关闭所有选项卡(B)", () => workspace.CloseAllTabs(), Enabled: () => workspace.Tabs.Value.Count > 0),
            MenuSeparator.Instance,
            new MenuGroup("移动(W)", new MenuNode[]
            {
                new MenuAction("下一个标签(X)", ShellCommands.NextSessionTab),
                new MenuAction("上一个标签(V)", ShellCommands.PreviousSessionTab),
                MenuSeparator.Instance,
                new MenuGroup("移动到标签(M)", moveItems),
            }),
            MenuSeparator.Instance,
            new MenuCheck("显示编号(U)", workspace.ShowTabNumbers.Value, value => workspace.ShowTabNumbers.Value = value),
            new MenuCheck("显示状态图标(I)", workspace.ShowTabStatusIcon.Value, value => workspace.ShowTabStatusIcon.Value = value),
        });

        var windowMenu = new MenuGroup("窗口(W)", new MenuNode[]
        {
            new MenuAction("新建窗口(N)", ShellCommands.NewWindow),
            MenuSeparator.Instance,
            new MenuAction("新建终端(T)", ShellCommands.NewTerminal, Enabled: () => workspace.CanNewTerminal),
            new MenuAction("新建文件传输(F)", ShellCommands.NewFileTransfer, Enabled: () => workspace.CanNewFileTransfer),
            new MenuAction("新建本地终端(L)", ShellCommands.NewLocalTerminal),
            MenuSeparator.Instance,
            new MenuAction("下一个窗口(X)", ShellCommands.WindowNext),
            new MenuAction("上一个窗口(V)", ShellCommands.WindowPrevious),
        });

        var help = new MenuGroup("帮助(H)", new MenuNode[]
        {
            new MenuAction("MyShell 帮助(H)", ShellCommands.OpenHelp),
            MenuSeparator.Instance,
            new MenuAction("关于 MyShell(A)...", ShellCommands.About),
        });

        return [file, edit, view, tools, tabMenu, windowMenu, help];
    }

    // ------------------------------------------------------------ 文件菜单（Xftp 8）

    static IReadOnlyList<MenuGroup> CreateFileMenuTree(WorkspaceStore workspace)
    {
        var active = workspace.ActiveTab;
        var files = active?.FilesState;
        bool hasFiles = active is { Kind: TabKind.Files } && files is not null;
        bool remote = hasFiles && files!.IsLocalOnly != true;
        bool connected = hasFiles && files!.Connection.Value == ConnectionState.Connected;
        bool canDisconnect = files?.CanDisconnect == true;
        bool canReconnect = files?.CanReconnect == true;
        bool canUpload = files?.CanUpload == true;
        bool canDownload = files?.CanDownload == true;
        bool canCopy = files?.ActivePane.SelectedEntries.Count > 0;
        bool canPermissions = remote && files?.ActiveSide.Value == FileSide.Remote
            && files.Remote.SelectedEntry is not null && files.Remote.FileSystem.SupportsPermissions;
        bool canReturn = files?.CanReturnToTerminal == true;
        var transferMode = files?.TransferMode.Value ?? FileTransferMode.Auto;
        bool queueExpanded = files?.Transfer.Expanded.Value ?? false;

        var file = new MenuGroup("文件(F)", new MenuNode[]
        {
            new MenuAction("新建(N)...", ShellCommands.NewSession),
            new MenuAction("新建本地选项卡(L)", ShellCommands.FileOpenLocalTab),
            new MenuAction("打开(O)...", ShellCommands.OpenSession),
            new MenuAction("关闭(C)", ShellCommands.CloseTab, Enabled: () => active is not null),
            MenuSeparator.Instance,
            new MenuAction("断开(D)", ShellCommands.Disconnect, Enabled: () => canDisconnect),
            new MenuAction("重新连接(T)", ShellCommands.Reconnect, Enabled: () => canReconnect),
            MenuSeparator.Instance,
            new MenuAction("导入(I)...", ShellCommands.ImportSessions),
            MenuSeparator.Instance,
            new MenuAction("当前会话属性(R)", ShellCommands.SessionProperties, Enabled: () => active is not null),
            MenuSeparator.Instance,
            new MenuAction("退出(X)", ShellCommands.ExitApp),
        });

        var edit = new MenuGroup("编辑(E)", new MenuNode[]
        {
            new MenuAction("复制(C)", ShellCommands.Copy, Enabled: () => canCopy),
            new MenuAction("粘贴(P)", ShellCommands.Paste, Enabled: () => remote && connected),
            MenuSeparator.Instance,
            new MenuAction("全选(A)", ShellCommands.SelectAll, Enabled: () => hasFiles),
            new MenuAction("搜索(F)", ShellCommands.Search, Enabled: () => hasFiles),
        });

        var view = new MenuGroup("查看(V)", new MenuNode[]
        {
            new MenuGroup("工具栏(T)", new MenuNode[]
            {
                new MenuCheck("菜单栏(M)", workspace.MenuBarVisible.Value, value => workspace.MenuBarVisible.Value = value),
                new MenuCheck("标准按钮(S)", workspace.ToolBarVisible.Value, value => workspace.ToolBarVisible.Value = value),
                new MenuCheck("地址栏(A)", workspace.AddressBarVisible.Value, value => workspace.AddressBarVisible.Value = value),
                new MenuCheck("链接栏(L)", workspace.LinkBarVisible.Value, value => workspace.LinkBarVisible.Value = value),
                new MenuCheck("查找栏(F)", workspace.FindBarVisible.Value, value => workspace.FindBarVisible.Value = value),
            }),
            MenuSeparator.Instance,
            new MenuCheck("状态栏(S)", workspace.StatusBarVisible.Value, value => workspace.StatusBarVisible.Value = value),
            new MenuCheck("传输队列(Q)", queueExpanded, value =>
            {
                if (files is not null) files.Transfer.Expanded.Value = value;
            }, ShellCommands.ToggleTransferQueue, Enabled: () => remote),
            new MenuCheck("会话管理器(I)", workspace.SessionPanelOpen.Value, value => workspace.SessionPanelOpen.Value = value, ShellCommands.FocusSessionManager),
            MenuSeparator.Instance,
            new MenuAction("刷新(R)", ShellCommands.Refresh, Enabled: () => hasFiles),
        });

        var commands = new MenuGroup("命令(C)", new MenuNode[]
        {
            new MenuAction("向右传输(R)", ShellCommands.TransferRight, Enabled: () => canUpload),
            new MenuAction("向左传输(L)", ShellCommands.TransferLeft, Enabled: () => canDownload),
            MenuSeparator.Instance,
            new MenuAction("更改权限(H)...", ShellCommands.ChangePermissions, Enabled: () => canPermissions),
            MenuSeparator.Instance,
            new MenuGroup("迁移类型(T)", new MenuNode[]
            {
                new MenuCheck("ASCII(I)", transferMode == FileTransferMode.Ascii, _ => workspace.RunCommand(ShellCommands.TransferModeAscii), ShellCommands.TransferModeAscii, Enabled: () => remote),
                new MenuCheck("二进制(Y)", transferMode == FileTransferMode.Binary, _ => workspace.RunCommand(ShellCommands.TransferModeBinary), ShellCommands.TransferModeBinary, Enabled: () => remote),
                new MenuCheck("自动(U)", transferMode == FileTransferMode.Auto, _ => workspace.RunCommand(ShellCommands.TransferModeAuto), ShellCommands.TransferModeAuto, Enabled: () => remote),
            }, Enabled: () => remote),
        });

        var tools = new MenuGroup("工具(T)", new MenuNode[]
        {
            new MenuAction("主机密钥管理者(H)...", ShellCommands.ManageHostKeys),
            new MenuAction("用户密钥管理者(K)...", ShellCommands.ManageUserKeys),
            MenuSeparator.Instance,
            new MenuAction("选项(O)...", ShellCommands.OpenOptions),
        });

        var windowMenu = new MenuGroup("窗口(W)", new MenuNode[]
        {
            new MenuAction("新建文件传输(F)", ShellCommands.NewFileTransfer, Enabled: () => workspace.CanNewFileTransfer || (active is { Kind: TabKind.Files } && files?.IsLocalOnly != true && active.SourceTab is not null)),
            new MenuAction("新建终端(T)", ShellCommands.NewTerminal, Enabled: () => workspace.CanNewTerminal),
        });

        var help = new MenuGroup("帮助(H)", new MenuNode[]
        {
            new MenuAction("MyShell 帮助(H)", ShellCommands.OpenHelp),
            MenuSeparator.Instance,
            new MenuAction("关于 MyShell(A)...", ShellCommands.About),
        });

        return [file, edit, view, commands, tools, windowMenu, help];
    }

}