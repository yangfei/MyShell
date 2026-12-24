using AwAUI;
using AwAUI.Platform;
using ButtonCtl = AwAUI.Controls.Button;
using TextBoxCtl = AwAUI.Controls.TextBox;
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
        // 选项对话框改过设置之后重建一次：字体、配色、复制粘贴行为都按新设置来
        _ = workspace.SettingsVersion.Value;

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
                bool hasSelection = source.HasSelection;
                if (tab.HasSelection.Peek() != hasSelection) tab.HasSelection.Value = hasSelection;
                string title = source.Title.Length > 0 ? source.Title : (tab.TitleOverride ?? entry.Name);
                if (tab.Title.Peek() != title) tab.Title.Value = title;
            }
            session.Changed += Track;
            return () => session.Changed -= Track;
        }, session);

        // 撰写栏：Alt+I / 查看→撰写→撰写栏请求打开并把焦点放进输入框
        int composeRequest = tab.ComposeRequest.Value;
        UseEffect(() =>
        {
            if (composeRequest <= 0) return null;
            if (!workspace.ComposeBarVisible.Value) workspace.ComposeBarVisible.Value = true;
            ComposeFocusRequest = ComposeFocusRequest + 1;
            return null;
        }, composeRequest);
        int composeFocus = ComposeFocusRequest;
        UseEffect(() =>
        {
            if (composeFocus > 0) Root?.RequestAfterLayout(() => _composeInput.Current?.Focus());
            return null;
        }, composeFocus);
        _ = ComposeRevision;   // 发送后清空输入框要重建一次

        int focusRequest = tab.FocusRequest.Value;
        var root = new Div { Class = "sh-term" };
        var pane = new Div { Class = "sh-term-pane", Key = "pane" };
        pane.Children.Add(new TerminalCanvas
        {
            Key = "canvas",
            Session = session,
            Family = workspace.FontFamilyFor(entry),
            WideFamily = workspace.WideFontFamilyFor(entry),
            FontSize = (float)workspace.FontSizeFor(tab),
            BoldStyle = workspace.BoldFor(entry),
            DefaultForeground = ColorOf(palette.Foreground, 0xbb),
            DefaultBackground = ColorOf(palette.Background, 0x00),
            CursorColor = palette.Cursor is { } cursor ? ColorOf(cursor, 0xbb) : ColorOf(palette.Foreground, 0xbb),
            BoldColor = palette.Bold is { } bold ? ColorOf(bold, 0xff) : null,
            SelectionColor = ColorOf(palette.SelectionBackground, 0x26, 0x4f, 0x78),
            // 查找高亮：其余匹配用暗黄，当前匹配用亮一点的琥珀色
            SearchColor = Color.FromRgb(0x5c, 0x4a, 0x00),
            CurrentSearchColor = Color.FromRgb(0xb0, 0x83, 0x0a),
            Highlights = workspace.HighlightSetFor(entry)?.Rules,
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
        if (overlay is not null)
        {
            overlay.Key = "overlay";
            pane.Children.Add(overlay);
        }
        root.Children.Add(pane);
        if (BuildComposeBar(workspace, session) is { } composeBar) root.Children.Add(composeBar);
        root.Children.Add(new QuickCommandBar { Key = "quickbar" });
        return root;
    }

    // ------------------------------------------------------------ 撰写栏

    [State] private int _composeFocusRequest;
    [State] private int _composeRevision;
    readonly Ref<Element> _composeInput = new();
    string _composeText = "";

    /// <summary>终端底部的撰写栏：多行输入框、发送按钮、关闭按钮。输入的文字用括号粘贴规则整段发给当前会话。</summary>
    Node? BuildComposeBar(WorkspaceStore workspace, TerminalSession session)
    {
        if (!workspace.ComposeBarVisible.Value) return null;
        var bar = new Div
        {
            Class = "sh-compose",
            Key = "composebar",
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                CloseCompose(workspace);
                e.PreventDefault();
                e.StopPropagation();
            },
        };
        bar.Children.Add(new Div { Class = "sh-compose-label", Children = { new Text("撰写栏") } });
        var inputHost = new Div
        {
            Class = "sh-compose-inputwrap",
            OnKeyDown = e =>
            {
                if (e.Key != "Enter" || (e.Modifiers & KeyModifiers.Control) == 0) return;
                SendCompose(session);
                e.PreventDefault();
                e.StopPropagation();
            },
        };
        inputHost.Children.Add(new TextBoxCtl
        {
            Ref = _composeInput,
            Class = "sh-compose-input",
            AcceptsReturn = true,
            Text = _composeText,
            Watermark = "输入要发送到当前会话的文字，Ctrl+Enter 或点「发送」发出去",
            TextChanged = value => _composeText = value,
        });
        bar.Children.Add(inputHost);
        bar.Children.Add(new ButtonCtl
        {
            Class = "sh-compose-send",
            Children = [new Text("发送(S)")],
            IsAccent = true,
            OnClick = _ => SendCompose(session),
        });
        bar.Children.Add(new ButtonCtl
        {
            Class = "sh-compose-close",
            Children = [new Text("关闭")],
            OnClick = _ => CloseCompose(workspace),
        });
        return bar;
    }

    void SendCompose(TerminalSession session)
    {
        if (_composeText.Length == 0) return;
        // 用括号粘贴规则整段发给会话：远端开了括号粘贴时两头带标记，像粘贴一样处理
        session.Paste(_composeText);
        _composeText = "";
        ComposeRevision = ComposeRevision + 1;
        Root?.RequestAfterLayout(() => _composeInput.Current?.Focus());
    }

    void CloseCompose(WorkspaceStore workspace)
    {
        // 关掉撰写栏以后焦点回到终端
        workspace.ComposeBarVisible.Value = false;
        Tab.FocusRequest.Value++;
    }

    void OnSized(WorkspaceTab tab, ITerminalConnectionHost connection, int cols, int rows, int width, int height)
    {
        if (tab.Size.Peek() != (cols, rows)) tab.Size.Value = (cols, rows);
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
        bool local = entry.Protocol == SessionProtocol.LocalShell;
        bool serial = entry.Protocol == SessionProtocol.Serial;
        string target = local ? (entry.Name.Length > 0 ? entry.Name : "本地终端")
            : serial ? (string.IsNullOrWhiteSpace(entry.Serial.PortName) ? "串口" : entry.Serial.PortName.Trim())
            : HostKeyStore.Name(entry.Host, entry.Port);
        string? message = tab.Message.Value;

        if (state == ConnectionState.Failed)
        {
            return Cover(
                local ? "本地终端没有启动" : serial ? "串口没有打开" : "连不上 " + target,
                new Div
                {
                    Class = "sh-term-overlay-text is-error",
                    Children = { new Text(message ?? (local ? "本地终端启动失败。" : serial ? "串口打开失败。" : "连接失败。")) },
                },
                new ButtonCtl { Children = [new Text("重新连接(R)")], IsAccent = true, OnClick = _ => workspace.Reconnect(tab) },
                new ButtonCtl { Children = [new Text("关闭标签(C)")], OnClick = _ => workspace.CloseTab(tab.Id) });
        }

        if (!tab.HasEverConnected)
        {
            // 还在连（或者用户主动断开了还没连上）：整屏等
            if (state is ConnectionState.Connecting or ConnectionState.Idle)
            {
                if (state != ConnectionState.Connecting) return null;
                if (local)
                    return Cover("正在启动" + target + "…", new Div { Class = "sh-term-overlay-text", Children = { new Text("本地终端启动后就可以直接输入命令。") } });
                if (serial)
                    return Cover("正在打开串口 " + target + "…", new Div { Class = "sh-term-overlay-text", Children = { new Text("串口打开后就可以直接输入。") } });
                bool ssh = entry.Protocol == SessionProtocol.Ssh;
                return Cover("正在连接到 " + target + "…", new Div { Class = "sh-term-overlay-text", Children = { new Text(ssh ? "要密码或者要核对主机密钥时会弹出对话框。" : "登录提示会直接显示在终端里。") } });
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

    public static IReadOnlyList<ContextMenuItem> Menu(WorkspaceStore workspace, WorkspaceTab tab)
    {
        var session = tab.Connection?.Session;
        bool connected = tab.State.Value == ConnectionState.Connected && tab.Connection is not null;
        bool hasSelection = session?.HasSelection == true;
        bool canDisconnect = workspace.CanDisconnect(tab);
        bool canReconnect = workspace.CanReconnect(tab);
        bool canStartLog = workspace.CanStartLogging(tab);
        bool canStopLog = workspace.CanStopLogging(tab);
        string G(string id) => workspace.Shortcuts.GestureFor(id) ?? "";
        return
        [
            new("传输(T)", null, Children:
            [
                new("ZMODEM(Z)", null, Children:
                [
                    new("发送(S)...", () => workspace.RunCommand(ShellCommands.ZmodemSend), IsEnabled: connected),
                    new("接收(R)...", () => workspace.RunCommand(ShellCommands.ZmodemReceive), IsEnabled: connected),
                ], IsEnabled: connected),
            ], IsEnabled: connected),
            new("日志(G)", null, Children:
            [
                new("开始记录(S)...", () => workspace.RunCommand(ShellCommands.StartLogging), IsEnabled: canStartLog),
                new("停止记录(T)", () => workspace.RunCommand(ShellCommands.StopLogging), IsEnabled: canStopLog),
                ContextMenuItem.Separator,
                new("打开日志文件(O)", () => workspace.RunCommand(ShellCommands.OpenLogFile), IsEnabled: canStopLog),
                new("打开日志文件夹(F)", () => workspace.RunCommand(ShellCommands.OpenLogFolder)),
                ContextMenuItem.Separator,
                new("包括终端代码(C)", () =>
                {
                    workspace.RunCommand(ShellCommands.ToggleLogTerminalCode);
                }, IsChecked: workspace.LogIncludeTerminalCode.Value),
            ]),
            ContextMenuItem.Separator,
            new("断开(D)", () => workspace.Disconnect(tab), G(ShellCommands.Disconnect), IsEnabled: canDisconnect),
            new("重新连接(O)", () => workspace.Reconnect(tab), G(ShellCommands.Reconnect), IsEnabled: canReconnect),
            ContextMenuItem.Separator,
            new("复制(C)", () => workspace.RunCommand(ShellCommands.Copy), G(ShellCommands.Copy), IsEnabled: hasSelection),
            new("粘贴(P)", () => workspace.RunCommand(ShellCommands.Paste), G(ShellCommands.Paste), IsEnabled: connected),
            new("粘贴选择内容(E)", () => workspace.RunCommand(ShellCommands.PasteSelection), G(ShellCommands.PasteSelection), IsEnabled: hasSelection),
            ContextMenuItem.Separator,
            new("全选(A)", () => workspace.RunCommand(ShellCommands.SelectAll), IsEnabled: connected),
            ContextMenuItem.Separator,
            new("查找(F)...", () => workspace.RunCommand(ShellCommands.Find)),
            ContextMenuItem.Separator,
            new("发送中断(B)", () => workspace.RunCommand(ShellCommands.SendBreak), G(ShellCommands.SendBreak), IsEnabled: connected),
            new("清屏(N)", null, Children:
            [
                new("清屏(L)", () => workspace.RunCommand(ShellCommands.ClearScreen), G(ShellCommands.ClearScreen), IsEnabled: connected),
                new("滚动缓冲区清除(O)", () => workspace.RunCommand(ShellCommands.ClearScrollback), G(ShellCommands.ClearScrollback), IsEnabled: connected),
                new("屏幕和滚动缓冲区清除(N)", () => workspace.RunCommand(ShellCommands.ClearScreenAndScrollback), G(ShellCommands.ClearScreenAndScrollback), IsEnabled: connected),
            ]),
            ContextMenuItem.Separator,
            new("全屏(U)", null, Children:
            [
                new("全屏(F)", () => workspace.RunCommand(ShellCommands.FullScreen), G(ShellCommands.FullScreen), IsChecked: workspace.FullScreen.Value),
                new("多窗格全屏(M)", () => workspace.RunCommand(ShellCommands.MultipaneFullScreen), G(ShellCommands.MultipaneFullScreen), IsChecked: workspace.MultipaneFullScreen.Value),
            ]),
            ContextMenuItem.Separator,
            new("当前会话属性(R)...", () => workspace.ShowSessionProperties(tab.Entry), G(ShellCommands.SessionProperties)),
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
