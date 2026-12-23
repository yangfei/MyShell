using AwAUI.Controls;
using AwAUI.UI;

namespace MyShell.App.Shell;

/// <summary>菜单里的一个条目。</summary>
public abstract record MenuNode
{
    public abstract string Header { get; init; }
}

/// <summary>带子菜单的条目。</summary>
public sealed record MenuGroup(string Header, IReadOnlyList<MenuNode> Items) : MenuNode;

/// <summary>点了执行一个操作的条目（与快捷键是同一个操作）。</summary>
public sealed record MenuAction(string Header, string CommandId, int Argument = 0) : MenuNode;

/// <summary>点了在开与关之间切换的条目，右边有勾。<paramref name="CommandId"/> 是对应的操作（用来显示快捷键），可以没有。</summary>
public sealed record MenuCheck(string Header, bool IsChecked, Action<bool> Set, string? CommandId = null) : MenuNode;

/// <summary>点了执行一段给定的代码的条目。</summary>
public sealed record MenuCustom(string Header, Action Run) : MenuNode;

/// <summary>一条横线。</summary>
public sealed record MenuSeparator : MenuNode
{
    public static readonly MenuSeparator Instance = new();

    public override string Header { get; init; } = "-";
}

/// <summary>
/// 菜单栏：按 Xshell 8 的七个顶级菜单（文件、编辑、查看、工具、选项卡、窗口、帮助）分组与分隔线排。
/// 条目的文字沿用 Xshell 中文版（括号里是助记字母），右侧显示这个操作的默认快捷键；还没有做的功能不列进来。
/// </summary>
public sealed partial class MenuBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = workspace.ShortcutsVersion.Value;   // 快捷键映射改过以后重建，菜单右侧的快捷键文字跟着变
        _ = workspace.QuickCommands.Value;      // 快速命令的名字改了以后菜单跟着变
        if (workspace.MenuBarVisible.Value is false) return new Div { Style = "display:none" };

        var tops = new NodeList();
        foreach (var top in CreateMenuTree(workspace))
        {
            var items = new NodeList();
            Fill(items, top.Items, workspace);
            tops.Add(new MenuItem { Key = top.Header, Header = top.Header, Children = items });
        }

        var bar = new AwAUI.Controls.Menu { Children = tops };

        var row = new Div { Class = "sh-menubar" };
        row.Children.Add(bar);
        return row;
    }

    /// <summary>整棵菜单树（界面构建与单元测试共用）：七个顶级菜单，按 Xshell 的风格分组并带分隔线。</summary>
    public static IReadOnlyList<MenuGroup> CreateMenuTree(WorkspaceStore workspace)
    {
        var quickItems = new List<MenuNode>();
        var quickCommands = workspace.QuickCommands.Value;
        for (int i = 0; i < quickCommands.Count; i++)
        {
            int number = i + 1;
            string name = quickCommands[i].Name;
            string label = string.IsNullOrWhiteSpace(name) ? $"快速命令 {number}" : $"{number}. {name}";
            quickItems.Add(new MenuAction(label, ShellCommands.QuickCommand, number));
        }

        var moveItems = new List<MenuNode>();
        for (int i = 1; i <= 10; i++) moveItems.Add(new MenuAction($"第 {i} 个标签", ShellCommands.MoveSessionTab, i));

        var file = new MenuGroup("文件(F)", new MenuNode[]
        {
            new MenuGroup("新建(N)", new MenuNode[]
            {
                new MenuAction("会话(S)...", ShellCommands.NewSession),
                new MenuCustom("文件夹(F)", () => workspace.CreateFolder()),
            }),
            new MenuAction("打开(O)...", ShellCommands.OpenSession),
            MenuSeparator.Instance,
            new MenuAction("属性(P)...", ShellCommands.SessionProperties),
            new MenuAction("断开连接(D)", ShellCommands.Disconnect),
            new MenuAction("重新连接(R)", ShellCommands.Reconnect),
            MenuSeparator.Instance,
            new MenuGroup("传输(T)", new MenuNode[]
            {
                new MenuAction("用 ZMODEM 接收(R)", ShellCommands.ZmodemReceive),
                new MenuAction("用 ZMODEM 发送(S)...", ShellCommands.ZmodemSend),
            }),
            MenuSeparator.Instance,
            new MenuGroup("日志(G)", new MenuNode[]
            {
                new MenuAction("开始日志记录(S)...", ShellCommands.StartLogging),
                new MenuAction("停止日志记录(T)", ShellCommands.StopLogging),
                MenuSeparator.Instance,
                new MenuAction("打开日志文件(O)", ShellCommands.OpenLogFile),
                new MenuAction("打开日志文件夹(F)", ShellCommands.OpenLogFolder),
                MenuSeparator.Instance,
                new MenuCheck("包括终端代码(C)", workspace.LogIncludeTerminalCode.Value, value =>
                {
                    workspace.LogIncludeTerminalCode.Value = value;
                    workspace.Settings.LogIncludeTerminalCode = value;
                    workspace.SaveSettings();
                }, ShellCommands.ToggleLogTerminalCode),
            }),
            MenuSeparator.Instance,
            new MenuAction("导入(I)...", ShellCommands.ImportSessions),
            MenuSeparator.Instance,
            new MenuAction("退出(X)", ShellCommands.ExitApp),
        });

        var edit = new MenuGroup("编辑(E)", new MenuNode[]
        {
            new MenuAction("复制(C)", ShellCommands.Copy),
            new MenuAction("粘贴(P)", ShellCommands.Paste),
            new MenuAction("粘贴选区(Y)", ShellCommands.PasteSelection),
            new MenuAction("全选(A)", ShellCommands.SelectAll),
            MenuSeparator.Instance,
            new MenuAction("查找(F)...", ShellCommands.Find),
            new MenuAction("撰写栏(B)", ShellCommands.FocusComposeBar),
            MenuSeparator.Instance,
            new MenuAction("清除屏幕(L)", ShellCommands.ClearScreen),
            new MenuAction("清除回滚缓冲区(B)", ShellCommands.ClearScrollback),
            new MenuAction("清除屏幕与回滚缓冲区(A)", ShellCommands.ClearScreenAndScrollback),
        });

        var view = new MenuGroup("查看(V)", new MenuNode[]
        {
            new MenuGroup("工具栏(T)", new MenuNode[]
            {
                new MenuCheck("菜单栏(M)", workspace.MenuBarVisible.Value, value => workspace.MenuBarVisible.Value = value),
                new MenuCheck("标准按钮(S)", workspace.ToolBarVisible.Value, value => workspace.ToolBarVisible.Value = value),
                new MenuCheck("地址栏(A)", workspace.AddressBarVisible.Value, value => workspace.AddressBarVisible.Value = value),
                new MenuCheck("提示栏(H)", workspace.HintBarVisible.Value, value => workspace.HintBarVisible.Value = value),
                new MenuCheck("会话选项卡栏(B)", workspace.TabBarVisible.Value, value => workspace.TabBarVisible.Value = value),
            }),
            MenuSeparator.Instance,
            new MenuCheck("会话管理器(M)", workspace.SessionPanelOpen.Value, value => workspace.SessionPanelOpen.Value = value, ShellCommands.FocusSessionManager),
            new MenuCheck("状态栏(B)", workspace.StatusBarVisible.Value, value => workspace.StatusBarVisible.Value = value),
            new MenuCheck("快速命令栏(Q)", workspace.QuickCommandBarVisible.Value, value => workspace.QuickCommandBarVisible.Value = value),
            new MenuCheck("隧道窗格(T)", workspace.TunnelPaneOpen.Value, value => workspace.TunnelPaneOpen.Value = value),
            new MenuAction("地址栏输入(D)", ShellCommands.FocusAddressBar),
            new MenuAction("焦点移到会话标签(T)", ShellCommands.FocusSessionTab),
            MenuSeparator.Instance,
            new MenuAction("更改布局(L)", ShellCommands.ChangeLayout),
            new MenuAction("向上选择布局(U)", ShellCommands.ChooseLayoutUp),
            new MenuCheck("多窗格全屏(M)", workspace.MultipaneFullScreen.Value, value => workspace.MultipaneFullScreen.Value = value, ShellCommands.MultipaneFullScreen),
            new MenuCheck("简洁布局模式(S)", workspace.SimpleLayout.Value, value =>
            {
                if (value != workspace.SimpleLayout.Value) workspace.ToggleSimpleLayout();
            }, ShellCommands.SimpleLayout),
            MenuSeparator.Instance,
            new MenuGroup("滚动(S)", new MenuNode[]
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
            new MenuCheck("总在最前(A)", workspace.AlwaysOnTop.Value, value => workspace.AlwaysOnTop.Value = value, ShellCommands.AlwaysOnTop),
            new MenuAction("全屏(F)", ShellCommands.FullScreen),
        });

        var tools = new MenuGroup("工具(T)", new MenuNode[]
        {
            new MenuGroup("发送键(K)", new MenuNode[]
            {
                new MenuAction("中断信号(B)", ShellCommands.SendBreak),
            }),
            MenuSeparator.Instance,
            new MenuAction("用户密钥(U)...", ShellCommands.ManageUserKeys),
            new MenuAction("主机密钥(H)...", ShellCommands.ManageHostKeys),
            MenuSeparator.Instance,
            new MenuAction("配色方案(C)...", ShellCommands.OpenColorSchemes),
            new MenuAction("高亮集(H)...", ShellCommands.OpenHighlightSets),
            new MenuAction("编辑快速命令(E)...", ShellCommands.OpenQuickCommands),
            new MenuAction("按键映射(K)...", ShellCommands.OpenKeyMap),
            new MenuAction("隧道(T)...", ShellCommands.OpenTunnels),
            new MenuGroup("快速命令(Q)", quickItems),
            MenuSeparator.Instance,
            new MenuGroup("脚本(S)", new MenuNode[]
            {
                new MenuAction("运行脚本文件(R)...", ShellCommands.RunScript),
                new MenuAction("脚本管理器(M)...", ShellCommands.ScriptManager),
            }),
            MenuSeparator.Instance,
            new MenuAction("选项(O)...", ShellCommands.OpenOptions),
        });

        // Xshell 8 的「选项卡(B)」菜单：标签页的新建、分组方向、关闭和显示开关
        var tabMenu = new MenuGroup("选项卡(B)", new MenuNode[]
        {
            new MenuAction("新选项卡(N)", ShellCommands.NewSession),
            new MenuGroup("新选项卡组(G)", new MenuNode[]
            {
                new MenuCustom("右(R)", () => workspace.SplitLayout(0)),
                new MenuCustom("底部(B)", () => workspace.SplitLayout(1)),
                new MenuCustom("顶(T)", () => workspace.SplitLayout(2)),
                new MenuCustom("左(L)", () => workspace.SplitLayout(3)),
            }),
            MenuSeparator.Instance,
            new MenuAction("复制会话(D)", ShellCommands.DuplicateSession),
            new MenuAction("关闭(C)", ShellCommands.CloseTab),
            new MenuCustom("关闭其他选项卡(O)", () =>
            {
                if (workspace.ActiveTab is { } active) workspace.CloseOtherTabs(active.Id);
            }),
            new MenuCustom("关闭右侧标签页(R)", () =>
            {
                if (workspace.ActiveTab is { } active) workspace.CloseTabsToRight(active.Id);
            }),
            new MenuCustom("关闭所有选项卡(B)", () => workspace.CloseAllTabs()),
            MenuSeparator.Instance,
            new MenuCheck("显示编号(U)", workspace.ShowTabNumbers.Value, value => workspace.ShowTabNumbers.Value = value),
            new MenuCheck("显示状态图标(I)", workspace.ShowTabStatusIcon.Value, value => workspace.ShowTabStatusIcon.Value = value),
        });

        var windowMenu = new MenuGroup("窗口(W)", new MenuNode[]
        {
            new MenuAction("新建窗口(N)", ShellCommands.NewWindow),
            new MenuAction("新建终端(T)", ShellCommands.NewTerminal),
            new MenuAction("新建文件传输(F)", ShellCommands.NewFileTransfer),
            MenuSeparator.Instance,
            new MenuAction("打开新标签页(O)", ShellCommands.OpenNewTab),
            new MenuAction("复制当前会话(D)", ShellCommands.DuplicateSession),
            new MenuAction("关闭标签(C)", ShellCommands.CloseTab),
            MenuSeparator.Instance,
            new MenuAction("下一个标签(X)", ShellCommands.NextSessionTab),
            new MenuAction("上一个标签(V)", ShellCommands.PreviousSessionTab),
            new MenuGroup("移动到标签(M)", moveItems),
            MenuSeparator.Instance,
            new MenuAction("标签管理器(T)...", ShellCommands.OpenTabManager),
        });

        var help = new MenuGroup("帮助(H)", new MenuNode[]
        {
            new MenuAction("帮助主题(H)", ShellCommands.OpenHelp),
            MenuSeparator.Instance,
            new MenuAction("关于 MyShell(A)...", ShellCommands.About),
        });

        return [file, edit, view, tools, tabMenu, windowMenu, help];
    }

    static void Fill(NodeList target, IReadOnlyList<MenuNode> nodes, WorkspaceStore workspace)
    {
        var gestures = workspace.Shortcuts;
        int index = 0;
        foreach (var node in nodes)
        {
            // 条目在菜单里的位置当 Key：重建时按位置对上，子菜单开着的状态、键盘选中的项都留得住
            object key = index++;
            switch (node)
            {
                case MenuSeparator:
                    target.Add(new Separator { Key = key });
                    break;
                case MenuGroup group:
                    var children = new NodeList();
                    Fill(children, group.Items, workspace);
                    target.Add(new MenuItem { Key = key, Header = group.Header, Children = children });
                    break;
                case MenuAction action:
                    target.Add(new MenuItem
                    {
                        Key = key,
                        Header = action.Header,
                        InputGesture = gestures.GestureFor(action.CommandId, action.Argument),
                        OnClick = _ => workspace.RunCommand(action.CommandId, action.Argument),
                    });
                    break;
                case MenuCheck check:
                    target.Add(new MenuItem
                    {
                        Key = key,
                        Header = check.Header,
                        IsChecked = check.IsChecked,
                        InputGesture = check.CommandId is null ? null : gestures.GestureFor(check.CommandId),
                        OnClick = _ => check.Set(!check.IsChecked),
                    });
                    break;
                case MenuCustom custom:
                    target.Add(new MenuItem { Key = key, Header = custom.Header, OnClick = _ => custom.Run() });
                    break;
            }
        }
    }
}