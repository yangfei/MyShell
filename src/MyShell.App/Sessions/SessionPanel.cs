using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using AwAUI.Controls;

namespace MyShell.App.Sessions;

/// <summary>会话管理器面板：顶部一排小按钮、搜索框、分组和会话的树。</summary>
public sealed partial class SessionPanel : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.SessionPanelOpen.Value is false) return new Div { Style = "display:none" };

        var panel = new Div { Class = "sh-session-panel", Style = $"width: {workspace.SessionPanelWidth.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}px;" };
        panel.Children.Add(new SessionPanelHead());
        panel.Children.Add(new SessionSearchBox());
        panel.Children.Add(new SessionTree());
        return panel;
    }
}

/// <summary>面板顶部的一排小按钮。</summary>
sealed partial class SessionPanelHead : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var head = new Div { Class = "sh-panel-head" };
        head.Children.Add(new Div { Class = "sh-panel-title", Children = { new Text("会话") } });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Plus, Tip = "新建会话", Run = () => workspace.RunCommand(ShellCommands.NewSession) });
        head.Children.Add(new ToolButton { Icon = ShellIcons.FolderPlus, Tip = "新建文件夹", Run = () => workspace.CreateFolder(null) });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Import, Tip = "导入 Xshell / Xftp 会话", Run = () => workspace.RunCommand(ShellCommands.ImportSessions) });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Properties, Tip = "属性", Run = () => workspace.RunCommand(ShellCommands.SessionProperties) });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Close, Tip = "隐藏会话管理器", Run = () => workspace.SessionPanelOpen.Value = false });
        return head;
    }
}

/// <summary>搜索框：输入文字后树里只留名称、主机、用户名或说明含关键字的会话。</summary>
sealed partial class SessionSearchBox : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        int request = workspace.SessionSearchFocusRequest.Value;
        UseEffect(() =>
        {
            if (request > 0) _input.Current?.Focus(new FocusOptions { SelectText = true });
            return null;
        }, request);

        var box = new Div { Class = "sh-panel-search" };
        box.Children.Add(new TextBox
        {
            Ref = _input,
            Watermark = "搜索会话(S)",
            TextChanged = value => workspace.SessionFilter.Value = value.Trim(),
            OnSubmit = _ =>
            {
                // 回车：搜索结果只有一个会话时直接连它
                var rows = SessionTreeBuilder.Build(workspace.Catalog.Value, workspace.SessionFilter.Value, workspace.CollapsedFolders.Value);
                if (rows.Count == 1 && rows[0].Session is { } only) workspace.OpenEntry(only);
            },
        });
        return box;
    }

    readonly Ref<Element> _input = new();
}

/// <summary>分组和会话的树。</summary>
sealed partial class SessionTree : Component
{
    readonly Ref<Element> _tree = new();




    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var rows = SessionTreeBuilder.Build(workspace.Catalog.Value, workspace.SessionFilter.Value, workspace.CollapsedFolders.Value);

        var tree = new Div { Class = "sh-tree", Ref = _tree };
        tree.OnPointerUp = e =>
        {
            // 空白处按右键：新建、导入、刷新
            if (e.Button == PointerButtons.Right && e.Target == _tree.Current)
                workspace.ShowContextMenu(e.Position.X, e.Position.Y, SessionMenus.Blank(workspace, ""));
        };
        if (rows.Count == 0)
        {
            tree.Children.Add(new Div
            {
                Class = "sh-tree-empty",
                Children = { new Text(workspace.Catalog.Value.Sessions.Count == 0 ? "还没有会话。点上面的「新建」，或者导入 Xshell / Xftp 的会话。" : "没有匹配的会话。") },
            });
        }
        foreach (var row in rows)
        {
            if (row.Session is { } entry) tree.Children.Add(new SessionRowView { Key = "s:" + entry.Id, Row = row });
            else tree.Children.Add(new SessionRowView { Key = "f:" + row.Path, Row = row });
        }
        foreach (var problem in workspace.Catalog.Value.Problems)
            tree.Children.Add(new Div { Class = "sh-tree-empty", Children = { new Text("有会话文件读不了：" + problem.Message) } });
        return tree;
    }
}

/// <summary>树里的一行。</summary>
sealed partial class SessionRowView : Component
{
    public SessionRow Row { get; set; } = null!;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var row = Row;
        bool isFolder = row.IsFolder;
        bool selected = isFolder ? workspace.SelectedFolder.Value == row.Path : workspace.SelectedSessionId.Value == row.Session!.Id;
        // 正在跑的会话名字加粗
        bool running = !isFolder && workspace.Tabs.Value.Any(t => t.Kind is TabKind.Terminal or TabKind.Rdp && t.Entry.Id == row.Session!.Id && IsLive(t.State.Value));

