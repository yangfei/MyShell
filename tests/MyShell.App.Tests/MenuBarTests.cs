using MyShell.App.Shell;
using MyShell.Core.Config;

namespace MyShell.App.Tests;

/// <summary>菜单栏：终端页按 Xshell 8、文件页按 Xftp 8，顶级顺序、条目、助记字母唯一和已实现命令可达。</summary>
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
    public void 终端页顶级菜单按Xshell顺序且每个菜单都有分隔线()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            var tree = MenuBar.CreateMenuTree(workspace);

            string[] headers = ["文件(F)", "编辑(E)", "查看(V)", "工具(T)", "选项卡(B)", "窗口(W)", "帮助(H)"];
            Assert.Equal(headers, tree.Select(menu => menu.Header));
            Assert.All(tree, menu => Assert.Contains(menu.Items, node => node is MenuSeparator));

            var fileNodes = Flatten(tree[0].Items).ToList();
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.NewSession && action.Header.StartsWith("新建"));
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.OpenSession);
            Assert.Contains(fileNodes, node => node is MenuGroup group && group.Header.StartsWith("传输"));
            Assert.Contains(fileNodes, node => node is MenuGroup group && group.Header.StartsWith("日志"));
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.SessionProperties);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.ImportSessions);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.ExitApp);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.Disconnect && action.Header.StartsWith("断开"));
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.Reconnect && action.Header.StartsWith("重新连接(C)"));

            var tabMenu = tree[4];
            var tabNodes = Flatten(tabMenu.Items).ToList();
            Assert.Contains(tabNodes, node => node is MenuCheck check && check.Header.Contains("显示编号"));
            Assert.Contains(tabNodes, node => node is MenuCheck check && check.Header.Contains("显示状态图标"));
            Assert.Contains(tabNodes, node => node is MenuGroup group && group.Header.Contains("新选项卡组"));
            Assert.Contains(tabNodes, node => node is MenuGroup group && group.Header.Contains("排列"));
            Assert.DoesNotContain(tabNodes, node => node is MenuAction action && action.CommandId == ShellCommands.DuplicateSession);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 文件页顶级菜单按Xftp顺序_命令菜单在工具前且窗口菜单文件在前()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            workspace.OpenLocalFilesTab();
            var tree = MenuBar.CreateMenuTree(workspace);

            string[] headers = ["文件(F)", "编辑(E)", "查看(V)", "命令(C)", "工具(T)", "窗口(W)", "帮助(H)"];
            Assert.Equal(headers, tree.Select(menu => menu.Header));
            Assert.All(tree.Where(menu => menu.Items.Count > 2), menu => Assert.Contains(menu.Items, node => node is MenuSeparator));

            var commandHeaders = tree[3].Items.Where(node => node is MenuAction).Select(node => node.Header).ToList();
            Assert.Equal(2, commandHeaders.Take(2).Count(header => header.StartsWith("向右传输") || header.StartsWith("向左传输")));
            Assert.StartsWith("向右传输", commandHeaders[0]);
            Assert.StartsWith("向左传输", commandHeaders[1]);

            var windowActions = tree[5].Items.OfType<MenuAction>().Select(action => action.Header).ToList();
            int file = windowActions.FindIndex(header => header.Contains("新建文件传输"));
            int terminal = windowActions.FindIndex(header => header.Contains("新建终端"));
            Assert.True(file >= 0 && terminal > file, "窗口菜单里新建文件传输在新建终端之前");

            var fileNodes = Flatten(tree[0].Items).ToList();
            Assert.DoesNotContain(fileNodes, node => node is MenuAction action && action.CommandId is ShellCommands.ZmodemReceive or ShellCommands.ZmodemSend or ShellCommands.StartLogging or ShellCommands.OpenOptions);
            Assert.Contains(fileNodes, node => node is MenuAction action && action.CommandId == ShellCommands.Reconnect);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void 同一层的助记字母不重复()
    {
        string root = "";
        try
        {
            var workspace = CreateWorkspace(out root);
            CheckMnemonics(MenuBar.CreateMenuTree(workspace), "终端页");
            workspace.OpenLocalFilesTab();
            CheckMnemonics(MenuBar.CreateMenuTree(workspace), "文件页");
        }
        finally
        {
            Cleanup(root);
        }
    }

    static void CheckMnemonics(IEnumerable<MenuGroup> tree, string what)
    {
        foreach (var group in tree) CheckLevel(group.Items, what + " / " + group.Header);
    }

    static void CheckLevel(IReadOnlyList<MenuNode> nodes, string path)
    {
        var seen = new Dictionary<char, string>();
        foreach (var node in nodes)
        {
            if (node is MenuSeparator) continue;
            char? key = MenuMnemonic.Parse(node.Header);
            if (key is { } letter)
            {
                Assert.False(seen.TryGetValue(letter, out string? previous), $"{path} 里助记字母 {letter} 重复：「{previous}」和「{node.Header}」");
                seen[letter] = node.Header;
            }
            if (node is MenuGroup group) CheckLevel(group.Items, path + " / " + group.Header);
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
                ShellCommands.NewLocalTerminal, ShellCommands.NewTerminal, ShellCommands.NewWindow,
                ShellCommands.OpenTabManager, ShellCommands.ImportSessions, ShellCommands.ExitApp,
                ShellCommands.SessionProperties, ShellCommands.DefaultSessionProperties,
                ShellCommands.FocusSessionTab, ShellCommands.Disconnect, ShellCommands.Reconnect,
                ShellCommands.CloseTab,
                ShellCommands.NextSessionTab, ShellCommands.PreviousSessionTab, ShellCommands.MoveSessionTab,
                ShellCommands.WindowPrevious, ShellCommands.WindowNext,
                ShellCommands.SelectAll, ShellCommands.Copy, ShellCommands.Paste, ShellCommands.PasteSelection,
                ShellCommands.Find, ShellCommands.FindNext, ShellCommands.FindPrevious, ShellCommands.FocusComposeBar,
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
                ShellCommands.OpenHelp, ShellCommands.About,
            ];
            var missing = implemented.Where(id => !commands.Contains(id)).ToList();
            Assert.Empty(missing);

            var moveArgs = ActionsFor(workspace, ShellCommands.MoveSessionTab).Select(action => action.Argument).ToHashSet();
            Assert.Equal(Enumerable.Range(1, 10).ToHashSet(), moveArgs);
            var quickArgs = ActionsFor(workspace, ShellCommands.QuickCommand).Select(action => action.Argument).ToHashSet();
            Assert.Equal(Enumerable.Range(1, 12).ToHashSet(), quickArgs);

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
