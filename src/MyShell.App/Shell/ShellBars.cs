using System.Globalization;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using MyShell.Core.Sessions;
using AwAUI.Controls;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using ComboBoxCtl = AwAUI.Controls.ComboBox;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Shell;

/// <summary>工具栏上的一个小按钮：一个图标（或者一段文字），可以有文字。带 <see cref="Dropdown"/> 时渲染成 Xshell 8 那样的分裂按钮。</summary>
public sealed partial class ToolButton : Component
{
    public SvgDocument? Icon { get; set; }

    /// <summary>图标的边长，默认 16 像素（主工具栏用 18）。</summary>
    public string IconSize { get; set; } = "16px";

    /// <summary>用文字当图标，例如字体按钮的「Aa」。</summary>
    public string? Glyph { get; set; }

    public string? Text { get; set; }

    public Action? Run { get; set; }

    /// <summary>点击按钮时带着按钮的矩形（客户区坐标）调用，用来在按钮下面弹下拉菜单。</summary>
    public Action<Rect>? ClickRect { get; set; }

    /// <summary>有值时按钮右侧多一个下拉箭头，点箭头弹出菜单（参数是箭头的矩形）。</summary>
    public Action<Rect>? Dropdown { get; set; }

    /// <summary>画成按下的样子（例如开关正开着）。</summary>
    public bool IsOn { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>无障碍名称，也是鼠标停在上面时的提示文字。</summary>
    public string? Tip { get; set; }

    public string? Class { get; set; }

    protected override Node Build()
    {
        string classes = Class is { Length: > 0 } extra ? extra + " sh-toolbutton" : "sh-toolbutton";
        var button = new Div
        {
            Class = Cx(classes, ("is-on", IsOn), ("is-disabled", !IsEnabled)),
            Role = Role.Button,
            TabIndex = IsEnabled ? 0 : -1,
            AriaLabel = Tip,
        };
        if (Tip is { } tip) button.Attributes["title"] = tip;
        if (IsEnabled)
        {
            if (ClickRect is { } clickRect) button.OnClick = e => { if (e.CurrentTarget is { } element) clickRect(element.BoundingRect); };
            else if (Run is { } run) button.OnClick = _ => run();
        }
        if (Icon is not null) button.Children.Add(new Icon(Icon) { Size = IconSize });
        if (Glyph is { } glyph) button.Children.Add(new Div { Class = "sh-toolglyph", Children = { new Text(glyph) } });
        if (Text is { } text) button.Children.Add(new Text(text));
        if (Dropdown is not { } dropdown) return button;

        var arrow = new Div
        {
            Class = Cx("sh-toolbutton sh-toolarrow", ("is-disabled", !IsEnabled)),
            Role = Role.Button,
            TabIndex = -1,
            AriaLabel = Tip is null ? "更多" : Tip + "，更多",
        };
        if (Tip is not null) arrow.Attributes["title"] = Tip;
        if (IsEnabled) arrow.OnClick = e => { if (e.CurrentTarget is { } element) dropdown(element.BoundingRect); };
        arrow.Children.Add(new Icon(ShellIcons.ChevronDown) { Size = "9px" });
        return new Div { Class = "sh-toolsplit", Children = { button, arrow } };
    }
}

/// <summary>标准按钮工具栏：与 Xshell 8 的默认内容与分组相同（只列已经做了的）。</summary>
public sealed partial class ToolBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.ToolBarVisible.Value is false) return new Div { Style = "display:none" };

        // 断开 / 重新连接按当前标签的状态启用（Xshell 没连接时把这两个按钮画成灰的）
        var tab = workspace.ActiveTab;
        bool sessionTab = tab is { Kind: TabKind.Terminal or TabKind.Rdp };
        var state = sessionTab ? tab!.State.Value : ConnectionState.Idle;
        bool canDisconnect = sessionTab && state is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting;
        bool canReconnect = sessionTab && state is ConnectionState.Disconnected or ConnectionState.Failed;

        var bar = new Div { Class = "sh-toolbar" };

        // —— 会话：新建、打开（带下拉）
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowPlus, IconSize = "18px", Tip = "新建会话",
            Run = () => workspace.RunCommand(ShellCommands.NewSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewSessionMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.FolderOpen, IconSize = "18px", Tip = "打开会话",
            Run = () => workspace.RunCommand(ShellCommands.OpenSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, OpenSessionMenu(workspace)),
        });
        bar.Children.Add(Separator());

        // —— 连接
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Disconnect, IconSize = "18px", Tip = "断开连接", IsEnabled = canDisconnect, Run = () => workspace.RunCommand(ShellCommands.Disconnect) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, IconSize = "18px", Tip = "重新连接", IsEnabled = canReconnect, Run = () => workspace.RunCommand(ShellCommands.Reconnect) });
        bar.Children.Add(Separator());

        // —— 属性
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowGear, IconSize = "18px", Tip = "会话属性",
            Run = () => workspace.RunCommand(ShellCommands.SessionProperties),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1,
            [
                new("属性(P)...", () => workspace.RunCommand(ShellCommands.SessionProperties)),
                DropdownItem.Separator,
                new("会话管理器(M)", () => workspace.RunCommand(ShellCommands.FocusSessionManager)),
            ]),
        });
        bar.Children.Add(Separator());

        // —— 查找
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Search, IconSize = "18px", Tip = "查找", Run = () => workspace.RunCommand(ShellCommands.Find) });
        bar.Children.Add(Separator());

        // —— 外观：编码、字体、配色方案、高亮集
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.Globe, IconSize = "18px", Tip = "编码",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 8, box.Bottom + 1, EncodingMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 8, box.Bottom + 1, EncodingMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Glyph = "Aa", Tip = "字体",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Font, box.Left, box.Bottom + 1),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Font, box.Left, box.Bottom + 1),
        });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ColorSwirl, IconSize = "18px", Tip = "配色方案", Run = () => workspace.RunCommand(ShellCommands.OpenColorSchemes) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.HighlightTag, IconSize = "18px", Tip = "高亮集", Run = () => workspace.RunCommand(ShellCommands.OpenHighlightSets) });
        bar.Children.Add(Separator());

        // —— 窗口
        bar.Children.Add(new ToolButton { Icon = ShellIcons.FullScreen, IconSize = "18px", Tip = "全屏", IsOn = workspace.FullScreen.Value, Run = () => workspace.RunCommand(ShellCommands.FullScreen) });
        bar.Children.Add(Separator());

        // —— 工具：按键映射、撰写栏、日志、快速命令、脚本
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Keyboard, IconSize = "18px", Tip = "按键映射", Run = () => workspace.RunCommand(ShellCommands.OpenKeyMap) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Edit, IconSize = "18px", Tip = "撰写栏", Run = () => workspace.RunCommand(ShellCommands.FocusComposeBar) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.DocumentArrow, IconSize = "18px", Tip = "开始日志记录", Run = () => workspace.RunCommand(ShellCommands.StartLogging) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Break, IconSize = "18px", Tip = "快速命令", Run = () => workspace.RunCommand(ShellCommands.OpenQuickCommands) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.RunScriptDoc, IconSize = "18px", Tip = "运行脚本", Run = () => workspace.RunCommand(ShellCommands.RunScript) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Script, IconSize = "18px", Tip = "脚本管理器", Run = () => workspace.RunCommand(ShellCommands.ScriptManager) });
        bar.Children.Add(Separator());

        // —— 标签与布局：新建终端（下拉里有新建文件传输）、布局方向（右 / 底部 / 顶 / 左）
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowPlus, IconSize = "18px", Tip = "新建终端",
            Run = () => workspace.RunCommand(ShellCommands.NewTerminal),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1,
            [
                new("新建终端(T)", () => workspace.RunCommand(ShellCommands.NewTerminal)),
                new("新建文件传输(F)", () => workspace.RunCommand(ShellCommands.NewFileTransfer)),
            ]),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.LayoutGrid, IconSize = "18px", Tip = "布局",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 40, box.Bottom + 1, LayoutMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 40, box.Bottom + 1, LayoutMenu(workspace)),
        });
        return bar;
    }

    static Div Separator() => new() { Class = "sh-tool-separator" };

    /// <summary>「新建」下拉（与 Xshell 8 的截图相同）：当前会话、默认会话、分隔线、会话列表、新建会话。</summary>
    public static IReadOnlyList<DropdownItem> NewSessionMenu(WorkspaceStore workspace)
    {
        var tab = workspace.ActiveTab;
        return
        [
            new("当前会话(C)", tab is null ? null : () => workspace.RunCommand(ShellCommands.DuplicateSession)),
            new("默认会话(D)", () => workspace.RunCommand(ShellCommands.NewSession)),
            DropdownItem.Separator,
            new("会话列表", () => workspace.RunCommand(ShellCommands.FocusSessionManager)),
            new("新建会话", () => workspace.RunCommand(ShellCommands.NewSession)),
        ];
    }

    /// <summary>「打开」下拉：打开(O)...、分隔线、会话列表、新建会话。</summary>
    public static IReadOnlyList<DropdownItem> OpenSessionMenu(WorkspaceStore workspace) =>
    [
        new("打开(O)...", () => workspace.RunCommand(ShellCommands.OpenSession)),
        DropdownItem.Separator,
        new("会话列表", () => workspace.RunCommand(ShellCommands.FocusSessionManager)),
        new("新建会话", () => workspace.RunCommand(ShellCommands.NewSession)),
    ];

    /// <summary>编码下拉：默认语言、Unicode (UTF-8)、其他（子菜单里是常用编码）。</summary>
    public static IReadOnlyList<DropdownItem> EncodingMenu(WorkspaceStore workspace)
    {
        var tab = workspace.ActiveTab;
        string effective = workspace.EffectiveEncoding(tab);
        bool Is(string code) => effective.Equals(code, StringComparison.OrdinalIgnoreCase);
        DropdownItem Other(string label, string code) => new(label, () => workspace.SetEncoding(code), IsChecked: Is(code));
        return
        [
            new("默认语言(D)", () => workspace.SetEncoding(null)),
            DropdownItem.Separator,
            new("Unicode (UTF-8)", () => workspace.SetEncoding("utf-8"), IsChecked: Is("utf-8")),
            new("Unicode (UTF-16LE)", () => workspace.SetEncoding("utf-16le"), IsChecked: Is("utf-16le")),
            DropdownItem.Separator,
            new("其他(M)", null, Children:
            [
                Other("简体中文 (GBK)", "gbk"),
                Other("简体中文 (GB18030)", "gb18030"),
                Other("繁体中文 (Big5)", "big5"),
                Other("日文 (EUC-JP)", "euc-jp"),
                Other("韩文 (EUC-KR)", "euc-kr"),
                Other("西欧 (ISO-8859-1)", "iso-8859-1"),
            ]),
        ];
    }

    /// <summary>布局下拉：右、底部、顶、左（Xshell 的「新选项卡组」方向）。</summary>
    public static IReadOnlyList<DropdownItem> LayoutMenu(WorkspaceStore workspace) =>
    [
        new("右(R)", () => workspace.SplitLayout(0), IsChecked: workspace.PaneLayout.Value == LayoutMode.TwoColumns && !workspace.PaneOrderReversed.Value),
        new("底部(B)", () => workspace.SplitLayout(1), IsChecked: workspace.PaneLayout.Value == LayoutMode.TwoRows && !workspace.PaneOrderReversed.Value),
        new("顶(T)", () => workspace.SplitLayout(2), IsChecked: workspace.PaneLayout.Value == LayoutMode.TwoRows && workspace.PaneOrderReversed.Value),
        new("左(L)", () => workspace.SplitLayout(3), IsChecked: workspace.PaneLayout.Value == LayoutMode.TwoColumns && workspace.PaneOrderReversed.Value),
    ];
}

