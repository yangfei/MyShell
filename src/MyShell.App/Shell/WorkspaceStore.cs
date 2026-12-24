using AwAUI.Threading;
using PlatformServices = AwAUI.Platform.PlatformServices;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Security;
using MyShell.Core.Scripting;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.Core.Transfer;
using MyShell.Core.Transfer.Zmodem;
using MyShell.TermCore;

namespace MyShell.App.Shell;

/// <summary>右键菜单的一项。<see cref="Action"/> 为空且 <see cref="Header"/> 为空的是分隔线。</summary>
public sealed record ContextMenuItem(string Header, Action? Action = null, string? Gesture = null, bool? IsChecked = null,
    IReadOnlyList<ContextMenuItem>? Children = null, bool IsEnabled = true)
{
    public static readonly ContextMenuItem Separator = new("");

    public bool IsSeparator => Action is null && Header.Length == 0 && Children is null;

    public bool HasChildren => Children is { Count: > 0 };
}

/// <summary>一个正要显示的右键菜单：菜单项，以及位置（窗口客户区坐标，逻辑像素）。</summary>
public sealed record ContextMenuModel(IReadOnlyList<ContextMenuItem> Items, double X, double Y);

/// <summary>工具栏下拉菜单里的一项。<see cref="Children"/> 不为空时是个带子菜单的条目（右侧有三角）。</summary>
public sealed record DropdownItem(string Header, Action? Action = null, string? Gesture = null, bool? IsChecked = null,
    IReadOnlyList<DropdownItem>? Children = null, bool IsEnabled = true, string? AriaLabel = null)
{
    public static readonly DropdownItem Separator = new("");

    public bool IsSeparator => Action is null && Header.Length == 0 && Children is null;

    public bool HasChildren => Children is { Count: > 0 };
}

/// <summary>菜单文字里括号中的助记字母，例如「新建(N)...」里的 N；没有时为空。</summary>
public static class MenuMnemonic
{
    public static char? Parse(string? header)
    {
        if (string.IsNullOrEmpty(header)) return null;
        for (int i = header.Length - 1; i >= 0; i--)
        {
            if (header[i] != ')') continue;
            int open = header.LastIndexOf('(', i - 1);
            if (open < 0) return null;
            if (i - open == 2 && char.IsAsciiLetterOrDigit(header[open + 1])) return char.ToUpperInvariant(header[open + 1]);
            return null;
        }
        return null;
    }
}

/// <summary>菜单栏上一个顶级菜单：标题、展开后的条目，以及它在窗口里的位置（用来把下拉对齐到它下面）。</summary>
public sealed record MainMenuTop(string Header, IReadOnlyList<DropdownItem> Items, double X, double Y, double Width);

/// <summary>工具栏下拉弹出的内容：菜单（Xshell 的按钮下拉）、菜单栏下拉或字体面板（字体、样式、字号三个下拉）。</summary>
public enum ToolPopupKind
{
    Menu,
    Font,
    MainMenu,
}

/// <summary>工具栏弹出的下拉菜单或面板以及它的位置（窗口客户区坐标，逻辑像素）。</summary>
public sealed record ToolPopupModel(ToolPopupKind Kind, double X, double Y, IReadOnlyList<DropdownItem>? Items = null,
    IReadOnlyList<MainMenuTop>? Tops = null, int ActiveTop = -1);

/// <summary>
/// 程序的工作区：会话库、打开的标签、各个栏的开关、当前的提示。
/// 所有操作都从这里走（菜单、快捷键、按钮调用的是同一个方法）；连接在后台线程上把状态写回来。
/// 必须在界面线程上创建。
/// </summary>
public sealed class WorkspaceStore
{
    const double MinPanelWidth = 150;
    const double MaxPanelWidth = 720;
    /// <summary>把分隔条拖过面板允许的最大宽度这么多，松手后面板就收起（与 Visual Studio 的面板一样）。</summary>
    const double CollapseThreshold = 120;
    const double MinFontSize = 6, MaxFontSize = 72, DefaultFontSize = 14;

    readonly List<TerminalPalette> _palettes = [];
    readonly List<HighlightSet> _highlightSets = [];
    readonly Dictionary<string, CancellationTokenSource> _zmodemTransfers = [];
    Timer? _noticeTimer;
    // 0 表示没有脚本在运行，1 表示有：同一时间只运行一个脚本（都用 Interlocked 读写）
    int _scriptRunning;
    bool _simpleSavedMenuBar = true, _simpleSavedToolBar = true, _simpleSavedSessionPanel = true, _simpleSavedStatusBar = true;

