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
                string title = source.Title.Length > 0 ? source.Title : entry.Name;
                if (tab.Title.Peek() != title) tab.Title.Value = title;
            }
            session.Changed += Track;
            return () => session.Changed -= Track;
        }, session);

        // 查找栏：Ctrl+Shift+F（或菜单「编辑 → 查找」）请求打开并聚焦输入框
        int findRequest = tab.FindRequest.Value;
        UseEffect(() =>
        {
            if (findRequest <= 0) return null;
            FindOpen = true;
            FindFocusRequest = FindFocusRequest + 1;
            return null;
        }, findRequest);
        int findFocus = FindFocusRequest;
        UseEffect(() =>
        {
            if (findFocus > 0) Root?.RequestAfterLayout(() => _findInput.Current?.Focus(new FocusOptions { SelectText = true }));
            return null;
        }, findFocus);

        // 撰写栏：Alt+I 请求打开并把焦点放进输入框
        int composeRequest = tab.ComposeRequest.Value;
        UseEffect(() =>
        {
            if (composeRequest <= 0) return null;
            ComposeOpen = true;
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

        if (BuildFindBar(session) is { } findBar) pane.Children.Add(findBar);
        var overlay = Overlay(workspace, tab, entry);
        if (overlay is not null)
        {
            overlay.Key = "overlay";
            pane.Children.Add(overlay);
        }
        root.Children.Add(pane);
        if (BuildComposeBar(session) is { } composeBar) root.Children.Add(composeBar);
        root.Children.Add(new QuickCommandBar { Key = "quickbar" });
        return root;
    }

    // ------------------------------------------------------------ 撰写栏

    [State] private bool _composeOpen;
    [State] private int _composeFocusRequest;
    [State] private int _composeRevision;
    readonly Ref<Element> _composeInput = new();
    string _composeText = "";

    /// <summary>终端底部的撰写栏：多行输入框、发送按钮、关闭按钮。输入的文字用括号粘贴规则整段发给当前会话。</summary>
    Node? BuildComposeBar(TerminalSession session)
    {
        if (!ComposeOpen) return null;
        var bar = new Div
        {
            Class = "sh-compose",
            Key = "composebar",
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                CloseCompose();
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
            OnClick = _ => CloseCompose(),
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

    void CloseCompose()
    {
        ComposeOpen = false;
        // 关掉撰写栏以后焦点回到终端
        Tab.FocusRequest.Value++;
    }

    // ------------------------------------------------------------ 查找栏

    [State] private bool _findOpen;
    [State] private bool _findCaseSensitive;
    [State] private bool _findWholeWord;
    [State] private bool _findRegex;
    [State] private string _findSummary = "";
    [State] private int _findFocusRequest;
    readonly Ref<Element> _findInput = new();
    string _findText = "";

    /// <summary>查找栏：输入框、大小写/全字/正则开关、上一个/下一个、匹配数、关闭。</summary>
    Node? BuildFindBar(TerminalSession session)
    {
        if (!FindOpen) return null;
        var bar = new Div
        {
            Class = "sh-findbar",
            Key = "findbar",
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                CloseFind(session);
                e.PreventDefault();
                e.StopPropagation();
            },
        };
        bar.Children.Add(new TextBoxCtl
        {
            Ref = _findInput,
            Class = "sh-findbar-input",
            DefaultText = _findText,
            Watermark = "查找…",
            TextChanged = value => { _findText = value; RunFind(session); },
            OnSubmit = _ => StepFind(session, 1),
        });
        bar.Children.Add(FindToggle("Aa", "区分大小写", FindCaseSensitive, () => { FindCaseSensitive = !FindCaseSensitive; RunFind(session); }));
        bar.Children.Add(FindToggle("全字", "全字匹配", FindWholeWord, () => { FindWholeWord = !FindWholeWord; RunFind(session); }));
        bar.Children.Add(FindToggle(".*", "正则表达式", FindRegex, () => { FindRegex = !FindRegex; RunFind(session); }));
        bar.Children.Add(new ButtonCtl
        {
            Class = "sh-findbar-button",
            AriaLabel = "上一个",
            Children = [new Icon(ShellIcons.ChevronUp) { Size = "13px" }],
            OnClick = _ => StepFind(session, -1),
        });
        bar.Children.Add(new ButtonCtl
        {
            Class = "sh-findbar-button",
            AriaLabel = "下一个",
            Children = [new Icon(ShellIcons.ChevronDown) { Size = "13px" }],
            OnClick = _ => StepFind(session, 1),
        });
        bar.Children.Add(new Div { Class = "sh-findbar-summary", Children = { new Text(FindSummary) } });
        bar.Children.Add(new ButtonCtl
        {
            Class = "sh-findbar-button",
            AriaLabel = "关闭查找",
            Children = [new Icon(ShellIcons.Close) { Size = "13px" }],
            OnClick = _ => CloseFind(session),
        });
        return bar;
    }

    static Div FindToggle(string label, string aria, bool on, Action run)
    {
        var node = new Div
        {
            Class = Cx("sh-findbar-toggle", ("is-on", on)),
            AriaLabel = aria,
            Children = { new Text(label) },
        };
        node.OnClick = _ => run();
        return node;
    }

    void RunFind(TerminalSession session)
    {
        if (_findText.Length == 0)
        {
            session.ClearSearch();
            FindSummary = "";
            return;
        }
        session.Search(_findText, FindCaseSensitive, FindWholeWord, FindRegex);
        RefreshFindSummary(session);
    }

    void StepFind(TerminalSession session, int direction)
    {
        if (_findText.Length == 0) return;
        session.SearchNext(direction);
        RefreshFindSummary(session);
    }

    void RefreshFindSummary(TerminalSession session)
    {
        if (session.SearchError is not null) { FindSummary = "正则有误"; return; }
        var (current, total) = session.SearchState;
        FindSummary = total == 0 ? "没有匹配" : $"{current} / {total}";
    }

    void CloseFind(TerminalSession session)
    {
        FindOpen = false;
        session.ClearSearch();
        // 关掉查找栏以后焦点回到终端
        Tab.FocusRequest.Value++;
    }

    static void OnSized(WorkspaceTab tab, ITerminalConnectionHost connection, int cols, int rows, int width, int height)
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
