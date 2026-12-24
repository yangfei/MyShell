using System.Globalization;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using MyShell.App.Files;
using MyShell.App.Sessions;
using MyShell.Core.Sessions;
using AwAUI.Controls;
using MyShell.Core.Ssh;
using MyShell.Core.Transfer;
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

    /// <summary>分裂按钮箭头的悬停提示（预告会展开什么）；为空时用「提示，更多」。</summary>
    public string? ArrowTip { get; set; }

    /// <summary>主体和箭头打开同一份弹出内容：悬停与按下反馈作为一个整体。</summary>
    public bool Unified { get; set; }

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
            if (ClickRect is { } clickRect)
            {
                button.OnClick = e =>
                {
                    if (e.CurrentTarget is not { } element) return;
                    element.Focus();
                    clickRect(element.BoundingRect);
                };
            }
            else if (Run is { } run)
            {
                button.OnClick = e =>
                {
                    e.CurrentTarget?.Focus();
                    run();
                };
            }
        }
        if (Icon is not null) button.Children.Add(new Icon(Icon) { Size = IconSize });
        if (Glyph is { } glyph) button.Children.Add(new Div { Class = "sh-toolglyph", Children = { new Text(glyph) } });
        if (Text is { } text) button.Children.Add(new Text(text));
        if (Dropdown is not { } dropdown) return button;

        string arrowAria = ArrowTip ?? (Tip is null ? "更多" : Tip + "，更多");
        var arrow = new Div
        {
            Class = Cx("sh-toolbutton sh-toolarrow", ("is-disabled", !IsEnabled)),
            Role = Role.Button,
            TabIndex = -1,
            AriaLabel = arrowAria,
        };
        arrow.Attributes["title"] = arrowAria;
        if (IsEnabled) arrow.OnClick = e => { if (e.CurrentTarget is { } element) { element.Focus(); dropdown(element.BoundingRect); } };
        arrow.Children.Add(new Icon(ShellIcons.ChevronDown) { Size = "9px" });
        return new Div { Class = Cx("sh-toolsplit", ("is-unified", Unified)), Children = { button, arrow } };
    }
}