    public WorkspaceStore(AppPaths paths)
    {
        Paths = paths;
        try { paths.EnsureDirectories(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Settings = AppSettings.Load(paths.Settings);
        Layout = WindowLayout.Load(paths.WindowLayout);
        Sessions = new SessionStore(paths.Sessions);
        Palettes = new PaletteStore(paths.ColorSchemes);
        HighlightSets = new HighlightSetStore(paths.HighlightSets);
        QuickCommandsStore = new QuickCommandStore(paths.QuickCommands);
        QuickCommands = new State<IReadOnlyList<QuickCommand>>(QuickCommandsStore.Load());
        BookmarksStore = new BookmarkStore(paths.Bookmarks);
        Bookmarks = new State<IReadOnlyList<Bookmark>>(BookmarksStore.Load());
        Protector = new MasterPasswordProtector(paths.MasterPassword);
        UserKeys = new UserKeyStore(paths.Keys);
        HostKeys = new HostKeyStore(paths.KnownHosts)
        {
            UnknownKeyHandler = AskUnknownKeyAsync,
            ChangedKeyHandler = AskChangedKeyAsync,
        };
        Shortcuts = new ShortcutMap(ShellCommands.XshellDefaults);
        Shortcuts.ApplyOverrides(Settings.Shortcuts);
        FileShortcuts = new ShortcutMap(ShellCommands.XftpDefaults);
        FileShortcuts.ApplyOverrides(Settings.Shortcuts);
        ReloadPalettes();
        ReloadHighlightSets();
        Catalog.Value = Sessions.Load();
        MenuBarVisible.Value = Layout.MenuBarVisible;
        SessionPanelOpen.Value = Layout.SessionPanelOpen;
        SessionPanelWidth.Value = Math.Clamp(Layout.SessionPanelWidth, MinPanelWidth, MaxPanelWidth);
        LogIncludeTerminalCode.Value = Settings.LogIncludeTerminalCode;
    }

    public AppPaths Paths { get; }
    public AppSettings Settings { get; private set; }
    public WindowLayout Layout { get; private set; }
    public SessionStore Sessions { get; }
    public PaletteStore Palettes { get; }
    public HighlightSetStore HighlightSets { get; }
    public QuickCommandStore QuickCommandsStore { get; }
    public BookmarkStore BookmarksStore { get; }

    /// <summary>全部高亮集（按名称排）。</summary>
    public IReadOnlyList<HighlightSet> HighlightSetsList => _highlightSets;
    /// <summary>凭据保护器：没设主密码时等同 DPAPI，设了主密码并解锁后用主密码加密（旧 DPAPI 密文仍能解）。</summary>
    public MasterPasswordProtector Protector { get; }
    public UserKeyStore UserKeys { get; }
    public HostKeyStore HostKeys { get; }
    public DialogService Dialogs { get; } = new();
    public ShortcutMap Shortcuts { get; }

    /// <summary>文件页有焦点时用的快捷键表（Xftp 默认表，同一套按键映射覆盖）。</summary>
    public ShortcutMap FileShortcuts { get; }

    /// <summary>平台服务（剪贴板、文件选择器……）。</summary>
    public PlatformServices Platform => Application.Current?.Platform ?? PlatformServices.Detached;

    /// <summary>界面线程的调度器。主窗口挂载时交给工作区：对话框、剪贴板这些等待结束之后靠它回到界面线程。</summary>
    public IDispatcher? Dispatcher { get; set; }

    /// <summary>主窗口的系统句柄：远程桌面的子窗口要挂在它下面（主窗口挂载时设置，卸载时清零）。0 表示拿不到。</summary>
    public IntPtr MainWindowHandle { get; set; }

    /// <summary>RDP 标签的内容显示出来以后要不要自动连接（和终端标签一样）。界面探针、按键测试把它关掉，免得真的去启动远程桌面宿主。</summary>
    public bool RdpAutoConnect { get; set; } = true;

    // ------------------------------------------------------------ 状态

    /// <summary>会话库的目录（全部会话与分组）。</summary>
    public State<SessionCatalog> Catalog { get; } = new(new SessionCatalog([], [], []));

    public State<IReadOnlyList<WorkspaceTab>> Tabs { get; } = new([]);

    /// <summary>当前标签的序号；一个标签都没有时是 -1。</summary>
    public State<int> ActiveIndex { get; } = new(-1);

    public State<bool> MenuBarVisible { get; } = new(true);
    public State<bool> ToolBarVisible { get; } = new(true);
    public State<bool> AddressBarVisible { get; } = new(true);
    public State<bool> TabBarVisible { get; } = new(true);
    public State<bool> StatusBarVisible { get; } = new(true);
    public State<bool> SessionPanelOpen { get; } = new(false);
    public State<double> SessionPanelWidth { get; } = new(260);

    /// <summary>地址栏下面的提示栏是否显示（旧版提示条；默认不显示，链接栏暂未提供）。</summary>
    public State<bool> HintBarVisible { get; } = new(false);

    /// <summary>地址栏下面的链接栏是否显示（查看 → 工具栏 → 链接栏）。</summary>
    public State<bool> LinkBarVisible { get; } = new(false);

    /// <summary>链接栏里保存的会话编号（按加入顺序）。</summary>
    public State<IReadOnlyList<string>> LinkIds { get; } = new([]);

    /// <summary>标签上显示编号（1、2、3……）。</summary>
    public State<bool> ShowTabNumbers { get; } = new(true);

    /// <summary>标签上显示连接状态图标（圆点）。</summary>
    public State<bool> ShowTabStatusIcon { get; } = new(true);

    /// <summary>隧道窗格（列出所有标签上的端口转发）是否显示。</summary>
    public State<bool> TunnelPaneOpen { get; } = new(false);

    /// <summary>端口转发列表或状态变过一次就加一：隧道窗格和隧道对话框读它，变了就重建。</summary>
    public State<int> TunnelsVersion { get; } = new(0);
    public State<bool> AlwaysOnTop { get; } = new(false);
    public State<bool> FullScreen { get; } = new(false);

    /// <summary>内容区的分屏布局方式（单窗格、两栏、两行、四宫格）。</summary>
    public State<LayoutMode> PaneLayout { get; } = new(LayoutMode.Single);

    /// <summary>分屏时当前标签所在的窗格放到后面（「顶」「左」新选项卡组）。</summary>
    public State<bool> PaneOrderReversed { get; } = new(false);

    /// <summary>多窗格全屏：只显示当前窗格（Shift+Alt+Enter 切换）。</summary>
    public State<bool> MultipaneFullScreen { get; } = new(false);

    /// <summary>简洁布局模式：隐藏菜单栏、工具栏、会话管理器和状态栏（Alt+S 切换）。</summary>
    public State<bool> SimpleLayout { get; } = new(false);

    /// <summary>日志里把终端控制序列也写进去（Xshell 的「包括终端代码」）。</summary>
    public State<bool> LogIncludeTerminalCode { get; } = new(false);

    /// <summary>12 个快速命令（Ctrl+F1..F12 对应 1..12 号）。</summary>
    public State<IReadOnlyList<QuickCommand>> QuickCommands { get; }

    /// <summary>文件标签的本地 / 远端目录书签（存在 文档\MyShell\bookmarks.json）。</summary>
    public State<IReadOnlyList<Bookmark>> Bookmarks { get; }

    /// <summary>终端标签底部显示快速命令栏（查看菜单里的开关；与 Xshell 8 一样默认不显示，按 Ctrl+F1..F12 或从查看菜单打开）。</summary>
    public State<bool> QuickCommandBarVisible { get; } = new(false);

    /// <summary>快捷键表改过一次就加一：菜单右侧的快捷键文字跟着重建。</summary>
    public State<int> ShortcutsVersion { get; } = new(0);

    /// <summary>设置改过一次就加一：终端标签读它，值变了就按新的设置（字体、配色、鼠标行为）重建。</summary>
    public State<int> SettingsVersion { get; } = new(0);

    /// <summary>临时改掉的字号（控制键 + 换挡 + 替换键 + 方括号）；为空时用会话或全局设置里的字号。</summary>
    public State<double?> ZoomFontSize { get; } = new((double?)null);

    // 会话管理器
    public State<string> SessionFilter { get; } = new("");
    public State<string?> SelectedSessionId { get; } = new((string?)null);
    public State<string?> SelectedFolder { get; } = new((string?)null);
    public State<HashSet<string>> CollapsedFolders { get; } = new(new HashSet<string>(StringComparer.Ordinal));

    /// <summary>请求把焦点放进会话搜索框；每次加一。</summary>
    public State<int> SessionSearchFocusRequest { get; } = new(0);

    // 地址栏
    public State<string> AddressText { get; } = new("");

    /// <summary>请求把焦点放进地址栏；每次加一。</summary>
    public State<int> AddressBarFocusRequest { get; } = new(0);

    // 查找栏（顶部那条「在终端中查找」/「在文件中查找」）
    /// <summary>请求把焦点放进顶部查找栏；每次加一。</summary>
    public State<int> FindFocusRequest { get; } = new(0);

    /// <summary>查找栏是否显示（查看 → 工具栏 → 查找栏）。</summary>
    public State<bool> FindBarVisible { get; } = new(true);

    /// <summary>终端底部撰写栏是否打开（查看 → 撰写 → 撰写栏）。</summary>
    public State<bool> ComposeBarVisible { get; } = new(false);

    /// <summary>请求把焦点放进会话标签栏里的当前标签；每次加一。</summary>
    public State<int> TabBarFocusRequest { get; } = new(0);

    /// <summary>日志开始 / 停止时加一：菜单、按钮、状态栏据此刷新。</summary>
    public State<int> LoggingVersion { get; } = new(0);

    /// <summary>窗口级的文件剪贴板（Ctrl+C 复制文件项、Ctrl+V 粘贴到另一栏或另一个标签）。</summary>
    public List<FileClipboardItem> FileClipboard { get; set; } = [];

    /// <summary>文件剪贴板变过一次就加一：工具栏的粘贴按钮据此启用。</summary>
    public State<int> FileClipboardVersion { get; } = new(0);

    // 键盘状态
    /// <summary>大小写锁定或数字锁定变过一次就加一：状态栏据此刷新 CAP / NUM。</summary>
    public State<int> KeyboardStateVersion { get; } = new(0);

    /// <summary>窗口底部的提示条；为空时不显示。</summary>
    public State<string?> Notice { get; } = new((string?)null);
    public State<bool> NoticeIsError { get; } = new(false);

    /// <summary>正要显示的右键菜单；为空时不显示。</summary>
    public State<ContextMenuModel?> ContextMenu { get; } = new((ContextMenuModel?)null);

    /// <summary>工具栏下拉菜单或字体面板；为空时不显示。</summary>
    public State<ToolPopupModel?> ToolPopup { get; } = new((ToolPopupModel?)null);

    /// <summary>执行了一个操作（菜单、快捷键、按钮共用）。</summary>
    public event Action<string, int>? CommandRun;

    /// <summary>用户要求退出程序（文件 → 退出）。主窗口据此关窗口。</summary>
    public event Action? ExitRequested;

    /// <summary>当前标签；没有标签时为空。</summary>
    public WorkspaceTab? ActiveTab => Tabs.Value.ElementAtOrDefault(ActiveIndex.Value);

    public WorkspaceTab? FindTab(string id) => Tabs.Value.FirstOrDefault(tab => tab.Id == id);

    static bool IsLive(WorkspaceTab tab) =>
        tab.State.Value is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting;

    /// <summary>当前标签是不是文件页（文件页用 Xftp 的菜单、工具栏和快捷键）。</summary>
    public bool IsFileMode => ActiveTab?.Kind == TabKind.Files;

    /// <summary>文件页是不是只浏览本地磁盘的「本地选项卡」。</summary>
    public bool IsLocalFilesTab => ActiveTab is { Kind: TabKind.Files, FilesState.IsLocalOnly: true };

    // ----- 能力判断：工具栏按钮、菜单、右键菜单一起用，不能做的动作同步灰显

    public bool CanDisconnect(WorkspaceTab? tab) => tab switch
    {
        { Kind: TabKind.Terminal or TabKind.Rdp } => tab.State.Value is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting,
        { Kind: TabKind.Files } => tab.FilesState?.CanDisconnect == true,
        _ => false,
    };

    public bool CanReconnect(WorkspaceTab? tab) => tab switch
    {
        { Kind: TabKind.Terminal or TabKind.Rdp } => tab.State.Value is ConnectionState.Disconnected or ConnectionState.Failed,
        { Kind: TabKind.Files } => tab.FilesState?.CanReconnect == true,
        _ => false,
    };

    /// <summary>当前页面能不能执行「新建终端」（终端/远程桌面按当前会话新建；文件页按来源终端的主机新建）。</summary>
    public bool CanNewTerminal => ActiveTab switch
    {
        { Kind: TabKind.Terminal } tab => tab.Entry.Protocol != SessionProtocol.Rdp,
        { Kind: TabKind.Rdp } => false,
        { Kind: TabKind.Files } tab => tab.FilesState?.IsLocalOnly == true || tab.SourceTab is not null || tab.Entry.Protocol is not (SessionProtocol.Ftp or SessionProtocol.Ftps),
        _ => false,
    };

    /// <summary>当前页面能不能执行「新建文件传输」（当前有安全外壳协议的终端连接可用）。</summary>
    public bool CanNewFileTransfer
    {
        get
        {
            var tab = ActiveTab;
            if (tab is null) return false;
            if (tab.Kind == TabKind.Files)
            {
                if (tab.FilesState?.IsLocalOnly == true) return false;
                return tab.SourceTab is { Kind: TabKind.Terminal, Entry.Protocol: SessionProtocol.Ssh } source
                    && source.State.Value == ConnectionState.Connected;
            }
            return tab.Kind == TabKind.Terminal && tab.Entry.Protocol == SessionProtocol.Ssh && tab.State.Value == ConnectionState.Connected;
        }
    }

    public bool CanCopy => ActiveTab switch
    {
        { Kind: TabKind.Files } tab => tab.FilesState?.ActivePane.SelectedEntries.Count > 0,
        { Kind: TabKind.Terminal } tab => tab.Connection?.Session.HasSelection == true,
        _ => false,
    };

    public bool CanPaste => ActiveTab switch
    {
        { Kind: TabKind.Files } tab => tab.FilesState is { IsDisposed: false } files && (files.IsLocalOnly || files.Connection.Value == ConnectionState.Connected),
        { Kind: TabKind.Terminal } tab => tab.State.Value == ConnectionState.Connected && tab.Connection is not null,
        _ => false,
    };

    public bool CanStartLogging(WorkspaceTab? tab) =>
        tab is { Kind: TabKind.Terminal } && tab.State.Value == ConnectionState.Connected && tab.Connection?.Session is { LogFilePath: null };

    public bool CanStopLogging(WorkspaceTab? tab) =>
        tab is { Kind: TabKind.Terminal } && tab.Connection?.Session is { LogFilePath: not null };

    public bool IsLogging(WorkspaceTab? tab) => tab is { Kind: TabKind.Terminal } && tab.Connection?.Session?.LogFilePath is not null;

    /// <summary>这个会话是否有终端或远程桌面标签正在连接或已经连着（文件标签复用终端连接，不算另一个会话）。</summary>
    public bool IsRunning(SessionEntry entry) => Tabs.Value.Any(tab =>
        tab.Kind is TabKind.Terminal or TabKind.Rdp && tab.Entry.Id == entry.Id && IsLive(tab));

    /// <summary>正在连接或已经连着的终端 / 远程桌面标签数。</summary>
    public int ActiveSessionCount => Tabs.Value.Count(tab =>
        tab.Kind is TabKind.Terminal or TabKind.Rdp && IsLive(tab));

    /// <summary>关闭窗口之前要不要先问一句：有连着的会话，并且设置里要求确认。</summary>
    public bool NeedsCloseConfirmation => Settings.ConfirmOnExit && ActiveSessionCount > 0;

    // ------------------------------------------------------------ 会话库

    /// <summary>重新读会话库（导入、保存、删除之后）。</summary>
    public void ReloadCatalog() => Catalog.Value = Sessions.Load();

    public void ReloadPalettes()
    {
        _palettes.Clear();
        _palettes.AddRange(Palettes.LoadAll());
    }

    /// <summary>重新读高亮集目录。</summary>
    public void ReloadHighlightSets()
    {
        _highlightSets.Clear();
        _highlightSets.AddRange(HighlightSets.LoadAll());
    }

    /// <summary>一个会话该用的高亮集：会话里指定了的；没有指定或者找不到时为空。</summary>
    public HighlightSet? HighlightSetFor(SessionEntry entry)
    {
        string? name = entry.Terminal.HighlightSet;
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _highlightSets.FirstOrDefault(set => set.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>一个会话该用的配色：会话里指定了的用指定的，否则用全局的，都找不到用 Xterm。</summary>
    public TerminalPalette PaletteFor(SessionEntry entry)
    {
        string? name = string.IsNullOrWhiteSpace(entry.Terminal.ColorScheme) ? Settings.ColorScheme : entry.Terminal.ColorScheme;
        return FindPalette(name) ?? TerminalPalette.Xterm;
    }

    TerminalPalette? FindPalette(string? name) =>
        _palettes.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>一个会话该用的字体族：会话里指定了的用指定的，否则用全局的，全局也没写就用 Consolas。</summary>
    public string FontFamilyFor(SessionEntry entry)
    {
        string? family = string.IsNullOrWhiteSpace(entry.Terminal.FontFamily) ? Settings.Terminal.FontFamily : entry.Terminal.FontFamily;
        return string.IsNullOrWhiteSpace(family) ? TerminalSettings.Defaults.FontFamily ?? "Consolas" : family;
    }

    /// <summary>一个会话该用的宽字符（中日韩文字）字体：会话里指定了的用指定的，否则用全局的；都没设时为空（用系统回退）。</summary>
    public string? WideFontFamilyFor(SessionEntry entry)
    {
        string? family = string.IsNullOrWhiteSpace(entry.Terminal.WideFontFamily) ? Settings.Terminal.WideFontFamily : entry.Terminal.WideFontFamily;
        return string.IsNullOrWhiteSpace(family) ? null : family;
    }

    /// <summary>当前标签该用的字号：临时改过的优先，其次会话设置，再次全局设置。</summary>
    public double FontSizeFor(WorkspaceTab? tab)
    {
        if (ZoomFontSize.Value is { } zoom) return zoom;
        return (tab?.Entry.Terminal ?? Settings.Terminal).ResolvedWith(Settings.Terminal).FontSize ?? DefaultFontSize;
    }

    /// <summary>一个会话该用的字体样式（粗体）：会话里指定了的用指定的，否则用全局的。</summary>
    public bool BoldFor(SessionEntry entry) => entry.Terminal.Bold ?? Settings.Terminal.Bold ?? false;

    /// <summary>一个会话该用的字符编码：会话里指定了的用指定的，否则用全局设置。</summary>
    public string EffectiveEncoding(WorkspaceTab? tab)
    {
        string? encoding = tab?.Entry.Terminal.Encoding;
        if (string.IsNullOrWhiteSpace(encoding)) encoding = Settings.Terminal.Encoding;
        return string.IsNullOrWhiteSpace(encoding) ? "utf-8" : encoding!;
    }

    /// <summary>工具栏上的字符编码选择：改当前标签的会话；没有标签时改全局默认值。</summary>
    public void SetEncoding(string? encoding)
    {
        string value = string.IsNullOrWhiteSpace(encoding) ? "utf-8" : encoding.Trim();
        var tab = ActiveTab;
        if (tab is not null && tab.Kind == TabKind.Terminal)
        {
            // 空表示跟随全局设置（「默认语言」）
            tab.Entry.Terminal.Encoding = string.IsNullOrWhiteSpace(encoding) ? null : value;
            if (!tab.Orphaned && FindSession(tab.Entry.Id) is not null) SaveSessionQuietly(tab.Entry);
        }
        else
        {
            Settings.Terminal.Encoding = value;
            SaveSettings();
        }
        SettingsVersion.Value++;
    }

    /// <summary>工具栏上的字体选择：改当前标签的会话；没有标签时改全局默认值。<paramref name="family"/>、<paramref name="bold"/>、<paramref name="size"/> 只改传了的那一项。</summary>
    public void SetTerminalFont(string? family = null, bool? bold = null, double? size = null)
    {
        var tab = ActiveTab;
        if (tab is not null && tab.Kind == TabKind.Terminal)
        {
            var terminal = tab.Entry.Terminal;
            if (family is not null) terminal.FontFamily = family;
            if (bold is not null) terminal.Bold = bold.Value;
            if (size is not null) terminal.FontSize = size.Value;
            if (!tab.Orphaned && FindSession(tab.Entry.Id) is not null) SaveSessionQuietly(tab.Entry);
        }
        else
        {
            if (family is not null) Settings.Terminal.FontFamily = family;
            if (bold is not null) Settings.Terminal.Bold = bold.Value;
            if (size is not null) Settings.Terminal.FontSize = size.Value;
            SaveSettings();
        }
        ZoomFontSize.Value = null;
        SettingsVersion.Value++;
    }

    void SaveSessionQuietly(SessionEntry entry)
    {
        try
        {
            Sessions.Save(entry);
            ReloadCatalog();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowNotice("会话没有保存上：" + error.Message, isError: true);
        }
    }

    /// <summary>会话属性对话框里选配色用的列表。</summary>
    public IReadOnlyList<TerminalPalette> PalettesList => _palettes;

    public SessionEntry? FindSession(string? id) => id is null ? null : Catalog.Value.Sessions.FirstOrDefault(s => s.Id == id);

    // ------------------------------------------------------------ 书签

    static StringComparison BookmarkPathComparison(BookmarkSide side) =>
        side == BookmarkSide.Local && OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>给当前目录加书签；同一个目录已经有书签时返回原来的那个。保存到 文档\MyShell\bookmarks.json。</summary>
    public Bookmark? AddBookmark(BookmarkSide side, string path, string? name = null)
    {
        string trimmed = (path ?? "").Trim();
        if (trimmed.Length == 0) return null;
        var list = Bookmarks.Value.ToList();
        Bookmark? existing = list.FirstOrDefault(bookmark =>
            bookmark.Side == side && string.Equals(bookmark.Path, trimmed, BookmarkPathComparison(side)));
        if (existing is not null) return existing;
        var bookmark = new Bookmark
        {
            Name = string.IsNullOrWhiteSpace(name) ? BookmarkStore.SuggestName(side, trimmed) : name.Trim(),
            Side = side,
            Path = trimmed,
        };
        list.Add(bookmark);
        SaveBookmarks(list);
        return bookmark;
    }

    /// <summary>删掉某个目录的书签；没有这个书签时返回 false。</summary>
    public bool RemoveBookmark(BookmarkSide side, string path)
    {
        var list = Bookmarks.Value.ToList();
        string trimmed = (path ?? "").Trim();
        int removed = list.RemoveAll(bookmark =>
            bookmark.Side == side && string.Equals(bookmark.Path, trimmed, BookmarkPathComparison(side)));
        if (removed == 0) return false;
        SaveBookmarks(list);
        return true;
    }

    public bool RemoveBookmark(Bookmark bookmark) => RemoveBookmark(bookmark.Side, bookmark.Path);

    void SaveBookmarks(List<Bookmark> list)
    {
        try
        {
            BookmarksStore.Save(list);
            Bookmarks.Value = list;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            ShowNotice("书签没有保存上：" + error.Message, isError: true);
        }
    }

    public void SaveSession(SessionEntry entry)
    {
        Sessions.Save(entry);
        ReloadCatalog();
        // 已经打开的标签换成新的条目：标题、状态栏、字体跟着变；正在跑的连接不受影响，下次连接才用新设置
        foreach (var tab in Tabs.Value.Where(t => t.Entry.Id == entry.Id))
        {
            tab.Entry = entry;
            tab.SessionName.Value = entry.Name;
            tab.Detail = WorkspaceTab.FileTargetText(entry);
            if (tab.Kind == TabKind.Files && tab.FilesState?.IsLocalOnly != true) tab.Title.Value = WorkspaceTab.FileTabTitle(entry.Name);
            else if (tab.Kind == TabKind.Rdp) tab.Title.Value = entry.Name;
        }
        // 外观、字体、配色、高亮集可能改了：让终端标签重建一次
        SettingsVersion.Update(version => version + 1);
    }

    public void DeleteSessions(IReadOnlyCollection<SessionEntry> entries)
    {
        var ids = entries.Select(e => e.Id).ToHashSet();
        foreach (var entry in entries) Sessions.Delete(entry);
        if (entries.Any(e => e.Id == SelectedSessionId.Value)) SelectedSessionId.Value = null;
        // 正在运行的会话不掐断：标签留着，只是它的条目已经不在会话库里了
        foreach (var tab in Tabs.Value.Where(t => ids.Contains(t.Entry.Id))) tab.Orphaned = true;
        ReloadCatalog();
    }

    /// <summary>折叠或展开一个分组。</summary>
    public void ToggleFolder(string folder) => CollapsedFolders.Update(folders =>
    {
        var next = new HashSet<string>(folders, StringComparer.Ordinal);
        if (!next.Remove(folder)) next.Add(folder);
        return next;
    });

    /// <summary>导入 Xshell / Xftp 的会话（弹出向导）。之后不再在启动时提醒。</summary>
    public void ShowImportWizard()
    {
        Settings.ImportPrompted = true;
        SaveSettings();
        _ = Dialogs.ShowAsync(new ImportWizardDialog(), CancellationToken.None);
    }

    // ------------------------------------------------------------ 会话管理器里的改动（都会弹对话框确认或要名字）

    static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException;

    /// <summary>新建文件夹。没有给名字就弹对话框问。</summary>
    public void CreateFolder(string? parent = null, string? name = null) => _ = CreateFolderAsync(parent, name);

    async Task CreateFolderAsync(string? parent, string? name)
    {
        string? chosen = name ?? await Dialogs.ShowAsync(new InputDialog
        {
            Title = "新建文件夹",
            Label = "文件夹名(F):",
            Required = true,
            Description = parent is { Length: > 0 } ? $"建在分组「{parent}」里。" : null,
        }, CancellationToken.None);
        await ToUi();
        if (chosen is null) return;
        string path = parent is { Length: > 0 } ? parent + "/" + chosen : chosen;
        try
        {
            Sessions.CreateFolder(path);
            ReloadCatalog();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("文件夹没有建上：" + error.Message, isError: true);
        }
    }

    public Task RenameSessionAsync(SessionEntry entry) => RenameAsync("重命名会话", entry.Name, name =>
    {
        Sessions.Rename(entry, name);
        foreach (var tab in Tabs.Value.Where(t => t.Entry.Id == entry.Id))
        {
            tab.Entry = entry;
            tab.SessionName.Value = name;
            if (tab.Kind == TabKind.Files) tab.Title.Value = WorkspaceTab.FileTabTitle(name);
            else if (tab.Kind == TabKind.Rdp) tab.Title.Value = name;
        }
    }, ReloadCatalog);

    public Task RenameFolderAsync(string folder)
    {
        string current = folder[(folder.LastIndexOf('/') + 1)..];
        return RenameAsync("重命名文件夹", current, name => Sessions.RenameFolder(folder, name), () =>
        {
            ReloadCatalog();
            // 里面的会话换了分组：已经打开的标签换成新的条目
            foreach (var tab in Tabs.Value)
                if (tab.Entry.Folder == folder || tab.Entry.Folder.StartsWith(folder + "/", StringComparison.Ordinal))
                    tab.Entry = FindSession(tab.Entry.Id) ?? tab.Entry;
        });
    }

    async Task RenameAsync(string title, string current, Action<string> rename, Action reload)
    {
        string? name = await Dialogs.ShowAsync(new InputDialog { Title = title, Label = "名称(N):", Value = current, Required = true }, CancellationToken.None);
        await ToUi();
        if (name is null || name == current) return;
        try
        {
            rename(name);
            reload();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("名称没有改上：" + error.Message, isError: true);
        }
    }

    public Task DeleteSessionAsync(SessionEntry entry) => DeleteAsync(
        $"确定删除会话「{entry.Name}」吗？\n此操作无法撤销。",
        "删除", () => DeleteSessions([entry]));

    public Task DeleteFolderAsync(string folder)
    {
        int inside = Catalog.Value.Sessions.Count(s => s.Folder == folder || s.Folder.StartsWith(folder + "/", StringComparison.Ordinal));
        string contents = inside > 0 ? $"和里面的 {inside} 个会话" : "";
        return DeleteAsync($"确定删除分组「{folder}」{contents}吗？\n此操作无法撤销。", "删除", () => DeleteFolderCore(folder));
    }

    void DeleteFolderCore(string folder)
    {
        Sessions.DeleteFolder(folder);
        if (SelectedFolder.Value == folder) SelectedFolder.Value = null;
        var remaining = Sessions.Load().Sessions.ToDictionary(s => s.Id);
        // 正在运行的会话不掐断：标签留着，只是它的条目已经不在会话库里了
        foreach (var tab in Tabs.Value)
            if (tab.Entry.Folder == folder || tab.Entry.Folder.StartsWith(folder + "/", StringComparison.Ordinal))
                tab.Orphaned = !remaining.ContainsKey(tab.Entry.Id);
        ReloadCatalog();
    }

    async Task DeleteAsync(string question, string verb, Action delete)
    {
        bool yes = await Dialogs.ShowAsync(new ConfirmDialog { Title = verb, Description = question, YesText = verb, IsDestructive = true }, CancellationToken.None);
        await ToUi();
        if (!yes) return;
        try
        {
            delete();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("没有删掉：" + error.Message, isError: true);
        }
    }

    // ------------------------------------------------------------ 标签

    /// <summary>
    /// 为一个会话条目打开标签。同一个会话可以开多个标签。
    /// 本地终端、串口协议的会话用各自的实现，其余协议走 TerminalConnection。
    /// </summary>
    public WorkspaceTab OpenSession(SessionEntry entry)
    {
        WorkspaceTab? tab = null;
        // 提问器要拿到标签现在用的条目（属性对话框保存后会换成新的对象）
        var connection = TerminalConnectionHosts.Create(entry, FindSession, Protector, HostKeys, new TabPrompter(this, () => tab?.Entry ?? entry));
        tab = WorkspaceTab.Terminal(entry, connection);
        tab.Detail = WorkspaceTab.FileTargetText(entry);
        connection.Changed += _ => OnConnectionChanged(tab, connection);
        if (connection is ITunnelHost tunnelHost)
        {
            tunnelHost.TunnelsChanged += NotifyTunnelsChanged;
            tunnelHost.TunnelFailed += PostTunnelFailure;
        }
        Tabs.Update(tabs => [.. tabs, tab]);
        ActiveIndex.Value = Tabs.Value.Count - 1;
        return tab;
    }

    /// <summary>打开一个本地终端标签（明确标「本地终端」的入口，不借用当前会话）。</summary>
    public WorkspaceTab OpenLocalTerminal()
    {
        var entry = new SessionEntry { Name = "本地终端", Protocol = SessionProtocol.LocalShell };
        return OpenSession(entry);
    }

    /// <summary>打开一个只浏览本地磁盘的「本地选项卡」。</summary>
    public WorkspaceTab OpenLocalFilesTab()
    {
        var entry = new SessionEntry { Name = "本地浏览", Protocol = SessionProtocol.LocalShell };
        var files = FilesTabState.LocalOnly(this, LocalFileSystem.DefaultDirectory());
        var tab = WorkspaceTab.LocalFiles(entry, files);
        Tabs.Update(tabs => [.. tabs, tab]);
        ActiveIndex.Value = Tabs.Value.Count - 1;
        _ = files.InitializeAsync();
        return tab;
    }

    /// <summary>
    /// 按当前会话打开一个新终端（Xshell 的「新建终端」/ 红色按钮 / Ctrl+Alt+T）：终端按自己的会话再开一条连接；
    /// 文件页按来源终端的主机新建远程终端；本地终端再开一个本地终端；独立的 FTP 文件页和远程桌面没有可用的终端。
    /// </summary>
    public WorkspaceTab? OpenTerminalForCurrent()
    {
        var active = ActiveTab;
        if (active is null)
        {
            ShowNotice("当前没有会话；请先用「新建」或「打开」选择一个会话。", isError: true);
            return null;
        }
        if (active.Kind == TabKind.Files)
        {
            if (active.FilesState?.IsLocalOnly == true) return OpenLocalTerminal();
            if (active.SourceTab is { } source) return OpenHostTerminal(source.Entry);
            if (active.Entry.Protocol is SessionProtocol.Ftp or SessionProtocol.Ftps)
            {
                ShowNotice("这个文件会话没有对应的终端。", isError: true);
                return null;
            }
            return OpenHostTerminal(active.Entry);
        }
        if (active.Kind == TabKind.Rdp)
        {
            ShowNotice("远程桌面会话没有对应的终端。", isError: true);
            return null;
        }
        if (active.Entry.Protocol == SessionProtocol.LocalShell) return OpenLocalTerminal();
        return OpenHostTerminal(active.Entry);
    }

    /// <summary>按一个会话的配置打开新终端；标题带上主机，方便同名会话之间辨认。</summary>
    WorkspaceTab OpenHostTerminal(SessionEntry entry)
    {
        var tab = OpenSession(entry);
        if (entry.Host.Length > 0 && !entry.Name.Contains(entry.Host, StringComparison.OrdinalIgnoreCase) && !entry.Name.Contains("@" + entry.Host, StringComparison.OrdinalIgnoreCase))
        {
            string title = $"{entry.Name} ({entry.Host})";
            tab.TitleOverride = title;
            tab.Title.Value = title;
        }
        return tab;
    }

    /// <summary>
    /// 打开一个会话首选的文件视图（导入的 SFTP 会话、地址栏的 sftp://）：先建一个终端标签在后台连上同一条连接，
    /// 连上以后打开用这条连接的文件标签并切到前台；连不上时留在终端标签上显示原因。
    /// </summary>
    public Task<WorkspaceTab?> OpenPreferredFilesAsync(SessionEntry entry, string? remoteStart = null)
    {
        WorkspaceTab? terminal = null;
        var connection = TerminalConnectionHosts.Create(entry, FindSession, Protector, HostKeys, new TabPrompter(this, () => terminal?.Entry ?? entry));
        terminal = WorkspaceTab.Terminal(entry, connection);
        terminal.Detail = WorkspaceTab.FileTargetText(entry);
        connection.Changed += _ => OnConnectionChanged(terminal, connection);
        if (connection is ITunnelHost tunnelHost)
        {
            tunnelHost.TunnelsChanged += NotifyTunnelsChanged;
            tunnelHost.TunnelFailed += PostTunnelFailure;
        }
        Tabs.Update(tabs => [.. tabs, terminal]);
        ActiveIndex.Value = Tabs.Value.Count - 1;
        ShowNotice($"正在连接 {WorkspaceTab.FileTargetText(entry)}…");
        return ConnectAndOpenFilesAsync(terminal, entry, remoteStart);
    }

    async Task<WorkspaceTab?> ConnectAndOpenFilesAsync(WorkspaceTab terminal, SessionEntry entry, string? remoteStart)
    {
        ConnectionState state;
        try { state = await terminal.Connection!.ConnectAsync(80, 24, 640, 384); }
        catch (Exception error) when (error is not OutOfMemoryException) { state = ConnectionState.Failed; }
        await ToUi();
        if (!Tabs.Value.Contains(terminal)) return null;   // 连接期间终端标签被关掉了
        if (state == ConnectionState.Connected && terminal.Connection?.Connection is { IsConnected: true } connection)
        {
            var files = new FilesTabState(this, terminal.Entry, connection, remoteStart);
            var tab = WorkspaceTab.Files(terminal, files);
            Tabs.Update(tabs => [.. tabs, tab]);
            ActiveIndex.Value = Tabs.Value.Count - 1;
            _ = files.InitializeAsync(fromTerminalDirectory: false);
            return tab;
        }
        ShowNotice("连接失败：" + (terminal.Message.Value ?? "连不上目标主机"), isError: true);
        return null;
    }

    /// <summary>
    /// 从会话管理器打开一个会话：安全外壳协议等协议打开终端标签；
    /// FTP / FTPS 会话直接用保存的密码打开文件标签（远端后端是 FluentFTP）；
    /// RDP 会话打开远程桌面标签（标签内容显示出来以后自动连接，远程桌面画面就嵌在标签里）。打开不了时返回空。
    /// </summary>
    public WorkspaceTab? OpenEntry(SessionEntry entry)
    {
        if (entry.Protocol == SessionProtocol.Rdp)
        {
            if (string.IsNullOrWhiteSpace(entry.Host))
            {
                ShowNotice("RDP 会话的主机不能是空的。", isError: true);
                return null;
            }
            var rdp = new RdpTabState(this, entry);
            var tab = WorkspaceTab.Rdp(entry, rdp);
            Tabs.Update(tabs => [.. tabs, tab]);
            ActiveIndex.Value = Tabs.Value.Count - 1;
            return tab;
        }
        if (entry.Protocol is SessionProtocol.Ftp or SessionProtocol.Ftps)
        {
            string? password = Protector.Unprotect(entry.Password);
            if (string.IsNullOrEmpty(password))
            {
                ShowNotice("这个 FTP 会话还没有保存密码，请先在会话属性里填写密码。", isError: true);
                return null;
            }
            if (string.IsNullOrWhiteSpace(entry.Host))
            {
                ShowNotice("FTP 会话的主机不能是空的。", isError: true);
                return null;
            }
            var files = new FilesTabState(this, entry, FtpFileSystem.FromSession(entry, password));
            var tab = WorkspaceTab.Files(entry, files);
            Tabs.Update(tabs => [.. tabs, tab]);
            ActiveIndex.Value = Tabs.Value.Count - 1;
            _ = files.InitializeAsync();
            return tab;
        }
        // 导入的会话记录了首选文件视图（SFTP）：先连上同一条连接，再打开文件标签并切到前台
        if (entry.OpenAs == PreferredView.Files && entry.Protocol == SessionProtocol.Ssh)
        {
            _ = OpenPreferredFilesAsync(entry, entry.RemoteDirectory);
            return Tabs.Value.LastOrDefault();
        }
        return OpenSession(entry);
    }

    /// <summary>
    /// 窗口 → 新建文件传输（Ctrl+Alt+F）：为当前活动终端标签打开文件标签，复用它的安全外壳协议连接
    /// （在同一条连接上开文件传输通道，不重新握手、不重新认证）。当前标签是文件标签时用它对应的终端标签。
    /// 没有可用的终端标签、终端不是安全外壳协议或者还没连上时，在提示条里说明并返回空。
    /// </summary>
    public WorkspaceTab? OpenFileTransfer()
    {
        WorkspaceTab? active = ActiveTab;
        WorkspaceTab? source = active switch
        {
            { Kind: TabKind.Files } fileTab => fileTab.SourceTab,
            { Kind: TabKind.Terminal } terminalTab => terminalTab,
            _ => null,
        };
        if (active is { Kind: TabKind.Files } current)
        {
            if (current.FilesState?.IsLocalOnly == true)
            {
                ShowNotice("本地选项卡没有远端连接，不能打开文件传输。", isError: true);
                return null;
            }
            // 文件页点绿色按钮 / 窗口→新建文件传输：返回已有的当前文件标签，不重复建同名标签
            if (current.SourceTab is null)
            {
                ShowNotice("这个文件会话没有可用的终端连接。", isError: true);
                return null;
            }
            Activate(current.Id);
            return current;
        }
        if (source is null || source.Kind != TabKind.Terminal)
        {
            ShowNotice("当前没有打开的终端标签，不能新建文件传输。", isError: true);
            return null;
        }
        if (source.Entry.Protocol != SessionProtocol.Ssh)
        {
            ShowNotice("只有安全外壳协议（SSH）终端可以直接打开文件传输。", isError: true);
            return null;
        }
        if (source.State.Value != ConnectionState.Connected || source.Connection?.Connection is not { IsConnected: true } connection)
        {
            ShowNotice("当前终端还没有连上，连上以后才能打开文件传输。", isError: true);
            return null;
        }
        // 同一来源终端的文件标签已经开着：切过去，不重复开同名标签
        var existing = Tabs.Value.FirstOrDefault(tab => tab.Kind == TabKind.Files && tab.SourceTab == source
            && tab.FilesState is { IsDisposed: false, IsLocalOnly: false });
        if (existing is not null)
        {
            Activate(existing.Id);
            ShowNotice("已切换到文件传输：" + existing.Title.Value);
            return existing;
        }
        // 终端实时当前目录优先（OSC 7）；取不到时按会话里配置的起始目录，再没有就用文件通道默认目录
        string currentDirectory = source.Connection?.Session.CurrentDirectory ?? "";
        bool fromTerminalDirectory = currentDirectory.StartsWith('/');
        string? remoteStart = fromTerminalDirectory ? currentDirectory : source.Entry.RemoteDirectory;
        var files = new FilesTabState(this, source.Entry, connection, remoteStart);
        var tab = WorkspaceTab.Files(source, files);
        Tabs.Update(tabs => [.. tabs, tab]);
        ActiveIndex.Value = Tabs.Value.Count - 1;
        _ = InitializeFileTabAsync(files, fromTerminalDirectory);
        return tab;
    }

    async Task InitializeFileTabAsync(FilesTabState files, bool fromTerminalDirectory)
    {
        await files.InitializeAsync(fromTerminalDirectory);
        if (files.IsDisposed) return;
        string landed = files.Remote.Navigator.CurrentPath;
        if (landed.Length > 0 && !fromTerminalDirectory && files.Connection.Value == ConnectionState.Connected)
        {
            // 没拿到终端实时目录：明确告诉用户实际落点，不假装已经同步
            ShowNotice($"没有取得终端当前目录，文件传输按实际目录打开：{landed}");
        }
    }

    /// <summary>切换到某个标签。</summary>
    public void Activate(string tabId)
    {
        int index = Tabs.Value.ToList().FindIndex(t => t.Id == tabId);
        if (index >= 0) ActiveIndex.Value = index;
    }

    public void CloseTab(string tabId) => RequestCloseTabs(Tabs.Value.Where(t => t.Id == tabId));

    /// <summary>
    /// 关闭其他选项卡：当前页必须保留；当前页是文件标签时，它依赖的来源终端也保留。
    /// </summary>
    public void CloseOtherTabs(string keepId)
    {
        var tabs = Tabs.Value;
        var keep = tabs.FirstOrDefault(tab => tab.Id == keepId);
        if (keep is null) return;
        var protectedTabs = new HashSet<WorkspaceTab> { keep };
        if (keep.Kind == TabKind.Files && keep.SourceTab is { } source) protectedTabs.Add(source);
        RequestCloseTabs(tabs.Where(tab => !protectedTabs.Contains(tab)));
    }

    public void CloseTabsToRight(string tabId)
    {
        var tabs = Tabs.Value;
        int index = tabs.ToList().FindIndex(tab => tab.Id == tabId);
        if (index < 0) return;
        // 保留当前页及左边的全部标签；如果某个保留的文件页依赖右边某个终端，那个终端也保留
        var protectedTabs = tabs.Take(index + 1).ToHashSet();
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var tab in tabs)
            {
                if (!protectedTabs.Contains(tab) || tab.Kind != TabKind.Files || tab.SourceTab is not { } source) continue;
                if (protectedTabs.Add(source)) changed = true;
            }
        }
        RequestCloseTabs(tabs.Skip(index + 1).Where(tab => !protectedTabs.Contains(tab)));
    }

    /// <summary>关闭所有标签。</summary>
    public void CloseAllTabs() => RequestCloseTabs(Tabs.Value);

    bool _closeTabsPromptOpen;
    HashSet<WorkspaceTab>? _pendingCloseTabs;

    /// <summary>
    /// 所有关闭入口共用：先算出真正受影响的标签（关来源终端会连带关掉复用它的文件标签），
    /// 有关联文件页或取消不了的传输任务时先确认；取消后标签、目录、传输都不变。
    /// </summary>
    void RequestCloseTabs(IEnumerable<WorkspaceTab> closing)
    {
        var tabs = Tabs.Value;
        var set = closing.ToHashSet();
        if (set.Count == 0) return;
        // 关掉终端标签时，复用它的连接的文件标签一起关掉（文件传输通道随连接一起没了）
        bool added = true;
        while (added)
        {
            added = false;
            foreach (var tab in tabs)
                if (tab.Kind == TabKind.Files && tab.SourceTab is { } source && set.Contains(source) && set.Add(tab)) added = true;
        }
        // 被保留的文件页依赖的终端不能悄悄关掉：保留必要的关联标签
        var remainingTabs = tabs.Where(tab => !set.Contains(tab)).ToList();
        foreach (var tab in remainingTabs)
            if (tab.Kind == TabKind.Files && tab.SourceTab is { } source && set.Contains(source)) set.Remove(source);
        if (set.Count == 0) return;
        // 会连带丢掉的文件页与正在进行的传输任务数
        var affectedFiles = set.Where(tab => tab.Kind == TabKind.Files && tab.FilesState is not null).Select(tab => tab.FilesState!).ToList();
        int activeTasks = affectedFiles.Sum(files => files.Transfer.Tasks.Value.Count(task => task.Status is TransferStatus.Queued or TransferStatus.Running));
        if (affectedFiles.Count > 0 && activeTasks > 0)
        {
            if (_closeTabsPromptOpen)
            {
                // 上一个关闭确认还开着：等它关掉以后再走同一套确认，不丢掉这次请求
                _pendingCloseTabs ??= [];
                _pendingCloseTabs.UnionWith(set);
                return;
            }
            _ = ConfirmCloseTabsAsync(set, affectedFiles.Count, activeTasks);
            return;
        }
        CloseTabsCore(set);
    }

    async Task ConfirmCloseTabsAsync(HashSet<WorkspaceTab> set, int filePages, int activeTasks)
    {
        _closeTabsPromptOpen = true;
        try
        {
            bool yes = await Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "关闭标签",
                Description = $"关闭这些标签会影响 {filePages} 个文件页，并取消 {activeTasks} 个正在进行的传输任务。\n确定要关闭吗？",
                YesText = "关闭",
                IsDestructive = true,
            }, CancellationToken.None);
            await ToUi();
            if (!yes) return;
            // 确认期间标签可能已经变了：只关还开着的
            set.IntersectWith(Tabs.Value);
            if (set.Count > 0) CloseTabsCore(set);
        }
        finally
        {
            _closeTabsPromptOpen = false;
            var pending = _pendingCloseTabs;
            _pendingCloseTabs = null;
            if (pending is { Count: > 0 }) RequestCloseTabs(pending.Intersect(Tabs.Value));
        }
    }