        var view = new Div
        {
            Class = Cx("sh-tree-row", ("is-folder", isFolder), ("is-selected", selected), ("is-running", running)),
            Style = $"padding-left: {row.Depth * 15 + 4}px;",
        };
        view.OnClick = _ => Select(workspace, row);
        view.OnDoubleClick = _ =>
        {
            if (row.Session is { } entry) workspace.OpenEntry(entry);
            else workspace.ToggleFolder(row.Path);
        };
        view.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            Select(workspace, row);
            workspace.ShowContextMenu(e.Position.X, e.Position.Y,
                row.Session is { } entry ? SessionMenus.Session(workspace, entry) : SessionMenus.Folder(workspace, row.Path));
        };

        // 分组前面是折叠箭头（点它只切换折叠，不改变选中）
        var twisty = new Div { Class = "sh-tree-twisty" };
        if (isFolder)
        {
            twisty.OnClick = e => { e.StopPropagation(); workspace.ToggleFolder(row.Path); };
            twisty.Children.Add(new Icon(workspace.CollapsedFolders.Value.Contains(row.Path) ? ShellIcons.ChevronRight : ShellIcons.ChevronDown) { Size = "13px" });
        }
        view.Children.Add(twisty);
        view.Children.Add(new Icon(isFolder ? ShellIcons.Folder : ShellIcons.ForSession(row.Session!)) { Size = "15px", Class = "sh-tree-icon" });
        var name = new Div { Class = "sh-tree-name", Children = { new Text(row.Name) } };
        name.Attributes["title"] = isFolder ? row.Path : SessionMenus.Describe(row.Session!);
        view.Children.Add(name);
        return view;
    }

    static bool IsLive(ConnectionState state) => state is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting;

    static void Select(WorkspaceStore workspace, SessionRow row)
    {
        if (row.Session is { } entry)
        {
            workspace.SelectedSessionId.Value = entry.Id;
            workspace.SelectedFolder.Value = null;
        }
        else
        {
            workspace.SelectedFolder.Value = row.Path;
            workspace.SelectedSessionId.Value = null;
        }
    }
}

/// <summary>会话管理器里的右键菜单。</summary>
static class SessionMenus
{
    /// <summary>鼠标停在会话上时显示的说明。</summary>
    public static string Describe(SessionEntry entry)
    {
        string target = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
        string user = entry.UserName.Length > 0 ? entry.UserName + "@" : "";
        string note = entry.Note ?? "";
        return note.Length > 0 ? $"{user}{target}\n{note}" : user + target;
    }

    public static IReadOnlyList<ContextMenuItem> Session(WorkspaceStore workspace, SessionEntry entry) =>
    [
        // 正在跑的会话在「连接」前面有勾
        new("连接(C)", () => workspace.OpenEntry(entry), null, workspace.IsRunning(entry)),
        new("在新标签中打开(W)", () => workspace.OpenEntry(entry)),
        ContextMenuItem.Separator,
        new("属性(P)...", () => workspace.ShowSessionProperties(entry), "Alt+P"),
        ContextMenuItem.Separator,
        new("重命名(R)", () => _ = workspace.RenameSessionAsync(entry), "F2"),
        new("删除(D)", () => _ = workspace.DeleteSessionAsync(entry), "Del"),
    ];

    public static IReadOnlyList<ContextMenuItem> Folder(WorkspaceStore workspace, string folder) =>
    [
        new("新建会话(N)...", () => workspace.ShowSessionProperties(null, folder)),
        new("新建文件夹(F)...", () => workspace.CreateFolder(folder)),
        ContextMenuItem.Separator,
        new("重命名(R)", () => _ = workspace.RenameFolderAsync(folder)),
        new("删除(D)", () => _ = workspace.DeleteFolderAsync(folder), "Del"),
    ];

    public static IReadOnlyList<ContextMenuItem> Blank(WorkspaceStore workspace, string folder) =>
    [
        new("新建会话(N)...", () => workspace.ShowSessionProperties(null, folder), "Alt+N"),
        new("新建文件夹(F)...", () => workspace.CreateFolder(folder)),
        ContextMenuItem.Separator,
        new("导入 Xshell / Xftp 会话(I)...", () => workspace.RunCommand(ShellCommands.ImportSessions)),
        new("刷新(R)", workspace.ReloadCatalog),
    ];
}
