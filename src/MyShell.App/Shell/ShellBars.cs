using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using MyShell.Core.Sessions;
using AwAUI.Controls;
using MyShell.Core.Ssh;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Shell;

/// <summary>工具栏上的一个小按钮：一个图标，可以有文字。</summary>
public sealed partial class ToolButton : Component
{
    public SvgDocument? Icon { get; set; }

    public string? Text { get; set; }

    public Action? Run { get; set; }

    /// <summary>画成按下的样子（例如开关正开着）。</summary>
    public bool IsOn { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>无障碍名称，也是鼠标停在上面时的提示文字。</summary>
    public string? Tip { get; set; }

    public string? Class { get; set; }

    protected override Node Build()
    {
        var button = new Div
        {
            Class = Class is { Length: > 0 } extra ? Cx(extra + " sh-toolbutton", ("is-on", IsOn), ("is-disabled", !IsEnabled)) : Cx("sh-toolbutton", ("is-on", IsOn), ("is-disabled", !IsEnabled)),
            Role = Role.Button,
            TabIndex = IsEnabled ? 0 : -1,
            AriaLabel = Tip,
        };
        if (Tip is { } tip) button.Attributes["title"] = tip;
        if (IsEnabled && Run is { } run) button.OnClick = _ => run();
        if (Icon is not null) button.Children.Add(new Icon(Icon) { Size = "16px" });
        if (Text is { } text) button.Children.Add(new Text(text));
        return button;
    }
}

/// <summary>标准按钮工具栏（与 Xshell 8 的默认内容相同，只列已经做了的）。</summary>
public sealed partial class ToolBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.ToolBarVisible.Value is false) return new Div { Style = "display:none" };

        var bar = new Div { Class = Cx("sh-toolbar", ("is-docked", workspace.AddressBarVisible.Value)) };
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Plus, Tip = "新建会话", Run = () => workspace.RunCommand(ShellCommands.NewSession) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.FolderOpen, Tip = "打开会话", Run = () => workspace.RunCommand(ShellCommands.OpenSession) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Properties, Tip = "会话属性", Run = () => workspace.RunCommand(ShellCommands.SessionProperties) });
        bar.Children.Add(new Div { Class = "sh-tool-separator" });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Copy, Tip = "复制", Run = () => workspace.RunCommand(ShellCommands.Copy) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Paste, Tip = "粘贴", Run = () => workspace.RunCommand(ShellCommands.Paste) });
        bar.Children.Add(new Div { Class = "sh-tool-separator" });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Terminal, Tip = "新建终端", Run = () => workspace.RunCommand(ShellCommands.NewTerminal) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, Tip = "重新连接", Run = () => workspace.RunCommand(ShellCommands.Reconnect) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Disconnect, Tip = "断开连接", Run = () => workspace.RunCommand(ShellCommands.Disconnect) });
        bar.Children.Add(new Div { Class = "sh-tool-separator" });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.PanelLeft, Tip = "会话管理器", IsOn = workspace.SessionPanelOpen.Value, Run = () => workspace.RunCommand(ShellCommands.FocusSessionManager) });
        return bar;
    }
}

/// <summary>地址栏：输入「用户名@主机:端口」回车就连接。</summary>
public sealed partial class AddressBar : Component
{
    readonly Ref<Element> _input = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.AddressBarVisible.Value is false) return new Div { Style = "display:none" };

        int request = workspace.AddressBarFocusRequest.Value;
        UseEffect(() =>
        {
            if (request > 0) _input.Current?.Focus(new FocusOptions { SelectText = true });
            return null;
        }, request);

        var bar = new Div { Class = "sh-addressbar" };
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowLeft, Tip = "后退", IsEnabled = false });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowRight, Tip = "前进", IsEnabled = false });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ArrowUp, Tip = "上级目录", IsEnabled = false });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, Tip = "刷新", IsEnabled = false });
        bar.Children.Add(new Div { Class = "sh-tool-separator" });
        bar.Children.Add(new TextBox
        {
            Class = "sh-address-input",
            Watermark = "输入 用户名@主机:端口 后回车连接",
            Ref = _input,
            TextChanged = value => workspace.AddressText.Value = value,
            OnSubmit = submit => _ = workspace.ConnectAddressAsync(submit.Value),
        });
        return bar;
    }
}

/// <summary>标签栏：每个标签一个带关闭按钮的标签，最右边是「新建」。</summary>
public sealed partial class TabBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.TabBarVisible.Value is false) return new Div { Style = "display:none" };

        int active = workspace.ActiveIndex.Value;
        var list = new Div { Class = "sh-tablist" };
        int index = 0;
        foreach (var tab in workspace.Tabs.Value)
            list.Children.Add(new TabItemView { Key = tab.Id, Tab = tab, IsActive = index++ == active });

        var bar = new Div { Class = "sh-tabbar" };
        bar.Children.Add(list);
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Plus, Tip = "新建会话", Run = () => workspace.RunCommand(ShellCommands.NewSession) });
        return bar;
    }
}

