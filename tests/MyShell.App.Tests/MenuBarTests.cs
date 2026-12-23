using MyShell.App.Shell;
using MyShell.Core.Config;

namespace MyShell.App.Tests;

/// <summary>菜单栏：顶级菜单、分隔线、探针依赖的条目，以及所有已实现操作都能从菜单到达。</summary>
public sealed class MenuBarTests
{
    static WorkspaceStore CreateWorkspace(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "myshell-menu-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "Local"));
        return new WorkspaceStore(paths);
    }

    static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void 顶级菜单按Xshell顺序且每个菜单都有分隔线_文件菜单保留探针依赖的条目()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var tree = MenuBar.CreateMenuTree(workspace);

            string[] headers = ["文件(F)", "编辑(E)", "查看(V)", "工具(T)", "选项卡(B)", "窗口(W)", "帮助(H)"];
            Assert.Equal(headers, tree.Select(menu => menu.Header));
            Assert.All(tree, menu => Assert.Contains(menu.Items, node => node is MenuSeparator));

            // Xshell 8 的「选项卡」菜单：标签的新建、关闭、显示编号和状态图标
            var tabMenu = tree[4];
            var tabNodes = Flatten(tabMenu.Items).ToList();
            Assert.Contains(tabNodes, node => node is MenuAction action && action.CommandId == ShellCommands.DuplicateSession);
            Assert.Contains(tabNodes, node => node is MenuCheck check && check.Header.Contains("显示编号"));
            Assert.Contains(tabNodes, node => node is MenuCheck check && check.Header.Contains("显示状态图标"));
            Assert.Contains(tabNodes, node => node is MenuGroup group && group.Header.Contains("新选项卡组"));

            var topFile = tree[0];
            var fileNodes = Flatten(topFile.Items).ToList();
            Assert.Contains(fileNodes, node => node is MenuGroup group && group.Header.Contains("新建"));
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.OpenSession);
            Assert.Contains(fileNodes, node => node is MenuGroup group && group.Header.Contains("传输"));
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.ImportSessions);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.ExitApp);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.Disconnect);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.Reconnect);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 所有已实现的操作都能从菜单到达_带参数的操作展开()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var commands = new HashSet<string>(StringComparer.Ordinal);
            foreach (var menu in MenuBar.CreateMenuTree(workspace))
                CollectCommands(menu.Items, commands);

            string[] implemented =
            [
                ShellCommands.NewSession, ShellCommands.OpenSession, ShellCommands.OpenNewTab,
                ShellCommands.NewTerminal, ShellCommands.NewWindow, ShellCommands.OpenTabManager,
                ShellCommands.ImportSessions, ShellCommands.ExitApp, ShellCommands.SessionProperties,
                ShellCommands.FocusSessionTab, ShellCommands.Disconnect, ShellCommands.Reconnect,
                ShellCommands.DuplicateSession, ShellCommands.SendBreak, ShellCommands.CloseTab,
                ShellCommands.NextSessionTab, ShellCommands.PreviousSessionTab, ShellCommands.MoveSessionTab,
                ShellCommands.SelectAll, ShellCommands.Copy, ShellCommands.Paste, ShellCommands.PasteSelection,
                ShellCommands.Find, ShellCommands.FocusComposeBar,
                ShellCommands.StartLogging, ShellCommands.StopLogging, ShellCommands.OpenLogFile,
                ShellCommands.OpenLogFolder, ShellCommands.ToggleLogTerminalCode,
                ShellCommands.ClearScreen, ShellCommands.ClearScrollback, ShellCommands.ClearScreenAndScrollback,
                ShellCommands.FocusAddressBar, ShellCommands.FocusSessionManager, ShellCommands.AlwaysOnTop,
                ShellCommands.FullScreen, ShellCommands.ChangeLayout, ShellCommands.ChooseLayoutUp,
                ShellCommands.MultipaneFullScreen, ShellCommands.SimpleLayout, ShellCommands.IncreaseFontSize,
                ShellCommands.DecreaseFontSize,
                ShellCommands.ScrollUp, ShellCommands.ScrollDown, ShellCommands.ScrollToTop, ShellCommands.ScrollToEnd,
                ShellCommands.PageUp, ShellCommands.PageDown, ShellCommands.QuickCommand,
                ShellCommands.ZmodemReceive, ShellCommands.ZmodemSend,
                ShellCommands.OpenTunnels, ShellCommands.OpenOptions, ShellCommands.OpenKeyMap,
                ShellCommands.OpenQuickCommands, ShellCommands.OpenColorSchemes, ShellCommands.OpenHighlightSets,
                ShellCommands.ManageUserKeys, ShellCommands.ManageHostKeys,
                ShellCommands.RunScript, ShellCommands.ScriptManager,
            ];
            var missing = implemented.Where(id => !commands.Contains(id)).ToList();
            Assert.Empty(missing);

            var moveArgs = ActionsFor(workspace, ShellCommands.MoveSessionTab).Select(action => action.Argument).ToHashSet();
            Assert.Equal(Enumerable.Range(1, 10).ToHashSet(), moveArgs);
            var quickArgs = ActionsFor(workspace, ShellCommands.QuickCommand).Select(action => action.Argument).ToHashSet();
            Assert.Equal(Enumerable.Range(1, 12).ToHashSet(), quickArgs);

            // 参数化操作在菜单右侧显示对应参数的快捷键
            Assert.Equal("Alt+2", workspace.Shortcuts.GestureFor(ShellCommands.MoveSessionTab, 2));
            Assert.Equal("Alt+1", workspace.Shortcuts.GestureFor(ShellCommands.MoveSessionTab));
            Assert.Equal("Ctrl+F3", workspace.Shortcuts.GestureFor(ShellCommands.QuickCommand, 3));
        }
        finally
        {
            Cleanup(root);
        }
    }

    static IEnumerable<MenuNode> Flatten(IReadOnlyList<MenuNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node is MenuGroup group)
                foreach (var child in Flatten(group.Items))
                    yield return child;
        }
    }

    static void CollectCommands(IReadOnlyList<MenuNode> nodes, HashSet<string> commands)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MenuGroup group:
                    CollectCommands(group.Items, commands);
                    break;
                case MenuAction action:
                    commands.Add(action.CommandId);
                    break;
                case MenuCheck check when check.CommandId is not null:
                    commands.Add(check.CommandId);
                    break;
            }
        }
    }

    static IEnumerable<MenuAction> ActionsFor(WorkspaceStore workspace, string commandId) =>
        MenuBar.CreateMenuTree(workspace).SelectMany(menu => Flatten(menu.Items)).OfType<MenuAction>().Where(action => action.CommandId == commandId);
}