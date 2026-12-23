using AwAUI;
using ButtonCtl = AwAUI.Controls.Button;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.App.TerminalUi;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using Color = AwAUI.Color;

namespace MyShell.App.Terminals;

/// <summary>
/// 一个终端标签的内容：终端画布，上面按连接状态盖一层提示。
/// 第一次知道画布多大的时候开始连接；连上之后状态变化只显示成顶上的一条横幅，屏幕上的内容留得住。
/// </summary>
public sealed partial class TerminalTab : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tab = Tab;
        var connection = tab.Connection!;
        var session = connection.Session;
        var entry = tab.Entry;
        var palette = workspace.PaletteFor(entry);
        lock (session.Sync) palette.ApplyTo(session.Terminal);

        // 画布第一次排出来（或者窗口变了）之后：没连过就开始连，连过的记下新尺寸（重连时用）
        UseEffect(() =>
        {
            void Track(TerminalSession source)
            {
                // 状态栏和标签标题：先比再写，免得每来一个数据包都往界面线程投一次
                var cursor = source.CursorPosition;
                if (tab.Cursor.Peek() != cursor) tab.Cursor.Value = cursor;
                bool scrolled = source.IsScrolledBack;
                if (tab.ScrolledBack.Peek() != scrolled) tab.ScrolledBack.Value = scrolled;
                string title = source.Title.Length > 0 ? source.Title : entry.Name;
                if (tab.Title.Peek() != title) tab.Title.Value = title;
            }
            session.Changed += Track;
            return () => session.Changed -= Track;
        }, session);

        int focusRequest = tab.FocusRequest.Value;
        var root = new Div { Class = "sh-term" };
        root.Children.Add(new TerminalCanvas
        {
            Session = session,
            Family = workspace.FontFamilyFor(entry),
            FontSize = (float)workspace.FontSizeFor(tab),
            DefaultForeground = ColorOf(palette.Foreground, 0xbb),
            DefaultBackground = ColorOf(palette.Background, 0x00),
            CursorColor = palette.Cursor is { } cursor ? ColorOf(cursor, 0xbb) : ColorOf(palette.Foreground, 0xbb),
            BoldColor = palette.Bold is { } bold ? ColorOf(bold, 0xff) : null,
            SelectionColor = ColorOf(palette.SelectionBackground, 0x26, 0x4f, 0x78),
            CopyOnSelect = workspace.Settings.CopyOnSelect,
            RightClickPastes = workspace.Settings.RightClickPastes,
            MiddleClickPastes = workspace.Settings.MiddleClickPastes,
            FocusRequest = focusRequest,
            OnSized = (cols, rows, width, height) => OnSized(tab, connection, cols, rows, width, height),
            OnCopy = text => _ = workspace.CopyAsync(text),
            OnPasteRequested = () => _ = workspace.PasteAsync(session),
            OnContextMenu = (x, y) => workspace.ShowContextMenu(x, y, Menu(workspace, tab)),
        });

        var overlay = Overlay(workspace, tab, entry);
        if (overlay is not null) root.Children.Add(overlay);
        return root;
    }

    static void OnSized(WorkspaceTab tab, TerminalConnection connection, int cols, int rows, int width, int height)
    {
        if (connection.State == ConnectionState.Idle)
            _ = connection.ConnectAsync(cols, rows, width, height);
        else
            connection.Resize(cols, rows, width, height);
    }

    /// <summary>
    /// 按连接状态给出盖在终端上的东西：还没连上过是整屏的提示，第一次没连上是整屏的错误；
    /// 连上过之后断了只在最上面压一条横幅，原来的屏幕内容还能看。
    /// </summary>
    static Node? Overlay(WorkspaceStore workspace, WorkspaceTab tab, SessionEntry entry)
    {
        var state = tab.State.Value;
        string target = HostKeyStore.Name(entry.Host, entry.Port);
        string? message = tab.Message.Value;

        if (state == ConnectionState.Failed)
        {
            return Cover(
                "连不上 " + target,
                new Div { Class = "sh-term-overlay-text is-error", Children = { new Text(message ?? "连接失败。") } },
                new ButtonCtl { Children = [new Text("重新连接(R)")], IsAccent = true, OnClick = _ => workspace.Reconnect(tab) },
                new ButtonCtl { Children = [new Text("关闭标签(C)")], OnClick = _ => workspace.CloseTab(tab.Id) });
        }

        if (!tab.HasEverConnected)
        {
            // 还在连（或者用户主动断开了还没连上）：整屏等
            if (state is ConnectionState.Connecting or ConnectionState.Idle)
            {
                return state == ConnectionState.Connecting
                    ? Cover("正在连接到 " + target + "…", new Div { Class = "sh-term-overlay-text", Children = { new Text("要密码或者要核对主机密钥时会弹出对话框。") } })
                    : null;
            }
            // 连上过又落回来了（重连次数用完、或者用户关掉了自动重连）：按下面的规则显示横幅
        }

        Node? banner = state switch
        {
            ConnectionState.Reconnecting => Banner("is-reconnect", ShellIcons.Clock,
                message ?? "连接断了，正在准备重新连接…", new ButtonCtl { Children = [new Text("取消")], OnClick = _ => workspace.Disconnect(tab) }),
            ConnectionState.Connecting => Banner("is-reconnect", ShellIcons.Clock,
                message ?? "正在重新连接…"),
            ConnectionState.Disconnected when tab.DisconnectedByUser => Banner("is-muted", ShellIcons.Disconnect, "已断开连接。",
                new ButtonCtl { Children = [new Text("重新连接(R)")], IsAccent = true, OnClick = _ => workspace.Reconnect(tab) }),
            ConnectionState.Disconnected => Banner("is-error", ShellIcons.Warning, message ?? "连接已断开。",
                new ButtonCtl { Children = [new Text("重新连接(R)")], IsAccent = true, OnClick = _ => workspace.Reconnect(tab) }),
            _ => null,
        };
        return banner;
    }

    static Div Cover(string title, params Node[] content)
    {
        var cover = new Div { Class = "sh-term-overlay" };
        cover.Children.Add(new Div { Class = "sh-term-overlay-title", Children = { new Text(title) } });
        foreach (var node in content) cover.Children.Add(node);
        return cover;
    }

    static Div Banner(string tone, AwAUI.Svg.SvgDocument icon, string text, params Node[] actions)
    {
        var banner = new Div { Class = "sh-term-banner " + tone };
        banner.Children.Add(new Icon(icon) { Size = "15px" });
        banner.Children.Add(new Text(text));
        if (actions.Length > 0) banner.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        foreach (var action in actions) banner.Children.Add(action);
        return banner;
    }

    static IReadOnlyList<ContextMenuItem> Menu(WorkspaceStore workspace, WorkspaceTab tab)
    {
        bool hasSelection = tab.Connection?.Session.HasSelection == true;
        return
        [
            new("复制(C)", () => workspace.RunCommand(ShellCommands.Copy), "Ctrl+Shift+C"),
            new("粘贴(P)", () => workspace.RunCommand(ShellCommands.Paste), "Ctrl+Shift+V"),
            new("全选(A)", () => workspace.RunCommand(ShellCommands.SelectAll)),
            ContextMenuItem.Separator,
            new("清除屏幕(L)", () => workspace.RunCommand(ShellCommands.ClearScreen), "Ctrl+Shift+L"),
            new("清除回滚缓冲区(B)", () => workspace.RunCommand(ShellCommands.ClearScrollback), "Ctrl+Shift+B"),
            ContextMenuItem.Separator,
            new("重新连接(R)", () => workspace.Reconnect(tab), "Ctrl+Shift+R"),
            new("断开连接(C)", () => workspace.Disconnect(tab)),
            ContextMenuItem.Separator,
            new("会话属性(P)...", () => workspace.ShowSessionProperties(tab.Entry), "Alt+P"),
        ];
    }

    /// <summary>「#rrggbb」或「rrggbb」换成颜色；认不出时用给的默认分量。</summary>
    static Color ColorOf(string? text, byte fallbackR, byte fallbackG = 0, byte fallbackB = 0)
    {
        string hex = (text ?? "").Trim().TrimStart('#');
        return hex.Length == 6 && ushort.TryParse(hex.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
            && ushort.TryParse(hex.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
            && ushort.TryParse(hex.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)
            ? Color.FromRgb((byte)r, (byte)g, (byte)b)
            : Color.FromRgb(fallbackR, fallbackG, fallbackB);
    }
}