/// <summary>标签栏里的一个标签。自己的状态、自己的标题变化时只重建这一个。</summary>
public sealed partial class TabItemView : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    public bool IsActive { get; set; }

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tab = Tab;
        var state = tab.State.Value;

        var view = new Div
        {
            Class = Cx("sh-tab", ("is-active", IsActive)),
            Role = Role.Tab,
            TabIndex = -1,
            AriaLabel = tab.Title.Value,
        };
        view.OnClick = _ => workspace.Activate(tab.Id);
        // 中键点击：关闭标签
        view.OnPointerDown = e =>
        {
            if (e.Button == PointerButtons.Middle)
            {
                e.PreventDefault();
                workspace.CloseTab(tab.Id);
            }
        };
        view.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, TabMenu(workspace, tab));
        };

        view.Children.Add(new Icon(tab.Kind == TabKind.Files ? ProtocolIcons.FileTransfer : ShellIcons.ForSession(tab.Entry)) { Size = "15px", Class = "sh-tab-icon" });
        var title = new Div { Class = "sh-tab-title", Children = { new Text(tab.Title.Value) } };
        title.Attributes["title"] = tab.Title.Value;
        view.Children.Add(title);
        var dot = new Div { Class = "sh-tab-state" };
        dot.Attributes["data-state"] = state switch
        {
            ConnectionState.Connecting => "connecting",
            ConnectionState.Connected => "connected",
            ConnectionState.Reconnecting => "connecting",
            ConnectionState.Disconnected => tab.DisconnectedByUser ? "" : "disconnected",
            ConnectionState.Failed => "failed",
            _ => "",
        };
        view.Children.Add(dot);
        view.Children.Add(new ToolButton { Icon = ShellIcons.Close, Class = "sh-tab-close", Tip = "关闭标签", Run = () => workspace.CloseTab(tab.Id) });

        // 切到这个标签时让它滚进可视范围
        bool active = IsActive;
        UseEffect(() =>
        {
            if (active) ScrollIntoView();
            return null;
        }, active);
        return view;
    }

    void ScrollIntoView()
    {
        if (GetRootElements().FirstOrDefault() is not { Parent: { } list } tab) return;
        var controller = list.ScrollController;
        if (controller is null) return;
        var tabBox = tab.BoundingRect;
        var listBox = list.BoundingRect;
        double delta = tabBox.Left < listBox.Left ? tabBox.Left - listBox.Left
            : tabBox.Right > listBox.Right ? tabBox.Right - listBox.Right : 0;
        if (delta != 0) controller.JumpTo(controller.OffsetX + delta, controller.OffsetY);
    }

    static IReadOnlyList<ContextMenuItem> TabMenu(WorkspaceStore workspace, WorkspaceTab tab)
    {
        // 文件标签没有自己的终端连接：不给「复制会话 / 重新连接 / 断开连接」
        if (tab.Kind == TabKind.Files)
        {
            return
            [
                new("关闭(C)", () => workspace.CloseTab(tab.Id), "Ctrl+Shift+F4"),
                new("关闭其他选项卡(O)", () => workspace.CloseOtherTabs(tab.Id)),
                new("关闭右侧标签页(R)", () => workspace.CloseTabsToRight(tab.Id)),
            ];
        }
        return
        [
            new("复制会话(D)", () => workspace.Duplicate(tab), "Shift+Alt+T"),
            new("重新连接(R)", () => workspace.Reconnect(tab), "Ctrl+Shift+R"),
            new("断开连接(C)", () => workspace.Disconnect(tab)),
            ContextMenuItem.Separator,
            new("关闭(C)", () => workspace.CloseTab(tab.Id), "Ctrl+Shift+F4"),
            new("关闭其他选项卡(O)", () => workspace.CloseOtherTabs(tab.Id)),
            new("关闭右侧标签页(R)", () => workspace.CloseTabsToRight(tab.Id)),
            ContextMenuItem.Separator,
            new("属性(P)...", () => workspace.ShowSessionProperties(tab.Entry), "Alt+P"),
        ];
    }
}