/// <summary>标准按钮工具栏：终端页按 Xshell 8、文件页按 Xftp 8 分组排列；切换标签时整组切换。</summary>
public sealed partial class ToolBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.ToolBarVisible.Value is false) return new Div { Style = "display:none" };
        _ = workspace.SettingsVersion.Value;
        _ = workspace.LoggingVersion.Value;
        _ = workspace.ActiveIndex.Value;
        _ = workspace.Tabs.Value;
        _ = workspace.ShortcutsVersion.Value;

        var tab = workspace.ActiveTab;
        var bar = tab?.Kind == TabKind.Files ? BuildFileBar(workspace, tab) : BuildTerminalBar(workspace, tab);
        bar.OnPointerUp = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            if (!ReferenceEquals(e.Target, e.CurrentTarget)) return;
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, ToolBarBlankMenu(workspace));
        };
        return bar;
    }

    // ------------------------------------------------------------ 终端工具栏（Xshell 8）

    Div BuildTerminalBar(WorkspaceStore workspace, WorkspaceTab? tab)
    {
        var bar = new Div { Class = "sh-toolbar" };
        // 状态变化要订阅到：当前标签的连接状态、有没有选区、日志状态
        var state = tab?.State.Value ?? ConnectionState.Idle;
        _ = state;
        bool canDisconnect = workspace.CanDisconnect(tab);
        bool canReconnect = workspace.CanReconnect(tab);
        bool hasSelection = tab?.HasSelection.Value == true;
        bool connected = tab is { Kind: TabKind.Terminal } && tab.State.Value == ConnectionState.Connected;

        // —— 新建、打开
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowPlus, IconSize = "18px", Tip = WithShortcut(workspace, "新建", ShellCommands.NewSession), ArrowTip = "新建选项",
            Run = () => workspace.RunCommand(ShellCommands.NewSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewButtonMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.FolderOpen, IconSize = "18px", Tip = WithShortcut(workspace, "打开", ShellCommands.OpenSession), ArrowTip = "打开选项",
            Run = () => workspace.RunCommand(ShellCommands.OpenSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, OpenButtonMenu(workspace)),
        });
        bar.Children.Add(Separator());

        // —— 连接：断开、重新连接
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Disconnect, IconSize = "18px", Tip = WithShortcut(workspace, "断开", ShellCommands.Disconnect), IsEnabled = canDisconnect, Run = () => workspace.RunCommand(ShellCommands.Disconnect) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, IconSize = "18px", Tip = WithShortcut(workspace, "重新连接", ShellCommands.Reconnect), IsEnabled = canReconnect, Run = () => workspace.RunCommand(ShellCommands.Reconnect) });
        bar.Children.Add(Separator());

        // —— 属性：当前会话 / 默认会话
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowGear, IconSize = "18px", Tip = WithShortcut(workspace, "当前会话属性", ShellCommands.SessionProperties), ArrowTip = "属性选择",
            Run = () => workspace.RunCommand(tab is null ? ShellCommands.DefaultSessionProperties : ShellCommands.SessionProperties),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, PropertiesMenu(workspace)),
        });
        bar.Children.Add(Separator());

        // —— 常用编辑：复制、粘贴、查找
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Copy, IconSize = "18px", Tip = WithShortcut(workspace, "复制", ShellCommands.Copy), IsEnabled = hasSelection, Run = () => workspace.RunCommand(ShellCommands.Copy) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Paste, IconSize = "18px", Tip = WithShortcut(workspace, "粘贴", ShellCommands.Paste), IsEnabled = connected, Run = () => workspace.RunCommand(ShellCommands.Paste) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Search, IconSize = "18px", Tip = WithShortcut(workspace, "查找", ShellCommands.Find), Run = () => workspace.RunCommand(ShellCommands.Find) });
        bar.Children.Add(Separator());

        // —— 外观：配色、编码、字体
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Palette, IconSize = "18px", Tip = "配色方案", Run = () => workspace.RunCommand(ShellCommands.OpenColorSchemes) });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.Globe, IconSize = "18px", Tip = "编码", ArrowTip = "编码列表", Unified = true,
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 8, box.Bottom + 1, EncodingMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 8, box.Bottom + 1, EncodingMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Glyph = "Aa", Tip = "字体", ArrowTip = "字体设置", Unified = true,
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Font, box.Left, box.Bottom + 1),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Font, box.Left, box.Bottom + 1),
        });
        bar.Children.Add(Separator());

        // —— 跨应用入口：红色终端、绿色文件传输
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.TerminalRed, IconSize = "18px", Tip = WithShortcut(workspace, "新建终端", ShellCommands.NewTerminal),
            IsEnabled = workspace.CanNewTerminal,
            Run = () => workspace.RunCommand(ShellCommands.NewTerminal),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.FileTransferGreen, IconSize = "18px", Tip = WithShortcut(workspace, "新建文件传输", ShellCommands.NewFileTransfer),
            IsEnabled = workspace.CanNewFileTransfer,
            Run = () => workspace.RunCommand(ShellCommands.NewFileTransfer),
        });
        bar.Children.Add(Separator());

        // —— 全屏
        bar.Children.Add(new ToolButton { Icon = ShellIcons.FullScreen, IconSize = "18px", Tip = WithShortcut(workspace, "全屏", ShellCommands.FullScreen), IsOn = workspace.FullScreen.Value, Run = () => workspace.RunCommand(ShellCommands.FullScreen) });
        bar.Children.Add(Separator());

        // —— 按键对应、突出显示集、运行脚本
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Keyboard, IconSize = "18px", Tip = "按键对应", Run = () => workspace.RunCommand(ShellCommands.OpenKeyMap) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.TextHighlight, IconSize = "18px", Tip = "突出显示集", Run = () => workspace.RunCommand(ShellCommands.OpenHighlightSets) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ScriptScroll, IconSize = "18px", Tip = "运行脚本", Run = () => workspace.RunCommand(ShellCommands.RunScript) });
        bar.Children.Add(Separator());

        // —— 开始记录、停止记录
        bool logging = workspace.IsLogging(tab);
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.LogStart, IconSize = "18px", Tip = "开始记录",
            IsEnabled = workspace.CanStartLogging(tab), IsOn = logging,
            Run = () => workspace.RunCommand(ShellCommands.StartLogging),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.LogStop, IconSize = "18px", Tip = "停止记录",
            IsEnabled = workspace.CanStopLogging(tab),
            Run = () => workspace.RunCommand(ShellCommands.StopLogging),
        });
        bar.Children.Add(Separator());

        // —— 新选项卡组、排列
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.PanePlus, IconSize = "18px", Tip = "新选项卡组", ArrowTip = "新建选项卡组方向", Unified = true,
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewTabGroupMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewTabGroupMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.ArrangeGrid, IconSize = "18px", Tip = "排列", ArrowTip = "排列方式", Unified = true,
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 60, box.Bottom + 1, ArrangeMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 60, box.Bottom + 1, ArrangeMenu(workspace)),
        });
        return bar;
    }

    // ------------------------------------------------------------ 文件工具栏（Xftp 8）

    Div BuildFileBar(WorkspaceStore workspace, WorkspaceTab tab)
    {
        var bar = new Div { Class = "sh-toolbar sh-toolbar-files" };
        var files = tab.FilesState;
        _ = files?.Revision.Value;
        _ = files?.Connection.Value;
        _ = files?.ActiveSide.Value;
        _ = workspace.FileClipboardVersion.Value;
        if (files is null) return bar;
        bool remote = !files.IsLocalOnly;
        bool connected = files.Connection.Value == ConnectionState.Connected;
        bool canDisconnect = files.CanDisconnect;
        bool canReconnect = files.CanReconnect;
        bool hasSelection = files.ActivePane.SelectedEntries.Count > 0;
        bool canOpenSelected = files.ActivePane.SelectedEntry is not null;

        // —— 新建、打开会话、打开选中的文件
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowPlus, IconSize = "18px", Tip = WithShortcut(workspace, "新建", ShellCommands.NewSession, fileMode: true), ArrowTip = "新建选项",
            Run = () => workspace.RunCommand(ShellCommands.NewSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewButtonMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.FolderOpen, IconSize = "18px", Tip = WithShortcut(workspace, "打开会话", ShellCommands.OpenSession, fileMode: true), ArrowTip = "打开选项",
            Run = () => workspace.RunCommand(ShellCommands.OpenSession),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, OpenButtonMenu(workspace)),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.File, IconSize = "18px", Tip = "打开选中的文件或文件夹",
            IsEnabled = canOpenSelected,
            Run = () => workspace.RunCommand(ShellCommands.FileOpen),
        });
        bar.Children.Add(Separator());

        // —— 文件连接：断开、重新连接
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Disconnect, IconSize = "18px", Tip = WithShortcut(workspace, "断开", ShellCommands.Disconnect, fileMode: true), IsEnabled = canDisconnect, Run = () => workspace.RunCommand(ShellCommands.Disconnect) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Reconnect, IconSize = "18px", Tip = WithShortcut(workspace, "重新连接", ShellCommands.Reconnect, fileMode: true), IsEnabled = canReconnect, Run = () => workspace.RunCommand(ShellCommands.Reconnect) });
        bar.Children.Add(Separator());

        // —— 属性：当前 / 默认
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.WindowGear, IconSize = "18px", Tip = WithShortcut(workspace, "当前会话属性", ShellCommands.SessionProperties), ArrowTip = "属性选择",
            Run = () => workspace.RunCommand(ShellCommands.SessionProperties),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, PropertiesMenu(workspace)),
        });
        bar.Children.Add(Separator());

        // —— 复制、粘贴
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Copy, IconSize = "18px", Tip = WithShortcut(workspace, "复制", ShellCommands.Copy, fileMode: true), IsEnabled = hasSelection, Run = () => workspace.RunCommand(ShellCommands.Copy) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.Paste, IconSize = "18px", Tip = WithShortcut(workspace, "粘贴", ShellCommands.Paste, fileMode: true), IsEnabled = (files.IsLocalOnly || (remote && connected)) && workspace.FileClipboard.Count > 0, Run = () => workspace.RunCommand(ShellCommands.Paste) });
        bar.Children.Add(Separator());

        // —— 向左传输、向右传输（左本地、右远端：向右=上传，向左=下载）
        string selectedLocal = files.Local.SelectedEntry?.Name ?? "选中的本地文件";
        string selectedRemote = files.Remote.SelectedEntry?.Name ?? "选中的远端文件";
        string localDir = files.Local.Navigator.CurrentPath.Length > 0 ? files.Local.Navigator.CurrentPath : "本地当前目录";
        string remoteDir = files.Remote.Navigator.CurrentPath.Length > 0 ? files.Remote.Navigator.CurrentPath : "远端当前目录";
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.TransferLeftBox, IconSize = "18px",
            Tip = $"向左传输：下载 {selectedRemote} → {localDir}",
            IsEnabled = files.CanDownload,
            Run = () => workspace.RunCommand(ShellCommands.TransferLeft),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.TransferRightBox, IconSize = "18px",
            Tip = $"向右传输：上传 {selectedLocal} → {remoteDir}",
            IsEnabled = files.CanUpload,
            Run = () => workspace.RunCommand(ShellCommands.TransferRight),
        });
        bar.Children.Add(Separator());

        // —— 红终端、绿文件传输、本地选项卡
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.TerminalRed, IconSize = "18px", Tip = WithShortcut(workspace, "新建终端", ShellCommands.NewTerminal, fileMode: true),
            IsEnabled = workspace.CanNewTerminal,
            Run = () => workspace.RunCommand(ShellCommands.NewTerminal),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.FileTransferGreen, IconSize = "18px", Tip = WithShortcut(workspace, "新建文件传输", ShellCommands.NewFileTransfer, fileMode: true),
            IsEnabled = remote && tab.SourceTab is not null && tab.SourceTab.State.Value == ConnectionState.Connected,
            Run = () => workspace.RunCommand(ShellCommands.NewFileTransfer),
        });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.LocalTab, IconSize = "18px", Tip = "本地选项卡",
            Run = () => workspace.RunCommand(ShellCommands.FileOpenLocalTab),
        });
        if (files.CanReturnToTerminal)
        {
            bar.Children.Add(new ToolButton
            {
                Icon = ShellIcons.Terminal, IconSize = "18px", Tip = "返回原终端",
                Run = () => workspace.RunCommand(ShellCommands.ReturnToTerminal),
            });
        }
        return bar;
    }

    static Div Separator() => new() { Class = "sh-tool-separator" };

    /// <summary>按钮悬停提示带上当前生效的快捷键（按键映射改了以后跟着变）。</summary>
    static string WithShortcut(WorkspaceStore workspace, string label, string commandId, bool fileMode = false, int argument = 0)
    {
        var map = fileMode ? workspace.FileShortcuts : workspace.Shortcuts;
        string? gesture = map.GestureFor(commandId, argument);
        return string.IsNullOrEmpty(gesture) ? label : $"{label} ({gesture})";
    }

    // ------------------------------------------------------------ 下拉菜单

    /// <summary>「新建」下拉：新建会话、新建本地终端、新建文件夹。</summary>
    public static IReadOnlyList<DropdownItem> NewButtonMenu(WorkspaceStore workspace) =>
    [
        new("新建会话(N)...", () => workspace.RunCommand(ShellCommands.NewSession)),
        new("新建本地终端(L)", () => workspace.RunCommand(ShellCommands.NewLocalTerminal)),
        new("新建本地选项卡(T)", () => workspace.RunCommand(ShellCommands.FileOpenLocalTab)),
        DropdownItem.Separator,
        new("新建文件夹(F)...", () => workspace.CreateFolder()),
    ];

    /// <summary>「打开」下拉：打开会话（会话选择对话框）、会话管理器。</summary>
    public static IReadOnlyList<DropdownItem> OpenButtonMenu(WorkspaceStore workspace) =>
    [
        new("打开(O)...", () => workspace.RunCommand(ShellCommands.OpenSession)),
        DropdownItem.Separator,
        new("会话管理器(M)", () => workspace.RunCommand(ShellCommands.FocusSessionManager)),
    ];

    /// <summary>属性下拉：当前会话、默认会话。</summary>
    public static IReadOnlyList<DropdownItem> PropertiesMenu(WorkspaceStore workspace)
    {
        bool hasSession = workspace.ActiveTab is not null;
        return
        [
            new("当前会话(C)...", () => workspace.RunCommand(ShellCommands.SessionProperties), IsEnabled: hasSession),
            new("默认会话(D)...", () => workspace.RunCommand(ShellCommands.DefaultSessionProperties)),
        ];
    }

    /// <summary>编码下拉：默认语言、Unicode (UTF-8 / UTF-16LE)、分隔线、其他（常用编码）；勾选与实际生效值一致。</summary>
    public static IReadOnlyList<DropdownItem> EncodingMenu(WorkspaceStore workspace)
    {
        var tab = workspace.ActiveTab;
        bool isDefault = tab is not { Kind: TabKind.Terminal } || string.IsNullOrWhiteSpace(tab.Entry.Terminal.Encoding);
        string effective = workspace.EffectiveEncoding(tab);
        bool Is(string code) => !isDefault && effective.Equals(code, StringComparison.OrdinalIgnoreCase);
        DropdownItem Other(string label, string code) => new(label, () => workspace.SetEncoding(code), IsChecked: Is(code));
        string[] common = ["utf-8", "utf-16le"];
        bool otherChecked = !isDefault && !common.Contains(effective, StringComparer.OrdinalIgnoreCase);
        return
        [
            new("默认语言(D)", () => workspace.SetEncoding(null), IsChecked: isDefault),
            new("Unicode (UTF-8)", () => workspace.SetEncoding("utf-8"), IsChecked: Is("utf-8")),
            new("Unicode (UTF-16LE)", () => workspace.SetEncoding("utf-16le"), IsChecked: Is("utf-16le")),
            DropdownItem.Separator,
            new("其他(M)", null, IsChecked: otherChecked, Children:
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

    /// <summary>新选项卡组方向：右、底部、顶、左；选定后在那个方向的新组里打开可工作的标签。</summary>
    public static IReadOnlyList<DropdownItem> NewTabGroupMenu(WorkspaceStore workspace) =>
    [
        new("右(R)", () => workspace.NewTabGroup(0)),
        new("底部(B)", () => workspace.NewTabGroup(1)),
        new("顶(T)", () => workspace.NewTabGroup(2)),
        new("左(L)", () => workspace.NewTabGroup(3)),
    ];

    /// <summary>排列下拉：垂直排列、水平排列、瓷砖排序、合并所有选项卡组。</summary>
    public static IReadOnlyList<DropdownItem> ArrangeMenu(WorkspaceStore workspace) =>
    [
        new("垂直排列(V)", () => workspace.ArrangeTabs(0)),
        new("水平排列(H)", () => workspace.ArrangeTabs(1)),
        new("瓷砖排序(T)", () => workspace.ArrangeTabs(2)),
        DropdownItem.Separator,
        new("合并所有选项卡组(M)", () => workspace.ArrangeTabs(3)),
    ];

    // ------------------------------------------------------------ 栏的显隐菜单（工具栏空白处和工具栏菜单共用）

    public static IReadOnlyList<ContextMenuItem> VisibilityMenuItems(WorkspaceStore workspace) =>
    [
        new("菜单栏(M)", () => workspace.MenuBarVisible.Value = !workspace.MenuBarVisible.Value, IsChecked: workspace.MenuBarVisible.Value),
        new("标准按钮(S)", () => workspace.ToolBarVisible.Value = !workspace.ToolBarVisible.Value, IsChecked: workspace.ToolBarVisible.Value),
        new("地址栏(A)", () => workspace.AddressBarVisible.Value = !workspace.AddressBarVisible.Value, IsChecked: workspace.AddressBarVisible.Value),
        new("链接栏(L)", () => workspace.LinkBarVisible.Value = !workspace.LinkBarVisible.Value, IsChecked: workspace.LinkBarVisible.Value),
        new("查找栏(F)", () => workspace.FindBarVisible.Value = !workspace.FindBarVisible.Value, IsChecked: workspace.FindBarVisible.Value),
    ];

    public static IReadOnlyList<ContextMenuItem> ToolBarBlankMenu(WorkspaceStore workspace) => VisibilityMenuItems(workspace);
}

/// <summary>会话栏（Xshell 8 的地址栏）：白底一整行，左边会话入口可点击，右边下拉箭头；输入会话名或地址回车就打开。</summary>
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
        var entryButton = new Div
        {
            Class = "sh-address-entry",
            Role = Role.Button,
            TabIndex = 0,
            AriaLabel = "打开会话",
            Children = { new Icon(ShellIcons.FolderOpen) { Size = "13px", Class = "sh-address-icon" } },
        };
        entryButton.Attributes["title"] = "打开会话选择";
        entryButton.OnClick = e =>
        {
            e.CurrentTarget?.Focus();
            workspace.RunCommand(ShellCommands.OpenSession);
        };
        bar.Children.Add(entryButton);
        var input = new TextBox
        {
            Class = "sh-address-input",
            Watermark = "主机,IP地址或会话名称",
            Ref = _input,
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
        };
        bar.Children.Add(input);
        return bar;
    }

    /// <summary>会话栏右侧的下拉：会话库里的会话（最多 20 个）、分隔线、本地终端、打开会话、新建会话。</summary>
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
        items.Add(new("本地终端(L)", () => workspace.RunCommand(ShellCommands.NewLocalTerminal)));
        items.Add(new("打开会话(O)...", () => workspace.RunCommand(ShellCommands.OpenSession)));
        items.Add(new("新建会话(N)...", () => workspace.RunCommand(ShellCommands.NewSession)));
        return items;
    }
}

