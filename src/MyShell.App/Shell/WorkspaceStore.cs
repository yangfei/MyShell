using AwAUI.Threading;
using PlatformServices = AwAUI.Platform.PlatformServices;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.Core.Config;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;

namespace MyShell.App.Shell;

/// <summary>右键菜单的一项。<see cref="Action"/> 为空且 <see cref="Header"/> 为空的是分隔线。</summary>
public sealed record ContextMenuItem(string Header, Action? Action = null, string? Gesture = null, bool? IsChecked = null)
{
    public static readonly ContextMenuItem Separator = new("");

    public bool IsSeparator => Action is null && Header.Length == 0;
}

/// <summary>一个正要显示的右键菜单：菜单项，以及位置（窗口客户区坐标，逻辑像素）。</summary>
public sealed record ContextMenuModel(IReadOnlyList<ContextMenuItem> Items, double X, double Y);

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
    Timer? _noticeTimer;

    public WorkspaceStore(AppPaths paths)
    {
        Paths = paths;
        try { paths.EnsureDirectories(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Settings = AppSettings.Load(paths.Settings);
        Layout = WindowLayout.Load(paths.WindowLayout);
        Sessions = new SessionStore(paths.Sessions);
        Palettes = new PaletteStore(paths.ColorSchemes);
        Protector = new DpapiSecretProtector();
        HostKeys = new HostKeyStore(paths.KnownHosts)
        {
            UnknownKeyHandler = AskUnknownKeyAsync,
            ChangedKeyHandler = AskChangedKeyAsync,
        };
        Shortcuts = new ShortcutMap(ShellCommands.XshellDefaults);
        ReloadPalettes();
        Catalog.Value = Sessions.Load();
        MenuBarVisible.Value = Layout.MenuBarVisible;
        SessionPanelOpen.Value = Layout.SessionPanelOpen;
        SessionPanelWidth.Value = Math.Clamp(Layout.SessionPanelWidth, MinPanelWidth, MaxPanelWidth);
    }

    public AppPaths Paths { get; }
    public AppSettings Settings { get; private set; }
    public WindowLayout Layout { get; private set; }
    public SessionStore Sessions { get; }
    public PaletteStore Palettes { get; }
    public ISecretProtector Protector { get; }
    public HostKeyStore HostKeys { get; }
    public DialogService Dialogs { get; } = new();
    public ShortcutMap Shortcuts { get; }

    /// <summary>平台服务（剪贴板、文件选择器……）。</summary>
    public PlatformServices Platform => Application.Current?.Platform ?? PlatformServices.Detached;

    /// <summary>界面线程的调度器。主窗口挂载时交给工作区：对话框、剪贴板这些等待结束之后靠它回到界面线程。</summary>
    public IDispatcher? Dispatcher { get; set; }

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
    public State<bool> SessionPanelOpen { get; } = new(true);
    public State<double> SessionPanelWidth { get; } = new(260);
    public State<bool> AlwaysOnTop { get; } = new(false);
    public State<bool> FullScreen { get; } = new(false);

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

    /// <summary>窗口底部的提示条；为空时不显示。</summary>
    public State<string?> Notice { get; } = new((string?)null);
    public State<bool> NoticeIsError { get; } = new(false);

    /// <summary>正要显示的右键菜单；为空时不显示。</summary>
    public State<ContextMenuModel?> ContextMenu { get; } = new((ContextMenuModel?)null);

    /// <summary>执行了一个操作（菜单、快捷键、按钮共用）。</summary>
    public event Action<string, int>? CommandRun;

    /// <summary>用户要求退出程序（文件 → 退出）。主窗口据此关窗口。</summary>
    public event Action? ExitRequested;

    /// <summary>当前标签；没有标签时为空。</summary>
    public WorkspaceTab? ActiveTab => Tabs.Value.ElementAtOrDefault(ActiveIndex.Value);

    public WorkspaceTab? FindTab(string id) => Tabs.Value.FirstOrDefault(tab => tab.Id == id);

    /// <summary>这个会话是否有标签正在连接或已经连着。</summary>
    public bool IsRunning(SessionEntry entry) => Tabs.Value.Any(tab =>
        tab.Entry.Id == entry.Id && tab.State.Value is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting);

    /// <summary>正在连接或已经连着的标签数。</summary>
    public int ActiveSessionCount => Tabs.Value.Count(tab =>
        tab.State.Value is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting);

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

    /// <summary>当前标签该用的字号：临时改过的优先，其次会话设置，再次全局设置。</summary>
    public double FontSizeFor(WorkspaceTab? tab)
    {
        if (ZoomFontSize.Value is { } zoom) return zoom;
        return (tab?.Entry.Terminal ?? Settings.Terminal).ResolvedWith(Settings.Terminal).FontSize ?? DefaultFontSize;
    }

    /// <summary>会话属性对话框里选配色用的列表。</summary>
    public IReadOnlyList<TerminalPalette> PalettesList => _palettes;

    public SessionEntry? FindSession(string? id) => id is null ? null : Catalog.Value.Sessions.FirstOrDefault(s => s.Id == id);

    public void SaveSession(SessionEntry entry)
    {
        Sessions.Save(entry);
        ReloadCatalog();
        // 已经打开的标签换成新的条目：标题、状态栏、字体跟着变；正在跑的连接不受影响，下次连接才用新设置
        foreach (var tab in Tabs.Value.Where(t => t.Entry.Id == entry.Id))
        {
            tab.Entry = entry;
            tab.SessionName.Value = entry.Name;
        }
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

    /// <summary>为一个会话条目打开标签。同一个会话可以开多个标签。</summary>
    public WorkspaceTab OpenSession(SessionEntry entry)
    {
        WorkspaceTab? tab = null;
        // 提问器要拿到标签现在用的条目（属性对话框保存后会换成新的对象）
        var connection = new TerminalConnection(entry, FindSession, Protector, HostKeys, new TabPrompter(this, () => tab?.Entry ?? entry));
        tab = WorkspaceTab.Terminal(entry, connection);
        connection.Changed += _ => OnConnectionChanged(tab, connection);
        Tabs.Update(tabs => [.. tabs, tab]);
        ActiveIndex.Value = Tabs.Value.Count - 1;
        return tab;
    }

    /// <summary>切换到某个标签。</summary>
    public void Activate(string tabId)
    {
        int index = Tabs.Value.ToList().FindIndex(t => t.Id == tabId);
        if (index >= 0) ActiveIndex.Value = index;
    }

    public void CloseTab(string tabId) => CloseTabs(Tabs.Value.Where(t => t.Id == tabId));

    public void CloseOtherTabs(string keepId) => CloseTabs(Tabs.Value.Where(t => t.Id != keepId));

    public void CloseTabsToRight(string tabId)
    {
        var tabs = Tabs.Value;
        int index = tabs.ToList().FindIndex(t => t.Id == tabId);
        if (index >= 0) CloseTabs(tabs.Skip(index + 1));
    }

    /// <summary>关掉一批标签。当前标签被关了就切到它右边最近的一个，没有就左边。</summary>
    void CloseTabs(IEnumerable<WorkspaceTab> closing)
    {
        var tabs = Tabs.Value;
        var set = closing.ToHashSet();
        if (set.Count == 0) return;
        var remaining = tabs.Where(t => !set.Contains(t)).ToList();
        foreach (var tab in set) tab.Connection?.Dispose();
        // 原来排在当前标签前面、这次被关掉的有几个，当前位置就往前挪几个
        int current = Math.Max(ActiveIndex.Value, 0);
        int active = current - tabs.Take(current).Count(set.Contains);
        Tabs.Value = remaining;
        ActiveIndex.Value = remaining.Count == 0 ? -1 : Math.Clamp(active, 0, remaining.Count - 1);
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

    /// <summary>断开或失败之后重新连接；正在连接或正在自动重连时不重复。</summary>
    public void Reconnect(WorkspaceTab tab)
    {
        tab.DisconnectedByUser = false;
        tab.Connection?.Reconnect();
    }

    public void Disconnect(WorkspaceTab tab)
    {
        tab.DisconnectedByUser = true;
        tab.Connection?.Disconnect();
    }

    /// <summary>用同一个会话再开一个标签并连接。</summary>
    public void Duplicate(WorkspaceTab tab) => OpenSession(tab.Entry);

    /// <summary>拖分隔条。<paramref name="width"/> 是面板的新宽度（逻辑像素）。</summary>
    public void ResizeSessionPanel(double width)
    {
        SessionPanelWidth.Value = Math.Clamp(width, MinPanelWidth, MaxPanelWidth);
        if (width > MaxPanelWidth + CollapseThreshold) SessionPanelOpen.Value = false;
    }

    void OnConnectionChanged(WorkspaceTab tab, TerminalConnection connection)
    {
        tab.State.Value = connection.State;
        tab.Message.Value = connection.Message;
        if (connection.State == ConnectionState.Connected) tab.HasEverConnected = true;
        tab.ServerVersion.Value = connection.State == ConnectionState.Connected ? connection.Connection?.ServerVersion : null;
    }

    /// <summary>从地址栏连一个没有存进会话库的目标。</summary>
    public async Task ConnectAddressAsync(string text)
    {
        if (!AddressTarget.TryParse(text, out var target))
        {
            ShowNotice("地址的写法是「用户名@主机:端口」，例如 root@192.168.1.10:22", isError: true);
            return;
        }
        string? user = target.UserName;
        if (string.IsNullOrEmpty(user))
        {
            user = await Dialogs.ShowAsync(new InputDialog
            {
                Title = "SSH 用户名",
                Label = "用户名(U):",
                Watermark = "root",
                Description = $"登录 {target.Host} 用的用户名。",
            }, CancellationToken.None);
            await ToUi();
            if (string.IsNullOrWhiteSpace(user)) return;
        }
        OpenSession(new SessionEntry
        {
            Name = $"{user}@{target.Host}",
            Host = target.Host,
            Port = target.Port,
            UserName = user,
        });
    }

    // ------------------------------------------------------------ 操作

    /// <summary>触发一条快捷键；没有实现的操作在提示条里说明。</summary>
    public void RunShortcut(Shortcut shortcut)
    {
        if (RunCommand(shortcut.Id, shortcut.Argument)) return;
        ShowNotice($"「{shortcut.Title}」还没有做");
    }

    /// <summary>执行一个操作。返回 false 表示这个操作还没有实现。</summary>
    public bool RunCommand(string id, int argument = 0)
    {
        CommandRun?.Invoke(id, argument);
        var tab = ActiveTab;
        var session = tab?.Connection?.Session;
        switch (id)
        {
            // 会话与标签
            case ShellCommands.NewSession:
                ShowSessionProperties(null, SelectedFolder.Value);
                return true;
            case ShellCommands.OpenSession:
            case ShellCommands.OpenNewTab:
            case ShellCommands.NewTerminal:
                SessionPanelOpen.Value = true;
                SessionSearchFocusRequest.Value++;
                return true;
            case ShellCommands.ImportSessions:
                ShowImportWizard();
                return true;
            case ShellCommands.ExitApp:
                ExitRequested?.Invoke();
                return true;
            case ShellCommands.SessionProperties when tab is not null:
                ShowSessionProperties(tab.Orphaned ? null : tab.Entry, tab.Orphaned ? tab.Entry.Folder : null);
                return true;
            case ShellCommands.FocusSessionTab when tab is not null:
                tab.FocusRequest.Value++;
                return true;
            case ShellCommands.Disconnect when tab is not null:
                Disconnect(tab);
                return true;
            case ShellCommands.Reconnect when tab is not null:
                Reconnect(tab);
                return true;
            case ShellCommands.DuplicateSession when tab is not null:
                Duplicate(tab);
                return true;
            case ShellCommands.CloseTab when tab is not null:
                CloseTab(tab.Id);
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

            // 编辑
            case ShellCommands.SelectAll when session is not null:
                session.SelectAll();
                return true;
            case ShellCommands.Copy when session is not null:
                _ = CopyAsync(session.SelectedText);
                return true;
            case ShellCommands.Paste when session is not null:
                _ = PasteAsync(session);
                return true;
            case ShellCommands.PasteSelection when session is not null:
                PasteText(session, session.SelectedText);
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

            default:
                return false;
        }

        static void Scroll(TerminalSession session, int lines) => session.ScrollLines(lines);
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
            SessionPanelOpen = SessionPanelOpen.Value,
            SessionPanelWidth = SessionPanelWidth.Value,
            MenuBarVisible = MenuBarVisible.Value,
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
