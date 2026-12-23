using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AwAUI;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Sessions;
using MyShell.App.Shell;
using MyShell.App.TerminalUi;
using MyShell.Core.Sessions;

namespace MyShell.App.Testing;

/// <summary>
/// 界面探针：程序自己驱动主窗口，把关键路径各走一遍，每一步截图并记下结果，然后退出。
/// 屏幕锁定或者窗口不在前台时，系统的输入注入会被拒绝；这里的事件直接交给界面框架，所以照样能跑。
/// <para>验证的东西：空工作区的样子、会话管理器、第一次连接时的主机密钥对话框和密码对话框
/// （由后台线程发起、用户在界面上敲密码、结果回到后台线程）、连接后的终端、键盘输入到远端、
/// 复制粘贴、快捷键、菜单、拖分隔条、会话属性、右键菜单、鼠标选区、断开后的样子。</para>
/// </summary>
public sealed class UiProbe
{
    readonly UIRoot _root;
    readonly MainWindow _window;
    readonly WorkspaceStore _workspace;
    readonly string _output;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly List<ProbeResult> _results = [];
    readonly StringBuilder _log = new();
    readonly int _uiThread = Environment.CurrentManagedThreadId;
    int _dialogsFromBackgroundThread;
    int _dialogsShown;
    string? _lastShortcut;

    sealed record ProbeResult(string Name, bool Passed, string Detail);

    UiProbe(MainWindow window, WorkspaceStore workspace, string output)
    {
        _window = window;
        _root = window.Root!;
        _workspace = workspace;
        _output = output;
    }

    /// <summary>开始跑。在主窗口挂载之后（界面线程上）调用。</summary>
    public static void Start(MainWindow window, WorkspaceStore workspace, string output)
    {
        Directory.CreateDirectory(output);
        new UiProbe(window, workspace, output).Run();
    }

    async void Run()
    {
        try
        {
            await RunAsync();
        }
        catch (Exception error)
        {
            Add("探针跑完", false, "探针自己出错了：" + error);
        }
        Finish();
    }

    // ------------------------------------------------------------ 步骤