/// <summary>地址栏下面的链接栏：左边是添加入口（把当前会话加进来），右边是已有链接，点名字打开。</summary>
public sealed partial class LinkBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.LinkBarVisible.Value is false) return new Div { Style = "display:none" };
        _ = workspace.LinkIds.Value;
        _ = workspace.Catalog.Value;
        var bar = new Div { Class = "sh-linkbar" };
        var add = new Div
        {
            Class = "sh-link-add",
            Role = Role.Button,
            TabIndex = 0,
            AriaLabel = "添加当前会话到链接栏",
            Children = { new Icon(ShellIcons.Plus) { Size = "11px" } },
        };
        add.Attributes["title"] = "添加当前会话到链接栏";
        add.OnClick = _ => workspace.AddCurrentLink();
        bar.Children.Add(add);
        foreach (string id in workspace.LinkIds.Value)
        {
            if (workspace.FindSession(id) is not { } entry) continue;
            string linkId = id;
            var link = entry;
            var chip = new Div
            {
                Key = "link:" + id,
                Class = "sh-link-chip",
                Role = Role.Button,
                TabIndex = 0,
                AriaLabel = "链接 " + link.Name,
                Children =
                {
                    new Icon(ShellIcons.ForSession(link)) { Key = "icon:" + id, Size = "13px" },
                    new Div { Class = "sh-link-name", Children = { new Text(link.Name) } },
                },
            };
            chip.Attributes["title"] = SessionMenus.Describe(link);
            chip.OnClick = _ => workspace.OpenLink(linkId);
            var remove = new Div
            {
                Class = "sh-link-remove",
                Role = Role.Button,
                AriaLabel = "删除链接 " + link.Name,
                Children = { new Icon(ShellIcons.Close) { Key = "close:" + id, Size = "10px" } },
            };
            remove.Attributes["title"] = "删除链接";
            remove.OnClick = e =>
            {
                e.StopPropagation();
                workspace.RemoveLink(linkId);
            };
            chip.Children.Add(remove);
            bar.Children.Add(chip);
        }
        return bar;
    }
}