/// <summary>状态栏：当前会话的名字、协议、地址、用户名，右边是光标位置和连接状态。</summary>
public sealed partial class StatusBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.StatusBarVisible.Value is false) return new Div { Style = "display:none" };

        var bar = new Div { Class = "sh-statusbar" };
        var tab = workspace.ActiveTab;
        if (tab is null)
        {
            bar.Children.Add(Item(ShellIcons.Info, "没有打开的会话", muted: true));
            return bar;
        }

        var entry = tab.Entry;
        if (tab.Kind == TabKind.Files)
        {
            // 文件标签没有终端光标和键盘锁定状态：显示会话信息，右边显示两边的当前路径
            bar.Children.Add(Item(ShellIcons.FileTransfer, "文件传输"));
            bar.Children.Add(Item(null, tab.SessionName.Value));
            bar.Children.Add(Item(null, ProtocolName(entry.Protocol)));
            string fileTarget = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
            bar.Children.Add(Item(ShellIcons.Desktop, fileTarget));
            bar.Children.Add(Item(ShellIcons.User, entry.UserName));
            bar.Children.Add(new Div { Class = "sh-status-spacer" });
            if (tab.FilesState is { } files)
            {
                _ = files.Revision.Value;
                bar.Children.Add(Item(null, "本地：" + files.Local.Navigator.CurrentPath, muted: true));
                bar.Children.Add(Item(null, "远端：" + files.Remote.Navigator.CurrentPath, muted: true));
            }
            return bar;
        }
        if (tab.Kind == TabKind.Rdp)
        {
            // 远程桌面标签没有终端光标和键盘锁定状态：显示会话信息与连接状态
            _ = tab.RdpState?.Revision.Value;
            var rdpState = tab.State.Value;
            bar.Children.Add(Item(ShellIcons.Desktop, "远程桌面"));
            bar.Children.Add(Item(null, tab.SessionName.Value));
            bar.Children.Add(Item(null, ProtocolName(entry.Protocol)));
            string rdpTarget = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
            bar.Children.Add(Item(ShellIcons.Desktop, rdpTarget));
            bar.Children.Add(Item(ShellIcons.User, entry.UserName));
            bar.Children.Add(new Div { Class = "sh-status-spacer" });
            bar.Children.Add(StatusText(tab, rdpState));
            return bar;
        }
        var state = tab.State.Value;
        bar.Children.Add(Item(state is ConnectionState.Connected ? ShellIcons.LockOpen : ShellIcons.Lock,
            state is ConnectionState.Connected ? "键盘已解锁" : "键盘已锁定"));
        bar.Children.Add(Item(null, tab.SessionName.Value));
        bar.Children.Add(Item(null, ProtocolName(entry.Protocol)));
        string target = entry.Protocol == SessionProtocol.Serial
            ? (string.IsNullOrWhiteSpace(entry.Serial.PortName) ? "" : $"{entry.Serial.PortName.Trim()} {entry.Serial.BaudRate}")
            : entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
        bar.Children.Add(Item(ShellIcons.Desktop, target));
        bar.Children.Add(Item(ShellIcons.User, entry.UserName));
        bar.Children.Add(new Div { Class = "sh-status-spacer" });
        var cursor = tab.Cursor.Value;
        bar.Children.Add(Item(null, $"{cursor.Row + 1}, {cursor.Column + 1}", muted: true));
        bar.Children.Add(StatusText(tab, state));
        return bar;
    }

    static Node StatusText(WorkspaceTab tab, ConnectionState state) => state switch
        {
            ConnectionState.Connected when tab.Kind == TabKind.Rdp => Item(null, tab.Message.Value ?? "远程桌面已连接", muted: true),
            ConnectionState.Connected => Item(null, tab.ServerVersion.Value is { } version ? version : "已连接", muted: true),
            ConnectionState.Connecting => Item(null, "正在连接…", muted: true),
            ConnectionState.Reconnecting => Item(ShellIcons.Warning, tab.Message.Value ?? "正在重新连接…", bad: true),
            ConnectionState.Disconnected when tab.DisconnectedByUser => Item(null, "已断开连接", muted: true),
            ConnectionState.Disconnected => Item(ShellIcons.Warning, tab.Message.Value ?? "连接已断开", bad: true),
            ConnectionState.Failed => Item(ShellIcons.Warning, tab.Message.Value ?? "连接失败", bad: true),
            _ => new Div { Style = "display:none" },
        };

    static Div Item(SvgDocument? icon, string text, bool muted = false, bool bad = false)
    {
        var item = new Div { Class = Cx("sh-status-item", ("is-muted", muted), ("is-bad", bad)) };
        if (icon is not null) item.Children.Add(new Icon(icon) { Size = "14px" });
        item.Children.Add(new Text(text));
        return item;
    }

    static string ProtocolName(SessionProtocol protocol) => protocol switch
    {
        SessionProtocol.Ssh => "SSH",
        SessionProtocol.LocalShell => "本地终端",
        SessionProtocol.Serial => "串口",
        SessionProtocol.Telnet => "TELNET",
        SessionProtocol.Rlogin => "RLOGIN",
        SessionProtocol.Ftp => "FTP",
        SessionProtocol.Ftps => "FTPS",
        SessionProtocol.Rdp => "RDP",
        _ => protocol.ToString(),
    };
}