/// <summary>会话栏（Xshell 8 的地址栏）：白底的一整行，左边一个图标，右边下拉箭头；输入「用户名@主机:端口」回车就连接。</summary>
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
        bar.Children.Add(new TextBox
        {
            Class = "sh-address-input",
            Watermark = "主机,IP地址或会话名称",
            Ref = _input,
            InnerLeftContent = new Icon(ShellIcons.Link) { Size = "13px", Class = "sh-address-icon" },
            InnerRightContent = new Div
            {
                Class = "sh-address-drop",
                Role = Role.Button,
                TabIndex = -1,
                AriaLabel = "会话列表",
                Children = { new Icon(ShellIcons.ChevronDown) { Size = "10px" } },
                OnClick = e =>
                {
                    var box = e.CurrentTarget is { } element ? element.BoundingRect : default;
                    workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 220, box.Bottom + 1, AddressMenu(workspace));
                },
            },
            TextChanged = value => workspace.AddressText.Value = value,
            OnSubmit = submit => _ = workspace.ConnectAddressAsync(submit.Value),
        });
        return bar;
    }

    /// <summary>会话栏右侧的下拉：会话库里的会话（最多 20 个）、分隔线、会话列表、新建会话。</summary>
    public static IReadOnlyList<DropdownItem> AddressMenu(WorkspaceStore workspace)
    {
        var items = new List<DropdownItem>();
        foreach (var entry in workspace.Catalog.Value.Sessions.Take(20))
        {
            var target = entry;
            string label = target.Folder.Length > 0 ? $"{target.Name}  ({target.Folder})" : target.Name;
            items.Add(new(label, () => workspace.OpenEntry(target)));
        }
        if (items.Count > 0) items.Add(DropdownItem.Separator);
        items.Add(new("会话列表", () => workspace.RunCommand(ShellCommands.FocusSessionManager)));
        items.Add(new("新建会话", () => workspace.RunCommand(ShellCommands.NewSession)));
        return items;
    }
}