/// <summary>旧的地址栏提示条：链接栏暂未提供，整行不显示。</summary>
public sealed partial class HintBar : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.HintBarVisible.Value is false || workspace.LinkBarVisible.Value is false) return new Div { Style = "display:none" };
        return new Div { Style = "display:none" };
    }
}

/// <summary>
/// 顶部的查找栏：终端页是「在终端中查找」，文件页是「在文件中查找」。
/// 右边有上一个 / 下一个、匹配数、清除条件和关闭整栏按钮。查找始终只作用在当前标签当前页面上。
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
        if (workspace.FindBarVisible.Value is false) return new Div { Style = "display:none" };

        int focusRequest = workspace.FindFocusRequest.Value;
        UseEffect(() =>
        {
            if (focusRequest > 0) Root?.RequestAfterLayout(() => _input.Current?.Focus(new FocusOptions { SelectText = true }));
            return null;
        }, focusRequest);

        _ = workspace.Tabs.Value;
        _ = workspace.ActiveIndex.Value;
        var tab = workspace.ActiveTab;
        bool fileMode = tab is { Kind: TabKind.Files };
        var files = tab?.FilesState;
        if (files is not null)
        {
            _ = files.Revision.Value;
            _ = files.ActiveSide.Value;
        }
        var session = tab is { Kind: TabKind.Terminal } terminalTab ? terminalTab.Connection?.Session : null;
        bool fileLocalOnly = files?.IsLocalOnly == true;

        // 终端页：查找词跟着当前终端；离开时清掉旧终端里的高亮
        UseEffect(() =>
        {
            if (fileMode || session is null)
            {
                SetSummary("");
                return null;
            }
            void OnSearchChanged(TerminalSession source) => PostUpdate(workspace, source);
            session.SearchChanged += OnSearchChanged;
            ApplyTerminalSearch(workspace, session);
            return () =>
            {
                session.SearchChanged -= OnSearchChanged;
                session.ClearSearch();
            };
        }, session);

        // 文件页：查找词作为当前栏的过滤条件；换标签 / 换栏时重新应用
        UseEffect(() =>
        {
            if (!fileMode || files is null || fileLocalOnly || files.IsLocalOnly)
            {
                return null;
            }
            ApplyFileFilter(files);
            return null;
        }, files, files?.ActiveSide.Value);

        var bar = new Div
        {
            Class = "sh-findbar",
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                ClearQuery(workspace, tab, files, session);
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
            Watermark = fileMode ? "在文件中查找" : "在终端中查找",
            InnerLeftContent = new Icon(ShellIcons.Search) { Size = "13px", Class = "sh-findbar-icon" },
            TextChanged = value =>
            {
                _query = value;
                if (fileMode) ApplyFileFilter(files);
                else ApplyTerminalSearch(workspace, session);
            },
            OnSubmit = _ => Step(workspace, tab, files, session, 1),
        });
        bar.Children.Add(Arrow(ShellIcons.ChevronUp, "上一个", () => Step(workspace, tab, files, session, -1)));
        bar.Children.Add(Arrow(ShellIcons.ChevronDown, "下一个", () => Step(workspace, tab, files, session, 1)));
        if (!fileMode)
        {
            bar.Children.Add(Toggle("Aa", "区分大小写", CaseSensitive, () => { CaseSensitive = !CaseSensitive; ApplyTerminalSearch(workspace, session); }));
            bar.Children.Add(Toggle("全字", "全字匹配", WholeWord, () => { WholeWord = !WholeWord; ApplyTerminalSearch(workspace, session); }));
            bar.Children.Add(Toggle(".*", "正则表达式", Regex, () => { Regex = !Regex; ApplyTerminalSearch(workspace, session); }));
        }
        string summaryText = fileMode ? FileSummaryText(files) : Summary;
        bar.Children.Add(new Div { Class = "sh-findbar-summary", Children = { new Text(summaryText) } });
        bar.Children.Add(Arrow(ShellIcons.Close, "清除查找", () => ClearQuery(workspace, tab, files, session)));
        var closeBar = new Div
        {
            Class = "sh-findbar-button sh-findbar-close",
            Role = Role.Button,
            TabIndex = -1,
            AriaLabel = "关闭查找栏",
            Children = { new Text("关闭") },
        };
        closeBar.Attributes["title"] = "关闭查找栏";
        closeBar.OnClick = _ => CloseBar(workspace, tab, files, session);
        bar.Children.Add(closeBar);
        return bar;
    }

    static TerminalSession? ActiveTerminal(WorkspaceStore workspace) =>
        workspace.ActiveTab is { Kind: TabKind.Terminal } tab ? tab.Connection?.Session : null;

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

    void ApplyTerminalSearch(WorkspaceStore workspace, TerminalSession? session)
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

    void ApplyFileFilter(FilesTabState? files)
    {
        if (files is null || files.IsLocalOnly) { SetSummary(""); return; }
        var pane = files.ActivePane;
        pane.SetFilter(_query);
        RefreshFile(pane);
    }

    void RefreshFile(FilePaneState pane)
    {
        if (_query.Length == 0) { SetSummary(""); return; }
        var (current, total) = pane.FilterPosition();
        SetSummary(total == 0 ? "没有匹配" : $"{current} / {total}");
    }

    string FileSummaryText(FilesTabState? files)
    {
        if (files is null || files.IsLocalOnly || _query.Length == 0) return "";
        var (_, total) = files.ActivePane.FilterPosition();
        if (total == 0) return "没有匹配";
        var (current, _) = files.ActivePane.FilterPosition();
        return $"{current} / {total}";
    }

    void Step(WorkspaceStore workspace, WorkspaceTab? tab, FilesTabState? files, TerminalSession? session, int direction)
    {
        if (tab is { Kind: TabKind.Files } && files is not null)
        {
            var pane = files.ActivePane;
            pane.StepSelection(direction);
            RefreshFile(pane);
            return;
        }
        session?.SearchNext(direction);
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
            if (!ReferenceEquals(ActiveTerminal(workspace), source) || _query.Length == 0) return;
            Refresh(source);
        }
        if (workspace.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Update);
        else Update();
    }

    void ClearQuery(WorkspaceStore workspace, WorkspaceTab? tab, FilesTabState? files, TerminalSession? session)
    {
        if (tab is { Kind: TabKind.Files } && files is not null && !files.IsLocalOnly)
            files.ActivePane.SetFilter("");
        else
            session?.ClearSearch();
        _query = "";
        InputRevision = InputRevision + 1;
        SetSummary("");
        // 退出查找以后焦点回到终端或文件列表（Esc 之后可以直接继续操作）
        if (tab is not null) tab.FocusRequest.Value++;
    }

    void CloseBar(WorkspaceStore workspace, WorkspaceTab? tab, FilesTabState? files, TerminalSession? session)
    {
        if (tab is { Kind: TabKind.Files } && files is not null && !files.IsLocalOnly) files.ActivePane.SetFilter("");
        else session?.ClearSearch();
        _query = "";
        InputRevision = InputRevision + 1;
        SetSummary("");
        workspace.FindBarVisible.Value = false;
        if (tab is not null) tab.FocusRequest.Value++;
    }
}