    async Task RunAsync()
    {
        // 连接在后台线程上发起对话框；记下来源的线程，最后核对
        _workspace.Dialogs.Shown += _ =>
        {
            Interlocked.Increment(ref _dialogsShown);
            if (Environment.CurrentManagedThreadId != _uiThread) Interlocked.Increment(ref _dialogsFromBackgroundThread);
        };
        _workspace.Shortcuts.Triggered += shortcut => _lastShortcut = shortcut.Id;
        Check("主窗口排出来了", await Until(() => _root.ViewportSize.Width > 0), $"界面根 {(_root.ViewportSize.Width)}×{_root.ViewportSize.Height}");


        // 1. 空的工作区
        await Task.Delay(400);
        await Ui();
        Shot("01-welcome");
        Add("空工作区：没有标签时显示欢迎页", _workspace.ActiveTab is null, _root.FocusManager.FocusedElement is null ? "键盘焦点为空" : "键盘焦点在窗口里");

        // 2. 会话管理器里有东西
        var first = new SessionEntry { Name = "演示-密码登录", Host = "127.0.0.1", Port = Program.ProbePort, UserName = "tester", Folder = "演示", Note = "界面探针用" };
        // 故意存一个错的密码：连接时先被服务器拒绝，再向用户要密码
        first.Password = _workspace.Protector.Protect("错误的密码");
        var second = new SessionEntry { Name = "演示-第二个", Host = "127.0.0.1", Port = Program.ProbePort, UserName = "tester", Folder = "演示/里层" };
        var third = new SessionEntry { Name = "没有分组的会话", Host = "example.invalid", Port = 22, UserName = "root" };
        foreach (var entry in new[] { first, second, third }) _workspace.Sessions.Save(entry);
        var catalog = _workspace.Sessions.Load();
        first = catalog.Sessions.First(s => s.Name == first.Name);
        second = catalog.Sessions.First(s => s.Name == second.Name);
        _workspace.ReloadCatalog();
        await Ui();
        Shot("02-sessions");
        var tree = SessionTreeBuilder.Build(_workspace.Catalog.Value, "", _workspace.CollapsedFolders.Value);
        Add("会话管理器列出分组与会话", tree.Count >= 5 && tree.Any(r => r.IsFolder && r.Name == "演示"), $"{tree.Count} 行");

        // 3. 打开标签：先核对主机密钥，再要密码
        int dialogsBefore = _dialogsShown;
        var tab = _workspace.OpenSession(first);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is HostKeyDialog, what: "等主机密钥对话框")) return;
        var hostKey = (HostKeyDialog)_workspace.Dialogs.Current.Peek()!;
        Check("第一次连接弹出主机密钥对话框", hostKey.Key.Port == Program.ProbePort && hostKey.Sha256.StartsWith("SHA256:"), $"{hostKey.Host} {hostKey.Key.Algorithm} {hostKey.Sha256[..16]}…");
        Check("对话框内容带着警告说明", hostKey.Description?.StartsWith("警告") == true, hostKey.Description?.Split('\n')[0] ?? "没有说明");
        await Task.Delay(300);
        await Ui();
        Shot("03-hostkey");
        hostKey.Submit(HostKeyChoice.AcceptAndSave);

        if (!await Until(() => _workspace.Dialogs.Current.Peek() is PasswordDialog, what: "等密码对话框")) return;
        var password = (PasswordDialog)_workspace.Dialogs.Current.Peek()!;
        Check("密码被拒后弹出密码对话框", password.Host == "127.0.0.1" && password.UserName == "tester", password.Reason ?? "没有说明原因");
        await Task.Delay(400);
        await Ui();
        Shot("04-password");
        var focused = _root.FocusManager.FocusedElement;
        Check("密码对话框里键盘焦点在密码框上", focused is InputElement, Describe(focused));
        // 像用户一样把密码敲进去、回车
        Type(Program.ProbePassword);
        Press("enter");
        if (!await Until(() => tab.State.Value == ConnectionState.Connected, what: "等连接成功")) { Shot("04b-连接失败"); return; }
        var session = tab.Connection!.Session;
        Add("后台线程发起对话框 → 用户敲密码 → 后台线程拿到密码连上",
            _dialogsShown == dialogsBefore + 2 && password.IsCompleted && tab.ServerVersion.Value is not null,
            $"一共弹出 {_dialogsShown - dialogsBefore} 个对话框，服务器版本 {tab.ServerVersion.Value}");
        Check("主机密钥记进了名单", _workspace.HostKeys.IsKnown("127.0.0.1", Program.ProbePort), "名单文件 " + Path.GetFileName(_workspace.Paths.KnownHosts));

        // 4. 终端里打字、回车，远端回显
        if (!await Until(() => session.ScreenText.Contains("test$"), 8000, "等服务器的提示符")) return;
        // 对话框关掉之后焦点回到原来的地方；用标签的「把焦点放进终端」请求把焦点换过去，等一帧
        tab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();
        Check("标签请求把键盘焦点放进终端", _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));
        // 测试服务端的 echo 只是把参数原样打印：敲的命令在屏幕上出现一次，远端回显再出现一次
        Type("echo 回显-成功");
        Press("enter");
        if (!await Until(() => Occurrences(session.ScreenText, "回显-成功") >= 2, 8000, "等远端回显"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 300)..].Replace("\n", "⏎"));
            Log("焦点元素：" + Describe(_root.FocusManager.FocusedElement) + "，连接状态 " + tab.State.Value);
            return;
        }
        Check("键盘输入送到远端并回显", true, "echo 回显-成功：命令行一次，远端回显一次");
        Check("标签标题跟着会话", tab.Title.Value == first.Name, tab.Title.Value);
        await Task.Delay(300);
        await Ui();
        Shot("05-connected");

        // 5. 剪贴板往返
        const string marker = "MyShell 剪贴板往返 ✓";
        bool set = await _workspace.Platform.Clipboard.SetTextAsync(marker);
        string? got = await _workspace.Platform.Clipboard.GetTextAsync();
        Add("剪贴板写入再读出", set && got == marker, got == marker ? "一致" : $"读回来的是「{got}」");

        // 6. 快捷键：再开一个标签。这个会话没有保存密码：服务器会改走键盘交互式认证，弹「SSH 用户身份验证」
        var tab2 = _workspace.OpenSession(second);
        await Ui();
        _ = AnswerSoon(tab2);
        if (!await Until(() => tab2.State.Value == ConnectionState.Connected, what: "等第二个标签连上")) return;
        Check("没有保存密码时弹出键盘交互式认证的对话框并连上", _interactive is { IsCompleted: true } && _interactive!.Questions.Count == 1,
            _interactive is null ? "没有弹出" : $"{_interactive.Instruction}／{_interactive.Questions[0].Prompt.Trim()}");
        int before = _workspace.ActiveIndex.Value;
        Press("ctrl+tab");
        Add("快捷键 Ctrl+Tab 切到下一个标签", _lastShortcut == ShellCommands.NextSessionTab && _workspace.ActiveIndex.Value != before,
            $"快捷键 {_lastShortcut}，标签 {before} → {_workspace.ActiveIndex.Value}");
        Press("ctrl+shift+tab");
        // 现在停在第 1 个标签上，往回走一个就绕到最后一个（第 2 个）
        Check("快捷键 Ctrl+Shift+Tab 切到上一个标签", _workspace.ActiveTab == tab2 && _lastShortcut == ShellCommands.PreviousSessionTab,
            $"快捷键 {_lastShortcut}，标签 {_workspace.ActiveTab?.SessionName.Value ?? ""}");
        Press("alt+2");
        Check("快捷键 Alt+2 切到第 2 个标签", _workspace.ActiveTab == tab2, _workspace.ActiveTab?.SessionName.Value ?? "");
        Press("alt+1");

        // 7. 菜单
        var fileMenu = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("文件"));
        if (fileMenu is null) { Add("找到菜单栏的「文件」", false, "没找到"); return; }
        _root.Input.DispatchClick(fileMenu);
        if (!await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建")) is not null, 3000, "等「文件」菜单展开")) return;
        await Task.Delay(200);
        await Ui();
        Shot("06-menu");
        var exitItem = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("退出"));
        Check("菜单展开：里面有「新建」「导入」「退出」", exitItem is not null && Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("导入")) is not null, "文件菜单");
        Press("esc");
        await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建")) is null, 3000);

        // 8. 拖会话管理器的分隔条
        var resizer = Find(e => e.HasClass("sh-panel-resizer"));
        double widthBefore = _workspace.SessionPanelWidth.Value;
        if (resizer is not null)
        {
            var box = resizer.BoundingRect;
            Pointer(RawPointerEventType.Down, PointerButtons.Left, box.Left + box.Width / 2, box.Top + 100);
            Pointer(RawPointerEventType.Move, PointerButtons.Left, box.Right + 90, box.Top + 100, holding: PointerButtons.Left);
            Pointer(RawPointerEventType.Move, PointerButtons.Left, box.Right + 140, box.Top + 100, holding: PointerButtons.Left);
            Pointer(RawPointerEventType.Up, PointerButtons.Left, box.Right + 140, box.Top + 100);
        }
        await Ui();
        Add("拖分隔条改变会话管理器的宽度", resizer is not null && Math.Abs(_workspace.SessionPanelWidth.Value - widthBefore - 142) < 6,
            resizer is null ? "没找到分隔条" : $"{widthBefore:0} → {_workspace.SessionPanelWidth.Value:0}");
        await Task.Delay(300);
        await Ui();
        Shot("07-resized");

        // 9. 会话属性对话框
        _ = _workspace.ShowSessionProperties(first);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is SessionPropertiesDialog, what: "等会话属性对话框")) return;
        await Task.Delay(300);
        await Ui();
        Shot("08-properties");
        var authPage = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("认证"));
        if (authPage is not null) _root.Input.DispatchClick(authPage);
        await Ui();
        await Task.Delay(200);
        await Ui();
        Shot("09-properties-auth");
        Check("会话属性能翻到「认证」页", Find(e => e.HasClass("sh-choice") && e.TextContent.Contains("键盘交互")) is not null, "认证页上有登录方法");
        ((SessionPropertiesDialog)_workspace.Dialogs.Current.Peek()!).Cancel();
        // 等对话框的遮罩撤掉
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等属性对话框关掉");
        await Task.Delay(400);
        await Ui();

        // 9b. 改了之后点确定：要写回原来的会话，不能多出一个同名的来
        var edit = new SessionPropertiesDialog(first);
        Task<SessionEntry?> saving = _workspace.ShowSessionProperties(edit);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() == edit, what: "等属性对话框再打开")) return;
        edit.Original.Note = "改过的说明";
        edit.Submit(edit.Original);
        SessionEntry? saved = await saving;
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等属性对话框关掉");
        await Task.Delay(400);
        await Ui();
        var reloaded = _workspace.Sessions.Load();
        var after = reloaded.Sessions.FirstOrDefault(s => s.Id == first.Id);
        Add("修改会话属性后写回原来的会话", saved is not null && saved.Id == first.Id && reloaded.Sessions.Count == 3 && after?.Note == "改过的说明",
            $"会话库里 {reloaded.Sessions.Count} 个会话，这个会话的说明是「{after?.Note}」");

        // 10. 终端里的右键菜单
        var surface = Find(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100);
        if (surface is null) { Add("终端画布", false, "没找到"); return; }
        var area = surface.BoundingRect;
        Pointer(RawPointerEventType.Down, PointerButtons.Right, area.Left + 120, area.Top + 60);
        Pointer(RawPointerEventType.Up, PointerButtons.Right, area.Left + 120, area.Top + 60);
        if (!await Until(() => _workspace.ContextMenu.Peek() is not null, 3000, "等右键菜单")) return;
        await Ui();
        Shot("10-contextmenu");
        Check("终端里按右键弹出菜单", _workspace.ContextMenu.Peek()!.Items.Any(i => i.Header.Contains("粘贴")), $"{_workspace.ContextMenu.Peek()!.Items.Count} 项");
        Press("esc");
        // 状态清掉之后遮罩要到下一帧才从界面上撤掉：等它真的没了再往下点
        if (!await Until(() => Find(e => e.HasClass("sh-context-backdrop")) is null, 3000, "等右键菜单关掉")) return;

        // 11. 鼠标选区。屏幕上第 2 行是「test$ echo 回显-成功」（视口第 1 行）：按网格度量把行列换算成画面上的位置
        var grid = TerminalCanvas.GridMetrics;
        Log($"画布 {area.Left:0},{area.Top:0} {area.Width:0}×{area.Height:0}；格子 {grid.CellWidth:0.##}×{grid.CellHeight:0.##}；指针被挡 {_root.IsPointerBlocked(surface)}");
        // 指针事件每到根级记一笔：按下、抬起各到了哪个元素
        _root.Input.PreviewPointerDown += e => _pointerTrace.Append($"↓{Describe(e.Target)}({e.Button}) ");
        _root.Input.PreviewPointerUp += e => _pointerTrace.Append($"↑{Describe(e.Target)}({e.Button}) ");
        (double X, double Y) Cell(int row, int column) =>
            (area.Left + (column + 0.5) * grid.CellWidth, area.Top + (row + 0.5) * grid.CellHeight);
        // 等待之后可能不在界面线程上：动指针之前先回去
        async Task Drag(int row, int fromColumn, int toColumn)
        {
            await Ui();
            var (x1, y) = Cell(row, fromColumn);
            double x2 = Cell(row, toColumn).X;
            Pointer(RawPointerEventType.Down, PointerButtons.Left, x1, y);
            Pointer(RawPointerEventType.Move, PointerButtons.None, x2, y, holding: PointerButtons.Left);
            Pointer(RawPointerEventType.Up, PointerButtons.Left, x2, y);
        }
        // 连击要敲得快（间隔比连击的判定时间短），两次独立操作之间又要隔开（比连击的判定时间长）
        async Task Click(int row, int column, int times)
        {
            var (x, y) = Cell(row, column);
            for (int i = 0; i < times; i++)
            {
                await Ui();
                Pointer(RawPointerEventType.Down, PointerButtons.Left, x, y);
                Pointer(RawPointerEventType.Up, PointerButtons.Left, x, y);
                await Task.Delay(60);
            }
        }
        string Selected() => session.SelectedText?.Trim() ?? "";
        // 按住左键从「echo」的前面拖到后面
        await Drag(1, 6, 10);
        await Ui();
        string selected = Selected();
        Log("拖选 " + _pointerTrace + "；有选区 " + session.HasSelection);
        Add("鼠标拖选得到文字", selected == "echo", $"选中「{selected}」");
        // 从行首拖到「成功」后面，选中的是整段文字
        await Task.Delay(600);
        await Drag(1, 0, 21);
        await Ui();
        selected = Selected();
        Add("拖过整段文字", selected == "test$ echo 回显-成功", $"选中「{selected}」");
        string? clipboard = await _workspace.Platform.Clipboard.GetTextAsync();
        await Ui();
        Add("选中就复制", clipboard == selected, clipboard == selected ? "剪贴板里就是选中的文字" : clipboard is null ? "剪贴板是空的" : $"剪贴板里是「{clipboard}」");
        await Task.Delay(600);
        await Click(1, 7, 2);
        await Ui();
        selected = Selected();
        Add("双击选词", selected == "echo", $"选中「{selected}」");
        await Task.Delay(600);
        await Click(1, 7, 3);
        await Ui();
        selected = Selected();
        Add("三击选行", selected.StartsWith("test$ echo 回显-成功"), $"选中「{selected}」");
        await Task.Delay(200);
        await Ui();
        Shot("11-selection");

        // 12. 粘贴：把一段文字贴进终端再回车。测试外壳登录时打开了括号粘贴模式，发出去的内容两头带标记，
        //     外壳把标记吃掉、执行中间的命令：屏幕上既有命令回显又有输出，而且看不到标记
        _ = _workspace.PasteAsync(session, "echo 粘贴-成功");
        if (!await Until(() => Occurrences(session.ScreenText, "粘贴-成功") >= 1, 8000, "等粘贴的内容上屏")) return;
        Check("粘贴的内容送到了远端，括号粘贴的标记没有出现在屏幕上", !session.ScreenText.Contains("^[[200~") && !session.ScreenText.Contains("^[[201~"),
            "屏幕 " + Occurrences(session.ScreenText, "粘贴-成功") + " 处「粘贴-成功」");
        Log("回车前的键盘焦点：" + Describe(_root.FocusManager.FocusedElement));
        Press("enter");
        if (!await Until(() => Occurrences(session.ScreenText, "粘贴-成功") >= 2, 8000, "等回车执行"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 300)..].Replace("\n", "⏎"));
            Log("键盘焦点：" + Describe(_root.FocusManager.FocusedElement));
            return;
        }
        Add("粘贴后回车，远端执行了粘贴的命令", true, "echo 粘贴-成功：命令行一次，远端输出一次");

        // 13. 断开
        _workspace.Disconnect(tab);
        await Until(() => tab.State.Value == ConnectionState.Disconnected, 5000);
        await Task.Delay(400);
        await Ui();
        Shot("12-disconnected");
        Check("主动断开后顶部出现横幅", tab.DisconnectedByUser && tab.State.Value == ConnectionState.Disconnected, tab.Message.Value ?? "已断开");

        // 14. 导入向导：真的导入一遍。读的是这台机器上 Xshell / Xftp 的会话文件，写进的是探针自己的数据目录。
        //     导进来的是用户的真实会话：这里只记数字，名称、主机、用户名不往外打，结果页也不截图。
        _workspace.ShowImportWizard();
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is ImportWizardDialog, what: "等导入向导")) return;
        await Task.Delay(300);
        await Ui();
        Shot("13-import");
        var wizard = (ImportWizardDialog)_workspace.Dialogs.Current.Peek()!;
        var sources = wizard.Sources;
        Check("导入向导列出了机器上的 Xshell / Xftp", sources.Count > 0, string.Join("、", sources.Select(s => $"{s.Label} {s.FileCount} 个")));
        if (sources.Count == 0) { _workspace.Dialogs.Dismiss(); return; }

        Element? FindButton(string caption) => Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == caption);
        var importButton = FindButton("导入(I)");
        if (importButton is null) { Add("找到向导里的「导入」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(importButton);
        // 导入做完后向导换成结果页：上面有「完成」
        if (!await Until(() => FindButton("完成") is not null, 60000, "等导入做完")) return;
        _root.Input.DispatchClick(FindButton("完成")!);
        if (!await Until(() => wizard.IsCompleted, 30000, "等导入向导关掉")) return;
        var outcome = await wizard.Result;
        await Ui();
        var importedCatalog = _workspace.Sessions.Load();
        Add("在向导里点「导入」：会话写进了会话库，保存过的密码迁了过来",
            outcome is { Sessions: > 0 } && importedCatalog.Sessions.Count == 3 + outcome.Sessions,
            outcome is null ? "向导没有给出结果"
                : $"导入 {outcome.Sessions} 个会话（会话库现在 {importedCatalog.Sessions.Count} 个），密码迁移 {outcome.PasswordsMigrated} 个、解不开 {outcome.PasswordsUnresolved} 个，配色 {outcome.ColorSchemes} 套，提示 {outcome.Issues.Count} 条");

        // 15. 还有会话连着的时候关窗口：先弹确认；点取消窗口还开着
        int active = _workspace.ActiveSessionCount;
        var main = _window.Window!;
        main.Close();
        if (active > 0 && await Until(() => _workspace.Dialogs.Current.Peek() is ConfirmDialog, 3000, "等关闭确认框"))
        {
            var confirm = (ConfirmDialog)_workspace.Dialogs.Current.Peek()!;
            Check("还有会话连着时关闭窗口先确认", confirm.Description?.Contains($"{active} 个会话") == true,
                confirm.Description?.Replace("\n", " ") ?? "");
            confirm.Cancel();
            await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等关闭确认框关掉");
            await Task.Delay(400);
            await Ui();
            Add("关闭确认里点取消：窗口还开着", !main.IsClosed, main.IsClosed ? "窗口已经关了" : "窗口还在");
        }
        else
        {
            Add("还有会话连着时关闭窗口先确认", false, $"活动会话 {active} 个，没有弹出确认框");
        }

        // 连接过程中的对话框都是后台线程发起的（主机密钥 1 个 + 密码 2 个）；会话属性和导入向导是界面线程自己弹的，不算
        Add("连接过程中的对话框都是后台线程发起的", _dialogsFromBackgroundThread >= 3, $"后台线程发起 {_dialogsFromBackgroundThread} 个，界面线程发起 {_dialogsShown - _dialogsFromBackgroundThread} 个");
    }

    InteractiveDialog? _interactive;
    readonly StringBuilder _pointerTrace = new();

    async Task AnswerSoon(WorkspaceTab tab)
    {
        // 连接在后台线程上提问：等界面上弹出对话框，程序替用户回答（密码框和键盘交互两种都可能）
        while (tab.State.Peek() is ConnectionState.Connecting or ConnectionState.Idle)
        {
            await Ui();
            switch (_workspace.Dialogs.Current.Peek())
            {
                case InteractiveDialog interactive:
                    _interactive = interactive;
                    interactive.Submit(interactive.Questions.Select(_ => Program.ProbePassword).ToArray());
                    break;
                case PasswordDialog password:
                    password.Submit(new PasswordAnswer(Program.ProbePassword, false));
                    break;
            }
            await Task.Delay(40);
        }
    }

    // ------------------------------------------------------------ 工具

    void Add(string name, bool passed, string detail)
    {
        _results.Add(new ProbeResult(name, passed, detail));
        Log($"{(passed ? "通过" : "失败")}  {name}：{detail}");
    }

    void Check(string name, bool condition, string detail) => Add(name, condition, detail);

    /// <summary>等条件成立，返回时一定在界面线程上。等待期间会离开界面线程，回来之后再读界面。</summary>
    async Task<bool> Until(Func<bool> condition, int milliseconds = 15000, string? what = null)
    {
        long deadline = _clock.ElapsedMilliseconds + milliseconds;
        while (!condition())
        {
            if (_clock.ElapsedMilliseconds > deadline)
            {
                // 超时了：把当时的界面拍下来，方便看是卡在哪一步
                await Ui();
                Shot("fail-" + (what ?? "等待"));
                Add(what ?? "等待", false, "超时");
                return false;
            }
            await Task.Delay(40);
            await Ui();
        }
        await Ui();
        return true;
    }

    /// <summary>回到界面线程上再继续。框架不设置同步上下文，任何等待之后都可能在别的线程上。</summary>
    UiSwitcher Ui() => new(_root.Host?.Dispatcher);

    /// <summary>跑一帧然后截图（必须在界面线程上）。</summary>
    void Shot(string name)
    {
        try
        {
            _root.RunFrame();
            using var bitmap = _root.CaptureSnapshot();
            if (bitmap is null) { Log($"截图 {name}：截不到画面"); return; }
            PngCodec.Save(bitmap, Path.Combine(_output, name + ".png"));
            Log($"截图 {name}.png {bitmap.Width}×{bitmap.Height}");
        }
        catch (Exception error)
        {
            Log($"截图 {name} 失败：{error.Message}");
        }
    }

    Element? Find(Func<Element, bool> match)
    {
        _root.RunFrame();
        return Find(_root.RootElement, match) ?? Find(_root.Overlay.Element, match);
    }

    static Element? Find(Element root, Func<Element, bool> match)
    {
        if (match(root)) return root;
        foreach (var child in root.Children)
            if (Find(child, match) is { } found) return found;
        return null;
    }

    /// <summary>派发输入之前核对一下：不在界面线程上就先记下来，框架随后会拒绝这次派发。</summary>
    void RequireUiThread(string what)
    {
        if (Environment.CurrentManagedThreadId != _uiThread)
            Log($"{what}事件不在界面线程上：线程 {Environment.CurrentManagedThreadId}，同步上下文 {SynchronizationContext.Current?.GetType().Name ?? "无"}");
    }

    void Pointer(RawPointerEventType type, PointerButtons changed, double x, double y, PointerButtons holding = PointerButtons.None)
    {
        RequireUiThread("指针");
        var raw = new RawPointerEvent(type, PointerType.Mouse, 1, new Point((float)x, (float)y), changed, holding, KeyModifiers.None, _clock.Elapsed);
        _root.Input.DispatchPointer(in raw);
    }

    void Press(string combo)
    {
        RequireUiThread("按键");
        var parts = combo.Split('+');
        var modifiers = KeyModifiers.None;
        PhysicalKey key = PhysicalKey.Unknown;
        foreach (var part in parts)
        {
            switch (part)
            {
                case "ctrl": modifiers |= KeyModifiers.Control; break;
                case "shift": modifiers |= KeyModifiers.Shift; break;
                case "alt": modifiers |= KeyModifiers.Alt; break;
                default: key = part switch
                {
                    "enter" => PhysicalKey.Enter,
                    "tab" => PhysicalKey.Tab,
                    "esc" => PhysicalKey.Escape,
                    "insert" => PhysicalKey.Insert,
                    _ => part.Length == 1 && char.IsAsciiDigit(part[0]) ? (PhysicalKey)((int)PhysicalKey.Digit0 + (part[0] - '0'))
                        : part.Length == 1 && char.IsAsciiLetterLower(part[0]) ? (PhysicalKey)((int)PhysicalKey.KeyA + (char.ToLower(part[0]) - 'a'))
                        : PhysicalKey.Unknown,
                };
                break;
            }
        }
        if (key == PhysicalKey.Unknown) { Log("不认识的按键 " + combo); return; }
        string logical = KeyValues.FromPhysicalKey(key, modifiers & KeyModifiers.Shift);
        foreach (var type in new[] { RawKeyEventType.Down, RawKeyEventType.Up })
        {
            var raw = new RawKeyEvent(type, key, modifiers, isRepeat: false, 0, _clock.Elapsed, logical);
            _root.Input.DispatchKey(in raw);
        }
    }

    /// <summary>像用户一样打字：每个字符先来按键事件，再来字符消息。</summary>
    void Type(string text)
    {
        foreach (char c in text)
        {
            string letter = c.ToString();
            var physical = char.IsAsciiLetterLower(c) ? (PhysicalKey)((int)PhysicalKey.KeyA + (c - 'a'))
                : char.IsAsciiDigit(c) ? (PhysicalKey)((int)PhysicalKey.Digit0 + (c - '0'))
                : c == ' ' ? PhysicalKey.Space : c == '-' ? PhysicalKey.Minus : PhysicalKey.Unknown;
            foreach (var type in new[] { RawKeyEventType.Down, RawKeyEventType.Up })
            {
                var raw = new RawKeyEvent(type, physical, KeyModifiers.None, isRepeat: false, 0, _clock.Elapsed, letter);
                _root.Input.DispatchKey(in raw, letter);
            }
            _root.Input.DispatchTextInput(letter);
        }
    }

    static string Describe(Element? element) => element is null ? "没有焦点元素" : $"{element.Tag}.{element.ClassName}";

    static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    void Log(string line)
    {
        _log.AppendLine($"{_clock.ElapsedMilliseconds,6}  {line}");
        Console.Error.WriteLine("[探针] " + line);
    }

    // ------------------------------------------------------------ 收尾

    void Finish()
    {
        int failed = _results.Count(r => !r.Passed);
        var report = new
        {
            shots = Directory.Exists(_output) ? Directory.GetFiles(_output, "*.png").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : [],
            passed = _results.Count - failed,
            failed,
            results = _results.Select(r => new { name = r.Name, passed = r.Passed, detail = r.Detail }),
            log = _log.ToString(),
        };
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try { File.WriteAllText(Path.Combine(_output, "result.json"), JsonSerializer.Serialize(report, options), new UTF8Encoding(false)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("[探针] 结果没有写上：" + error.Message); }
        Console.Error.WriteLine($"[探针] 共 {_results.Count} 项，失败 {failed} 项");
        foreach (var tab in _workspace.Tabs.Value) tab.Connection?.Dispose();
        int code = failed == 0 && _results.Count > 0 ? 0 : 1;
        // 收尾时不再弹「关闭确认」
        _workspace.Settings.ConfirmOnExit = false;
        _window.Window?.Close();
        // 窗口关不掉时兜底退出
        _ = Task.Delay(2000).ContinueWith(_ => Environment.Exit(code));
    }
}
