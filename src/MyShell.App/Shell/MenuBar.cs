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
/// 菜单栏：按 Xshell 8 的分类与文字排。条目的文字沿用 Xshell 中文版（括号里是助记字母），
/// 右侧显示这个操作的默认快捷键；还没有做的功能不列进来。
/// </summary>
public sealed partial class MenuBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.MenuBarVisible.Value is false) return new Div { Style = "display:none" };

        var file = new MenuGroup("文件(F)", new MenuNode[]
        {
            new MenuGroup("新建(N)", new MenuNode[]
            {
                new MenuAction("会话(S)...", ShellCommands.NewSession),
                new MenuCustom("文件夹(F)", () => workspace.CreateFolder()),
            }),
            new MenuAction("打开(O)...", ShellCommands.OpenSession),
            new MenuAction("属性(P)...", ShellCommands.SessionProperties),
            MenuSeparator.Instance,
            new MenuAction("导入(I)...", ShellCommands.ImportSessions),
            MenuSeparator.Instance,
            new MenuAction("退出(X)", ShellCommands.ExitApp),
        });

        var edit = new MenuGroup("编辑(E)", new MenuNode[]
        {
            new MenuAction("复制(C)", ShellCommands.Copy),
            new MenuAction("粘贴(P)", ShellCommands.Paste),
            new MenuAction("全选(A)", ShellCommands.SelectAll),
            MenuSeparator.Instance,
            new MenuAction("清除屏幕(L)", ShellCommands.ClearScreen),
            new MenuAction("清除回滚缓冲区(B)", ShellCommands.ClearScrollback),
            new MenuAction("清除屏幕与回滚缓冲区(A)", ShellCommands.ClearScreenAndScrollback),
            MenuSeparator.Instance,
            new MenuAction("查找(F)...", ShellCommands.Find),
        });

        var view = new MenuGroup("查看(V)", new MenuNode[]
        {
            new MenuGroup("工具栏(T)", new MenuNode[]
            {
                new MenuCheck("菜单栏(M)", workspace.MenuBarVisible.Value, value => workspace.MenuBarVisible.Value = value),
                new MenuCheck("标准按钮(S)", workspace.ToolBarVisible.Value, value => workspace.ToolBarVisible.Value = value),
                new MenuCheck("地址栏(A)", workspace.AddressBarVisible.Value, value => workspace.AddressBarVisible.Value = value),
                new MenuCheck("会话选项卡栏(B)", workspace.TabBarVisible.Value, value => workspace.TabBarVisible.Value = value),
            }),
            MenuSeparator.Instance,
            new MenuCheck("会话管理器(M)", workspace.SessionPanelOpen.Value, value => workspace.SessionPanelOpen.Value = value, ShellCommands.FocusSessionManager),
            new MenuCheck("状态栏(B)", workspace.StatusBarVisible.Value, value => workspace.StatusBarVisible.Value = value),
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
            new MenuAction("选项(O)...", ShellCommands.OpenOptions),
        });

        var windowMenu = new MenuGroup("窗口(W)", new MenuNode[]
        {
            new MenuAction("新建窗口(N)", ShellCommands.NewWindow),
            new MenuAction("新建终端(T)", ShellCommands.NewTerminal),
            new MenuAction("新建文件传输(F)", ShellCommands.NewFileTransfer),
        });

        var help = new MenuGroup("帮助(H)", new MenuNode[]
        {
            new MenuAction("帮助主题(H)", ShellCommands.OpenHelp),
            MenuSeparator.Instance,
            new MenuAction("关于 MyShell(A)...", ShellCommands.About),
        });

        var tops = new NodeList();
        foreach (var top in new MenuGroup[] { file, edit, view, tools, windowMenu, help })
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
                        InputGesture = gestures.GestureFor(action.CommandId),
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
