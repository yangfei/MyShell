using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Sessions;
using MyShell.App.Terminals;
using MyShell.App.Testing;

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
        content.Children.Add(activeTab is null
            ? new Welcome()
            : new TerminalTab { Key = activeTab.Id, Tab = activeTab });
        body.Children.Add(content);
        window.Children.Add(body);
        window.Children.Add(new NoticeBar());
        window.Children.Add(new StatusBar());

        // 快捷键不挂在这棵树上，而是挂在界面根的按键预览事件上（见 OnPreviewKey）：没有焦点元素时按键也收得到
        var shell = new Div { Style = "width: 100%; height: 100%;", TabIndex = 0 };
        shell.Children.Add(window);
        shell.Children.Add(new DialogLayer());
        shell.Children.Add(new ContextMenuLayer());
        return Provide(workspace, shell);
    }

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
            window.Closing += OnWindowClosing;
        }
        workspace.Shortcuts.Triggered += OnShortcut;
        workspace.ExitRequested += CloseWindow;
        var root = Root!;
        // 对话框、剪贴板这些等待结束之后，工作区靠这个调度器回到界面线程
        workspace.Dispatcher = root.Host?.Dispatcher;
        root.Input.PreviewKeyDown += OnPreviewKey;
        root.FocusManager.FocusChanged += OnFocusChanged;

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
            KeyTestRunner.Start(Root!, script, () => { CloseWindow(); _ = Task.Delay(3000).ContinueWith(_ => Environment.Exit(0)); });
        if (Program.UiProbeOutput is { } output) UiProbe.Start(this, workspace, output);
    }

    protected override void OnUnmount()
    {
        var workspace = Workspace;
        workspace.Shortcuts.Triggered -= OnShortcut;
        workspace.ExitRequested -= CloseWindow;
        if (Root is { } root)
        {
            root.Input.PreviewKeyDown -= OnPreviewKey;
            root.FocusManager.FocusChanged -= OnFocusChanged;
        }
        if (HostWindow is { } window) window.Closing -= OnWindowClosing;
        _windowSync?.Dispose();
        _windowSync = null;
        base.OnUnmount();
    }

    /// <summary>
    /// 窗口要关了：先记住它现在的样子。还有会话连着（并且设置里要求确认）时先拦住这次关闭，弹确认框，
    /// 用户点了「关闭」才真的关；点了取消就留在这里。
    /// </summary>
    bool OnWindowClosing()
    {
        if (HostWindow is { } window) Workspace.SaveLayout(window);
        if (_allowClose) return true;
        if (!Workspace.NeedsCloseConfirmation) return true;
        if (!_closePromptOpen) _ = ConfirmCloseAsync();
        return false;
    }

    /// <summary>还有连着的会话时，关窗口前问一句。</summary>
    async Task ConfirmCloseAsync()
    {
        var workspace = Workspace;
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
            if (!yes) return;
            _allowClose = true;
            HostWindow?.Close();
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    bool _allowClose;
    bool _closePromptOpen;

    /// <summary>主窗口（界面探针用它来关窗口）。</summary>
    public Window? Window => HostWindow;

    void CloseWindow()
    {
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
        if (workspace.Dialogs.Current.Peek() is not null || workspace.ContextMenu.Peek() is not null) return;
        if (workspace.Shortcuts.Handle(e))
        {
            e.PreventDefault();
            e.StopPropagation();
        }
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
            if (Root?.FocusManager.FocusedElement is not null || Workspace.Dialogs.Current.Peek() is not null) return;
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