/// <summary>地址栏下面的提示条（Xshell 8 的「要添加当前会话，点击左侧的箭头按钮。」）。</summary>
public sealed partial class HintBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.HintBarVisible.Value is false) return new Div { Style = "display:none" };
        var bar = new Div { Class = "sh-hintbar" };
        bar.Children.Add(new Icon(ShellIcons.WindowPlus) { Size = "14px" });
        bar.Children.Add(new Text("要添加当前会话，点击左侧的箭头按钮。"));
        return bar;
    }
}

/// <summary>
/// 顶部的查找栏（Xshell 8 的「在终端中查找」）：白底一整行，左边放大镜和输入框，
/// 右边是选项开关（Aa / 全字 / .*）、上一个 / 下一个、匹配数和清除按钮。查找始终作用在当前标签的终端上。
/// </summary>
public sealed partial class FindBar : Component
{
    [State] private bool _caseSensitive;
    [State] private bool _wholeWord;
    [State] private bool _regex;
    [State] private string _summary = "";
    [State] private int _inputRevision;
    readonly Ref<Element> _input = new();
    string _query = "";

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        int focusRequest = workspace.FindFocusRequest.Value;
        UseEffect(() =>
        {
            if (focusRequest > 0) Root?.RequestAfterLayout(() => _input.Current?.Focus(new FocusOptions { SelectText = true }));
            return null;
        }, focusRequest);

