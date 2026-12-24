using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.App.Sessions;
using MyShell.App.Terminals;
using MyShell.App.Testing;
using MyShell.App.Tunnels;

namespace MyShell.App.Shell;

/// <summary>
/// 主窗口：菜单栏、工具栏、地址栏、标签栏，下面是「会话管理器 | 当前标签的内容」，最底下是提示条和状态栏。
/// 对话框和右键菜单盖在这一切之上。
/// <para>这个组件的 Build 只读很少几个状态（面板开没开、当前是哪个标签）；
/// 标题、连接状态、光标位置这些变得勤的状态都由各个小部件自己去读，变了只重建它们自己。</para>
/// </summary>
public sealed partial class MainWindow : Component
{
    public WorkspaceStore Workspace { get; set; } = null!;

    readonly Action<PointerEvent> _resizerDown;
    readonly Action<PointerEvent> _resizerMove;
    readonly Action<PointerEvent> _resizerUp;
    IDisposable? _windowSync;
    Element? _resizer;
    TrayController? _tray;

    /// <summary>系统托盘图标；平台不支持或者创建失败时为空。</summary>
    public TrayController? Tray => _tray;

    public MainWindow()
    {
        _resizerDown = OnResizerDown;
        _resizerMove = OnResizerMove;
        _resizerUp = OnResizerUp;
    }

    /// <summary>手写组件自带全局样式：第一次挂载时登记到当前界面根。</summary>
    protected override string? GlobalStyleSheet => ShellStyles.Css;

    protected override Node Build()
    {
        var workspace = Workspace;
        bool panelOpen = workspace.SessionPanelOpen.Value;
        var activeTab = workspace.ActiveTab;
        LayoutMode layoutMode = workspace.PaneLayout.Value;
        bool multipaneFullScreen = workspace.MultipaneFullScreen.Value;
        var tabs = workspace.Tabs.Value;
        int activeIndex = workspace.ActiveIndex.Value;

        // 换了当前标签之后把键盘焦点放进它的终端（与 Xshell 一样：切过去就能直接打字）
        UseEffect(() =>
        {
            var target = activeTab;
            Root?.RequestAfterLayout(() =>
            {
                if (target is not null) target.FocusRequest.Value++;
            });
            return null;
        }, activeTab?.Id);

        var window = new Div { Class = "sh-window" };
        window.Children.Add(new MenuBar());
        window.Children.Add(new ToolBar());
        window.Children.Add(new AddressBar());
        window.Children.Add(new LinkBar());
        // 顶部查找栏（终端 / 文件共用；简洁布局模式下也保留，方便随时退出查找）
        window.Children.Add(new FindBar());
        window.Children.Add(new TabBar());

        var body = new Div { Class = "sh-body" };
        if (panelOpen)
        {
            body.Children.Add(new SessionPanel());
            body.Children.Add(new Div
            {
                Class = "sh-panel-resizer",
                Role = Role.Separator,
                AriaLabel = "调整会话管理器的宽度",
                OnPointerDown = _resizerDown,
                OnPointerMove = _resizerMove,
                OnPointerUp = _resizerUp,
                OnPointerCancel = _resizerUp,
            });
        }
        var content = new Div { Class = "sh-content" };
        if (activeTab is null)
        {
            content.Children.Add(new Welcome());
        }
        else if (layoutMode == LayoutMode.Single || multipaneFullScreen)
        {
            // 单窗格（或多窗格全屏）保持和以前一样的结构：内容区里直接放当前标签的内容（终端或文件浏览器）
            content.Children.Add(TabContent(activeTab));
        }
        else
        {
            var grid = new Div
            {
                Class = layoutMode switch
                {
                    LayoutMode.TwoColumns => "sh-panes is-two-columns",
                    LayoutMode.TwoRows => "sh-panes is-two-rows",
                    _ => "sh-panes is-four-grid",
                },
            };
            IReadOnlyList<int?> allocation = MultipaneLayout.Allocate(layoutMode, tabs.Count, activeIndex);
            // 「顶」「左」新选项卡组：当前标签所在的窗格放到后面，另一组在前面
            if (workspace.PaneOrderReversed.Value && layoutMode is LayoutMode.TwoColumns or LayoutMode.TwoRows)
                allocation = allocation.Reverse().ToList();
            for (int paneIndex = 0; paneIndex < allocation.Count; paneIndex++)
            {
                int? tabIndex = allocation[paneIndex];
                var pane = new Div { Key = "pane:" + paneIndex, Class = Cx("sh-pane", ("is-active", tabIndex == activeIndex)) };
                if (tabIndex is { } index && index >= 0 && index < tabs.Count)
                {
                    WorkspaceTab paneTab = tabs[index];
                    bool isActive = index == activeIndex;
                    // 点一下窗格就把那个窗格里的标签切成当前标签
                    pane.OnPointerDownCapture = _ => { if (!isActive) workspace.Activate(paneTab.Id); };
                    pane.Children.Add(TabContent(paneTab));
                }
                else
                {
                    pane.Children.Add(new Div { Class = "sh-pane-empty", Children = { new Text("空窗格") } });
                }
                grid.Children.Add(pane);
            }
            content.Children.Add(grid);
        }
        body.Children.Add(content);
        if (workspace.TunnelPaneOpen.Value) body.Children.Add(new TunnelPane());
        window.Children.Add(body);
        window.Children.Add(new NoticeBar());
        window.Children.Add(new StatusBar());

        // 快捷键不挂在这棵树上，而是挂在界面根的按键预览事件上（见 OnPreviewKey）：没有焦点元素时按键也收得到
        var shell = new Div { Style = "width: 100%; height: 100%;", TabIndex = 0 };
        shell.Children.Add(window);
        shell.Children.Add(new DialogLayer());
        shell.Children.Add(new ContextMenuLayer());
        shell.Children.Add(new ToolPopupLayer());
        return Provide(workspace, shell);
    }