    /// <summary>真正关掉一批标签。当前标签被关了就切到它右边最近的一个，没有就左边。</summary>
    void CloseTabsCore(HashSet<WorkspaceTab> set)
    {
        var tabs = Tabs.Value;
        if (set.Count == 0) return;
        var remaining = tabs.Where(tab => !set.Contains(tab)).ToList();
        foreach (var tab in set)
        {
            CancelZmodem(tab.Id);
            // 关标签不是「会话意外断开」，不要弹断开通知
            tab.DisconnectedByUser = true;
            // 先关文件传输通道（队列里还在进行的任务一起取消），再关连接
            tab.FilesState?.Dispose();
            tab.FilesState = null;
            tab.RdpState?.Dispose();
            tab.RdpState = null;
            tab.Connection?.Dispose();
        }
        // 原来排在当前标签前面、这次被关掉的有几个，当前位置就往前挪几个
        int current = Math.Max(ActiveIndex.Value, 0);
        int active = current - tabs.Take(current).Count(set.Contains);
        Tabs.Value = remaining;
        ActiveIndex.Value = remaining.Count == 0 ? -1 : Math.Clamp(active, 0, remaining.Count - 1);
        NotifyTunnelsChanged();
    }

    // ------------------------------------------------------------ 端口转发

    void NotifyTunnelsChanged()
    {
        void Bump() => TunnelsVersion.Value = TunnelsVersion.Value + 1;
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Bump);
        else Bump();
    }

    void PostTunnelFailure(string message)
    {
        void Show() => ShowNotice("端口转发启动失败：" + message, isError: true);
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Show);
        else Show();
    }

    /// <summary>给标签的终端连接添加一条临时端口转发；规则不合法、没连上或启动失败时抛异常。</summary>
    public ActiveTunnel AddTunnel(WorkspaceTab tab, TunnelRule rule)
    {
        if (tab.Connection is not ITunnelHost host || tab.Connection.Connection is null)
            throw new InvalidOperationException("当前标签没有已连接的安全外壳协议会话。");
        return host.AddTunnel(rule);
    }

    /// <summary>停止并移除标签上的一条端口转发。</summary>
    public void StopTunnel(WorkspaceTab tab, string tunnelId) => (tab.Connection as ITunnelHost)?.StopTunnel(tunnelId);

    /// <summary>工具 → 隧道：管理当前标签的临时端口转发。</summary>
    async Task ShowTunnelsAsync()
    {
        var tab = ActiveTab;
        if (tab is null)
        {
            ShowNotice("当前没有打开的标签。");
            return;
        }
        if (tab.Connection is not ITunnelHost || tab.Connection.Connection is null)
        {
            ShowNotice("当前标签没有已连接的安全外壳协议会话，不能管理端口转发。", isError: true);
            return;
        }
        await Dialogs.ShowAsync(new TunnelsDialog(tab), CancellationToken.None);
        await ToUi();
    }

    /// <summary>切到第 <paramref name="index"/> 个标签（从 0 起）。</summary>
    public void MoveTab(int index)
    {
        if ((uint)index < (uint)Tabs.Value.Count) ActiveIndex.Value = index;
    }

    public void NextTab(int step = 1)
    {
        int count = Tabs.Value.Count;
        if (count == 0) return;
        ActiveIndex.Value = ((ActiveIndex.Value + step) % count + count) % count;
    }

    /// <summary>断开或失败之后重新连接；正在连接或正在自动重连时不重复。RDP 标签是结束远程桌面宿主进程后重新连接。</summary>
    public void Reconnect(WorkspaceTab tab)
    {
        tab.DisconnectedByUser = false;
        if (tab.Kind == TabKind.Rdp)
        {
            tab.RdpState?.Reconnect();
            return;
        }
        tab.Connection?.Reconnect();
    }

    public void Disconnect(WorkspaceTab tab)
    {
        tab.DisconnectedByUser = true;
        if (tab.Kind == TabKind.Rdp)
        {
            tab.RdpState?.Disconnect();
            return;
        }
        tab.Connection?.Disconnect();
    }

    /// <summary>连接 RDP 标签的远程桌面（没有在连接时启动宿主进程，已经连着时把这个标签切到前台）。</summary>
    public void OpenRdpWindow(WorkspaceTab tab) => tab.RdpState?.Open();

    /// <summary>用同一个会话再开一个标签并连接。</summary>
    public void Duplicate(WorkspaceTab tab)
    {
        if (tab.Kind == TabKind.Rdp) OpenEntry(tab.Entry);
        else OpenSession(tab.Entry);
    }

    /// <summary>拖分隔条。<paramref name="width"/> 是面板的新宽度（逻辑像素）。</summary>
    public void ResizeSessionPanel(double width)
    {
        SessionPanelWidth.Value = Math.Clamp(width, MinPanelWidth, MaxPanelWidth);
        if (width > MaxPanelWidth + CollapseThreshold) SessionPanelOpen.Value = false;
    }

    void OnConnectionChanged(WorkspaceTab tab, ITerminalConnectionHost connection)
    {
        ConnectionState previous = tab.State.Peek();
        // 连接状态和服务器版本是分别投递到界面线程的：先写版本信息，最后写状态，
        // 这样界面上一看到「已连接」就能读到对应的服务器版本（界面探针会同时核对这两项）
        tab.ServerVersion.Value = connection.State == ConnectionState.Connected ? connection.Connection?.ServerVersion : null;
        tab.Message.Value = connection.Message;
        if (connection.State == ConnectionState.Connected)
        {
            if (!tab.HasEverConnected)
            {
                tab.HasEverConnected = true;
                // 第一次连上：会话里设了「一连上就开始记日志」就把日志开起来
                var logging = tab.Entry.Logging;
                if (logging.AutoStart && tab.Connection?.Session is { } session && session.LogFilePath is null)
                    StartAutoLogging(tab, logging);
            }
        }
        tab.State.Value = connection.State;
        // 复用这条终端连接的文件标签跟着更新连接状态（断开后文件页可以重新连接，不误断别的会话）
        if (tab.Kind == TabKind.Terminal)
        {
            foreach (var filesTab in Tabs.Value)
                if (filesTab.Kind == TabKind.Files && filesTab.SourceTab == tab && filesTab.FilesState is { } filesState)
                    filesState.OnSourceConnectionChanged(connection.State, connection.Message);
        }
        if (ShouldNotifyDisconnect(previous, connection.State, tab.DisconnectedByUser, tab.HasEverConnected))
            NotifySessionDisconnected(tab, connection.Message);
    }

    /// <summary>
    /// 会话状态从 <paramref name="previous"/> 变成 <paramref name="current"/> 时要不要发「会话断开」通知：
    /// 只对连上过的会话、在意外断开（包括自动重连最终失败）时通知；用户主动断开、关标签不通知。
    /// </summary>
    public static bool ShouldNotifyDisconnect(ConnectionState previous, ConnectionState current, bool disconnectedByUser, bool everConnected) =>
        current == ConnectionState.Disconnected && previous != ConnectionState.Disconnected && !disconnectedByUser && everConnected;

    /// <summary>会话意外断开或重连失败时的通知回调（默认发系统通知；测试可以替换成自己的处理）。</summary>
    public Action<string, string>? SessionNotification { get; set; }

    void NotifySessionDisconnected(WorkspaceTab tab, string? message)
    {
        // 界面探针不弹系统通知，免得干扰探针和桌面
        if (Program.UiProbeOutput is not null) return;
        string name = tab.SessionName.Value.Length > 0 ? tab.SessionName.Value : tab.Entry.Name;
        string detail = string.IsNullOrWhiteSpace(message) ? "连接已断开" : message!;
        string title = "MyShell：会话已断开";
        string body = $"{name}：{detail}";
        void Show()
        {
            if (SessionNotification is { } sink)
            {
                sink(title, body);
                return;
            }
            try
            {
                AwAUI.Platform.NotificationService service = Platform.Notifications;
                if (!service.IsSupported) return;
                _ = service.ShowAsync(new AwAUI.Platform.NotificationRequest
                {
                    Title = title,
                    Body = body,
                    Urgency = AwAUI.Platform.NotificationUrgency.Normal,
                }, CancellationToken.None);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // 通知发不出去不影响程序
            }
        }
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Show);
        else Show();
    }

    /// <summary>按会话里的日志设置自动开一个日志文件（路径模板按会话名与日期展开）。</summary>
    void StartAutoLogging(WorkspaceTab tab, LogSettings logging)
    {
        if (tab.Connection?.Session is not { } session) return;
        try
        {
            string path = LogPaths.Resolve(logging.FilePath, tab.Entry, Paths, DateTime.Now);
            session.StartLogging(path, append: !logging.Overwrite, includeTerminalCode: Settings.LogIncludeTerminalCode, withTimestamps: logging.WithTimestamps);
            LoggingVersion.Value++;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice("自动日志没有开起来：" + error.Message, isError: true);
        }
    }

    /// <summary>
    /// 从地址栏打开目标：已经保存的会话名（或「分组/会话名」）直接打开那个会话，不再当成新主机问用户名；
    /// sftp:// 地址识别为文件传输，打开文件界面并定位到地址里的远端路径。
    /// </summary>
    public async Task ConnectAddressAsync(string text)
    {
        string input = (text ?? "").Trim();
        if (input.Length == 0) return;
        var saved = Catalog.Value.Sessions.FirstOrDefault(entry =>
            entry.Name.Equals(input, StringComparison.OrdinalIgnoreCase)
            || (entry.Folder.Length > 0 && (entry.Folder + "/" + entry.Name).Equals(input, StringComparison.OrdinalIgnoreCase)));
        if (saved is not null)
        {
            OpenEntry(saved);
            return;
        }
        if (!AddressTarget.TryParse(input, out var target))
        {
            ShowNotice("地址的写法是「用户名@主机:端口」、会话名，或 sftp://用户名@主机:端口/路径", isError: true);
            return;
        }
        string? user = target.UserName;
        if (string.IsNullOrEmpty(user))
        {
            user = await Dialogs.ShowAsync(new InputDialog
            {
                Title = target.IsFileTransfer ? "文件传输用户名" : "SSH 用户名",
                Label = "用户名(U):",
                Watermark = "root",
                Description = $"登录 {target.Host} 用的用户名。",
            }, CancellationToken.None);
            await ToUi();
            if (string.IsNullOrWhiteSpace(user)) return;
        }
        var entry = new SessionEntry
        {
            Name = $"{user}@{target.Host}",
            Host = target.Host,
            Port = target.Port,
            UserName = user,
        };
        if (target.IsFileTransfer)
        {
            ShowNotice($"正在打开文件传输：{user}@{target.Host}:{target.Port}{target.Path}");
            await OpenPreferredFilesAsync(entry, target.Path);
            return;
        }
        OpenSession(entry);
    }

    /// <summary>打开会话选择对话框（文件 → 打开、工具栏「打开」、Alt+O、新选项卡、地址栏左图标都用它）。取消不改变已有标签。</summary>
    public async Task ShowSessionChooserAsync()
    {
        var dialog = new SessionChooserDialog
        {
            Title = "打开会话",
            Description = "选择一个已保存的会话打开；也可以打开本地终端或新建会话。",
            Sessions = Catalog.Value.Sessions.ToList(),
        };
        var choice = await Dialogs.ShowAsync(dialog, CancellationToken.None);
        await ToUi();
        if (choice is null) return;
        if (choice.LocalTerminal)
        {
            OpenLocalTerminal();
            return;
        }
        if (choice.NewSession)
        {
            _ = ShowSessionProperties(null, SelectedFolder.Value);
            return;
        }
        if (choice.Entry is { } entry) OpenEntry(entry);
    }

    /// <summary>默认会话属性（当前会话属性下拉里的「默认会话」）：改全局默认设置。</summary>
    async Task ShowDefaultSessionPropertiesAsync()
    {
        var result = await Dialogs.ShowAsync(new OptionsDialog(Settings, defaultProperties: true), CancellationToken.None);
        await ToUi();
        if (result is not null) ApplySettings(result);
    }

    /// <summary>产品帮助：终端页和文件页各自定位到对应操作说明。</summary>
    public void ShowHelp()
    {
        string text = IsFileMode
            ? "MyShell 文件传输帮助\n\n• 左栏是本地文件，右栏是远端文件。\n• 「向右传输」把本地选中的文件上传到远端当前目录；「向左传输」把远端选中的文件下载到本地当前目录。\n• 双击文件夹进入；双击文件按方向直接传输。\n• Ctrl+C / Ctrl+V 复制粘贴文件项，Ctrl+F 搜索当前栏，F5 刷新当前栏，Alt+← / Alt+→ 后退 / 前进。\n• 工具栏红色终端按钮用相同主机会话新建终端；本地选项卡只浏览本地磁盘。"
            : "MyShell 终端帮助\n\n• 绿色文件传输按钮（Ctrl+Alt+F）用当前终端的安全外壳协议连接打开文件传输；红色终端按钮（Ctrl+Alt+T）用当前会话新建终端。\n• Ctrl+Shift+F 查找终端文本，Alt+I 打开撰写栏，Alt+P 打开当前会话属性。\n• 右侧工具栏可切换编码、字体，或打开配色方案、按键对应、突出显示集。\n• 详细说明见项目仓库 README。";
        _ = Dialogs.ShowAsync(new MessageDialog { Title = "MyShell 帮助", Description = text }, CancellationToken.None);
    }

    /// <summary>关于 MyShell：版本与项目信息。</summary>
    public void ShowAbout()
    {
        string version = typeof(WorkspaceStore).Assembly.GetName().Version is { } v ? v.ToString(3) : "0.3.0";
        string text = $"MyShell {version}\n\nXshell 与 Xftp 合一的开源替代（MIT 许可）。\n项目地址：https://github.com/yangfei/MyShell";
        _ = Dialogs.ShowAsync(new MessageDialog { Title = "关于 MyShell", Description = text }, CancellationToken.None);
    }

    /// <summary>把当前活动标签的会话加入链接栏（已经在了就不重复）。</summary>
    public void AddCurrentLink()
    {
        var tab = ActiveTab;
        if (tab is null)
        {
            ShowNotice("当前没有打开的会话。", isError: true);
            return;
        }
        if (tab.Entry.Protocol is SessionProtocol.Ftp or SessionProtocol.Ftps or SessionProtocol.LocalShell)
        {
            ShowNotice("这个会话不能加到链接栏。", isError: true);
            return;
        }
        if (LinkIds.Value.Contains(tab.Entry.Id)) return;
        LinkIds.Value = [.. LinkIds.Value, tab.Entry.Id];
        ShowNotice($"已添加链接：{tab.SessionName.Value}");
    }

    public void RemoveLink(string id) => LinkIds.Value = LinkIds.Value.Where(item => item != id).ToList();

    public void OpenLink(string id)
    {
        if (FindSession(id) is { } entry) OpenEntry(entry);
        else
        {
            LinkIds.Value = LinkIds.Value.Where(item => item != id).ToList();
            ShowNotice("这个链接对应的会话已经不存在了。", isError: true);
        }
    }

    /// <summary>在打开的 MyShell 窗口之间循环切换（Alt+← / Alt+→、窗口菜单）。</summary>
    void SwitchWindow(int direction)
    {
        if (!OperatingSystem.IsWindows())
        {
            ShowNotice("窗口切换只支持 Windows。");
            return;
        }
        var windows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;
            int length = GetWindowTextLengthW(handle);
            if (length <= 0) return true;
            var title = new System.Text.StringBuilder(length + 1);
            GetWindowTextW(handle, title, title.Capacity);
            if (title.ToString().EndsWith(" - MyShell", StringComparison.Ordinal)) windows.Add(handle);
            return true;
        }, IntPtr.Zero);
        if (windows.Count <= 1)
        {
            ShowNotice("没有其他 MyShell 窗口。");
            return;
        }
        int current = windows.IndexOf(MainWindowHandle);
        if (current < 0) current = 0;
        int next = ((current + direction) % windows.Count + windows.Count) % windows.Count;
        ShowWindowAsync(windows[next], 9 /* SW_RESTORE */);
        SetForegroundWindow(windows[next]);
    }

    delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowTextLengthW(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowTextW(IntPtr handle, System.Text.StringBuilder text, int maxCount);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr handle, int command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr handle);

    /// <summary>切换简洁布局模式：进入时记下原来的栏开关并隐藏菜单栏、工具栏、会话管理器和状态栏，退出时恢复原状。</summary>
    public void ToggleSimpleLayout()
    {
        if (!SimpleLayout.Value)
        {
            _simpleSavedMenuBar = MenuBarVisible.Value;
            _simpleSavedToolBar = ToolBarVisible.Value;
            _simpleSavedSessionPanel = SessionPanelOpen.Value;
            _simpleSavedStatusBar = StatusBarVisible.Value;
            MenuBarVisible.Value = false;
            ToolBarVisible.Value = false;
            SessionPanelOpen.Value = false;
            StatusBarVisible.Value = false;
            SimpleLayout.Value = true;
        }
        else
        {
            MenuBarVisible.Value = _simpleSavedMenuBar;
            ToolBarVisible.Value = _simpleSavedToolBar;
            SessionPanelOpen.Value = _simpleSavedSessionPanel;
            StatusBarVisible.Value = _simpleSavedStatusBar;
            SimpleLayout.Value = false;
        }
    }

    /// <summary>
    /// 拼「新建窗口」的启动参数（纯逻辑）：程序平时由 dotnet.exe MyShell.dll 启动，这时进程路径是 dotnet，
    /// 命令行第一个参数是 MyShell.dll，要把 dll 路径作为参数带上；如果直接运行 MyShell.exe（应用宿主），直接启动它就行。
    /// 新进程带 <see cref="StartupPolicy.MultiInstanceEnvironmentVariable"/>=1，允许它在已有的单实例之外再开一个窗口。
    /// </summary>
    public static System.Diagnostics.ProcessStartInfo BuildNewWindowStartInfo(string processPath, string? firstArgument)
    {
        var start = new System.Diagnostics.ProcessStartInfo { FileName = processPath, UseShellExecute = false };
        bool isDotnet = Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        if (isDotnet && !string.IsNullOrWhiteSpace(firstArgument) && firstArgument.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(firstArgument);
        start.Environment[StartupPolicy.MultiInstanceEnvironmentVariable] = "1";
        return start;
    }

    /// <summary>新建窗口（Ctrl+Alt+N / 窗口 → 新建窗口）：启动一个新的独立进程，不传递探针之类的参数。</summary>
    void LaunchNewWindow()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(processPath))
            {
                ShowNotice("新建窗口失败：拿不到当前程序的路径", isError: true);
                return;
            }
            string? firstArgument = Environment.GetCommandLineArgs().FirstOrDefault();
            System.Diagnostics.Process.Start(BuildNewWindowStartInfo(processPath, firstArgument));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ShowNotice("新建窗口失败：" + error.Message, isError: true);
        }
    }

    async Task ShowTabManagerAsync()
    {
        await Dialogs.ShowAsync(new TabManagerDialog(), CancellationToken.None);
        await ToUi();
    }

    // ------------------------------------------------------------ 脚本（xsh 对象模型）

    /// <summary>现在有没有脚本在运行（同一时间只运行一个脚本）。</summary>
    public bool IsScriptRunning => Volatile.Read(ref _scriptRunning) == 1;

    /// <summary>
    /// 在后台线程上运行一个 .js / .py 脚本。已经有脚本在跑、文件不存在或类型不认识时返回 false 并在提示条说明；
    /// 脚本结束后把成功或失败说明用提示条显示（回到界面线程再写）。脚本里的 xsh 对象读写的都是当前活动终端标签。
    /// </summary>
    public bool StartScript(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!File.Exists(path))
        {
            ShowNotice("找不到脚本文件：" + path, isError: true);
            return false;
        }
        if (!ScriptLibrary.IsScriptFile(path))
        {
            ShowNotice("只支持 .js 和 .py 脚本：" + Path.GetFileName(path), isError: true);
            return false;
        }
        if (Interlocked.CompareExchange(ref _scriptRunning, 1, 0) != 0)
        {
            ShowNotice("已经有脚本在运行，请等它结束。", isError: true);
            return false;
        }
        string scriptsDirectory = Paths.Scripts;
        _ = Task.Run(() => RunScriptOnBackground(path, scriptsDirectory));
        return true;
    }

    void RunScriptOnBackground(string path, string scriptsDirectory)
    {
        string fileName = Path.GetFileName(path);
        ScriptRunResult result;
        try
        {
            result = new ScriptRunner(new WorkspaceScriptHost(this)).RunFile(path, scriptsDirectory);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            result = ScriptRunResult.Fail("脚本运行失败：" + error.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _scriptRunning, 0);
        }
        PostToUi(() =>
        {
            if (result.Success)
            {
                string output = CompactScriptText(result.Output);
                ShowNotice(output.Length > 0 ? $"脚本运行完成：{fileName}（输出：{output}）" : $"脚本运行完成：{fileName}");
            }
            else
            {
                ShowNotice($"脚本运行失败：{fileName}：{CompactScriptText(result.Error)}", isError: true);
            }
        });
    }

    static string CompactScriptText(string? text)
    {
        string compact = (text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return compact.Length > 120 ? compact[..120] + "…" : compact;
    }

    void PostToUi(Action action)
    {
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(action);
        else action();
    }

    /// <summary>「运行脚本文件…」：选一个 .js / .py 文件，在后台线程上运行。</summary>
    async Task PickAndRunScriptAsync()
    {
        var options = new AwAUI.Platform.FilePickerOptions { Title = "运行脚本文件" };
        var filter = new AwAUI.Platform.FilePickerFileType("MyShell 脚本 (JavaScript / Python)");
        filter.Patterns.Add("*.js");
        filter.Patterns.Add("*.py");
        options.FileTypes.Add(filter);
        var picked = await Platform.Files.PickFilesAsync(options, CancellationToken.None);
        await ToUi();
        if (picked.Status != AwAUI.Platform.PickerStatus.Ok || picked.Value is not { Count: > 0 } files) return;
        string path = files[0].Path;
        if (string.IsNullOrWhiteSpace(path)) return;
        StartScript(path);
    }

    /// <summary>「脚本管理器」：列出脚本目录里的 .js / .py，可运行、刷新、打开目录。</summary>
    async Task ShowScriptsAsync()
    {
        try { Directory.CreateDirectory(Paths.Scripts); }
        catch (Exception error) when (IsFileError(error)) { }
        await Dialogs.ShowAsync(new ScriptsDialog(), CancellationToken.None);
        await ToUi();
    }

    // ------------------------------------------------------------ 操作

    /// <summary>触发一条快捷键；没有实现的操作在提示条里说明。</summary>
    public void RunShortcut(Shortcut shortcut)
    {
        if (RunCommand(shortcut.Id, shortcut.Argument)) return;
        ShowNotice($"「{shortcut.Title}」还没有做");
    }

    /// <summary>执行一个操作。返回 false 表示这个操作还没有实现。</summary>
    /// <param name="id">操作标识（<see cref="ShellCommands"/> 里的常量）。</param>
    /// <param name="argument">带参数的操作的参数（标签序号、快速命令编号等）。</param>
    /// <param name="scriptPath">「运行脚本文件」直接指定脚本路径（界面探针与将来其他入口用）；为空时弹出文件选择对话框。</param>
    public bool RunCommand(string id, int argument = 0, string? scriptPath = null)
    {
        CommandRun?.Invoke(id, argument);
        var tab = ActiveTab;
        var session = tab?.Connection?.Session;
        var files = tab?.FilesState;
        switch (id)
        {
            // 会话与标签
            case ShellCommands.NewSession:
                ShowSessionProperties(null, SelectedFolder.Value);
                return true;
            case ShellCommands.OpenSession:
            case ShellCommands.OpenNewTab:
                _ = ShowSessionChooserAsync();
                return true;
            case ShellCommands.NewLocalTerminal:
                OpenLocalTerminal();
                return true;
            case ShellCommands.NewTerminal:
                OpenTerminalForCurrent();
                return true;
            case ShellCommands.NewFileTransfer:
                OpenFileTransfer();
                return true;
            case ShellCommands.NewWindow:
                LaunchNewWindow();
                return true;
            case ShellCommands.OpenTabManager:
                _ = ShowTabManagerAsync();
                return true;
            case ShellCommands.ImportSessions:
                ShowImportWizard();
                return true;
            case ShellCommands.ExitApp:
                ExitRequested?.Invoke();
                return true;
            case ShellCommands.SessionProperties:
                if (tab is null)
                {
                    _ = ShowDefaultSessionPropertiesAsync();
                    return true;
                }
                if (tab.Kind == TabKind.Files && tab.FilesState?.IsLocalOnly == true)
                {
                    _ = ShowDefaultSessionPropertiesAsync();
                    return true;
                }
                ShowSessionProperties(tab.Orphaned && tab.Kind != TabKind.Files ? null : tab.Entry, tab.Orphaned && tab.Kind != TabKind.Files ? tab.Entry.Folder : null);
                return true;
            case ShellCommands.DefaultSessionProperties:
                _ = ShowDefaultSessionPropertiesAsync();
                return true;
            case ShellCommands.FocusSessionTab when tab is not null:
                TabBarVisible.Value = true;
                TabBarFocusRequest.Value++;
                return true;
            case ShellCommands.Disconnect:
                if (tab is null) ShowNotice("当前没有打开的标签。");
                else if (tab.Kind == TabKind.Files)
                {
                    if (tab.FilesState?.CanDisconnect == true) tab.FilesState.Disconnect();
                    else ShowNotice("文件连接已经断开。");
                }
                else if (CanDisconnect(tab)) Disconnect(tab);
                else ShowNotice("当前没有可以断开的连接。");
                return true;
            case ShellCommands.Reconnect:
                if (tab is null) ShowNotice("当前没有打开的标签。");
                else if (tab.Kind == TabKind.Files)
                {
                    if (tab.FilesState?.CanReconnect == true) _ = tab.FilesState.ReconnectAsync();
                    else _ = tab.FilesState?.RefreshActiveAsync();
                }
                else if (CanReconnect(tab)) Reconnect(tab);
                else ShowNotice("当前会话没有断开，不需要重新连接。");
                return true;
            case ShellCommands.DuplicateSession:
                if (tab is not null) Duplicate(tab);
                return true;
            case ShellCommands.SendBreak:
                if (session is not null) session.SendBreak();
                else ShowNotice("当前没有打开的终端会话。", isError: true);
                return true;
            case ShellCommands.CloseTab:
                if (tab is not null) CloseTab(tab.Id);
                return true;
            case ShellCommands.NextSessionTab:
                NextTab(+1);
                return true;
            case ShellCommands.PreviousSessionTab:
                NextTab(-1);
                return true;
            case ShellCommands.MoveSessionTab:
                MoveTab(argument - 1);
                return true;
            case ShellCommands.WindowPrevious:
                SwitchWindow(-1);
                return true;
            case ShellCommands.WindowNext:
                SwitchWindow(+1);
                return true;

            // 编辑
            case ShellCommands.SelectAll:
                if (tab is { Kind: TabKind.Files }) tab.FilesState?.SelectAll();
                else session?.SelectAll();
                return true;
            case ShellCommands.Copy:
                if (tab is { Kind: TabKind.Files })
                {
                    if (tab.FilesState is { } fileState) _ = fileState.CopySelectedAsync();
                }
                else if (session is not null && session.HasSelection) _ = CopyAsync(session.SelectedText);
                return true;
            case ShellCommands.Paste:
                if (tab is { Kind: TabKind.Files })
                {
                    if (tab.FilesState is { } pasteState) _ = pasteState.PasteAsync();
                }
                else if (session is not null) _ = PasteAsync(session);
                return true;
            case ShellCommands.PasteSelection:
                if (session is not null) PasteText(session, session.SelectedText);
                return true;
            case ShellCommands.Find:
            case ShellCommands.Search:
                FindBarVisible.Value = true;
                FindFocusRequest.Value++;
                return true;
            case ShellCommands.FindNext:
                if (tab is { Kind: TabKind.Files }) tab.FilesState?.ActivePane.StepSelection(1);
                else session?.SearchNext(1);
                return true;
            case ShellCommands.FindPrevious:
                if (tab is { Kind: TabKind.Files }) tab.FilesState?.ActivePane.StepSelection(-1);
                else session?.SearchNext(-1);
                return true;
            case ShellCommands.FocusComposeBar:
                if (tab is { Kind: TabKind.Terminal }) tab.ComposeRequest.Value++;
                else ShowNotice(tab is null ? "当前没有打开的终端。" : "文件页没有撰写栏。", isError: true);
                return true;
            case ShellCommands.ToggleComposeBar:
                if (tab is not { Kind: TabKind.Terminal })
                {
                    ShowNotice("文件页没有撰写栏。", isError: true);
                    return true;
                }
                ComposeBarVisible.Value = !ComposeBarVisible.Value;
                if (ComposeBarVisible.Value) tab.ComposeRequest.Value++;
                else tab.FocusRequest.Value++;
                return true;

            // 日志
            case ShellCommands.StartLogging when tab is not null:
                if (tab.Kind != TabKind.Terminal) ShowNotice("文件页没有终端日志对象。", isError: true);
                else if (!CanStartLogging(tab)) ShowNotice("当前会话还没有连上，或者已经在记录日志。", isError: true);
                else _ = StartLoggingAsync(tab);
                return true;
            case ShellCommands.StopLogging:
                if (tab?.Kind == TabKind.Terminal && session?.LogFilePath is not null)
                {
                    session.StopLogging();
                    LoggingVersion.Value++;
                    ShowNotice("已停止记录日志");
                }
                else ShowNotice("当前会话没有在记录日志。");
                return true;
            case ShellCommands.OpenLogFile:
                if (tab?.Kind == TabKind.Terminal && session?.LogFilePath is { } currentLog) OpenWithShell(currentLog);
                else ShowNotice("当前会话没有在记录日志。");
                return true;
            case ShellCommands.OpenLogFolder:
                OpenWithShell(session?.LogFilePath is { } logPath ? Path.GetDirectoryName(logPath)! : Paths.Logs);
                return true;
            case ShellCommands.ToggleLogTerminalCode:
                LogIncludeTerminalCode.Value = !LogIncludeTerminalCode.Value;
                Settings.LogIncludeTerminalCode = LogIncludeTerminalCode.Value;
                SaveSettings();
                return true;
            case ShellCommands.ClearScreen when session is not null:
                // 换页字符：命令行程序收到后把提示符重画到屏幕顶端，原来的内容进了回滚区
                session.Send("\x0c");
                return true;
            case ShellCommands.ClearScrollback:
                session?.ClearScrollback();
                return true;
            case ShellCommands.ClearScreenAndScrollback:
                session?.ClearScreenAndScrollback();
                return true;

            // 查看
            case ShellCommands.FocusAddressBar:
                AddressBarVisible.Value = true;
                AddressBarFocusRequest.Value++;
                return true;
            case ShellCommands.FocusSessionManager:
                SessionPanelOpen.Value = true;
                SessionSearchFocusRequest.Value++;
                return true;
            case ShellCommands.AlwaysOnTop:
                AlwaysOnTop.Value = !AlwaysOnTop.Value;
                return true;
            case ShellCommands.FullScreen:
                FullScreen.Value = !FullScreen.Value;
                return true;
            case ShellCommands.ChangeLayout:
                PaneLayout.Value = MultipaneLayout.Next(PaneLayout.Value);
                PaneOrderReversed.Value = false;
                MultipaneFullScreen.Value = false;
                return true;
            case ShellCommands.ChooseLayoutUp:
                PaneLayout.Value = MultipaneLayout.Previous(PaneLayout.Value);
                PaneOrderReversed.Value = false;
                MultipaneFullScreen.Value = false;
                return true;
            case ShellCommands.MultipaneFullScreen:
                MultipaneFullScreen.Value = !MultipaneFullScreen.Value;
                return true;
            case ShellCommands.SimpleLayout:
                ToggleSimpleLayout();
                return true;
            case ShellCommands.IncreaseFontSize:
                ZoomFontSize.Value = Math.Min(MaxFontSize, FontSizeFor(tab) + 1);
                return true;
            case ShellCommands.DecreaseFontSize:
                ZoomFontSize.Value = Math.Max(MinFontSize, FontSizeFor(tab) - 1);
                return true;

            // 滚动
            case ShellCommands.ScrollUp when session is not null:
                Scroll(session, -1);
                return true;
            case ShellCommands.ScrollDown when session is not null:
                Scroll(session, +1);
                return true;
            case ShellCommands.ScrollToTop when session is not null:
                session.ScrollToTop();
                return true;
            case ShellCommands.ScrollToEnd when session is not null:
                session.ScrollToBottom();
                return true;
            case ShellCommands.PageUp when session is not null:
                Scroll(session, -session.Terminal.Rows);
                return true;
            case ShellCommands.PageDown when session is not null:
                Scroll(session, +session.Terminal.Rows);
                return true;

            // 快速命令
            case ShellCommands.QuickCommand:
                RunQuickCommand(argument);
                return true;

            // ZMODEM 文件传输（终端字节流里）
            case ShellCommands.ZmodemReceive:
                if (tab is { Kind: TabKind.Terminal } && session is not null) _ = StartZmodemReceiveAsync(tab, session);
                else ShowNotice("当前没有打开的终端会话。", isError: true);
                return true;
            case ShellCommands.ZmodemSend:
                if (tab is { Kind: TabKind.Terminal } && session is not null) _ = StartZmodemSendAsync(tab, session);
                else ShowNotice("当前没有打开的终端会话。", isError: true);
                return true;

            // 文件页（Xftp）
            case ShellCommands.Refresh when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } refreshState) _ = refreshState.RefreshActiveAsync();
                return true;
            case ShellCommands.FileOpen when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } openState) OpenSelectedFile(openState);
                return true;
            case ShellCommands.FileOpenLocalTab:
                OpenLocalFilesTab();
                return true;
            case ShellCommands.ReturnToTerminal:
                files?.ReturnToTerminal();
                return true;
            case ShellCommands.NavigateBack when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } backState) _ = backState.ActivePane.GoBackAsync();
                return true;
            case ShellCommands.NavigateForward when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } forwardState) _ = forwardState.ActivePane.GoForwardAsync();
                return true;
            case ShellCommands.CopyPath when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } pathState) _ = pathState.CopySelectedPathAsync();
                return true;
            case ShellCommands.CopyFolderPath when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } folderPathState) _ = folderPathState.CopyFolderPathAsync();
                return true;
            case ShellCommands.EditWithNotepad when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } editState) EditSelectedFile(editState);
                return true;
            case ShellCommands.TransferRight when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } rightState) _ = rightState.TransferRightAsync();
                return true;
            case ShellCommands.TransferLeft when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } leftState) _ = leftState.TransferLeftAsync();
                return true;
            case ShellCommands.ToggleTransferQueue when tab is { Kind: TabKind.Files }:
                if (tab.FilesState is { } queueState) queueState.Transfer.Expanded.Value = !queueState.Transfer.Expanded.Value;
                return true;
            case ShellCommands.ChangePermissions:
                if (tab is { Kind: TabKind.Files } && tab.FilesState is { } permissionsState) _ = permissionsState.EditSelectedPermissionsAsync();
                else if (tab is { Kind: TabKind.Files }) { }
                else ShowNotice("当前不是文件页。", isError: true);
                return true;
            case ShellCommands.TransferModeAscii:
                files?.SetTransferMode(FileTransferMode.Ascii);
                return true;
            case ShellCommands.TransferModeBinary:
                files?.SetTransferMode(FileTransferMode.Binary);
                return true;
            case ShellCommands.TransferModeAuto:
                files?.SetTransferMode(FileTransferMode.Auto);
                return true;

            // 工具
            case ShellCommands.OpenTunnels:
                _ = ShowTunnelsAsync();
                return true;
            case ShellCommands.OpenOptions:
                _ = ShowOptionsAsync();
                return true;
            case ShellCommands.OpenKeyMap:
                _ = ShowKeyMapAsync();
                return true;
            case ShellCommands.OpenQuickCommands:
                _ = ShowQuickCommandsAsync();
                return true;
            case ShellCommands.OpenColorSchemes:
                _ = ShowColorSchemesAsync();
                return true;
            case ShellCommands.OpenHighlightSets:
                _ = ShowHighlightSetsAsync();
                return true;
            case ShellCommands.ManageUserKeys:
                _ = ShowUserKeysAsync();
                return true;
            case ShellCommands.ManageHostKeys:
                _ = ShowHostKeysAsync();
                return true;

            // 脚本
            case ShellCommands.RunScript:
                if (!string.IsNullOrWhiteSpace(scriptPath)) StartScript(scriptPath);
                else _ = PickAndRunScriptAsync();
                return true;
            case ShellCommands.ScriptManager:
                _ = ShowScriptsAsync();
                return true;

            // 帮助
            case ShellCommands.OpenHelp:
                ShowHelp();
                return true;
            case ShellCommands.About:
                ShowAbout();
                return true;

            default:
                return false;
        }

        static void Scroll(TerminalSession session, int lines) => session.ScrollLines(lines);
    }

    /// <summary>打开文件列表里当前选中的项：文件夹进入，文件按所在栏用默认程序打开。</summary>
    void OpenSelectedFile(FilesTabState files)
    {
        FilePaneState pane = files.ActivePane;
        if (pane.SelectedEntry is not { } entry)
        {
            ShowNotice("先在文件列表里选中要打开的文件或文件夹。");
            return;
        }
        if (entry.IsDirectory)
        {
            _ = pane.OpenAsync(entry);
            return;
        }
        if (files.ActiveSide.Value == FileSide.Remote) _ = files.OpenRemoteFileAsync(entry);
        else files.OpenLocalFile(entry);
    }

    /// <summary>编辑当前选中的文件：远端用记事本打开临时副本，本地用默认程序打开。</summary>
    void EditSelectedFile(FilesTabState files)
    {
        FilePaneState pane = files.ActivePane;
        if (pane.SelectedEntry is not { } entry || entry.IsDirectory)
        {
            ShowNotice("先在文件列表里选中一个文件。");
            return;
        }
        if (files.ActiveSide.Value == FileSide.Remote) _ = files.OpenForEditAsync(entry);
        else files.OpenLocalFile(entry);
    }

    /// <summary>「选项」对话框：确定后把新设置存下来，并让打开的终端标签按新设置刷新。</summary>
    async Task ShowOptionsAsync()
    {
        var result = await Dialogs.ShowAsync(new OptionsDialog(Settings), CancellationToken.None);
        await ToUi();
        if (result is not null) ApplySettings(result);
    }

    /// <summary>「高亮集」对话框：里面改了就保存；关掉之后把高亮集重新读一遍，打开的终端标签跟着换高亮。</summary>
    async Task ShowHighlightSetsAsync()
    {
        await Dialogs.ShowAsync(new HighlightSetsDialog(), CancellationToken.None);
        await ToUi();
        ReloadHighlightSets();
        SettingsVersion.Update(version => version + 1);
    }

    /// <summary>「配色方案」对话框：里面改了就保存、刷新；关掉之后把配色重新读一遍，打开的终端标签跟着换颜色。</summary>
    async Task ShowColorSchemesAsync()
    {
        await Dialogs.ShowAsync(new ColorSchemesDialog(), CancellationToken.None);
        await ToUi();
        ReloadPalettes();
        SettingsVersion.Update(version => version + 1);
    }

    /// <summary>「用户密钥」对话框：里面直接读密钥目录，导入、生成、删除都立即写进目录。</summary>
    async Task ShowUserKeysAsync()
    {
        await Dialogs.ShowAsync(new UserKeysDialog(), CancellationToken.None);
        await ToUi();
    }

    /// <summary>「主机密钥」对话框：里面改完立即保存主机密钥名单。</summary>
    async Task ShowHostKeysAsync()
    {
        await Dialogs.ShowAsync(new HostKeysDialog(), CancellationToken.None);
        await ToUi();
    }

    /// <summary>「按键映射」对话框：确定后把与默认不同的映射写进设置、保存、重建快捷键表并让菜单立即刷新。</summary>
    async Task ShowKeyMapAsync()
    {
        var overrides = await Dialogs.ShowAsync(new KeyMapDialog(Settings.Shortcuts), CancellationToken.None);
        await ToUi();
        if (overrides is null) return;
        ApplyShortcutOverrides(overrides);
    }

    /// <summary>用新的按键映射替换设置里的映射：保存设置、重建快捷键表（主窗口订阅的事件不变）、刷新菜单上的快捷键文字。</summary>
    public void ApplyShortcutOverrides(IReadOnlyDictionary<string, string> overrides)
    {
        Settings.Shortcuts = new Dictionary<string, string>(overrides, StringComparer.Ordinal);
        SaveSettings();
        Shortcuts.ApplyOverrides(Settings.Shortcuts);
        FileShortcuts.ApplyOverrides(Settings.Shortcuts);
        ShortcutsVersion.Update(version => version + 1);
    }

    /// <summary>「编辑快速命令」对话框：里面点确定就保存到文件，终端底部的快速命令栏随之刷新。</summary>
    async Task ShowQuickCommandsAsync()
    {
        await Dialogs.ShowAsync(new QuickCommandsDialog(QuickCommands.Value), CancellationToken.None);
        await ToUi();
    }

    /// <summary>保存 12 项快速命令（总是写满 12 项）并刷新界面；写文件失败时抛出让调用方提示。</summary>
    public void SaveQuickCommands(IReadOnlyList<QuickCommand> commands)
    {
        var normalized = QuickCommandStore.Normalize(commands);
        QuickCommandsStore.Save(normalized);
        QuickCommands.Value = normalized;
    }

    /// <summary>执行第 <paramref name="number"/> 号快速命令（1..12）：把文字发给当前会话，需要回车时再发一个回车。</summary>
    void RunQuickCommand(int number)
    {
        var session = ActiveTab?.Connection?.Session;
        if (session is null)
        {
            ShowNotice("当前没有打开的会话。");
            return;
        }
        var commands = QuickCommands.Value;
        if (number < 1 || number > commands.Count) return;
        var command = commands[number - 1];
        if (!command.Enabled)
        {
            ShowNotice($"快速命令 {number} 已停用。");
            return;
        }
        if (command.Text.Length == 0)
        {
            ShowNotice($"快速命令 {number} 没有内容。");
            return;
        }
        session.Paste(command.Text);
        if (command.SendEnter) session.Send("\r");
    }

    /// <summary>用新的设置替换当前设置：存进设置文件，并让各处界面（终端字体、配色、鼠标行为）按新设置重建。</summary>
    public void ApplySettings(AppSettings settings)
    {
        Settings = settings;
        LogIncludeTerminalCode.Value = settings.LogIncludeTerminalCode;
        SaveSettings();
        SettingsVersion.Update(version => version + 1);
    }

    // ------------------------------------------------------------ 主密码

    /// <summary>设置主密码（原来没有主密码）：把会话里保存的密码和私钥口令改用主密码加密后写回。</summary>
    public int SetMasterPassword(string password, int iterations = MasterPasswordFile.DefaultIterations)
    {
        if (Protector.HasMasterPassword) throw new InvalidOperationException("已经设置了主密码，请使用「更改主密码」");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("主密码不能是空的", nameof(password));
        MasterPasswordFile file = MasterPasswordFile.Create(password, iterations);
        MasterPasswordProtector next = MasterPasswordProtector.CreateUnlocked(file, password);
        int count = Sessions.ReencryptSecrets(Protector, next);
        Protector.Adopt(file, password);
        ReloadCatalog();
        SyncTabSecrets();
        return count;
    }

    /// <summary>更改主密码（需要旧主密码）：先用旧主密码解出全部会话密码，再用新主密码加密写回。</summary>
    public int ChangeMasterPassword(string oldPassword, string newPassword)
    {
        if (!Protector.HasMasterPassword) throw new InvalidOperationException("还没有设置主密码");
        if (string.IsNullOrEmpty(newPassword)) throw new ArgumentException("新主密码不能是空的", nameof(newPassword));
        if (!Protector.VerifyPassword(oldPassword) || !Protector.Unlock(oldPassword))
            throw new InvalidOperationException("旧主密码不对");
        MasterPasswordFile file = MasterPasswordFile.Create(newPassword);
        MasterPasswordProtector next = MasterPasswordProtector.CreateUnlocked(file, newPassword);
        int count = Sessions.ReencryptSecrets(Protector, next);
        Protector.Adopt(file, newPassword);
        ReloadCatalog();
        SyncTabSecrets();
        return count;
    }

    /// <summary>移除主密码（需要先验证）：会话密码改回用 DPAPI 加密写回，然后删掉主密码文件。</summary>
    public int RemoveMasterPassword(string password)
    {
        if (!Protector.HasMasterPassword) throw new InvalidOperationException("还没有设置主密码");
        if (!Protector.VerifyPassword(password) || !Protector.Unlock(password))
            throw new InvalidOperationException("主密码不对");
        var dpapi = new DpapiSecretProtector();
        int count = Sessions.ReencryptSecrets(Protector, dpapi);
        Protector.ClearMasterPassword();
        ReloadCatalog();
        SyncTabSecrets();
        return count;
    }

    /// <summary>换保护方式以后，把打开着的标签里的会话条目也换成重新加密后的密文（下次保存不会把旧密文写回去）。</summary>
    void SyncTabSecrets()
    {
        foreach (var tab in Tabs.Value)
        {
            var fresh = FindSession(tab.Entry.Id);
            if (fresh is null) continue;
            tab.Entry.Password = fresh.Password;
            tab.Entry.KeyPassphrase = fresh.KeyPassphrase;
        }
    }

    // ------------------------------------------------------------ ZMODEM 文件传输

    static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} 字节",
    };

    void PostZmodemNotice(string text, bool isError = false)
    {
        if (Dispatcher is { } dispatcher) dispatcher.Post(() => ShowNotice(text, isError));
        else ShowNotice(text, isError);
    }

    /// <summary>取消某个标签上正在进行的 ZMODEM 传输。</summary>
    public void CancelZmodem(string tabId)
    {
        if (_zmodemTransfers.TryGetValue(tabId, out var cancellation)) cancellation.Cancel();
    }

    /// <summary>「用 ZMODEM 接收」：等待远端运行 sz 发来文件，保存到「文档\MyShell\Downloads」。</summary>
    async Task StartZmodemReceiveAsync(WorkspaceTab tab, TerminalSession session)
    {
        if (session.Sender is null)
        {
            ShowNotice("当前会话没有连接，不能接收文件。", isError: true);
            return;
        }
        if (_zmodemTransfers.ContainsKey(tab.Id))
        {
            ShowNotice("这个标签已经在进行 ZMODEM 传输。", isError: true);
            return;
        }
        string directory;
        try
        {
            directory = Paths.Downloads;
            Directory.CreateDirectory(directory);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice("下载目录建不出来：" + error.Message, isError: true);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _zmodemTransfers[tab.Id] = cancellation;
        ShowNotice("等待远端发送文件（ZMODEM）……");
        long lastProgress = 0;
        void Progress(ZmodemProgress progress)
        {
            long now = Environment.TickCount64;
            if (now - lastProgress < 200 && progress.BytesDone < progress.TotalBytes) return;
            lastProgress = now;
            string total = progress.TotalBytes > 0 ? FormatBytes(progress.TotalBytes) : "未知大小";
            string percent = progress.TotalBytes > 0 ? $" {progress.BytesDone * 100 / progress.TotalBytes}%" : "";
            PostZmodemNotice($"ZMODEM 接收 {progress.FileName}：{FormatBytes(progress.BytesDone)} / {total}{percent}");
        }
        try
        {
            var result = await ZmodemTerminalTransfer.ReceiveAsync(session, directory, new ZmodemReceiveOptions(), Progress, cancellation.Token);
            await ToUi();
            if (result.Success)
            {
                string names = result.Files.Count > 0 ? string.Join("、", result.Files.Select(Path.GetFileName)) : "";
                ShowNotice(result.Files.Count > 0
                    ? $"ZMODEM 接收完成：{names}，共 {FormatBytes(result.BytesTransferred)}，保存在 {directory}"
                    : "ZMODEM 接收结束：没有收到文件");
            }
            else if (result.Cancelled)
            {
                ShowNotice("ZMODEM 接收已取消", isError: true);
            }
            else
            {
                ShowNotice("ZMODEM 接收失败：" + result.Message, isError: true);
            }
        }
        catch (OperationCanceledException)
        {
            await ToUi();
            ShowNotice("ZMODEM 接收已取消", isError: true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await ToUi();
            ShowNotice("ZMODEM 接收失败：" + error.Message, isError: true);
        }
        finally
        {
            if (_zmodemTransfers.TryGetValue(tab.Id, out var current) && current == cancellation) _zmodemTransfers.Remove(tab.Id);
            cancellation.Dispose();
        }
    }

    /// <summary>「用 ZMODEM 发送」：先选本地文件，再让远端运行 rz 接收。</summary>
    async Task StartZmodemSendAsync(WorkspaceTab tab, TerminalSession session)
    {
        if (session.Sender is null)
        {
            ShowNotice("当前会话没有连接，不能发送文件。", isError: true);
            return;
        }
        if (_zmodemTransfers.ContainsKey(tab.Id))
        {
            ShowNotice("这个标签已经在进行 ZMODEM 传输。", isError: true);
            return;
        }
        var picked = await Platform.Files.PickFilesAsync(new AwAUI.Platform.FilePickerOptions { Title = "用 ZMODEM 发送文件" }, CancellationToken.None);
        await ToUi();
        if (picked.Status != AwAUI.Platform.PickerStatus.Ok || picked.Value is null) return;
        string[] files = picked.Value.Select(file => file.Path).Where(path => path.Length > 0).ToArray();
        if (files.Length == 0) return;
        // 选文件期间连接可能断了，也可能别的操作已经开始了传输
        if (session.Sender is null)
        {
            ShowNotice("当前会话没有连接，不能发送文件。", isError: true);
            return;
        }
        if (_zmodemTransfers.ContainsKey(tab.Id))
        {
            ShowNotice("这个标签已经在进行 ZMODEM 传输。", isError: true);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _zmodemTransfers[tab.Id] = cancellation;
        ShowNotice("准备发送文件（ZMODEM）……");
        long lastProgress = 0;
        void Progress(ZmodemProgress progress)
        {
            long now = Environment.TickCount64;
            if (now - lastProgress < 200 && progress.BytesDone < progress.TotalBytes) return;
            lastProgress = now;
            string total = progress.TotalBytes > 0 ? FormatBytes(progress.TotalBytes) : "未知大小";
            string percent = progress.TotalBytes > 0 ? $" {progress.BytesDone * 100 / progress.TotalBytes}%" : "";
            PostZmodemNotice($"ZMODEM 发送 {progress.FileName}：{FormatBytes(progress.BytesDone)} / {total}{percent}");
        }
        try
        {
            var result = await ZmodemTerminalTransfer.SendAsync(session, files, new ZmodemSendOptions(), Progress, cancellation.Token);
            await ToUi();
            if (result.Success)
            {
                string names = result.Files.Count > 0 ? string.Join("、", result.Files.Select(Path.GetFileName)) : "";
                ShowNotice(result.Files.Count > 0
                    ? $"ZMODEM 发送完成：{names}，共 {FormatBytes(result.BytesTransferred)}"
                    : "ZMODEM 发送结束");
            }
            else if (result.Cancelled)
            {
                ShowNotice("ZMODEM 发送已取消", isError: true);
            }
            else
            {
                ShowNotice("ZMODEM 发送失败：" + result.Message, isError: true);
            }
        }
        catch (OperationCanceledException)
        {
            await ToUi();
            ShowNotice("ZMODEM 发送已取消", isError: true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await ToUi();
            ShowNotice("ZMODEM 发送失败：" + error.Message, isError: true);
        }
        finally
        {
            if (_zmodemTransfers.TryGetValue(tab.Id, out var current) && current == cancellation) _zmodemTransfers.Remove(tab.Id);
            cancellation.Dispose();
        }
    }

    // ------------------------------------------------------------ 日志

    /// <summary>「开始日志记录」：先让用户选日志文件放哪，然后开始把远端输出写进去。</summary>
    async Task StartLoggingAsync(WorkspaceTab tab)
    {
        if (tab.Connection?.Session is not { } session) return;
        var entry = tab.Entry;
        string suggested = LogPaths.Resolve(entry.Logging.FilePath, entry, Paths, DateTime.Now);
        var picked = await Platform.Files.PickSaveFileAsync(new AwAUI.Platform.FilePickerOptions
        {
            Title = "开始日志记录",
            SuggestedFileName = Path.GetFileName(suggested),
            DefaultExtension = "log",
        }, CancellationToken.None);
        await ToUi();
        if (picked.Status != AwAUI.Platform.PickerStatus.Ok || picked.Value is null || picked.Value.Path.Length == 0) return;
        string path = picked.Value.Path;
        try
        {
            // 用户挑好的文件：接着往后写，免得把已有内容盖掉
            session.StartLogging(path, append: true, includeTerminalCode: Settings.LogIncludeTerminalCode, withTimestamps: entry.Logging.WithTimestamps);
            LoggingVersion.Value++;
            ShowNotice("开始记录日志：" + Path.GetFileName(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice("日志文件打不开：" + error.Message, isError: true);
        }
    }

    /// <summary>用系统默认的程序打开文件或文件夹。</summary>
    public void OpenWithShell(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ShowNotice("打不开：" + error.Message, isError: true);
        }
    }

    // ------------------------------------------------------------ 线程

    /// <summary>回到界面线程上再继续（写在 await 后面）。等待之后还要改会话库、标签、提示的，先回到界面线程。</summary>
    public UiSwitcher ToUi() => new(Dispatcher);

    // ------------------------------------------------------------ 剪贴板

    public async Task CopyAsync(string text)
    {
        if (text.Length == 0) return;
        bool set = await Platform.Clipboard.SetTextAsync(text);
        await ToUi();
        if (!set) ShowNotice("复制失败：剪贴板正被别的程序占用", isError: true);
    }

    /// <summary>把剪贴板里的文字（或给定的一段文字）粘贴到终端。</summary>
    public async Task PasteAsync(TerminalSession session, string? text = null)
    {
        text ??= await Platform.Clipboard.GetTextAsync();
        // 发送不碰界面；回到界面线程只是为了让调用方之后的状态读写不出错
        await ToUi();
        PasteText(session, text);
    }

    static void PasteText(TerminalSession session, string? text)
    {
        if (!string.IsNullOrEmpty(text)) session.Paste(text);
    }

    // ------------------------------------------------------------ 提示与右键菜单

    public void ShowNotice(string text, bool isError = false)
    {
        NoticeIsError.Value = isError;
        Notice.Value = text;
        _noticeTimer?.Dispose();
        _noticeTimer = new Timer(_ => Notice.Value = null, null, TimeSpan.FromSeconds(isError ? 12 : 6), Timeout.InfiniteTimeSpan);
    }

    public void HideContextMenu() => ContextMenu.Value = null;

    public void ShowContextMenu(double x, double y, IReadOnlyList<ContextMenuItem> items)
    {
        if (items.Count == 0) return;
        ContextMenu.Value = new ContextMenuModel(items, x, y);
    }

    /// <summary>在工具栏按钮下面弹出下拉菜单或字体面板。</summary>
    public void ShowToolPopup(ToolPopupKind kind, double x, double y, IReadOnlyList<DropdownItem>? items = null) =>
        ToolPopup.Value = new ToolPopupModel(kind, x, y, items);

    /// <summary>打开菜单栏某个顶级菜单的下拉（<paramref name="tops"/> 是菜单栏上全部顶级菜单与它们的位置）。</summary>
    public void ShowMainMenu(IReadOnlyList<MainMenuTop> tops, int index)
    {
        if (index < 0 || index >= tops.Count) return;
        var top = tops[index];
        ToolPopup.Value = new ToolPopupModel(ToolPopupKind.MainMenu, top.X, top.Y, top.Items, tops, index);
    }

    /// <summary>菜单栏下拉打开时用左右方向键切到相邻的顶级菜单。</summary>
    public void SwitchMainMenu(int step)
    {
        if (ToolPopup.Peek() is not { Kind: ToolPopupKind.MainMenu, Tops: { Count: > 0 } tops } popup) return;
        int next = ((popup.ActiveTop + step) % tops.Count + tops.Count) % tops.Count;
        var top = tops[next];
        ToolPopup.Value = popup with { ActiveTop = next, X = top.X, Y = top.Y, Items = top.Items };
    }

    public void HideToolPopup() => ToolPopup.Value = null;

    /// <summary>
    /// Xshell 的「新选项卡组」方向：右、底部、顶、左。把内容区分成两栏（右/左）或两行（底部/顶），
    /// 并在新方向的窗格里打开一个可工作的新标签，获得焦点。
    /// </summary>
    public void NewTabGroup(int direction)
    {
        MultipaneFullScreen.Value = false;
        // 右 / 底部：新标签（活动标签）放在第二个窗格；顶 / 左：新标签放在第一个窗格
        PaneOrderReversed.Value = direction is 0 or 1;
        PaneLayout.Value = direction is 0 or 3 ? LayoutMode.TwoColumns : LayoutMode.TwoRows;
        var active = ActiveTab;
        if (active is null) OpenLocalTerminal();
        else if (active.Kind == TabKind.Rdp) OpenLocalTerminal();
        else OpenTerminalForCurrent();
        if (Tabs.Value.Count > 0) ActiveIndex.Value = Tabs.Value.Count - 1;
    }

    /// <summary>只调整已有标签的分屏排列（Xshell 的「排列」菜单）：垂直排列、水平排列、瓷砖排序、合并所有选项卡组。</summary>
    public void ArrangeTabs(int mode)
    {
        MultipaneFullScreen.Value = false;
        PaneOrderReversed.Value = false;
        PaneLayout.Value = mode switch
        {
            0 => LayoutMode.TwoColumns,
            1 => LayoutMode.TwoRows,
            2 => LayoutMode.FourGrid,
            _ => LayoutMode.Single,
        };
    }

    /// <summary>兼容旧调用：按方向切换分屏布局（不新建选项卡组）。</summary>
    public void SplitLayout(int direction)
    {
        MultipaneFullScreen.Value = false;
        PaneOrderReversed.Value = direction is 2 or 3;
        PaneLayout.Value = direction is 0 or 3 ? LayoutMode.TwoColumns : LayoutMode.TwoRows;
    }

    /// <summary>切换撰写栏（查看 → 撰写 → 撰写栏）：关掉后焦点回到终端。</summary>
    public void SetComposeBarVisible(bool visible)
    {
        if (ComposeBarVisible.Value == visible) return;
        ComposeBarVisible.Value = visible;
        var tab = ActiveTab;
        if (tab is not { Kind: TabKind.Terminal }) return;
        if (visible) tab.ComposeRequest.Value++;
        else tab.FocusRequest.Value++;
    }

    // ------------------------------------------------------------ 对话框

    /// <summary>
    /// 会话属性对话框：编辑 <paramref name="entry"/>，或者新建一个放在 <paramref name="folder"/> 里的会话。
    /// 用户点了确定并且写进了会话库，结果才是改好的条目；取消或没存上时为空。
    /// </summary>
    public Task<SessionEntry?> ShowSessionProperties(SessionEntry? entry, string? folder = null) =>
        ShowPropertiesAsync(new SessionPropertiesDialog(entry, folder));

    /// <summary>打开一个已经备好的会话属性对话框（例如先改好表单里的副本再给人看）。</summary>
    public Task<SessionEntry?> ShowSessionProperties(SessionPropertiesDialog dialog) => ShowPropertiesAsync(dialog);

    async Task<SessionEntry?> ShowPropertiesAsync(SessionPropertiesDialog dialog)
    {
        var result = await Dialogs.ShowAsync(dialog, CancellationToken.None);
        await ToUi();
        if (result is not { } entry) return null;
        // 表单里编辑的是副本，副本带着新的编号：编辑已有的会话时要换回原来的编号，才会写回原来的会话文件，
        // 已经打开的标签也才认得出这是同一个会话。会话也不能拿自己当跳板机。
        if (dialog.EditedId is { } id) entry.Id = id;
        entry.JumpSessionIds.RemoveAll(jump => jump == entry.Id);
        try
        {
            SaveSession(entry);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowNotice("会话没有保存上：" + error.Message, isError: true);
            return null;
        }
        return entry;
    }

    const string UnknownKeyWarning = "警告！该服务器的主机密钥未知。请与系统管理员核对下面的主机密钥。";
    const string ChangedKeyWarning = "警告！这台服务器出示的主机密钥和以前记录的不一样。\n可能是服务器重装或更换了密钥，也可能是有人正在冒充这台服务器。请向系统管理员确认后再接受。";

    Task<bool> AskUnknownKeyAsync(HostKeyInfo key, CancellationToken cancellationToken) =>
        AskHostKeyAsync(new HostKeyDialog { Title = "SSH 安全警告", Description = UnknownKeyWarning, Key = key, Changed = false }, cancellationToken);

    Task<bool> AskChangedKeyAsync(HostKeyInfo key, CancellationToken cancellationToken) =>
        AskHostKeyAsync(new HostKeyDialog { Title = "SSH 安全警告", Description = ChangedKeyWarning, Key = key, Changed = true }, cancellationToken);

    async Task<bool> AskHostKeyAsync(HostKeyDialog dialog, CancellationToken cancellationToken)
    {
        var choice = await Dialogs.ShowAsync(dialog, cancellationToken).ConfigureAwait(false);
        if (choice == HostKeyChoice.AcceptOnce)
        {
            // 名单在处理器回答「信任」后会自动记下这把密钥；只接受一次的把它撤掉
            HostKeys.Forget(dialog.Key.Host, dialog.Key.Port);
        }
        return choice != HostKeyChoice.Reject;
    }

    // ------------------------------------------------------------ 保存

    public void SaveSettings()
    {
        try { Settings.Save(Paths.Settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice("设置没有保存上：" + error.Message, isError: true);
        }
    }

    /// <summary>记住窗口现在的样子，下次启动时恢复。</summary>
    public void SaveLayout(Window window)
    {
        var size = window.ClientSize;
        Layout = new WindowLayout
        {
            Width = (int)Math.Round(size.Width),
            Height = (int)Math.Round(size.Height),
            Maximized = window.IsMaximized,
            // 最大化时的位置没有意义
            Left = window.IsMaximized ? Layout.Left : (int)Math.Round(window.Position.X),
            Top = window.IsMaximized ? Layout.Top : (int)Math.Round(window.Position.Y),
            SessionPanelOpen = SimpleLayout.Value ? _simpleSavedSessionPanel : SessionPanelOpen.Value,
            SessionPanelWidth = SessionPanelWidth.Value,
            MenuBarVisible = SimpleLayout.Value ? _simpleSavedMenuBar : MenuBarVisible.Value,
        };
        try { Layout.Save(Paths.WindowLayout); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 一个标签专用的提问器：用户在密码框里勾了「记住密码」时，把密码加密后写回这个标签对应的会话条目。
    /// 跳板机的密码不保存（那是另一个会话的凭据）；快速连接的条目不在会话库里，也不保存。
    /// </summary>
    sealed class TabPrompter(WorkspaceStore owner, Func<SessionEntry> currentEntry) : IAuthenticationPrompter
    {
        public async Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken)
        {
            var request = new PasswordDialog { Title = "SSH 密码", Host = host, UserName = userName, Reason = reason };
            var answer = await owner.Dialogs.ShowAsync(request, cancellationToken).ConfigureAwait(false);
            var entry = currentEntry();
            if (answer is { Remember: true, Password.Length: > 0 } && entry.Host == host && entry.UserName == userName &&
                owner.FindSession(entry.Id) is not null)
            {
                entry.Password = owner.Protector.Protect(answer.Password);
                try { owner.SaveSession(entry); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    owner.ShowNotice("密码没有保存上：" + error.Message, isError: true);
                }
            }
            return answer?.Password;
        }

        public Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken) =>
            owner.Dialogs.AnswerAsync(instruction, questions, cancellationToken);
    }
}