        _ = workspace.Tabs.Value;
        _ = workspace.ActiveIndex.Value;
        var session = ActiveSession(workspace);

        // 当前标签换了：把查找词用到新的终端上；离开时清掉旧终端里的高亮
        UseEffect(() =>
        {
            if (session is null)
            {
                SetSummary("");
                return null;
            }
            void OnSearchChanged(TerminalSession source) => PostUpdate(workspace, source);
            session.SearchChanged += OnSearchChanged;
            Apply(workspace, session);
            return () =>
            {
                session.SearchChanged -= OnSearchChanged;
                session.ClearSearch();
            };
        }, session);

        var bar = new Div
        {
            Class = "sh-findbar",
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                Clear(workspace, session);
                e.PreventDefault();
                e.StopPropagation();
            },
        };
        bar.Children.Add(new TextBoxCtl
        {
            Key = "findinput:" + InputRevision,
            Ref = _input,
            Class = "sh-findbar-input",
            DefaultText = _query,
            Watermark = "在终端中查找",
            InnerLeftContent = new Icon(ShellIcons.Search) { Size = "13px", Class = "sh-findbar-icon" },
            TextChanged = value => { _query = value; Apply(workspace, session); },
            OnSubmit = _ => { if (session is not null) Step(session, 1); },
        });
        bar.Children.Add(Arrow(ShellIcons.ChevronUp, "上一个", () => { if (session is not null) Step(session, -1); }));
        bar.Children.Add(Arrow(ShellIcons.ChevronDown, "下一个", () => { if (session is not null) Step(session, 1); }));
        bar.Children.Add(Toggle("Aa", "区分大小写", CaseSensitive, () => { CaseSensitive = !CaseSensitive; Apply(workspace, session); }));
        bar.Children.Add(Toggle("全字", "全字匹配", WholeWord, () => { WholeWord = !WholeWord; Apply(workspace, session); }));
        bar.Children.Add(Toggle(".*", "正则表达式", Regex, () => { Regex = !Regex; Apply(workspace, session); }));
        bar.Children.Add(new Div { Class = "sh-findbar-summary", Children = { new Text(Summary) } });
        bar.Children.Add(Arrow(ShellIcons.Close, "清除查找", () => Clear(workspace, session)));
        return bar;
    }

    static TerminalSession? ActiveSession(WorkspaceStore workspace)
    {
        var tab = workspace.ActiveTab;
        return tab?.Connection?.Session ?? tab?.SourceTab?.Connection?.Session;
    }

    static Div Toggle(string label, string aria, bool on, Action run)
    {
        var node = new Div
        {
            Class = Cx("sh-findbar-toggle", ("is-on", on)),
            Role = Role.Button,
            TabIndex = -1,
            AriaLabel = aria,
            Children = { new Text(label) },
        };
        node.Attributes["title"] = aria;
        node.OnClick = _ => run();
        return node;
    }

    static Div Arrow(SvgDocument icon, string aria, Action run)
    {
        var node = new Div
        {
            Class = "sh-findbar-button",
            Role = Role.Button,
            TabIndex = -1,
            AriaLabel = aria,
            Children = { new Icon(icon) { Size = "12px" } },
        };
        node.Attributes["title"] = aria;
        node.OnClick = _ => run();
        return node;
    }

    void Apply(WorkspaceStore workspace, TerminalSession? session)
    {
        if (session is null)
        {
            SetSummary("");
            return;
        }
        if (_query.Length == 0)
        {
            session.ClearSearch();
            SetSummary("");
            return;
        }
        session.Search(_query, CaseSensitive, WholeWord, Regex);
        Refresh(session);
    }

    static void Step(TerminalSession session, int direction)
    {
        session.SearchNext(direction);
    }

    void Refresh(TerminalSession session)
    {
        if (session.SearchError is not null)
        {
            SetSummary("正则有误");
            return;
        }
        var (current, total) = session.SearchState;
        SetSummary(total == 0 ? "没有匹配" : $"{current} / {total}");
    }

    void SetSummary(string text)
    {
        if (Summary != text) Summary = text;
    }

    /// <summary>查找结果在后台线程上也可能会变：投递到界面线程再更新匹配数。</summary>
    void PostUpdate(WorkspaceStore workspace, TerminalSession source)
    {
        void Update()
        {
            if (!ReferenceEquals(ActiveSession(workspace), source) || _query.Length == 0) return;
            Refresh(source);
        }
        if (workspace.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Update);
        else Update();
    }

    void Clear(WorkspaceStore workspace, TerminalSession? session)
    {
        session?.ClearSearch();
        _query = "";
        InputRevision = InputRevision + 1;
        SetSummary("");
        // 清掉查找以后焦点回到终端（与 Xshell 一样，Esc 之后可以直接继续打字）
        if (workspace.ActiveTab is { } tab) tab.FocusRequest.Value++;
    }
}