/// <summary>标签栏：带编号、状态圆点和关闭按钮的标签，右边是「新建」、滚动按钮和所有标签的下拉。</summary>
public sealed partial class TabBar : Component
{
    readonly Ref<Element> _list = new();
    readonly Ref<Element> _bar = new();
    readonly Ref<Element> _spacer = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (workspace.TabBarVisible.Value is false) return new Div { Style = "display:none" };
        _ = workspace.TabBarFocusRequest.Value;
        _ = workspace.ActiveIndex.Value;
        _ = workspace.Tabs.Value;

        int active = workspace.ActiveIndex.Value;
        int focusRequest = workspace.TabBarFocusRequest.Value;
        var list = new Div { Class = "sh-tablist", Ref = _list };
        int index = 0;
        foreach (var tab in workspace.Tabs.Value)
        {
            int current = index++;
            list.Children.Add(new TabItemView { Key = tab.Id, Tab = tab, Index = current, IsActive = current == active, FocusRequest = focusRequest });
        }

        var bar = new Div { Class = "sh-tabbar", Ref = _bar };
        bar.Children.Add(list);
        var add = new ToolButton
        {
            Icon = ShellIcons.Plus, Class = "sh-tab-add", Tip = "新建选项卡", ArrowTip = "新建选项卡或本地终端",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewTabMenu(workspace)),
            Dropdown = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left, box.Bottom + 1, NewTabMenu(workspace)),
        };
        bar.Children.Add(add);
        var spacer = new Div { Class = "sh-tabbar-spacer", Ref = _spacer };
        bar.Children.Add(spacer);
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ChevronLeft, Tip = "向左滚动标签", Run = () => ScrollTabs(-160) });
        bar.Children.Add(new ToolButton { Icon = ShellIcons.ChevronRight, Tip = "向右滚动标签", Run = () => ScrollTabs(160) });
        bar.Children.Add(new ToolButton
        {
            Icon = ShellIcons.ChevronDown, Tip = "所有标签",
            ClickRect = box => workspace.ShowToolPopup(ToolPopupKind.Menu, box.Left - 160, box.Bottom + 1, TabListMenu(workspace)),
        });

        void BlankDown(PointerEvent e)
        {
            if (e.Button != PointerButtons.Right) return;
            workspace.ShowContextMenu(e.Position.X, e.Position.Y, TabBarMenu(workspace));
        }
        void BlankDouble(PointerEvent e) => workspace.RunCommand(ShellCommands.NewLocalTerminal);
        bar.OnPointerUp = e =>
        {
            if (IsBlankTarget(e.Target)) BlankDown(e);
        };
        bar.OnDoubleClick = e =>
        {
            if (IsBlankTarget(e.Target)) BlankDouble(e);
        };
        return bar;
    }

    bool IsBlankTarget(Element? target) =>
        target is not null && (ReferenceEquals(target, _bar.Current) || ReferenceEquals(target, _list.Current) || ReferenceEquals(target, _spacer.Current));

    void ScrollTabs(double delta)
    {
        if (_list.Current?.ScrollController is not { } controller) return;
        controller.JumpTo(Math.Max(0, controller.OffsetX + delta), controller.OffsetY);
    }

    /// <summary>标签栏加号的下拉：本地终端、新建会话、打开会话、分隔线、已保存的会话。</summary>
    public static IReadOnlyList<DropdownItem> NewTabMenu(WorkspaceStore workspace)
    {
        var items = new List<DropdownItem>
        {
            new("本地终端(L)", () => workspace.RunCommand(ShellCommands.NewLocalTerminal)),
            new("新建会话(N)...", () => workspace.RunCommand(ShellCommands.NewSession)),
            new("打开会话(O)...", () => workspace.RunCommand(ShellCommands.OpenSession)),
        };
        var sessions = workspace.Catalog.Value.Sessions.Take(20).ToList();
        if (sessions.Count > 0)
        {
            items.Add(DropdownItem.Separator);
            foreach (var entry in sessions)
            {
                var target = entry;
                string label = target.Folder.Length > 0 ? $"{target.Name}  ({target.Folder})" : target.Name;
                items.Add(new(label, () => workspace.OpenEntry(target)));
            }
        }
        return items;
    }

    /// <summary>标签栏空白处右键：新选项卡、新选项卡组、排列、显示编号、显示状态图标。</summary>
    public static IReadOnlyList<ContextMenuItem> TabBarMenu(WorkspaceStore workspace) =>
    [
        new("新选项卡(N)", () => workspace.RunCommand(ShellCommands.OpenNewTab)),
        new("新选项卡组(G)", null, Children:
        [
            new("右(R)", () => workspace.NewTabGroup(0)),
            new("底部(B)", () => workspace.NewTabGroup(1)),
            new("顶(T)", () => workspace.NewTabGroup(2)),
            new("左(L)", () => workspace.NewTabGroup(3)),
        ]),
        new("排列(A)", null, Children:
        [
            new("垂直排列(V)", () => workspace.ArrangeTabs(0)),
            new("水平排列(H)", () => workspace.ArrangeTabs(1)),
            new("瓷砖排序(T)", () => workspace.ArrangeTabs(2)),
            ContextMenuItem.Separator,
            new("合并所有选项卡组(M)", () => workspace.ArrangeTabs(3)),
        ]),
        ContextMenuItem.Separator,
        new("显示编号(U)", () => workspace.ShowTabNumbers.Value = !workspace.ShowTabNumbers.Value, IsChecked: workspace.ShowTabNumbers.Value),
        new("显示状态图标(I)", () => workspace.ShowTabStatusIcon.Value = !workspace.ShowTabStatusIcon.Value, IsChecked: workspace.ShowTabStatusIcon.Value),
    ];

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

    /// <summary>焦点移到会话标签的请求序号（每次加一）。</summary>
    public int FocusRequest { get; set; }

    readonly Ref<Element> _view = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tab = Tab;
        var state = tab.State.Value;
        bool showNumber = workspace.ShowTabNumbers.Value;
        bool showIcon = workspace.ShowTabStatusIcon.Value;
        bool active = IsActive;
        int focusRequest = FocusRequest;

        var view = new Div
        {
            Ref = _view,
            Class = Cx("sh-tab", ("is-active", IsActive)),
            Role = Role.Tab,
            TabIndex = IsActive ? 0 : -1,
            AriaLabel = tab.Title.Value,
        };
        string tip = tab.Title.Value;
        if (!string.IsNullOrWhiteSpace(tab.Detail)) tip += "\n" + tab.Detail;
        view.Attributes["title"] = tip;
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
        view.OnKeyDown = e =>
        {
            if (e.Key is "Enter" or " ") workspace.Activate(tab.Id);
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
        title.Attributes["title"] = tip;
        view.Children.Add(title);
        view.Children.Add(new ToolButton { Icon = ShellIcons.Close, Class = "sh-tab-close", Tip = "关闭标签", Run = () => workspace.CloseTab(tab.Id) });

        // 切到这个标签时让它滚进可视范围
        UseEffect(() =>
        {
            if (active) ScrollIntoView();
            return null;
        }, active);

        // 「焦点移到会话标签」：把键盘焦点放在当前标签上
        UseEffect(() =>
        {
            if (focusRequest > 0 && active) Root?.RequestAfterLayout(() => _view.Current?.Focus());
            return null;
        }, focusRequest, active);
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

    public static IReadOnlyList<ContextMenuItem> TabMenu(WorkspaceStore workspace, WorkspaceTab tab)
    {
        var items = new List<ContextMenuItem>
        {
            new("新选项卡(N)", () => workspace.RunCommand(ShellCommands.OpenNewTab)),
            new("新选项卡组(G)", null, Children:
            [
                new("右(R)", () => workspace.NewTabGroup(0)),
                new("底部(B)", () => workspace.NewTabGroup(1)),
                new("顶(T)", () => workspace.NewTabGroup(2)),
                new("左(L)", () => workspace.NewTabGroup(3)),
            ]),
            ContextMenuItem.Separator,
        };
        // 文件标签没有自己的终端连接：重连 / 断开按文件连接状态判断
        bool canReconnect = workspace.CanReconnect(tab);
        bool canDisconnect = workspace.CanDisconnect(tab);
        if (tab.Kind == TabKind.Files)
        {
            items.Add(new("重新连接(L)", () => workspace.Reconnect(tab), GestureFor(workspace, ShellCommands.Reconnect), IsEnabled: canReconnect));
            items.Add(new("断开连接(E)", () => workspace.Disconnect(tab), IsEnabled: canDisconnect));
        }
        else
        {
            items.Add(new("重新连接(L)", () => workspace.Reconnect(tab), GestureFor(workspace, ShellCommands.Reconnect), IsEnabled: canReconnect));
            items.Add(new("复制会话(D)", () => workspace.Duplicate(tab), GestureFor(workspace, ShellCommands.DuplicateSession)));
            items.Add(new("断开连接(E)", () => workspace.Disconnect(tab), IsEnabled: canDisconnect));
            items.Add(ContextMenuItem.Separator);
            items.Add(new("属性(P)...", () => workspace.ShowSessionProperties(tab.Entry), GestureFor(workspace, ShellCommands.SessionProperties)));
        }
        items.Add(ContextMenuItem.Separator);
        items.Add(new("关闭(C)", () => workspace.CloseTab(tab.Id), GestureFor(workspace, ShellCommands.CloseTab)));
        items.Add(new("关闭右侧标签页(R)", () => workspace.CloseTabsToRight(tab.Id)));
        items.Add(new("关闭其他选项卡(O)", () => workspace.CloseOtherTabs(tab.Id)));
        items.Add(new("关闭所有选项卡(B)", () => workspace.CloseAllTabs()));
        items.Add(ContextMenuItem.Separator);
        items.Add(new("显示编号(U)", () => workspace.ShowTabNumbers.Value = !workspace.ShowTabNumbers.Value, IsChecked: workspace.ShowTabNumbers.Value));
        items.Add(new("显示状态图标(I)", () => workspace.ShowTabStatusIcon.Value = !workspace.ShowTabStatusIcon.Value, IsChecked: workspace.ShowTabStatusIcon.Value));
        return items;
    }

    static string? GestureFor(WorkspaceStore workspace, string id) => workspace.Shortcuts.GestureFor(id);
}

