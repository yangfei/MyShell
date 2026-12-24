using System.Globalization;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Sessions;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Files;

/// <summary>
/// 文件标签的内容（Xftp 风格的双栏）：左边本地、右边远端两个文件浏览器；本地选项卡只有本地一栏。
/// 浏览器状态放在 <see cref="WorkspaceTab.FilesState"/> 里，切到别的标签再切回来还在。
/// 两栏各自的路径在路径输入框里完整可编辑；窗口状态栏显示主机、账户、选择和传输状态。
/// </summary>
public sealed partial class FileTab : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    protected override Node Build()
    {
        FilesTabState files = Tab.FilesState ?? throw new InvalidOperationException("文件标签没有文件浏览器状态。");
        _ = files.Revision.Value;   // 路径、列表、选择变了就重建一次
        var workspace = Use<WorkspaceStore>();
        int tabFocus = Tab.FocusRequest.Value;
        UseEffect(() =>
        {
            if (tabFocus > 0) files.FocusRequest.Value = files.FocusRequest.Value + 1;
            return null;
        }, tabFocus);

        var root = new Div { Class = "sh-files" };
        var panes = new Div { Class = "sh-files-panes" };
        panes.Children.Add(new FilePaneView
        {
            Key = "local",
            Workspace = workspace,
            Pane = files.Local,
            Files = files,
            Revision = files.Revision,
            Side = "local",
            Title = "本地",
        });
        if (!files.IsLocalOnly)
        {
            panes.Children.Add(new FilePaneView
            {
                Key = "remote",
                Workspace = workspace,
                Pane = files.Remote,
                Files = files,
                Revision = files.Revision,
                Side = "remote",
                Title = "远端",
            });
        }
        root.Children.Add(panes);
        if (!files.IsLocalOnly) root.Children.Add(new TransferPanel { Key = "transfer", Queue = files.Transfer });
        return root;
    }
}

/// <summary>
/// 文件标签里的一栏（本地或远端）：后退/前进/上级/刷新按钮、路径输入框、文件列表和书签。
/// 单击选中（Ctrl 多选），双击文件夹进入、双击文件按方向传输；方向键在当前列表里移动，回车打开。
/// </summary>
public sealed partial class FilePaneView : Component
{
    public WorkspaceStore Workspace { get; set; } = null!;

    public FilePaneState Pane { get; set; } = null!;

    /// <summary>整个文件标签的状态（上传下载、传输队列都在里面）。</summary>
    public FilesTabState Files { get; set; } = null!;

    public State<int> Revision { get; set; } = null!;

    /// <summary>哪一栏：<c>local</c> 或 <c>remote</c>。</summary>
    public string Side { get; set; } = "local";

    public string Title { get; set; } = "";

    readonly Ref<Element> _list = new();