/// <summary>标签栏：带编号、状态圆点和关闭按钮的标签，右边是「新建」、滚动按钮和所有标签的下拉。</summary>
public sealed partial class TabBar : Component
{
    readonly Ref<Element> _list = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.TabBarVisible.Value is false) return new Div { Style = "display:none" };

        int active = workspace.ActiveIndex.Value;
        var list = new Div { Class = "sh-tablist", Ref = _list };
        int index = 0;
        foreach (var tab in workspace.Tabs.Value)
        {
            int current = index++;
            list.Children.Add(new TabItemView { Key = tab.Id, Tab = tab, Index = current, IsActive = current == active });
        }

        var bar = new Div { Class = "sh-tabbar" };
        bar.Children.Add(list);
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Plus, Class = "sh-tab-add", Tip = "新建会话", Run = () => workspace.RunCommand(ShellCommands.NewSession) });
        bar.Children.Add(new Div { Class = "sh-tabbar-spacer" });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ChevronLeft, Tip = "向左滚动标签", Run = () => ScrollTabs(-160) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ChevronRight, Tip = "向右滚动标签", Run = () => ScrollTabs(160) });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.ChevronDown, Tip = "所有标签",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 160, box.Bottom + 1, TabListMenu(workspace)),
        });
        return bar;
    }

    void ScrollTabs(double delta)
    {
        if (_list.Current?.ScrollController is not { } controller) return;
        controller.JumpTo(Math.Max(0, controller.OffsetX + delta), controller.OffsetY);
    }

    /// <summary>标签栏最右边下拉里的内容：所有标签（打勾的是当前标签）和标签管理器。</summary>
    public static IReadOnlyList<DropdownItem> TabListMenu(WorkspaceStore workspace)
    {
        var tabs = workspace.Tabs.Value;
        int active = workspace.ActiveIndex.Value;
        var items = new List<DropdownItem>();
        for (int i = 0; i < tabs.Count; i++)
        {
            int index = i;
            string title = tabs[i].Title.Value;
            items.Add(new($"{i + 1} {title}", () => workspace.MoveTab(index), IsChecked: i == active));
        }
        if (items.Count > 0) items.Add(DropdownItem.Separator);
        items.Add(new("标签管理器(T)...", () => workspace.RunCommand(ShellCommands.OpenTabManager)));
        return items;
    }
}

