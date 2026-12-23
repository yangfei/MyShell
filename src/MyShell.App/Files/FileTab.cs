using System.Globalization;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Files;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Files;

/// <summary>
/// 文件标签的内容（Xftp 风格的双栏）：左边本地、右边远端两个文件浏览器，底部状态栏显示两边的当前路径。
/// 浏览器状态放在 <see cref="WorkspaceTab.FilesState"/> 里，切到别的标签再切回来还在。
/// </summary>
public sealed partial class FileTab : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    protected override Node Build()
    {
        FilesTabState files = Tab.FilesState ?? throw new InvalidOperationException("文件标签没有文件浏览器状态。");
        _ = files.Revision.Value;   // 路径、列表、选择变了就重建一次

        var root = new Div { Class = "sh-files" };
        var panes = new Div { Class = "sh-files-panes" };
        panes.Children.Add(new FilePaneView { Key = "local", Pane = files.Local, Files = files, Revision = files.Revision, Side = "local", Title = "本地" });
        panes.Children.Add(new FilePaneView { Key = "remote", Pane = files.Remote, Files = files, Revision = files.Revision, Side = "remote", Title = "远端" });
        root.Children.Add(panes);
        root.Children.Add(new TransferPanel { Key = "transfer", Queue = files.Transfer });

        var status = new Div { Class = "sh-files-statusbar" };
        status.Children.Add(new Div { Class = "sh-files-status-item sh-files-status-local", Children = { new Text(StatusPath(files.Local, "本地")) } });
        status.Children.Add(new Div { Class = "sh-files-status-item sh-files-status-remote", Children = { new Text(StatusPath(files.Remote, "远端")) } });
        root.Children.Add(status);
        return root;
    }

    static string StatusPath(FilePaneState pane, string side)
    {
        string path = pane.Navigator.CurrentPath;
        string value = path.Length > 0 ? path : pane.IsLoading ? "正在读取…" : "还没有打开";
        return side + "：" + value;
    }
}

/// <summary>
/// 文件标签里的一栏（本地或远端）：后退/前进/上级/刷新按钮、路径输入框、文件列表和底部路径。
/// 列表按文件夹在前、名称排序；单击选中，双击文件夹进入。
/// </summary>
public sealed partial class FilePaneView : Component
{
    public FilePaneState Pane { get; set; } = null!;

    /// <summary>整个文件标签的状态（上传下载、传输队列都在里面）。</summary>
    public FilesTabState Files { get; set; } = null!;

    public State<int> Revision { get; set; } = null!;

    /// <summary>哪一栏：<c>local</c> 或 <c>remote</c>。</summary>
    public string Side { get; set; } = "local";

    public string Title { get; set; } = "";

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision.Value;
        FilePaneState pane = Pane;
        FilesTabState files = Files;
        FileNavigator navigator = pane.Navigator;
        bool remote = Side == "remote";

        var root = new Div
        {
            Class = Cx("sh-files-pane", ("is-local", !remote), ("is-remote", remote)),
            AriaLabel = Title + "文件",
        };

        var head = new Div { Class = "sh-files-pane-head" };
        head.Children.Add(new Icon(remote ? ShellIcons.FileTransfer : ShellIcons.Desktop) { Size = "14px", Class = "sh-files-pane-icon" });
        head.Children.Add(new Div { Class = "sh-files-pane-title", Children = { new Text(Title) } });
        head.Children.Add(new Div { Class = "sh-files-pane-count", Children = { new Text(navigator.Entries.Count.ToString(CultureInfo.InvariantCulture) + " 项") } });
        root.Children.Add(head);