    protected override Node Build()
    {
        var workspace = Workspace;
        _ = Revision.Value;
        _ = Files.ActiveSide.Value;
        int focusTick = Files.FocusRequest.Value;
        FilePaneState pane = Pane;
        FilesTabState files = Files;
        FileNavigator navigator = pane.Navigator;
        bool remote = Side == "remote";
        FileSide side = remote ? FileSide.Remote : FileSide.Local;
        bool active = files.ActiveSide.Value == side || files.IsLocalOnly;
        var visible = pane.VisibleEntries;

        var root = new Div
        {
            Class = Cx("sh-files-pane", ("is-local", !remote), ("is-remote", remote), ("is-active", active)),
            AriaLabel = Title + "文件",
        };
        root.OnPointerDownCapture = _ => files.SetActiveSide(side);

        var head = new Div { Class = "sh-files-pane-head" };
        head.Children.Add(new Icon(remote ? ShellIcons.FileTransfer : ShellIcons.Desktop) { Size = "14px", Class = "sh-files-pane-icon" });
        head.Children.Add(new Div { Class = "sh-files-pane-title", Children = { new Text(Title) } });
        string countText = pane.Filter.Length > 0
            ? $"{visible.Count} / {navigator.Entries.Count} 项"
            : navigator.Entries.Count.ToString(CultureInfo.InvariantCulture) + " 项";
        head.Children.Add(new Div { Class = "sh-files-pane-count", Children = { new Text(countText) } });
        root.Children.Add(head);

        var toolbar = new Div { Class = "sh-files-toolbar" };
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowLeft, Tip = "后退", IsEnabled = navigator.CanGoBack && !pane.IsLoading, Run = () => _ = pane.GoBackAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowRight, Tip = "前进", IsEnabled = navigator.CanGoForward && !pane.IsLoading, Run = () => _ = pane.GoForwardAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowUp, Tip = "上级目录", IsEnabled = navigator.CanGoUp && !pane.IsLoading, Run = () => _ = pane.GoUpAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.Refresh, Tip = "刷新", IsEnabled = !pane.IsLoading, Run = () => _ = pane.RefreshAsync() });
        toolbar.Children.Add(new ToolButton
        {
            Class = "sh-files-bookmark-add",
            Icon = ShellIcons.Star,
            Tip = remote ? "把当前远端目录加到书签" : "把当前本地目录加到书签",
            IsEnabled = navigator.CurrentPath.Length > 0 && !pane.IsLoading,
            Run = () =>
            {
                if (workspace.AddBookmark(remote ? BookmarkSide.Remote : BookmarkSide.Local, navigator.CurrentPath) is { } bookmark)
                    workspace.ShowNotice($"已加书签：{bookmark.Name}（{bookmark.Path}）");
            },
        });
        var pathBox = new TextBoxCtl
        {
            Class = "sh-files-path",
            AriaLabel = Title + "路径",
            Text = pane.InputPath.Length > 0 ? pane.InputPath : navigator.CurrentPath,
            Watermark = remote ? "输入远端路径后回车跳转" : "输入本地路径后回车跳转",
            OnSubmit = submit =>
            {
                files.SetActiveSide(side);
                _ = pane.NavigateAsync(submit.Value);
            },
        };
        var pathHost = new Div { Class = "sh-files-pathhost", OnPointerDownCapture = _ => files.SetActiveSide(side) };
        pathHost.Children.Add(pathBox);
        toolbar.Children.Add(pathHost);
        root.Children.Add(toolbar);

        // 书签条：这一栏对应的书签，点名字跳过去，点 × 删掉
        var sideBookmarks = workspace.Bookmarks.Value
            .Where(bookmark => bookmark.Side == (remote ? BookmarkSide.Remote : BookmarkSide.Local))
            .ToList();
        if (sideBookmarks.Count > 0)
        {
            var strip = new Div { Class = "sh-files-bookmarks" };
            strip.Children.Add(new Div { Class = "sh-files-bookmarks-label", Children = { new Text("书签：") } });
            foreach (Bookmark bookmark in sideBookmarks)
            {
                Bookmark current = bookmark;
                bool isActive = string.Equals(navigator.CurrentPath, current.Path, pane.FileSystem.PathComparison);
                var chip = new Div
                {
                    Key = "bookmark:" + current.Path,
                    Class = Cx("sh-bookmark", ("is-active", isActive)),
                    AriaLabel = "书签 " + current.Name,
                };
                chip.Attributes["title"] = current.Path;
                chip.OnClick = e => { _ = pane.NavigateAsync(current.Path); };
                chip.Children.Add(new Div { Class = "sh-bookmark-name", Children = { new Text(current.Name) } });
                var remove = new Div
                {
                    Class = "sh-bookmark-remove",
                    Role = Role.Button,
                    AriaLabel = "删除书签 " + current.Name,
                    Children = { new Text("×") },
                };
                remove.Attributes["title"] = "删除书签";
                remove.OnClick = e =>
                {
                    e.StopPropagation();
                    workspace.RemoveBookmark(current.Side, current.Path);
                };
                chip.Children.Add(remove);
                strip.Children.Add(chip);
            }
            root.Children.Add(strip);
        }

        var listHead = new Div { Class = "sh-files-listhead" };
        listHead.Children.Add(new Div { Class = "sh-files-col-name", Children = { new Text("名称") } });
        listHead.Children.Add(new Div { Class = "sh-files-col-size", Children = { new Text("大小") } });
        listHead.Children.Add(new Div { Class = "sh-files-col-time", Children = { new Text("修改时间") } });
        root.Children.Add(listHead);

        var list = new Div { Class = "sh-files-list", Ref = _list, TabIndex = 0, AriaLabel = Title + "文件列表" };
        list.OnKeyDown = e => OnListKeyDown(e, pane, files, side);
        list.OnPointerDownCapture = _ =>
        {
            files.SetActiveSide(side);
            _list.Current?.Focus();
        };
        list.OnPointerDown = e =>
        {
            if (e.Button != PointerButtons.Left || !ReferenceEquals(e.Target, e.CurrentTarget)) return;
            files.SetActiveSide(side);
            pane.ClearSelection();
            _list.Current?.Focus();
        };
        list.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right || e.Target is not null && !ReferenceEquals(e.Target, e.CurrentTarget)) return;
            files.SetActiveSide(side);
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, BlankMenu(workspace, files, pane, side, remote));
        };
        if (pane.IsLoading && navigator.Entries.Count == 0)
            list.Children.Add(new Div { Class = "sh-files-empty", Children = { new Text("正在读取…") } });
        else if (navigator.Error is { } error && navigator.Entries.Count == 0)
            list.Children.Add(new Div { Class = "sh-files-error", Children = { new Text(error) } });
        else if (visible.Count == 0)
            list.Children.Add(new Div { Class = "sh-files-empty", Children = { new Text(pane.Filter.Length > 0 ? "没有匹配的文件。" : "这个文件夹是空的。") } });
        foreach (FileSystemEntry entry in visible)
            list.Children.Add(Row(workspace, pane, entry, remote, side, files));
        root.Children.Add(list);

        // 错误只在对应栏底部显示一行，避免多行重复挤压列表
        bool staleError = navigator.Error is not null && navigator.Entries.Count > 0;
        if (staleError)
        {
            var footer = new Div { Class = "sh-files-footer" };
            footer.Children.Add(new Div
            {
                Class = "sh-files-footer-text is-error",
                Children = { new Text(navigator.Error!) },
            });
            footer.Attributes["title"] = navigator.Error!;
            root.Children.Add(footer);
        }

        // 焦点请求：切到这个文件标签或当前栏时，把方向键焦点放进列表
        UseEffect(() =>
        {
            if (focusTick >= 0 && active) Root?.RequestAfterLayout(() => _list.Current?.Focus());
            return null;
        }, focusTick);
        return root;
    }

    void OnListKeyDown(KeyEvent e, FilePaneState pane, FilesTabState files, FileSide side)
    {
        if (e.Modifiers != KeyModifiers.None) return;
        if (e.Key == "ArrowDown")
        {
            pane.StepSelection(1);
            e.PreventDefault();
            e.StopPropagation();
            Root?.RequestAfterLayout(() => _list.Current?.Focus());
        }
        else if (e.Key == "ArrowUp")
        {
            pane.StepSelection(-1);
            e.PreventDefault();
            e.StopPropagation();
            Root?.RequestAfterLayout(() => _list.Current?.Focus());
        }
        else if (e.Key == "Backspace")
        {
            files.SetActiveSide(side);
            _ = pane.GoUpAsync();
            e.PreventDefault();
            e.StopPropagation();
        }
        else if (e.Key == "Enter")
        {
            if (pane.SelectedEntry is not { } entry) return;
            e.PreventDefault();
            e.StopPropagation();
            if (entry.IsDirectory) _ = pane.OpenAsync(entry);
            else if (side == FileSide.Remote) _ = files.DownloadAsync(entry);
            else _ = files.UploadAsync(entry);
        }
    }

    static Node Row(WorkspaceStore workspace, FilePaneState pane, FileSystemEntry entry, bool remote, FileSide side, FilesTabState files)
    {
        bool selected = pane.IsSelected(entry.Name);
        var row = new Div
        {
            Key = entry.Name,
            Class = Cx("sh-files-row", ("is-dir", entry.IsDirectory), ("is-link", entry.IsSymbolicLink), ("is-selected", selected)),
            AriaLabel = entry.Name,
        };
        row.OnClick = e =>
        {
            files.SetActiveSide(side);
            bool additive = (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
            pane.Select(entry.Name, additive);
        };
        // 双击文件夹进入；双击文件直接传输（远端双击 = 下载到本地当前目录，本地双击 = 上传到远端当前目录）
        row.OnDoubleClick = e =>
        {
            files.SetActiveSide(side);
            pane.Select(entry.Name);
            if (entry.IsDirectory) _ = pane.OpenAsync(entry);
            else if (remote) _ = files.DownloadAsync(entry);
            else _ = files.UploadAsync(entry);
        };
        row.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            files.SetActiveSide(side);
            if (!pane.IsSelected(entry.Name)) pane.Select(entry.Name);
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, RowMenu(workspace, files, pane, entry, remote, side));
        };

        var nameCell = new Div { Class = "sh-files-col-name" };
        SvgDocument icon = entry.Kind switch
        {
            FileEntryKind.Directory => ShellIcons.Folder,
            FileEntryKind.SymbolicLink => ShellIcons.Link,
            _ => ShellIcons.File,
        };
        nameCell.Children.Add(new Icon(icon) { Size = "14px", Class = "sh-files-row-icon" });
        var name = new Div { Class = "sh-files-cell-text", Children = { new Text(entry.Name) } };
        name.Attributes["title"] = entry.Name;
        nameCell.Children.Add(name);
        row.Children.Add(nameCell);
        row.Children.Add(new Div { Class = "sh-files-col-size", Children = { new Text(entry.IsDirectory ? "" : FormatSize(entry.Size)) } });
        row.Children.Add(new Div { Class = "sh-files-col-time", Children = { new Text(FormatTime(entry.ModifiedUtc)) } });
        return row;
    }

    // ------------------------------------------------------------ 右键菜单

    public static IReadOnlyList<ContextMenuItem> RowMenu(WorkspaceStore workspace, FilesTabState files, FilePaneState pane, FileSystemEntry entry, bool remote, FileSide side)
    {
        var items = new List<ContextMenuItem>();
        bool connected = files.Connection.Value == ConnectionState.Connected && files.TransferChannel is not null;
        string copyPathGesture = workspace.FileShortcuts.GestureFor(ShellCommands.CopyPath) ?? "Ctrl+Shift+F";
        string editGesture = workspace.FileShortcuts.GestureFor(ShellCommands.EditWithNotepad) ?? "Ctrl+E";
        if (entry.IsDirectory)
        {
            items.Add(new ContextMenuItem("打开(O)", () => { _ = pane.OpenAsync(entry); }));
            if (remote)
            {
                if (files.SourceTab?.State.Value == ConnectionState.Connected)
                {
                    items.Add(new ContextMenuItem("在终端中打开(T)", () => files.OpenInTerminal(entry.FullPath)));
                }
                if (files.Remote.FileSystem.SupportsPermissions)
                    items.Add(new ContextMenuItem("权限(P)…", () => { _ = files.EditPermissionsAsync(entry); }));
            }
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("复制路径(Y)", () => _ = workspace.CopyAsync(entry.FullPath), copyPathGesture));
            items.Add(new ContextMenuItem("刷新(R)", () => { _ = pane.RefreshAsync(); }, "F5"));
        }
        else if (remote)
        {
            // 远端文件：传输在前，打开 / 编辑、复制路径、权限按组放置；无可回传副本时禁用回传
            items.Add(new ContextMenuItem("传输：下载到本地(T)", () => { _ = files.DownloadAsync(entry); }, IsEnabled: connected));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("打开(O)", () => { _ = files.OpenRemoteFileAsync(entry); }));
            items.Add(new ContextMenuItem("用记事本编辑(E)", () => { _ = files.OpenForEditAsync(entry); }, editGesture));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("复制路径(Y)", () => _ = workspace.CopyAsync(entry.FullPath), copyPathGesture));
            items.Add(ContextMenuItem.Separator);
            if (files.Remote.FileSystem.SupportsPermissions)
                items.Add(new ContextMenuItem("权限(P)…", () => { _ = files.EditPermissionsAsync(entry); }));
            items.Add(new ContextMenuItem("上传已修改的文件(U)", () => { _ = files.UploadEditedAsync(entry); }, IsEnabled: files.HasEditedCopy(entry)));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("刷新(R)", () => { _ = pane.RefreshAsync(); }, "F5"));
        }
        else
        {
            items.Add(new ContextMenuItem("传输：上传到远端(T)", () => { _ = files.UploadAsync(entry); }, IsEnabled: connected));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("编辑(E)", () => files.OpenLocalFile(entry), editGesture));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("复制路径(Y)", () => _ = workspace.CopyAsync(entry.FullPath), copyPathGesture));
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("刷新(R)", () => { _ = pane.RefreshAsync(); }, "F5"));
        }
        return items;
    }

    public static IReadOnlyList<ContextMenuItem> BlankMenu(WorkspaceStore workspace, FilesTabState files, FilePaneState pane, FileSide side, bool remote)
    {
        var items = new List<ContextMenuItem>();
        var bookmarks = workspace.Bookmarks.Value.Where(bookmark => bookmark.Side == (remote ? BookmarkSide.Remote : BookmarkSide.Local)).ToList();
        var bookmarkItems = new List<ContextMenuItem>
        {
            new("添加书签(A)", () =>
            {
                if (workspace.AddBookmark(remote ? BookmarkSide.Remote : BookmarkSide.Local, pane.Navigator.CurrentPath) is { } bookmark)
                    workspace.ShowNotice($"已加书签：{bookmark.Name}（{bookmark.Path}）");
            }),
        };
        if (bookmarks.Count > 0)
        {
            bookmarkItems.Add(ContextMenuItem.Separator);
            foreach (var bookmark in bookmarks)
            {
                var target = bookmark;
                bookmarkItems.Add(new ContextMenuItem(target.Name, () => { _ = pane.NavigateAsync(target.Path); }));
            }
        }
        items.Add(new ContextMenuItem("书签(B)", null, Children: bookmarkItems));
        items.Add(new ContextMenuItem("复制文件夹路径(C)", () => _ = workspace.CopyAsync(pane.Navigator.CurrentPath), workspace.FileShortcuts.GestureFor(ShellCommands.CopyFolderPath) ?? "Ctrl+Shift+R"));
        items.Add(new ContextMenuItem("刷新(E)", () => { _ = pane.RefreshAsync(); }, "F5"));
        if (remote)
        {
            if (files.SourceTab?.State.Value == ConnectionState.Connected)
                items.Add(new ContextMenuItem("在终端中打开当前目录(T)", () => files.OpenInTerminal(pane.Navigator.CurrentPath)));
            if (files.CanReturnToTerminal)
                items.Add(new ContextMenuItem("返回原终端(R)", files.ReturnToTerminal));
        }
        return items;
    }

    /// <summary>把字节数写成「512 B」「1.5 KB」「2 MB」这样。</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "";
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double value = bytes / 1024.0;
        string unit = "KB";
        if (value >= 1024) { value /= 1024; unit = "MB"; }
        if (value >= 1024) { value /= 1024; unit = "GB"; }
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + unit;
    }

    /// <summary>修改时间写成「2026-12-23 09:30」（本地时区）；没有修改时间时写「—」。</summary>
    public static string FormatTime(DateTime? modifiedUtc) =>
        modifiedUtc is { } time ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
}