/// <summary>右键菜单：一层透明遮罩（点它或按 Esc 关闭）加上菜单本身。</summary>
public sealed partial class ContextMenuLayer : Component
{
    const double RowHeight = 22, SeparatorHeight = 7, PaddingY = 4, MinWidth = 168, CharWidth = 7.5, TextInset = 40;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var menu = workspace.ContextMenu.Value;
        if (menu is null) return new Div { Style = "display:none" };

        var backdrop = new Div
        {
            Class = "sh-context-backdrop",
            TabIndex = 0,
            OnPointerDown = _ => workspace.HideContextMenu(),
            OnKeyDown = e => { if (e.Key == "Escape") workspace.HideContextMenu(); },
        };

        var box = new Div { Class = "sh-contextmenu", Style = $"left: {PlaceX(menu.X, Width(menu))}px; top: {PlaceY(menu.Y, Height(menu))}px;" };
        foreach (var item in menu.Items)
        {
            if (item.IsSeparator)
            {
                box.Children.Add(new Div { Class = "sh-contextmenu-separator" });
                continue;
            }
            var entry = item;
            var row = new Div
            {
                Class = Cx("sh-contextmenu-row", ("is-disabled", entry.Action is null)),
                Role = Role.MenuItem,
            };
            row.OnClick = _ =>
            {
                workspace.HideContextMenu();
                entry.Action?.Invoke();
            };
            if (entry.IsChecked == true) row.Children.Add(new Icon(ShellIcons.Check) { Key = "check", Size = "13px", Class = "sh-contextmenu-check" });
            row.Children.Add(new Text(entry.Header));
            if (entry.Gesture is { } gesture) row.Children.Add(new Div { Class = "sh-contextmenu-gesture", Children = { new Text(gesture) } });
            box.Children.Add(row);
        }
        backdrop.Children.Add(box);

        // 菜单打开期间把焦点放在遮罩上，Esc 才有人收
        UseEffect(() =>
        {
            GetRootElements().FirstOrDefault()?.Focus();
            return null;
        }, menu);
        return backdrop;
    }

    // 估算尺寸，免得菜单伸出窗口
    double Width(ContextMenuModel menu) => Math.Max(MinWidth, menu.Items.Where(i => !i.IsSeparator).Select(i => TextInset + (i.Header.Length + (i.Gesture?.Length ?? 0) + 2) * CharWidth).DefaultIfEmpty(MinWidth).Max());

    double Height(ContextMenuModel menu) => PaddingY * 2 + menu.Items.Sum(i => i.IsSeparator ? SeparatorHeight : RowHeight);

    // 菜单还没排出来，量不到尺寸，按文字长度估一个，保证不伸出窗口
    double PlaceX(double start, double size)
    {
        double width = Root?.ViewportSize.Width ?? 1200;
        return Math.Clamp(start, 0, Math.Max(0, width - size - 8));
    }

    double PlaceY(double start, double size)
    {
        double height = Root?.ViewportSize.Height ?? 800;
        return Math.Clamp(start, 0, Math.Max(0, height - size - 8));
    }
}

/// <summary>窗口底部的提示条：某个操作的结果、还没有做的功能。</summary>
public sealed partial class NoticeBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.Notice.Value is not { } text) return new Div { Style = "display:none" };
        var bar = new Div { Class = Cx("sh-infobar", ("is-error", workspace.NoticeIsError.Value)) };
        bar.Children.Add(new Text(text) { Class = "sh-infobar-text" });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Close, Tip = "关闭提示", Run = () => workspace.Notice.Value = null });
        return bar;
    }
}

/// <summary>一个标签都没有时的内容区。</summary>
public sealed partial class Welcome : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var page = new Div { Class = "sh-welcome" };
        page.Children.Add(new Icon(ShellIcons.Terminal) { Size = "48px" });
        page.Children.Add(new Div { Class = "sh-welcome-title", Children = { new Text("MyShell") } });
        page.Children.Add(new Div { Children = { new Text("在左边的会话管理器里双击一个会话，或者在地址栏输入「用户名@主机:端口」后回车。") } });
        var actions = new Div { Class = "sh-term-overlay-actions" };
        actions.Children.Add(new ButtonCtl { Children = [new Text("新建会话")], IsAccent = true, OnClick = _ => workspace.RunCommand(ShellCommands.NewSession) });
        actions.Children.Add(new ButtonCtl { Children = [new Text("导入 Xshell / Xftp 会话")], OnClick = _ => workspace.RunCommand(ShellCommands.ImportSessions) });
        page.Children.Add(actions);
        return page;
    }
}