/// <summary>标签栏里的一个标签。自己的状态、自己的标题变化时只重建这一个。</summary>
public sealed partial class TabItemView : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    public bool IsActive { get; set; }

    /// <summary>标签在标签栏里的序号（从 0 起，显示时加一）。</summary>
    public int Index { get; set; }

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tab = Tab;
        var state = tab.State.Value;
        bool showNumber = workspace.ShowTabNumbers.Value;
        bool showIcon = workspace.ShowTabStatusIcon.Value;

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

        if (showIcon)
        {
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
        }
        if (showNumber)
            view.Children.Add(new Div { Class = "sh-tab-number", Children = { new Text((Index + 1).ToString(CultureInfo.InvariantCulture)) } });
        var title = new Div { Class = "sh-tab-title", Children = { new Text(tab.Title.Value) } };
        title.Attributes["title"] = tab.Title.Value;
        view.Children.Add(title);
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

/// <summary>状态栏：Xshell 8 的样式——左边是一句话的状态，右边是终端尺寸、光标位置、会话数和 CAP / NUM。</summary>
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
            bar.Children.Add(Item(null, "未连接。", muted: true));
            bar.Children.Add(new Div { Class = "sh-status-spacer" });
            AddKeys(workspace, bar);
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

        // 终端标签：左边状态一句话，右边尺寸 / 光标位置 / 会话数 / CAP / NUM
        var state = tab.State.Value;
        var size = tab.Size.Value;
        if (size.Columns <= 0 || size.Rows <= 0)
        {
            var resolved = entry.Terminal.ResolvedWith(workspace.Settings.Terminal);
            size = (resolved.Columns ?? 80, resolved.Rows ?? 24);
        }
        var cursor = tab.Cursor.Value;
        bar.Children.Add(StateItem(tab, state));
        bar.Children.Add(new Div { Class = "sh-status-spacer" });
        bar.Children.Add(Item(ShellIcons.Frame, $"{size.Columns}x{size.Rows}"));
        bar.Children.Add(Item(ShellIcons.TextCursor, $"{cursor.Row + 1}, {cursor.Column + 1}"));
        bar.Children.Add(Item(null, $"{workspace.Tabs.Value.Count} 会话"));
        AddKeys(workspace, bar);
        return bar;
    }

    static Div StateItem(WorkspaceTab tab, ConnectionState state)
    {
        string text;
        bool muted = false, bad = false;
        switch (state)
        {
            case ConnectionState.Connected:
                text = "已连接。";
                break;
            case ConnectionState.Connecting:
                text = tab.Message.Value ?? "正在连接…";
                break;
            case ConnectionState.Reconnecting:
                text = tab.Message.Value ?? "正在重新连接…";
                bad = true;
                break;
            case ConnectionState.Disconnected when tab.DisconnectedByUser:
                text = "未连接。";
                muted = true;
                break;
            case ConnectionState.Disconnected:
                text = tab.Message.Value ?? "连接已断开。";
                bad = true;
                break;
            case ConnectionState.Failed:
                text = tab.Message.Value ?? "连接失败。";
                bad = true;
                break;
            default:
                text = "未连接。";
                muted = true;
                break;
        }
        return Item(null, text, muted: muted, bad: bad);
    }

    static void AddKeys(WorkspaceStore workspace, Div bar)
    {
        _ = workspace.KeyboardStateVersion.Value;
        bar.Children.Add(KeyCap("CAP", CapsLockOn()));
        bar.Children.Add(KeyCap("NUM", NumLockOn()));
    }

    static Div KeyCap(string label, bool on)
    {
        var key = new Div { Class = Cx("sh-status-item sh-keycap", ("is-on", on)) };
        key.Children.Add(new Text(label));
        return key;
    }

    [DllImport("user32.dll")]
    static extern short GetKeyState(int virtualKey);

    static bool CapsLockOn() => KeyOn(0x14);
    static bool NumLockOn() => KeyOn(0x90);

    static bool KeyOn(int virtualKey)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return (GetKeyState(virtualKey) & 0x0001) != 0; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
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
        if (icon is not null) item.Children.Add(new Icon(icon) { Size = "12px" });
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

/// <summary>
/// 工具栏按钮的下拉菜单和字体面板：一层透明遮罩（点空白或按 Esc 关闭）加上弹出的内容。
/// 菜单条目带勾选、快捷键文字和子菜单（编码的「其他」）；字体面板是字体、样式、字号三个下拉。
/// </summary>
public sealed partial class ToolPopupLayer : Component
{
    [State] private int _submenu = -1;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var popup = workspace.ToolPopup.Value;
        if (popup is null) return new Div { Style = "display:none" };