        var toolbar = new Div { Class = "sh-files-toolbar" };
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowLeft, Tip = "后退", IsEnabled = navigator.CanGoBack && !pane.IsLoading, Run = () => _ = pane.GoBackAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowRight, Tip = "前进", IsEnabled = navigator.CanGoForward && !pane.IsLoading, Run = () => _ = pane.GoForwardAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowUp, Tip = "上级目录", IsEnabled = navigator.CanGoUp && !pane.IsLoading, Run = () => _ = pane.GoUpAsync() });
        toolbar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, Tip = "刷新", IsEnabled = !pane.IsLoading, Run = () => _ = pane.RefreshAsync() });
        if (remote)
        {
            toolbar.Children.Add(new ToolButton
            {
                Class = "sh-files-transfer-button",
                Text = "← 下载",
                Tip = "下载选中的文件到本地当前目录",
                IsEnabled = files.CanDownload,
                Run = () => files.DownloadSelected(),
            });
        }
        else
        {
            toolbar.Children.Add(new ToolButton
            {
                Class = "sh-files-transfer-button",
                Text = "上传 →",
                Tip = "上传选中的文件到远端当前目录",
                IsEnabled = files.CanUpload,
                Run = () => files.UploadSelected(),
            });
        }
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
        toolbar.Children.Add(new TextBoxCtl
        {
            Class = "sh-files-path",
            AriaLabel = Title + "路径",
            Text = pane.InputPath.Length > 0 ? pane.InputPath : navigator.CurrentPath,
            Watermark = remote ? "输入远端路径后回车跳转" : "输入本地路径后回车跳转",
            OnSubmit = submit => _ = pane.NavigateAsync(submit.Value),
        });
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
                bool active = string.Equals(navigator.CurrentPath, current.Path, pane.FileSystem.PathComparison);
                var chip = new Div
                {
                    Key = "bookmark:" + current.Path,
                    Class = Cx("sh-bookmark", ("is-active", active)),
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

        var list = new Div { Class = "sh-files-list" };
        if (pane.IsLoading && navigator.Entries.Count == 0)
            list.Children.Add(new Div { Class = "sh-files-empty", Children = { new Text("正在读取…") } });
        else if (navigator.Error is { } error)
            list.Children.Add(new Div { Class = "sh-files-error", Children = { new Text(error) } });
        else if (navigator.Entries.Count == 0)
            list.Children.Add(new Div { Class = "sh-files-empty", Children = { new Text("这个文件夹是空的。") } });
        foreach (FileSystemEntry entry in navigator.Entries)
            list.Children.Add(Row(pane, entry, remote, files, workspace));
        root.Children.Add(list);

        bool staleError = navigator.Error is not null && navigator.Entries.Count > 0;
        string footerText = staleError ? navigator.Error!
            : pane.IsLoading ? "正在读取…"
            : navigator.CurrentPath;
        var footer = new Div { Class = "sh-files-footer" };
        footer.Children.Add(new Div
        {
            Class = Cx("sh-files-footer-text", ("is-error", staleError)),
            Children = { new Text(footerText) },
        });
        footer.Attributes["title"] = footerText;
        root.Children.Add(footer);
        return root;
    }

    static Node Row(FilePaneState pane, FileSystemEntry entry, bool remote, FilesTabState files, WorkspaceStore workspace)
    {
        bool selected = string.Equals(pane.SelectedName, entry.Name, StringComparison.Ordinal);
        var row = new Div
        {
            Key = entry.Name,
            Class = Cx("sh-files-row", ("is-dir", entry.IsDirectory), ("is-link", entry.IsSymbolicLink), ("is-selected", selected)),
            AriaLabel = entry.Name,
        };
        row.OnClick = _ => pane.Select(entry.Name);
        // 双击文件夹进入；双击文件直接传输（远端双击 = 下载到本地当前目录，本地双击 = 上传到远端当前目录）
        row.OnDoubleClick = e =>
        {
            pane.Select(entry.Name);
            if (entry.IsDirectory) _ = pane.OpenAsync(entry);
            else if (remote) files.Download(entry);
            else files.Upload(entry);
        };
        row.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            pane.Select(entry.Name);
            var items = new List<ContextMenuItem>();
            if (entry.IsDirectory)
            {
                items.Add(new ContextMenuItem("打开(O)", () => { _ = pane.OpenAsync(entry); }));
                if (remote)
                {
                    items.Add(new ContextMenuItem("在终端中打开(T)", () => files.OpenInTerminal(entry.FullPath)));
                    if (files.Remote.FileSystem.SupportsPermissions)
                        items.Add(new ContextMenuItem("权限(P)…", () => { _ = files.EditPermissionsAsync(entry); }));
                }
            }
            else if (remote)
            {
                items.Add(new ContextMenuItem("传输：下载到本地(T)", () => files.Download(entry)));
                items.Add(new ContextMenuItem("用记事本编辑(E)", () => { _ = files.OpenForEditAsync(entry); }));
                items.Add(new ContextMenuItem("上传已修改的文件(U)", () => { _ = files.UploadEditedAsync(entry); }));
                if (files.Remote.FileSystem.SupportsPermissions)
                    items.Add(new ContextMenuItem("权限(P)…", () => { _ = files.EditPermissionsAsync(entry); }));
            }
            else
            {
                items.Add(new ContextMenuItem("传输：上传到远端(T)", () => files.Upload(entry)));
                items.Add(new ContextMenuItem("用记事本编辑(E)", () => files.OpenLocalFile(entry)));
            }
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem("刷新(R)", () => { _ = pane.RefreshAsync(); }));
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, items);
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