    /// <summary>按标签的种类给出内容区组件：终端标签是终端，文件标签是双栏文件浏览器，RDP 标签显示状态与操作按钮。</summary>
    static Node TabContent(WorkspaceTab tab) => tab.Kind switch
    {
        TabKind.Files => new FileTab { Key = tab.Id, Tab = tab },
        TabKind.Rdp => new RdpTab { Key = tab.Id, Tab = tab },
        _ => new TerminalTab { Key = tab.Id, Tab = tab },
    };

    protected override void OnMount()
    {
        base.OnMount();
        var workspace = Workspace;
        if (HostWindow is { } window)
        {
            // 经典浅色外观：窗口边框也固定成浅色，不跟着系统变深色
            window.Theme = WindowTheme.Light;
            // 置顶、全屏、窗口标题跟着状态走
            _windowSync = Reactive.Effect(() =>
            {
                window.Topmost = workspace.AlwaysOnTop.Value;
                if (workspace.FullScreen.Value) window.WindowState = WindowState.FullScreen;
                else if (window.WindowState == WindowState.FullScreen) window.WindowState = WindowState.Normal;
                var tab = workspace.ActiveTab;
                window.Title = tab is null ? "MyShell" : $"{tab.Title.Value} - MyShell";
            });
            window.ClosingRequested += OnClosingRequested;
            window.StateChanged += OnWindowStateChanged;
            window.Closed += OnWindowClosed;
            // 托盘图标创建失败（例如没有桌面环境）时为空，主窗口照常工作
            _tray = TrayController.TryCreate(window.Platform, () => RunOnUi(ShowMainWindowFromTray), () => RunOnUi(() => _ = ExitFromTrayAsync()));
        }
        // 主窗口的系统句柄：远程桌面的子窗口要挂在它下面（拿不到时远程桌面退回独立窗口）
        IntPtr windowHandle = HostWindow?.TryGetPlatformHandle() is { IsValid: true } platform ? platform.Handle : IntPtr.Zero;
        if (windowHandle != IntPtr.Zero)
        {
            // 标题栏和任务栏的图标：用图标文件里尺寸正好的位图，不缩放
            AppIcons.ApplyToWindow(windowHandle);
            // 托盘图标按标题栏小图标的尺寸取
            if (_tray is not null && AppIcons.Decode(AppIcons.IconSize(windowHandle, small: true)) is { } trayIcon) _tray.Icon.Icon = trayIcon;
        }
        workspace.Shortcuts.Triggered += OnShortcut;
        workspace.FileShortcuts.Triggered += OnShortcut;
        workspace.ExitRequested += OnExitRequested;
        var root = Root!;
        // 对话框、剪贴板这些等待结束之后，工作区靠这个调度器回到界面线程
        workspace.Dispatcher = root.Host?.Dispatcher;
        // 远程桌面的子窗口要挂在这个主窗口下面
        workspace.MainWindowHandle = windowHandle;
        // 单实例：主窗口挂好后如果启动期间收到了「激活已有窗口」的请求，现在补上
        Program.MainWindowMounted(root.Host?.Dispatcher);
        root.Input.PreviewKeyDown += OnPreviewKey;
        root.FocusManager.FocusChanged += OnFocusChanged;

        // 设置了主密码而且还没解锁：启动时先问主密码再继续（界面探针、按键测试这类自动跑的模式不被主密码挡住）
        if (Program.UiProbeOutput is null && Program.KeyTestScript is null && workspace.Protector.IsLocked)
            _ = UnlockAtStartupAsync();
        else
            AfterStartup();
    }