        UseEffect(() =>
        {
            if (Submenu != -1) Submenu = -1;
            return null;
        }, popup);

        var backdrop = new Div
        {
            Class = "sh-popup-backdrop",
            TabIndex = 0,
            OnPointerDown = e => { if (ReferenceEquals(e.Target, e.CurrentTarget)) workspace.HideToolPopup(); },
            OnKeyDown = e => { if (e.Key == "Escape") workspace.HideToolPopup(); },
        };
        backdrop.Children.Add(popup.Kind == ToolPopupKind.Font ? BuildFontPanel(workspace, popup) : BuildMenu(workspace, popup));

        // 打开期间焦点放在遮罩上，Esc 才有人收
        UseEffect(() =>
        {
            GetRootElements().FirstOrDefault()?.Focus();
            return null;
        }, popup);
        return backdrop;
    }

    // ------------------------------------------------------------ 菜单

    Div BuildMenu(WorkspaceStore workspace, ToolPopupModel popup)
    {
        var items = popup.Items ?? [];
        double width = MenuWidth(items);
        double height = MenuHeight(items);
        var box = MenuList(workspace, items, width, topLevel: true);
        box.Style = $"left: {PlaceX(popup.X, width).ToString("0.#", CultureInfo.InvariantCulture)}px; " +
                    $"top: {PlaceY(popup.Y, height).ToString("0.#", CultureInfo.InvariantCulture)}px; " +
                    $"width: {width.ToString("0", CultureInfo.InvariantCulture)}px;";
        return box;
    }

    Div MenuList(WorkspaceStore workspace, IReadOnlyList<DropdownItem> items, double width, bool topLevel)
    {
        var box = new Div
        {
            Class = topLevel ? "sh-dropdown" : "sh-dropdown sh-submenu",
            Style = topLevel ? "" : $"width: {width.ToString("0", CultureInfo.InvariantCulture)}px;",
        };
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsSeparator)
            {
                box.Children.Add(new Div { Class = "sh-dropdown-separator" });
                continue;
            }
            int index = i;
            var row = new Div
            {
                Class = Cx("sh-dropdown-row", ("is-disabled", item.Action is null && item.Children is null)),
                Role = Role.MenuItem,
            };
            if (item.Action is { } action)
                row.OnClick = _ => { workspace.HideToolPopup(); action(); };
            else if (item.Children is not null)
                row.OnClick = _ => Submenu = index;
            if (item.Children is not null)
                row.OnPointerEnter = _ => { if (Submenu != index) Submenu = index; };
            if (item.IsChecked == true) row.Children.Add(new Icon(ShellIcons.Check) { Size = "13px", Class = "sh-dropdown-check" });
            row.Children.Add(new Text(item.Header));
            if (item.Gesture is { Length: > 0 } gesture) row.Children.Add(new Div { Class = "sh-dropdown-gesture", Children = { new Text(gesture) } });
            if (item.Children is { } children)
            {
                row.Children.Add(new Icon(ShellIcons.ChevronRight) { Size = "11px", Class = "sh-dropdown-arrow" });
                if (Submenu == index) row.Children.Add(MenuList(workspace, children, MenuWidth(children), topLevel: false));
            }
            box.Children.Add(row);
        }
        return box;
    }

    static double TextWidth(string text)
    {
        double width = 0;
        foreach (char c in text) width += c > 0x2E7F ? 12.5 : 7.0;
        return width;
    }

    static double MenuWidth(IReadOnlyList<DropdownItem> items)
    {
        double width = 150;
        foreach (var item in items)
        {
            if (item.IsSeparator) continue;
            double w = 52 + TextWidth(item.Header);
            if (item.Gesture is { Length: > 0 } gesture) w += 28 + TextWidth(gesture);
            if (item.Children is not null) w += 16;
            if (w > width) width = w;
        }
        return Math.Ceiling(width);
    }

    static double MenuHeight(IReadOnlyList<DropdownItem> items)
    {
        double height = 8;
        foreach (var item in items) height += item.IsSeparator ? 7 : 24;
        return height;
    }

    // ------------------------------------------------------------ 字体面板

    Node BuildFontPanel(WorkspaceStore workspace, ToolPopupModel popup)
    {
        var tab = workspace.ActiveTab;
        var entry = tab?.Entry;
        string currentFamily = entry is not null
            ? workspace.FontFamilyFor(entry)
            : (string.IsNullOrWhiteSpace(workspace.Settings.Terminal.FontFamily) ? "Consolas" : workspace.Settings.Terminal.FontFamily!);
        bool currentBold = entry is not null ? workspace.BoldFor(entry) : (workspace.Settings.Terminal.Bold ?? false);
        double currentSize = workspace.FontSizeFor(tab);

        var families = FontFamilies().ToList();
        int familyIndex = families.FindIndex(name => name.Equals(currentFamily, StringComparison.OrdinalIgnoreCase));
        if (familyIndex < 0)
        {
            families.Insert(0, currentFamily);
            familyIndex = 0;
        }
        string[] styles = ["Normal", "Bold"];
        var sizes = new List<double> { 8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 22, 24, 28, 32 };
        int sizeIndex = sizes.FindIndex(size => Math.Abs(size - currentSize) < 0.01);
        if (sizeIndex < 0)
        {
            sizes.Add(currentSize);
            sizes.Sort();
            sizeIndex = sizes.IndexOf(currentSize);
        }

        const double width = 390, height = 46;
        var box = new Div
        {
            Class = "sh-dropdown sh-fontpopup",
            Style = $"left: {PlaceX(popup.X, width).ToString("0.#", CultureInfo.InvariantCulture)}px; " +
                    $"top: {PlaceY(popup.Y, height).ToString("0.#", CultureInfo.InvariantCulture)}px;",
        };
        box.Children.Add(new ComboBoxCtl
        {
            Key = "font-family",
            Class = "sh-font-combo sh-font-family",
            Placeholder = "字体",
            ItemsSource = families,
            ItemText = item => item?.ToString() ?? "",
            DefaultSelectedIndex = familyIndex,
            SelectedIndexChanged = index => { if (index >= 0 && index < families.Count) workspace.SetTerminalFont(family: families[index]); },
        });
        box.Children.Add(new ComboBoxCtl
        {
            Key = "font-style",
            Class = "sh-font-combo sh-font-style",
            Placeholder = "样式",
            ItemsSource = styles,
            ItemText = item => item?.ToString() ?? "",
            DefaultSelectedIndex = currentBold ? 1 : 0,
            SelectedIndexChanged = index => { if (index is 0 or 1) workspace.SetTerminalFont(bold: index == 1); },
        });
        box.Children.Add(new ComboBoxCtl
        {
            Key = "font-size",
            Class = "sh-font-combo sh-font-size",
            Placeholder = "字号",
            ItemsSource = sizes,
            ItemText = item => item is double size ? size.ToString("0.#", CultureInfo.InvariantCulture) : item?.ToString() ?? "",
            DefaultSelectedIndex = sizeIndex,
            SelectedIndexChanged = index => { if (index >= 0 && index < sizes.Count) workspace.SetTerminalFont(size: sizes[index]); },
        });
        return box;
    }

    /// <summary>系统里装的字体族名（从注册表读，读不到就用几个常见等宽字体）。</summary>
    static IReadOnlyList<string> FontFamilies()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
                if (key is not null)
                {
                    foreach (string value in key.GetValueNames())
                    {
                        string name = value;
                        int cut = name.LastIndexOf(" (", StringComparison.Ordinal);
                        if (cut > 0) name = name[..cut];
                        if (name.Length > 0) names.Add(name);
                    }
                }
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException or System.Security.Cryptography.CryptographicException)
            {
            }
        }
        foreach (string fallback in new[] { "Consolas", "Cascadia Mono", "DejaVu Sans Mono", "Courier New", "Microsoft YaHei" }) names.Add(fallback);
        return [.. names];
    }

    double PlaceX(double start, double width)
    {
        double viewport = Root?.ViewportSize.Width ?? 1200;
        return Math.Clamp(start, 4, Math.Max(4, viewport - width - 4));
    }

    double PlaceY(double start, double height)
    {
        double viewport = Root?.ViewportSize.Height ?? 800;
        return Math.Clamp(start, 4, Math.Max(4, viewport - height - 4));
    }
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
        page.Children.Add(new Div { Children = { new Text("点工具栏上的「打开会话」选择一个会话，或者在地址栏输入「用户名@主机:端口」后回车。") } });
        var actions = new Div { Class = "sh-term-overlay-actions" };
        actions.Children.Add(new ButtonCtl { Children = [new Text("新建会话")], IsAccent = true, OnClick = _ => workspace.RunCommand(ShellCommands.NewSession) });
        actions.Children.Add(new ButtonCtl { Children = [new Text("导入 Xshell / Xftp 会话")], OnClick = _ => workspace.RunCommand(ShellCommands.ImportSessions) });
        page.Children.Add(actions);
        return page;
    }
}