/// <summary>状态栏：Xshell 8 的样式——左边是一句话的状态，右边是终端尺寸、光标位置、会话数和 CAP / NUM；文件页显示主机、账户、选择和传输状态。</summary>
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
            var files = tab.FilesState;
            if (files is not null) _ = files.Revision.Value;
            bool localOnly = files?.IsLocalOnly == true;
            bar.Children.Add(Item(localOnly ? ShellIcons.LocalTab : ShellIcons.FileTransfer, localOnly ? "本地浏览" : "文件传输"));
            bar.Children.Add(Item(null, tab.SessionName.Value));
            if (!localOnly)
            {
                bar.Children.Add(Item(null, ProtocolName(entry.Protocol)));
                string fileTarget = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
                if (fileTarget.Length > 0) bar.Children.Add(Item(ShellIcons.Desktop, fileTarget));
                if (entry.UserName.Length > 0) bar.Children.Add(Item(ShellIcons.User, entry.UserName));
            }
            bar.Children.Add(new Div { Class = "sh-status-spacer" });
            if (files is not null)
            {
                var selected = files.ActivePane.SelectedEntry;
                if (selected is not null)
                {
                    string side = files.ActiveSide.Value == FileSide.Local ? "本地" : "远端";
                    bar.Children.Add(Item(null, $"已选：{selected.Name}（{side}）"));
                }
                var tasks = files.Transfer.Tasks.Value;
                int active = tasks.Count(task => task.Status is TransferStatus.Queued or TransferStatus.Running);
                int failed = tasks.Count(task => task.Status == TransferStatus.Failed);
                if (active > 0) bar.Children.Add(Item(null, $"传输中 {active} 项"));
                else if (failed > 0) bar.Children.Add(Item(ShellIcons.Warning, $"失败 {failed} 项", bad: true));
                if (!localOnly && files.Connection.Value is ConnectionState.Connecting or ConnectionState.Disconnected or ConnectionState.Failed)
                {
                    string text = files.Connection.Value switch
                    {
                        ConnectionState.Connecting => files.ConnectionMessage.Value ?? "正在连接…",
                        ConnectionState.Disconnected => files.ConnectionMessage.Value ?? "已断开连接。",
                        _ => files.ConnectionMessage.Value ?? "连接失败。",
                    };
                    bar.Children.Add(Item(ShellIcons.Warning, text, bad: files.Connection.Value == ConnectionState.Failed));
                }
            }
            return bar;
        }
        if (tab.Kind == TabKind.Rdp)
        {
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
/// 工具栏按钮的下拉菜单、菜单栏下拉和字体面板：一层透明遮罩加上统一的菜单画面（或字体面板）。
/// </summary>
public sealed partial class ToolPopupLayer : Component
{
    Element? _restoreFocus;
    bool _pressedOutside;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var popup = workspace.ToolPopup.Value;
        bool open = popup is not null;

        // 打开前记下焦点所在的控件，关掉后回到原处
        UseEffect(() =>
        {
            if (!open) return null;
            _restoreFocus = Root?.FocusManager.FocusedElement;
            return () =>
            {
                var target = _restoreFocus;
                _restoreFocus = null;
                if (target is null) return;
                Root?.RequestAfterLayout(() =>
                {
                    if (target.IsVisible && target.IsFocusable)
                    {
                        target.Focus();
                        return;
                    }
                    if (Root?.FocusManager.FocusedElement is null && workspace.ActiveTab is { } tab) tab.FocusRequest.Value++;
                });
            };
        }, open);

        if (popup is null) return new Div { Style = "display:none" };

        if (popup.Kind == ToolPopupKind.Font)
        {
            var fontBackdrop = new Div
            {
                Class = "sh-popup-backdrop",
                TabIndex = 0,
                OnPointerDown = e =>
                {
                    if (ReferenceEquals(e.Target, e.CurrentTarget))
                    {
                        e.PreventDefault();
                        e.StopPropagation();
                        workspace.HideToolPopup();
                    }
                },
                OnKeyDown = e =>
                {
                    if (e.Key == "Escape")
                    {
                        e.PreventDefault();
                        e.StopPropagation();
                        workspace.HideToolPopup();
                    }
                },
                Children = { BuildFontPanel(workspace, popup) },
            };
            UseEffect(() =>
            {
                GetRootElements().FirstOrDefault()?.Focus();
                return null;
            }, popup);
            return fontBackdrop;
        }

        _pressedOutside = false;
        var backdrop = new Div
        {
            Class = "sh-popup-backdrop",
            TabIndex = -1,
            OnPointerDown = e =>
            {
                if (!ReferenceEquals(e.Target, e.CurrentTarget)) return;
                e.PreventDefault();
                e.StopPropagation();
                _pressedOutside = true;
            },
            OnPointerUp = e =>
            {
                if (!_pressedOutside) return;
                _pressedOutside = false;
                e.PreventDefault();
                e.StopPropagation();
                workspace.HideToolPopup();
            },
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                e.PreventDefault();
                e.StopPropagation();
                workspace.HideToolPopup();
            },
        };
        backdrop.Children.Add(new MenuSurface
        {
            Items = popup.Items ?? [],
            Left = popup.X,
            Top = popup.Y,
            IsMainMenu = popup.Kind == ToolPopupKind.MainMenu,
            Close = workspace.HideToolPopup,
            MoveMain = popup.Kind == ToolPopupKind.MainMenu ? workspace.SwitchMainMenu : null,
        });
        return backdrop;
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

/// <summary>右键菜单：一层透明遮罩加上统一的菜单画面（支持子菜单、勾选、禁用和键盘导航）。</summary>
public sealed partial class ContextMenuLayer : Component
{
    Element? _restoreFocus;
    bool _pressedOutside;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var menu = workspace.ContextMenu.Value;
        bool open = menu is not null;

        UseEffect(() =>
        {
            if (!open) return null;
            _restoreFocus = Root?.FocusManager.FocusedElement;
            return () =>
            {
                var target = _restoreFocus;
                _restoreFocus = null;
                if (target is null) return;
                Root?.RequestAfterLayout(() =>
                {
                    if (target.IsVisible && target.IsFocusable)
                    {
                        target.Focus();
                        return;
                    }
                    if (Root?.FocusManager.FocusedElement is null && workspace.ActiveTab is { } tab) tab.FocusRequest.Value++;
                });
            };
        }, open);

        if (menu is null) return new Div { Style = "display:none" };

        _pressedOutside = false;
        var backdrop = new Div
        {
            Class = "sh-context-backdrop",
            TabIndex = -1,
            OnPointerDown = e =>
            {
                if (!ReferenceEquals(e.Target, e.CurrentTarget)) return;
                e.PreventDefault();
                e.StopPropagation();
                _pressedOutside = true;
            },
            OnPointerUp = e =>
            {
                if (!_pressedOutside) return;
                _pressedOutside = false;
                e.PreventDefault();
                e.StopPropagation();
                workspace.HideContextMenu();
            },
            OnKeyDown = e =>
            {
                if (e.Key != "Escape") return;
                e.PreventDefault();
                e.StopPropagation();
                workspace.HideContextMenu();
            },
        };
        backdrop.Children.Add(new MenuSurface
        {
            Items = MenuConvert.FromContext(menu.Items),
            Left = menu.X,
            Top = menu.Y,
            IsContext = true,
            Close = workspace.HideContextMenu,
        });
        return backdrop;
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
        page.Children.Add(new Div { Children = { new Text("点工具栏上的「打开」选择一个会话，或者在地址栏输入「用户名@主机:端口」或会话名后回车。") } });
        var actions = new Div { Class = "sh-term-overlay-actions" };
        actions.Children.Add(new ButtonCtl { Children = [new Text("新建会话")], IsAccent = true, OnClick = _ => workspace.RunCommand(ShellCommands.NewSession) });
        actions.Children.Add(new ButtonCtl { Children = [new Text("打开会话")], OnClick = _ => workspace.RunCommand(ShellCommands.OpenSession) });
        actions.Children.Add(new ButtonCtl { Children = [new Text("导入 Xshell / Xftp 会话")], OnClick = _ => workspace.RunCommand(ShellCommands.ImportSessions) });
        page.Children.Add(actions);
        return page;
    }
}