    /// <summary>启动时输入主密码解锁：取消、关闭或连续输错 3 次就退出程序。</summary>
    async Task UnlockAtStartupAsync()
    {
        var workspace = Workspace;
        string? error = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var dialog = new MasterUnlockDialog { AttemptsLeft = 4 - attempt, Error = error };
            string? password = await workspace.Dialogs.ShowAsync(dialog, CancellationToken.None);
            await workspace.ToUi();
            if (password is null)
            {
                // 取消或关闭对话框：退出程序
                ForceCloseWindow();
                return;
            }
            if (workspace.Protector.Unlock(password))
            {
                AfterStartup();
                return;
            }
            error = "主密码不对。";
        }
        ForceCloseWindow();
    }

    /// <summary>启动的收尾：问要不要导入、启动按键测试或界面探针。</summary>
    void AfterStartup()
    {
        var workspace = Workspace;
        // 第一次用、会话库是空的、机器上装过 Xshell 或 Xftp：直接问要不要导入（界面探针跑的时候不弹，免得挡住后面的步骤）
        if (Program.UiProbeOutput is null && !workspace.Settings.ImportPrompted)
        {
            workspace.Settings.ImportPrompted = true;
            workspace.SaveSettings();
            bool found;
            try { found = workspace.Catalog.Value.Sessions.Count == 0 && ImportSource.Find().Count > 0; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { found = false; }
            if (found) _ = workspace.Dialogs.ShowAsync(new ImportWizardDialog(), CancellationToken.None);
        }

        if (Program.KeyTestScript is { } script)
            KeyTestRunner.Start(Root!, script, () => ForceCloseWindow());
        if (Program.UiProbeOutput is { } output)
        {
            if (Program.RdpCheckServer is { } server) RdpCheck.Start(this, workspace, output, server, Program.RdpCheckUser, Program.ProbePort is > 0 ? Program.ProbePort : 3389);
            else if (Program.ShotOutput is { } shots) DocShots.Start(this, workspace, shots, Program.ShotLocalDemo ?? "");
            else UiProbe.Start(this, workspace, output);
        }
    }

    protected override void OnUnmount()
    {
        var workspace = Workspace;
        workspace.Shortcuts.Triggered -= OnShortcut;
        workspace.FileShortcuts.Triggered -= OnShortcut;
        workspace.ExitRequested -= OnExitRequested;
        if (Root is { } root)
        {
            root.Input.PreviewKeyDown -= OnPreviewKey;
            root.FocusManager.FocusChanged -= OnFocusChanged;
        }
        if (HostWindow is { } window)
        {
            window.ClosingRequested -= OnClosingRequested;
            window.StateChanged -= OnWindowStateChanged;
            window.Closed -= OnWindowClosed;
        }
        Workspace.MainWindowHandle = IntPtr.Zero;
        DisposeTray();
        _windowSync?.Dispose();
        _windowSync = null;
        Program.MainWindowUnmounted();
        base.OnUnmount();
    }

    /// <summary>
    /// 窗口要关了：先记住它现在的样子。开启「关闭到托盘」时用户点窗口的关闭按钮只把窗口藏到托盘；
    /// 还有会话连着（并且设置里要求确认）时拦住这次关闭，弹确认框，用户点了「关闭」才真的关；点了取消就留在这里。
    /// </summary>
    void OnClosingRequested(WindowClosingEventArgs args)
    {
        if (HostWindow is not { } window) return;
        Workspace.SaveLayout(window);
        if (_allowClose) return;
        if (TrayPolicy.HideOnClose(Workspace.Settings, _tray is not null, args.Reason))
        {
            args.Cancel = true;
            window.Hide();
            return;
        }
        if (!Workspace.NeedsCloseConfirmation) return;
        args.Cancel = true;
        if (!_closePromptOpen) _ = ConfirmCloseAsync();
    }

    /// <summary>最小化主窗口时按设置藏到托盘（托盘不可用时不藏，免得窗口找不回来）。</summary>
    void OnWindowStateChanged(Window window)
    {
        if (!window.IsVisible) return;
        if (TrayPolicy.HideOnMinimize(Workspace.Settings, _tray is not null, window.WindowState)) window.Hide();
    }

    void OnWindowClosed(Window window)
    {
        window.Closed -= OnWindowClosed;
        DisposeTray();
    }

    /// <summary>还有连着的会话时，关窗口或退出前问一句；返回用户是否同意。</summary>
    async Task<bool> AskExitConfirmationAsync()
    {
        var workspace = Workspace;
        if (_closePromptOpen) return false;
        _closePromptOpen = true;
        try
        {
            int active = workspace.ActiveSessionCount;
            bool yes = await workspace.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "关闭 MyShell",
                Description = $"还有 {active} 个会话处于连接状态，关闭窗口会断开它们。\n确定要关闭吗？",
                YesText = "关闭",
                IsDestructive = true,
            }, CancellationToken.None);
            await workspace.ToUi();
            return yes;
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    /// <summary>用户点窗口关闭按钮（没有开「关闭到托盘」）又还有会话连着：确认之后才真的关。</summary>
    async Task ConfirmCloseAsync()
    {
        if (!await AskExitConfirmationAsync()) return;
        await Workspace.ToUi();
        ForceCloseWindow();
    }

    /// <summary>文件 → 退出：即使开了「关闭到托盘」也真正退出；还有会话连着时先确认。</summary>
    void OnExitRequested() => _ = ExitApplicationAsync();

    async Task ExitApplicationAsync()
    {
        if (HostWindow is not { } window || window.IsClosed) return;
        if (Workspace.NeedsCloseConfirmation && !await AskExitConfirmationAsync()) return;
        await Workspace.ToUi();
        ForceCloseWindow();
    }

    /// <summary>托盘菜单 → 退出：窗口藏在托盘里时先恢复窗口再问要不要关闭；取消的话重新藏回托盘。</summary>
    async Task ExitFromTrayAsync()
    {
        if (HostWindow is not { } window || window.IsClosed) return;
        bool hidden = !window.IsVisible;
        if (Workspace.NeedsCloseConfirmation)
        {
            if (hidden) ShowMainWindowFromTray();
            bool yes = await AskExitConfirmationAsync();
            await Workspace.ToUi();
            if (!yes)
            {
                if (hidden && HostWindow is { } current && !current.IsClosed) current.Hide();
                return;
            }
        }
        else
        {
            await Workspace.ToUi();
        }
        ForceCloseWindow();
    }

    /// <summary>托盘图标点击/双击或菜单「显示主窗口」：把隐藏或最小化的主窗口恢复并激活。</summary>
    public void ShowMainWindowFromTray()
    {
        if (HostWindow is not { } window || window.IsClosed) return;
        window.BringToFront();
    }

    void RunOnUi(Action action)
    {
        if (Root?.Host?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(action);
        else action();
    }

    void DisposeTray()
    {
        _tray?.Dispose();
        _tray = null;
    }

    bool _allowClose;
    bool _closePromptOpen;

    /// <summary>主窗口（界面探针用它来关窗口）。</summary>
    public Window? Window => HostWindow;

    /// <summary>真正关闭窗口并退出（已经过确认，或者程序启动阶段就决定要退出）。</summary>
    void ForceCloseWindow()
    {
        _allowClose = true;
        HostWindow?.Close();
        // 窗口关不掉时兜底退出
        _ = Task.Delay(3000).ContinueWith(_ => Environment.Exit(0));
    }

    void OnShortcut(Shortcut shortcut) => Workspace.RunShortcut(shortcut);

    /// <summary>
    /// 快捷键在按键预览事件里处理：这是每个按键派发的第一站，不管焦点在哪都会经过这里。
    /// 对话框或右键菜单开着的时候不抢，让它们自己处理按键。
    /// </summary>
    void OnPreviewKey(KeyEvent e)
    {
        if (e.Type != "keydown") return;
        var workspace = Workspace;
        // 状态栏右边的 CAP / NUM 跟着大小写锁定、数字锁定刷新
        if (e.PhysicalKey is PhysicalKey.CapsLock or PhysicalKey.NumLock)
            workspace.KeyboardStateVersion.Value++;
        // 对话框、右键菜单、工具栏下拉 / 菜单栏下拉开着的时候不抢按键，让它们自己处理
        if (workspace.Dialogs.Current.Peek() is not null || workspace.ContextMenu.Peek() is not null || workspace.ToolPopup.Peek() is not null)
            return;

        // F1：产品帮助（主菜单里显示 F1）
        if (e.PhysicalKey == PhysicalKey.F1 && e.Modifiers == KeyModifiers.None)
        {
            workspace.RunCommand(ShellCommands.OpenHelp);
            e.PreventDefault();
            e.StopPropagation();
            return;
        }

        // Alt + 菜单助记字母展开对应的顶级菜单
        if (e.Modifiers == KeyModifiers.Alt && MnemonicKey(e) is { } mnemonic && workspace.MenuBarVisible.Value)
        {
            if (MenuBar.OpenByMnemonic(workspace, mnemonic))
            {
                e.PreventDefault();
                e.StopPropagation();
                return;
            }
        }

        var active = workspace.ActiveTab;
        bool fileMode = active?.Kind == TabKind.Files;
        bool textFocus = Root?.FocusManager.FocusedElement is InputElement;
        bool handled;
        if (fileMode && !textFocus)
        {
            // 文件列表有焦点：F5 刷新当前栏，其余用 Xftp 的快捷键表
            if (e.PhysicalKey == PhysicalKey.F5 && e.Modifiers == KeyModifiers.None)
            {
                workspace.RunCommand(ShellCommands.Refresh);
                handled = true;
            }
            else
            {
                handled = workspace.FileShortcuts.Handle(e);
            }
        }
        else
        {
            handled = workspace.Shortcuts.Handle(e);
        }
        if (handled)
        {
            e.PreventDefault();
            e.StopPropagation();
        }
    }

    /// <summary>Alt 组合键里的助记字母（按逻辑键取，取不到时按物理键）。</summary>
    static char? MnemonicKey(KeyEvent e)
    {
        if (e.Key.Length == 1 && char.IsAsciiLetterOrDigit(e.Key[0])) return char.ToUpperInvariant(e.Key[0]);
        if (e.PhysicalKey is >= PhysicalKey.KeyA and <= PhysicalKey.KeyZ)
            return (char)('A' + (e.PhysicalKey - PhysicalKey.KeyA));
        if (e.PhysicalKey is >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9)
            return (char)('0' + (e.PhysicalKey - PhysicalKey.Digit0));
        return null;
    }

    /// <summary>
    /// 焦点被清掉了（拿走焦点的元素已经不在了，或者对话框关掉后原来的位置回不去）：
    /// 有标签就放进它的终端，没有就放回窗口里。对话框正要打开的时候不管，让它来安排焦点。
    /// </summary>
    void OnFocusChanged(FocusChangedEventArgs e)
    {
        if (e.NewFocus is not null) return;
        Root?.RequestAfterLayout(() =>
        {
            // 对话框或菜单弹层正开着的时候不把焦点抢回终端；弹层自己会把焦点放在菜单上
            if (Root?.FocusManager.FocusedElement is not null || Workspace.Dialogs.Current.Peek() is not null
                || Workspace.ToolPopup.Peek() is not null || Workspace.ContextMenu.Peek() is not null) return;
            var tab = Workspace.ActiveTab;
            if (tab is not null) tab.FocusRequest.Value++;
            else GetRootElements().FirstOrDefault()?.Focus();
        });
    }

    // ------------------------------------------------------------ 会话管理器的分隔条

    void OnResizerDown(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left) return;
        e.PreventDefault();
        _resizer = e.CurrentTarget;
        _resizer?.SetPointerCapture(e.PointerId);
        _resizer?.SetStyleOverride("background", "#cce4f8");
    }

    void OnResizerMove(PointerEvent e)
    {
        if (_resizer is null) return;
        // 分隔条贴在面板的右边缘，窗口内容区从最左边开始：指针的横坐标就是面板的新宽度
        Workspace.ResizeSessionPanel(e.Position.X + 2);
    }

    void OnResizerUp(PointerEvent e)
    {
        if (_resizer is not { } resizer) return;
        if (resizer.HasPointerCapture(e.PointerId)) resizer.ReleasePointerCapture(e.PointerId);
        resizer.ClearStyleOverrides();
        _resizer = null;
    }
}
