using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AwAUI;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.App.Sessions;
using MyShell.App.Shell;
using MyShell.App.TerminalUi;
using MyShell.Core.Config;
using MyShell.Core.Files;
using MyShell.Core.Scripting;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.Core.Transfer;
using MyShell.TermCore;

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
        Check("空工作区里新建终端和新建文件传输按钮灰显（没有会话时可执行状态同步）",
            Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建终端", StringComparison.Ordinal)) is { } noTabTerminal && noTabTerminal.HasClass("is-disabled")
            && Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建文件传输", StringComparison.Ordinal)) is { } noTabFiles && noTabFiles.HasClass("is-disabled"),
            "新建终端 / 新建文件传输 灰显");

        // 2. 会话管理器里有东西
        var first = new SessionEntry { Name = "演示-密码登录", Host = "127.0.0.1", Port = Program.ProbePort, UserName = "tester", Folder = "演示", Note = "界面探针用" };
        // 故意存一个错的密码：连接时先被服务器拒绝，再向用户要密码
        first.Password = _workspace.Protector.Protect("错误的密码");
        // 一连上就自动记日志：文件写到探针数据目录的 Logs 里（相对路径）
        first.Logging.AutoStart = true;
        first.Logging.FilePath = "probe-{name}.log";
        // 给第一个会话挂一个高亮集：屏幕上出现的「回显」两个字会被标成红色加粗
        _workspace.HighlightSets.Save(new HighlightSet { Name = "探针高亮", Rules = [new HighlightRule { Keyword = "回显", TextColor = "#ff5555", Bold = true }] });
        _workspace.ReloadHighlightSets();
        first.Terminal.HighlightSet = "探针高亮";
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
        // 会话里设了「一连上就开始记日志」：日志文件已经在数据目录的 Logs 里了
        string logFile = Path.Combine(_workspace.Paths.Logs, "probe-" + first.Name + ".log");
        // 日志还在写（文件是共享写的）：读的时候也要允许别人继续写
        string logText = "";
        try
        {
            using var logStream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var logReader = new StreamReader(logStream, Encoding.UTF8);
            logText = logReader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check("一连上就自动开始记日志：远端输出写进日志文件，里面没有终端控制序列",
            logText.Contains("回显-成功") && !logText.Contains('\x1b'),
            File.Exists(logFile) ? $"日志 {logText.Length} 个字符" : "日志文件没建出来：" + logFile);
        await Task.Delay(300);
        await Ui();
        Shot("05-connected");

        // 4b. ZMODEM 接收：命令进入等待状态并给出提示，取消后终端恢复正常
        _workspace.RunCommand(ShellCommands.ZmodemReceive);
        if (!await Until(() => _workspace.Notice.Value?.Contains("等待远端") == true, 3000, "等 ZMODEM 接收进入等待状态")) return;
        Check("菜单命令「用 ZMODEM 接收」进入等待状态并提示", _workspace.Notice.Value?.Contains("等待远端发送文件") == true, _workspace.Notice.Value ?? "");
        _workspace.CancelZmodem(tab.Id);
        if (!await Until(() => _workspace.Notice.Value?.Contains("取消") == true, 5000, "等 ZMODEM 接收取消")) return;
        await Task.Delay(150);
        await Ui();
        Shot("05b-zmodem-cancel");
        Check("取消 ZMODEM 接收后终端恢复正常", session.Sender is not null && tab.State.Value == ConnectionState.Connected,
            $"连接状态 {tab.State.Value}");
        _workspace.Notice.Value = null;
        await Ui();

        // 4c. 隧道窗格与端口转发：打开窗格，加一条临时本地转发（目标测试 SSH 服务端），验证经转发能读到版本串，
        //     在「隧道」对话框里能看到，再从窗格停止并关闭窗格
        static int FreeLocalPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
        _workspace.TunnelPaneOpen.Value = true;
        await Task.Delay(150);
        await Ui();
        Shot("05c-tunnel-pane");
        Check("隧道窗格打开时显示空状态",
            Find(e => e.HasClass("sh-tunnel-pane")) is not null
            && Find(e => e.HasClass("sh-tunnel-empty")) is not null,
            "隧道窗格显示，里面没有转发");
        int tunnelPort = FreeLocalPort();
        _workspace.AddTunnel(tab, new TunnelRule
        {
            Kind = TunnelKind.Local,
            Enabled = true,
            LocalHost = "127.0.0.1",
            LocalPort = tunnelPort,
            RemoteHost = "127.0.0.1",
            RemotePort = Program.ProbePort,
        });
        string tunnelPortText = tunnelPort.ToString();
        string probePortText = Program.ProbePort.ToString();
        if (!await Until(() => Find(e => e.HasClass("sh-tunnel-row")
            && e.TextContent.Contains(tunnelPortText) && e.TextContent.Contains(probePortText)) is not null, 5000, "等隧道窗格列出新转发")) return;
        await Task.Delay(150);
        await Ui();
        Shot("05c-tunnel-pane-active");
        Check("隧道窗格列出活动转发：会话名、类型、监听地址、目标地址、状态",
            Find(e => e.HasClass("sh-tunnel-row") && e.TextContent.Contains(first.Name) && e.TextContent.Contains("运行中")) is not null,
            $"本地 127.0.0.1:{tunnelPort} → 127.0.0.1:{Program.ProbePort}");
        string banner = "";
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(IPAddress.Loopback, tunnelPort, timeoutCts.Token);
            byte[] buffer = new byte[4];
            await tcp.GetStream().ReadExactlyAsync(buffer, timeoutCts.Token);
            banner = Encoding.ASCII.GetString(buffer);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Log("本地转发端到端失败：" + error.Message); }
        Check("本地转发端到端：本机连转发端口读到测试服务端的 SSH 版本串", banner == "SSH-", $"读到「{banner}」");
        _workspace.RunCommand(ShellCommands.OpenTunnels);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is TunnelsDialog, 3000, "等隧道对话框")) return;
        await Task.Delay(200);
        await Ui();
        Shot("05d-tunnels-dialog");
        Check("「隧道」对话框列出当前标签的转发，并带添加端口转发的控件",
            Find(e => e.HasClass("sh-tunnel-row") && e.TextContent.Contains(tunnelPortText) && e.TextContent.Contains("运行中")) is not null
            && Find(e => e.TextContent.Contains("本地端口(P)")) is not null
            && Find(e => e.TextContent.Contains("添加临时端口转发")) is not null,
            "转发列表与添加表单");
        var closeTunnels = FindButton("关闭");
        if (closeTunnels is not null) _root.Input.DispatchClick(closeTunnels);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等隧道对话框关掉")) return;
        await Task.Delay(200);
        await Ui();
        var stopTunnel = Find(e => e.HasClass("sh-tunnel-stop"));
        if (stopTunnel is null) { Add("隧道窗格里的「停止」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(stopTunnel);
        if (!await Until(() => Find(e => e.HasClass("sh-tunnel-row")) is null && Find(e => e.HasClass("sh-tunnel-empty")) is not null, 5000, "等转发停止并从列表消失")) return;
        Check("隧道窗格点「停止」后转发停止并从列表消失", (tab.Connection as ITunnelHost)?.Tunnels.Count == 0, "转发列表为空");
        await Ui();
        Shot("05e-tunnel-stopped");
        _workspace.TunnelPaneOpen.Value = false;
        await Task.Delay(150);
        await Ui();
        Check("关闭隧道窗格后它不再显示", Find(e => e.HasClass("sh-tunnel-pane")) is null, "隧道窗格已隐藏");

        // 4d. 文件标签（Xftp 风格双栏）：在当前终端标签上按 Ctrl+Alt+F 打开文件标签，复用同一条安全外壳协议连接
        //     （在同一条连接上开文件传输通道，不重新握手认证）；远端一栏列出测试服务端 SFTP 根目录里的文件和文件夹，
        //     单击选中、双击文件夹进入、点「上级目录」「后退」「前进」导航；截图后关掉文件标签，切回终端标签
        int tabsBeforeFiles = _workspace.Tabs.Value.Count;
        Press("ctrl+alt+f");
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeFiles + 1
            && _workspace.ActiveTab is { Kind: TabKind.Files }, 5000, "等文件标签打开")) return;
        var filesTab = _workspace.ActiveTab!;
        var files = filesTab.FilesState;
        if (files is null) { Add("文件标签带着文件浏览器状态", false, "没有文件浏览器状态"); return; }
        Check("快捷键 Ctrl+Alt+F 在当前终端标签上打开文件标签，复用同一条安全外壳协议连接",
            filesTab.SourceTab == tab
            && _lastShortcut == ShellCommands.NewFileTransfer
            && SharedSftp.LastError is null,
            $"文件标签「{filesTab.Title.Value}」，来源是终端标签「{tab.Title.Value}」；"
            + (SharedSftp.LastError is { } why ? "共用连接失败：" + why : "文件传输通道开在同一条连接上"));
        if (!await Until(() => Find(e => e.HasClass("sh-files-pane") && e.HasClass("is-remote")) is { } pane
            && Find(pane, e => e.HasClass("sh-files-row")) is not null, 10000, "等远端文件列表列出来")) return;
        await Task.Delay(200);
        await Ui();

        var localPane = Find(e => e.HasClass("sh-files-pane") && e.HasClass("is-local"));
        var remotePane = Find(e => e.HasClass("sh-files-pane") && e.HasClass("is-remote"));
        if (localPane is null || remotePane is null) { Add("文件标签双栏", false, "没找到左右两栏"); return; }
        string RowName(Element row) => Find(row, e => e.HasClass("sh-files-cell-text"))?.TextContent.Trim() ?? row.TextContent.Trim();
        string InputValue(Element pane)
        {
            var box = Find(pane, e => e.HasClass("sh-files-path"));
            return box is null ? "" : Find(box, e => e is InputElement) is InputElement input ? input.Value : "";
        }
        var remoteRows = new List<Element>();
        Collect(remotePane, e => e.HasClass("sh-files-row"), remoteRows);
        var remoteNames = remoteRows.Select(RowName).ToList();
        string[] expectedNames = ["docs", "子目录", "file0.txt", "file1.txt", "file2.txt", "file3.txt", "file4.txt"];
        Check("远端文件列表：列出测试服务端 SFTP 根目录里的文件和文件夹，文件夹在前按名称排",
            remoteNames.SequenceEqual(expectedNames),
            $"远端 {remoteNames.Count} 项：" + string.Join("、", remoteNames));

        var localRows = new List<Element>();
        Collect(localPane, e => e.HasClass("sh-files-row"), localRows);
        string localPath = InputValue(localPane);
        string remotePath = InputValue(remotePane);
        var localButtons = new List<Element>();
        Collect(localPane, e => e.HasClass("sh-toolbutton"), localButtons);
        var remoteButtons = new List<Element>();
        Collect(remotePane, e => e.HasClass("sh-toolbutton"), remoteButtons);
        string localHome = LocalFileSystem.DefaultDirectory();
        Check("文件标签是双栏：左本地从用户主目录开始、右远端从根目录开始，每栏有后退/前进/上级/刷新按钮和路径输入框",
            localPane.TextContent.Contains("本地") && remotePane.TextContent.Contains("远端")
            && localButtons.Count >= 4 && remoteButtons.Count >= 4
            && string.Equals(localPath, localHome, StringComparison.OrdinalIgnoreCase)
            && remotePath == "/"
            && localButtons.Any(b => b.GetAttribute("title") == "后退") && localButtons.Any(b => b.GetAttribute("title") == "前进")
            && localButtons.Any(b => b.GetAttribute("title") == "上级目录") && localButtons.Any(b => b.GetAttribute("title") == "刷新"),
            $"本地路径「{localPath}」（{localRows.Count} 项），远端路径「{remotePath}」，每栏 {localButtons.Count} / {remoteButtons.Count} 个按钮");
        Check("文件页不再重复显示路径页脚和文件状态栏（路径只在输入框里完整可编辑）",
            Find(e => e.HasClass("sh-files-statusbar")) is null,
            "没有重复的文件状态栏");
        Check("标签栏出现文件标签，标题用「会话名 - 文件传输」",
            Find(e => e.HasClass("sh-tab") && e.TextContent.Contains(first.Name) && e.TextContent.Contains("文件传输")) is not null,
            filesTab.Title.Value);
        Check("主窗口状态栏对文件标签显示主机、账户和会话信息（没有终端光标）",
            Find(e => e.HasClass("sh-statusbar") && e.TextContent.Contains("文件传输") && e.TextContent.Contains("tester")
                && e.TextContent.Contains("127.0.0.1")) is not null,
            Find(e => e.HasClass("sh-statusbar"))?.TextContent.Trim() ?? "没找到状态栏");

        // 单击选中一项
        var fileRow = remoteRows.FirstOrDefault(r => RowName(r) == "file0.txt");
        if (fileRow is not null) _root.Input.DispatchClick(fileRow);
        if (!await Until(() => files.Remote.SelectedName == "file0.txt", 3000, "等列表项被选中")) return;
        await Task.Delay(100);
        await Ui();
        Check("单击列表项选中它（选中状态）",
            Find(e => e.HasClass("sh-files-row") && e.HasClass("is-selected") && e.TextContent.Contains("file0.txt")) is not null,
            "选中的是 " + (files.Remote.SelectedName ?? "（无）"));
        Check("状态栏显示当前选中的文件与所在栏",
            Find(e => e.HasClass("sh-statusbar") && e.TextContent.Contains("已选：file0.txt") && e.TextContent.Contains("远端")) is not null,
            Find(e => e.HasClass("sh-statusbar"))?.TextContent.Trim() ?? "没找到状态栏");
        Shot("05f-file-tab");

        // 双击文件夹进入
        Element? RemotePaneNow() => Find(e => e.HasClass("sh-files-pane") && e.HasClass("is-remote"));
        Element? RemoteToolButton(string tip) => RemotePaneNow() is { } now
            ? Find(now, e => e.HasClass("sh-toolbutton") && e.GetAttribute("title") == tip) : null;
        var folderRow = RemotePaneNow() is { } currentRemote
            ? Find(currentRemote, e => e.HasClass("sh-files-row") && RowName(e) == "子目录") : null;
        if (folderRow is null) { Add("找到远端的「子目录」", false, "没找到"); return; }
        var folderBox = folderRow.BoundingRect;
        double clickX = folderBox.Left + folderBox.Width / 2, clickY = folderBox.Top + folderBox.Height / 2;
        Pointer(RawPointerEventType.Down, PointerButtons.Left, clickX, clickY);
        Pointer(RawPointerEventType.Up, PointerButtons.Left, clickX, clickY);
        Pointer(RawPointerEventType.Down, PointerButtons.Left, clickX, clickY);
        Pointer(RawPointerEventType.Up, PointerButtons.Left, clickX, clickY);
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/子目录", 5000, "等双击进入子目录")) return;
        Check("双击文件夹进入：远端路径变成 /子目录，列表是空的",
            files.Remote.Navigator.CurrentPath == "/子目录" && files.Remote.Navigator.Entries.Count == 0
            && Find(e => e.HasClass("sh-files-empty")) is not null,
            $"远端当前目录「{files.Remote.Navigator.CurrentPath}」，{files.Remote.Navigator.Entries.Count} 项");

        // 上级目录 → 根；后退 → 子目录；前进 → 根
        var upButton = RemoteToolButton("上级目录");
        if (upButton is null) { Add("远端栏的「上级目录」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(upButton);
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/" && files.Remote.Navigator.Entries.Count == 7, 5000, "等上级目录回到根")) return;
        var backButton = RemoteToolButton("后退");
        if (backButton is null) { Add("远端栏的「后退」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(backButton);
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/子目录", 5000, "等后退回到子目录")) return;
        var forwardButton = RemoteToolButton("前进");
        if (forwardButton is null) { Add("远端栏的「前进」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(forwardButton);
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/" && files.Remote.Navigator.Entries.Count == 7, 5000, "等前进回到根")) return;
        Check("「上级目录」「后退」「前进」按钮能在根目录与子目录之间导航",
            files.Remote.Navigator.CurrentPath == "/" && files.Remote.Navigator.Entries.Count == 7
            && string.Equals(InputValue(RemotePaneNow()!), "/", StringComparison.Ordinal),
            "根 → 子目录 → 根 → 子目录 → 根");

        // 路径输入框：输入远端路径回车跳转
        var pathPane = RemotePaneNow();
        var pathBox = pathPane is null ? null : Find(pathPane, e => e.HasClass("sh-files-path"));
        var pathInput = pathBox is null ? null : Find(pathBox, e => e is InputElement) as InputElement;
        if (pathInput is null) { Add("远端栏的路径输入框", false, "没找到"); return; }
        pathInput.Focus();
        await Ui();
        Press("ctrl+a");
        Type("/docs");
        Press("enter");
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/docs", 5000, "等路径输入框回车跳到 /docs")) return;
        Check("路径输入框输入远端路径回车跳转",
            files.Remote.Navigator.CurrentPath == "/docs" && files.Remote.Navigator.Entries.Count == 0
            && string.Equals(InputValue(RemotePaneNow()!), "/docs", StringComparison.Ordinal),
            $"远端当前目录「{files.Remote.Navigator.CurrentPath}」");

        // 4e. 传输引擎与传输队列：本地临时目录写一个小文件，本地一栏选中它点「上传 →」，
        //     经传输队列上传到测试服务端 SFTP 根目录下的 /probe-upload.txt（run.py 里 start_server 的 --root 是 tools/uiprobe/work/sftp，
        //     所以直接读本地的那个目录就能核对上传结果）；再从远端一栏选中它点「← 下载」传回本地核对；最后删掉两边测试文件
        string transferTemp = Path.Combine(Path.GetTempPath(), "myshell-uiprobe-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(transferTemp);
        const string uploadName = "probe-upload.txt";
        string uploadText = string.Concat(Enumerable.Repeat("MyShell 传输探针内容 ✓\r\n", 200));
        string localUpload = Path.Combine(transferTemp, uploadName);
        File.WriteAllText(localUpload, uploadText, new UTF8Encoding(false));
        byte[] uploadBytes = File.ReadAllBytes(localUpload);
        string serverUpload = Path.Combine(Environment.CurrentDirectory, "tools", "uiprobe", "work", "sftp", uploadName);

        // 本地一栏跳到临时目录；远端一栏回到根目录
        if (!await files.Local.NavigateAsync(transferTemp)) { Add("本地一栏跳到临时目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        if (!await files.Remote.NavigateAsync("/")) { Add("远端一栏回到根目录", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        Element? LocalPaneNow() => Find(e => e.HasClass("sh-files-pane") && e.HasClass("is-local"));
        var transferLocalRow = LocalPaneNow() is { } localNow
            ? Find(localNow, e => e.HasClass("sh-files-row") && RowName(e) == uploadName) : null;
        if (transferLocalRow is null) { Add("本地列表里的测试文件", false, "没找到 " + uploadName); return; }
        _root.Input.DispatchClick(transferLocalRow);
        if (!await Until(() => files.Local.SelectedName == uploadName, 3000, "等本地测试文件被选中")) return;
        await Ui();
        Element? FileBarButton(string titlePrefix) => Find(e => e.HasClass("sh-toolbutton")
            && (e.GetAttribute("title") ?? "").StartsWith(titlePrefix, StringComparison.Ordinal));
        Check("本地选中文件后工具栏「向右传输」按钮可用，悬停提示显示来源和目标目录",
            FileBarButton("向右传输") is { } rightTip && !rightTip.HasClass("is-disabled")
            && (rightTip.GetAttribute("title") ?? "").Contains(uploadName, StringComparison.Ordinal)
            && (rightTip.GetAttribute("title") ?? "").Contains("→", StringComparison.Ordinal),
            FileBarButton("向右传输")?.GetAttribute("title") ?? "没找到向右传输按钮");

        // 右键菜单里有「传输」
        var menuRow = LocalPaneNow() is { } menuPane
            ? Find(menuPane, e => e.HasClass("sh-files-row") && RowName(e) == uploadName) : null;
        if (menuRow is not null)
        {
            var menuBox = menuRow.BoundingRect;
            double menuX = menuBox.Left + Math.Min(40, menuBox.Width / 2), menuY = menuBox.Top + menuBox.Height / 2;
            Pointer(RawPointerEventType.Down, PointerButtons.Right, menuX, menuY);
            Pointer(RawPointerEventType.Up, PointerButtons.Right, menuX, menuY);
            // 等菜单真的排出来并拿到键盘焦点（按 Esc 才能关掉）
            if (!await Until(() => _workspace.ContextMenu.Peek() is not null && Find(e => e.HasClass("sh-contextmenu")) is not null, 3000, "等文件右键菜单")) return;
            await Ui();
            Check("文件列表右键菜单有「传输」项",
                _workspace.ContextMenu.Peek()!.Items.Any(item => item.Header.Contains("传输", StringComparison.Ordinal)),
                string.Join("、", _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).Select(item => item.Header)));
            Press("esc");
            if (!await Until(() => Find(e => e.HasClass("sh-context-backdrop")) is null, 3000, "等文件右键菜单关掉")) return;
        }

        // 点工具栏「向右传输」：经传输队列上传到测试服务端 SFTP 根目录
        var uploadButton = FileBarButton("向右传输");
        if (uploadButton is null) { Add("文件工具栏的「向右传输」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(uploadButton);
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Direction == TransferDirection.Upload
                && task.RemotePath == "/" + uploadName && task.Status == TransferStatus.Done)
            && _workspace.Notice.Value?.Contains("传输完成", StringComparison.Ordinal) == true, 10000, "等上传任务完成")) return;
        TransferTask? uploadTask = files.Transfer.Tasks.Value.FirstOrDefault(task => task.Direction == TransferDirection.Upload && task.RemotePath == "/" + uploadName);
        byte[] serverBytes = File.Exists(serverUpload) ? File.ReadAllBytes(serverUpload) : [];
        Check("传输队列把本地文件上传到测试服务端的文件传输协议（SFTP）根目录，本地对应路径的文件内容一致",
            uploadTask is { Status: TransferStatus.Done }
            && uploadTask.TotalBytes == uploadBytes.Length && uploadTask.TransferredBytes == uploadBytes.Length
            && serverBytes.AsSpan().SequenceEqual(uploadBytes),
            uploadTask is null ? "没有上传任务"
                : $"任务「{uploadTask.FileName}」{uploadTask.TransferredBytes}/{uploadTask.TotalBytes} 字节 {uploadTask.Status}；服务端目录下的文件 {serverUpload} 有 {serverBytes.Length} 字节");

        // 上传完成后远端一栏自动刷新，列表里出现新文件
        if (!await Until(() => RemotePaneNow() is { } remoteAfterUpload
            && Find(remoteAfterUpload, e => e.HasClass("sh-files-row") && RowName(e) == uploadName) is not null, 5000, "等远端列表刷新出上传的文件")) return;
        Check("上传完成后远端列表自动刷新，出现新文件",
            files.Remote.Navigator.CurrentPath == "/" && files.Remote.Navigator.Entries.Any(entry => entry.Name == uploadName),
            $"远端当前目录「{files.Remote.Navigator.CurrentPath}」，{files.Remote.Navigator.Entries.Count} 项");

        // 断点续传：把服务端上的文件截成前 1000 字节，再用「续传」选项上传一次，应当从 1000 字节处接着写、内容恢复完整
        File.WriteAllBytes(serverUpload, uploadBytes[..1000]);
        ITransferChannel resumeChannel = files.TransferChannel!;
        string resumeId = files.Transfer.EnqueueUpload(resumeChannel, localUpload, "/" + uploadName, new TransferOptions { Resume = true });
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Id == resumeId && task.Status == TransferStatus.Done), 10000, "等断点续传上传完成")) return;
        TransferTask? resumeTask = files.Transfer.Tasks.Value.FirstOrDefault(task => task.Id == resumeId);
        byte[] resumedBytes = File.Exists(serverUpload) ? File.ReadAllBytes(serverUpload) : [];
        Check("断点续传：服务端已有前半段时从断点接着传，传完文件内容完整",
            resumeTask is { Status: TransferStatus.Done } && resumeTask.TransferredBytes == uploadBytes.Length
            && resumedBytes.AsSpan().SequenceEqual(uploadBytes),
            resumeTask is null ? "没有续传任务"
                : $"续传任务 {resumeTask.TransferredBytes}/{resumeTask.TotalBytes} 字节 {resumeTask.Status}；服务端文件 {resumedBytes.Length} 字节");

        // 传输队列面板：列出任务（名称、方向、进度、状态）和「清空已完成」，可以折叠再展开
        Check("传输队列面板列出任务：文件名、方向、进度、状态和「清空已完成」按钮",
            Find(e => e.HasClass("sh-transfer-row") && e.TextContent.Contains(uploadName) && e.TextContent.Contains("上传")
                && e.TextContent.Contains("已完成") && e.TextContent.Contains("100%")) is not null
            && Find(e => e.HasClass("sh-transfer-clear") && e.TextContent.Contains("清空已完成")) is not null,
            Find(e => e.HasClass("sh-transfer-row"))?.TextContent.Trim() ?? "没找到传输任务行");
        var transferHead = Find(e => e.HasClass("sh-transfer-head"));
        if (transferHead is null) { Add("传输队列面板的标题栏", false, "没找到"); return; }
        _root.Input.DispatchClick(transferHead);
        if (!await Until(() => !files.Transfer.Expanded.Value && Find(e => e.HasClass("sh-transfer-list")) is null, 3000, "等传输队列折叠")) return;
        Check("点传输队列标题栏折叠面板，再点一次展开",
            Find(e => e.HasClass("sh-transfer-panel") && e.HasClass("is-collapsed")) is not null, "面板已折叠");
        _root.Input.DispatchClick(Find(e => e.HasClass("sh-transfer-head"))!);
        if (!await Until(() => files.Transfer.Expanded.Value && Find(e => e.HasClass("sh-transfer-row")) is not null, 3000, "等传输队列展开")) return;

        // 「← 下载」：删掉本地文件后选中远端文件下载回来，内容仍然一致，本地列表自动刷新
        File.Delete(localUpload);
        await files.Local.RefreshAsync();
        await Ui();
        var remoteUploadRow = RemotePaneNow() is { } pickPane
            ? Find(pickPane, e => e.HasClass("sh-files-row") && RowName(e) == uploadName) : null;
        if (remoteUploadRow is null) { Add("远端列表里的上传文件", false, "没找到 " + uploadName); return; }
        _root.Input.DispatchClick(remoteUploadRow);
        if (!await Until(() => files.Remote.SelectedName == uploadName, 3000, "等远端上传文件被选中")) return;
        await Ui();
        Check("远端选中文件后工具栏「向左传输」按钮可用，悬停提示显示来源和目标目录",
            FileBarButton("向左传输") is { } leftTip && !leftTip.HasClass("is-disabled")
            && (leftTip.GetAttribute("title") ?? "").Contains(uploadName, StringComparison.Ordinal)
            && (leftTip.GetAttribute("title") ?? "").Contains("→", StringComparison.Ordinal),
            FileBarButton("向左传输")?.GetAttribute("title") ?? "没找到向左传输按钮");
        var downloadButton = FileBarButton("向左传输");
        if (downloadButton is null) { Add("文件工具栏的「向左传输」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(downloadButton);
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Direction == TransferDirection.Download
                && task.Status == TransferStatus.Done), 10000, "等下载任务完成")) return;
        TransferTask? downloadTask = files.Transfer.Tasks.Value.FirstOrDefault(task => task.Direction == TransferDirection.Download);
        byte[] downloadedBytes = File.Exists(localUpload) ? File.ReadAllBytes(localUpload) : [];
        Check("「向左传输」把远端文件下载回本地当前目录，内容与上传的一致",
            downloadTask is { Status: TransferStatus.Done }
            && string.Equals(downloadTask.LocalPath, localUpload, StringComparison.OrdinalIgnoreCase)
            && downloadedBytes.AsSpan().SequenceEqual(uploadBytes),
            downloadTask is null ? "没有下载任务"
                : $"任务「{downloadTask.FileName}」{downloadTask.TransferredBytes}/{downloadTask.TotalBytes} 字节 {downloadTask.Status}；本地文件 {localUpload} 有 {downloadedBytes.Length} 字节");
        if (!await Until(() => LocalPaneNow() is { } localList
            && Find(localList, e => e.HasClass("sh-files-row") && RowName(e) == uploadName) is not null, 5000, "等本地列表刷新出下载的文件")) return;
        // 断点续传下载：把本地文件截成前 1000 字节，再用「续传」选项下载一次，应当只补剩下的部分、内容恢复完整
        File.WriteAllBytes(localUpload, uploadBytes[..1000]);
        string downloadResumeId = files.Transfer.EnqueueDownload(files.TransferChannel!, localUpload, "/" + uploadName, new TransferOptions { Resume = true });
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Id == downloadResumeId && task.Status == TransferStatus.Done), 10000, "等断点续传下载完成")) return;
        TransferTask? downloadResumeTask = files.Transfer.Tasks.Value.FirstOrDefault(task => task.Id == downloadResumeId);
        byte[] downloadResumedBytes = File.Exists(localUpload) ? File.ReadAllBytes(localUpload) : [];
        Check("断点续传下载：本地已有前半段时从断点接着下载，下载完文件内容完整",
            downloadResumeTask is { Status: TransferStatus.Done } && downloadResumeTask.TransferredBytes == uploadBytes.Length
            && downloadResumedBytes.AsSpan().SequenceEqual(uploadBytes),
            downloadResumeTask is null ? "没有续传下载任务"
                : $"续传下载任务 {downloadResumeTask.TransferredBytes}/{downloadResumeTask.TotalBytes} 字节 {downloadResumeTask.Status}；本地文件 {downloadResumedBytes.Length} 字节");
        await Task.Delay(200);
        await Ui();
        Shot("05g-file-transfer");

        // 失败重试：本地文件先不存在导致上传失败，队列里出现「重试」按钮；把文件补上再点「重试」，上传成功
        const string retryName = "retry-later.txt";
        string retryLocal = Path.Combine(transferTemp, retryName);
        string retryServer = Path.Combine(Environment.CurrentDirectory, "tools", "uiprobe", "work", "sftp", retryName);
        string retryId = files.Transfer.EnqueueUpload(files.TransferChannel!, retryLocal, "/" + retryName);
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Id == retryId && task.Status == TransferStatus.Failed)
            && Find(e => e.HasClass("sh-transfer-row") && e.TextContent.Contains(retryName) && e.TextContent.Contains("失败")) is not null, 10000, "等不存在的本地文件上传失败")) return;
        Check("传输队列摘要显示失败数",
            Find(e => e.HasClass("sh-transfer-summary") && e.TextContent.Contains("失败 1 项")) is not null,
            Find(e => e.HasClass("sh-transfer-summary"))?.TextContent.Trim() ?? "没找到摘要");
        // 折叠后也能看出异常
        var failHead = Find(e => e.HasClass("sh-transfer-head"));
        if (failHead is not null) _root.Input.DispatchClick(failHead);
        if (!await Until(() => !files.Transfer.Expanded.Value && Find(e => e.HasClass("sh-transfer-panel") && e.HasClass("is-collapsed")) is not null, 3000, "等折叠传输队列")) return;
        Check("传输队列折叠后摘要仍显示失败数",
            Find(e => e.HasClass("sh-transfer-summary") && e.TextContent.Contains("失败 1 项")) is not null,
            "折叠状态下的摘要");
        if (Find(e => e.HasClass("sh-transfer-head")) is { } failHeadAgain) _root.Input.DispatchClick(failHeadAgain);
        if (!await Until(() => files.Transfer.Expanded.Value, 3000, "等展开传输队列")) return;
        // 「清空已完成」只移除完成项，失败记录留下来继续重试
        var clearKeepingFailed = Find(e => e.HasClass("sh-transfer-clear"));
        if (clearKeepingFailed is null) { Add("清空已完成按钮（保留失败）", false, "没找到"); return; }
        _root.Input.DispatchClick(clearKeepingFailed);
        if (!await Until(() => files.Transfer.Tasks.Value.Count == 1 && files.Transfer.Tasks.Value[0].Id == retryId
            && files.Transfer.Tasks.Value[0].Status == TransferStatus.Failed
            && Find(e => e.HasClass("sh-transfer-row") && e.TextContent.Contains(retryName)) is not null, 3000, "等清空已完成保留失败任务")) return;
        Check("「清空已完成」只移除完成项，失败记录仍能定位和重试",
            files.Transfer.Tasks.Value.Count == 1 && Find(e => e.HasClass("sh-transfer-retry")) is not null,
            "队列里只剩失败的那一项");
        File.WriteAllText(retryLocal, "重试后上传的内容", new UTF8Encoding(false));
        await Ui();
        var retryRow = Find(e => e.HasClass("sh-transfer-row") && e.TextContent.Contains(retryName));
        var retryButton = retryRow is null ? null : Find(retryRow, e => e.HasClass("sh-transfer-retry"));
        if (retryButton is null) { Add("失败任务的「重试」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(retryButton);
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.Id == retryId && task.Status == TransferStatus.Done), 10000, "等点重试后上传成功")) return;
        Check("任务失败后队列里出现「重试」按钮，点它重新上传成功",
            File.Exists(retryServer) && File.ReadAllText(retryServer, Encoding.UTF8) == "重试后上传的内容",
            Find(e => e.HasClass("sh-transfer-row") && e.TextContent.Contains(retryName))?.TextContent.Trim() ?? "没找到任务行");

        // 点「清空已完成」清掉队列里已经结束的任务
        var clearTransferButton = Find(e => e.HasClass("sh-transfer-clear"));
        if (clearTransferButton is null) { Add("传输队列面板的「清空已完成」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(clearTransferButton);
        if (!await Until(() => files.Transfer.Tasks.Value.Count == 0 && Find(e => e.HasClass("sh-transfer-row")) is null, 3000, "等清空已完成")) return;
        Check("点「清空已完成」清掉已经结束的传输任务，列表变空", files.Transfer.Tasks.Value.Count == 0,
            Find(e => e.HasClass("sh-transfer-empty"))?.TextContent.Trim() ?? "传输队列列表已清空");

        // 收尾：删掉服务端上的测试文件和本地临时目录
        ITransferChannel? cleanupChannel = files.TransferChannel;
        if (cleanupChannel is not null)
        {
            await Task.Run(() =>
            {
                cleanupChannel.DeleteRemoteFile("/" + uploadName, CancellationToken.None);
                cleanupChannel.DeleteRemoteFile("/" + retryName, CancellationToken.None);
            });
            await Ui();
        }
        await files.Remote.RefreshAsync();
        await Ui();
        Check("删掉服务端上的测试文件后，对应路径的文件和远端列表里都没有了",
            !File.Exists(serverUpload) && !File.Exists(retryServer)
            && files.Remote.Navigator.Entries.All(entry => entry.Name != uploadName && entry.Name != retryName),
            $"{serverUpload} 存在={File.Exists(serverUpload)}，{retryServer} 存在={File.Exists(retryServer)}");
        try { Directory.Delete(transferTemp, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        // 4f. 书签：当前本地 / 远端目录加书签、点击书签跳转、删除书签（存到 文档\MyShell\bookmarks.json）
        if (!await files.Local.NavigateAsync(LocalFileSystem.DefaultDirectory())) { Add("本地一栏回到用户主目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        if (!await files.Remote.NavigateAsync("/docs")) { Add("远端一栏跳到 /docs", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        var addRemoteBookmark = RemotePaneNow() is { } bookmarkPane ? Find(bookmarkPane, e => e.HasClass("sh-files-bookmark-add")) : null;
        if (addRemoteBookmark is null) { Add("远端一栏的加书签按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(addRemoteBookmark);
        if (!await Until(() => _workspace.Bookmarks.Value.Any(bookmark => bookmark.Side == BookmarkSide.Remote && bookmark.Path == "/docs")
            && Find(e => e.HasClass("sh-bookmark") && e.TextContent.Contains("docs")) is not null, 3000, "等远端书签添加")) return;
        string bookmarksText = File.Exists(_workspace.Paths.Bookmarks) ? File.ReadAllText(_workspace.Paths.Bookmarks) : "";
        Check("给远端当前目录加书签：出现书签条并写进 bookmarks.json",
            _workspace.Bookmarks.Value.Any(bookmark => bookmark.Side == BookmarkSide.Remote && bookmark.Path == "/docs" && bookmark.Name == "docs")
            && bookmarksText.Contains("/docs", StringComparison.Ordinal) && bookmarksText.Contains("\"side\": \"remote\"", StringComparison.Ordinal),
            _workspace.Paths.Bookmarks);
        if (!await files.Remote.NavigateAsync("/")) { Add("远端一栏回到根目录", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        var remoteBookmarkChip = RemotePaneNow() is { } chipPane ? Find(chipPane, e => e.HasClass("sh-bookmark") && e.TextContent.Contains("docs")) : null;
        if (remoteBookmarkChip is null) { Add("远端一栏的书签", false, "没找到"); return; }
        _root.Input.DispatchClick(remoteBookmarkChip);
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/docs", 5000, "等点击书签跳到 /docs")) return;
        Check("点书签跳到书签对应的远端目录 /docs",
            files.Remote.Navigator.CurrentPath == "/docs"
            && Find(e => e.HasClass("sh-bookmark") && e.HasClass("is-active")) is not null,
            $"远端当前目录「{files.Remote.Navigator.CurrentPath}」");
        var removeRemoteBookmark = RemotePaneNow() is { } removeBookmarkPane ? Find(removeBookmarkPane, e => e.HasClass("sh-bookmark-remove")) : null;
        if (removeRemoteBookmark is null) { Add("书签上的删除按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(removeRemoteBookmark);
        if (!await Until(() => _workspace.Bookmarks.Value.All(bookmark => !(bookmark.Side == BookmarkSide.Remote && bookmark.Path == "/docs"))
            && Find(e => e.HasClass("sh-bookmark")) is null, 3000, "等远端书签删除")) return;
        string bookmarksAfterDelete = File.Exists(_workspace.Paths.Bookmarks) ? File.ReadAllText(_workspace.Paths.Bookmarks) : "";
        Check("点书签上的 × 删除书签：界面和 bookmarks.json 里都没有了",
            !bookmarksAfterDelete.Contains("/docs", StringComparison.Ordinal), "远端书签已删除");

        // 本地一栏也能加书签、删书签
        var addLocalBookmark = LocalPaneNow() is { } localBookmarkPane ? Find(localBookmarkPane, e => e.HasClass("sh-files-bookmark-add")) : null;
        if (addLocalBookmark is null) { Add("本地一栏的加书签按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(addLocalBookmark);
        if (!await Until(() => _workspace.Bookmarks.Value.Any(bookmark => bookmark.Side == BookmarkSide.Local), 3000, "等本地书签添加")) return;
        Bookmark localBookmark = _workspace.Bookmarks.Value.First(bookmark => bookmark.Side == BookmarkSide.Local);
        Check("给本地当前目录加书签：书签条出现在本地一栏",
            LocalPaneNow() is { } localBookmarkStrip
            && Find(localBookmarkStrip, e => e.HasClass("sh-bookmark") && e.TextContent.Contains(localBookmark.Name)) is not null,
            localBookmark.Path);
        var removeLocalBookmark = LocalPaneNow() is { } localRemovePane ? Find(localRemovePane, e => e.HasClass("sh-bookmark-remove")) : null;
        if (removeLocalBookmark is null) { Add("本地书签上的删除按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(removeLocalBookmark);
        if (!await Until(() => _workspace.Bookmarks.Value.All(bookmark => bookmark.Side != BookmarkSide.Local), 3000, "等本地书签删除")) return;

        // 4g. 权限对话框：右键远端文件 →「权限(P)…」打开，显示路径、八进制权限和 9 个复选框，点取消关掉
        if (!await files.Remote.NavigateAsync("/")) { Add("远端一栏回到根目录", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        var permissionRow = RemotePaneNow() is { } permissionPane ? Find(permissionPane, e => e.HasClass("sh-files-row") && RowName(e) == "file0.txt") : null;
        if (permissionRow is null) { Add("远端文件 file0.txt", false, "没找到"); return; }
        var permissionBox = permissionRow.BoundingRect;
        double permissionX = permissionBox.Left + Math.Min(40, permissionBox.Width / 2), permissionY = permissionBox.Top + permissionBox.Height / 2;
        Pointer(RawPointerEventType.Down, PointerButtons.Right, permissionX, permissionY);
        Pointer(RawPointerEventType.Up, PointerButtons.Right, permissionX, permissionY);
        if (!await Until(() => _workspace.ContextMenu.Peek() is not null && Find(e => e.HasClass("sh-contextmenu")) is not null, 3000, "等远端文件右键菜单")) return;
        await Ui();
        var remoteFileMenuItems = _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).ToList();
        var remoteFileMenu = remoteFileMenuItems.Select(item => item.Header).ToList();
        Check("远端文件右键菜单有下载、用记事本编辑、上传已修改的文件、权限",
            remoteFileMenu.Any(header => header.Contains("传输", StringComparison.Ordinal))
            && remoteFileMenu.Any(header => header.Contains("用记事本编辑", StringComparison.Ordinal))
            && remoteFileMenu.Any(header => header.Contains("上传已修改的文件", StringComparison.Ordinal))
            && remoteFileMenu.Any(header => header.Contains("权限", StringComparison.Ordinal))
            && remoteFileMenuItems.First(item => item.Header.Contains("上传已修改的文件", StringComparison.Ordinal)).IsEnabled == false,
            string.Join("、", remoteFileMenu) + "（没有可回传副本时「上传已修改的文件」禁用）");
        var permissionsItem = Find(e => e.Role == Role.MenuItem && e.IsVisible && e.TextContent.Contains("权限(P)…"));
        if (permissionsItem is null) { Add("右键菜单里的「权限(P)…」", false, "没找到"); return; }
        _root.Input.DispatchClick(permissionsItem);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is PermissionsDialog, 3000, "等权限对话框")) return;
        await Task.Delay(200);
        await Ui();
        var permissionDialog = (PermissionsDialog)_workspace.Dialogs.Current.Peek()!;
        var permissionRoot = Find(e => e.HasClass("sh-permissions"));
        var permissionCheckboxes = new List<Element>();
        if (permissionRoot is not null) Collect(permissionRoot, e => e.Role == Role.CheckBox, permissionCheckboxes);
        string octalText = "";
        if (permissionRoot is not null && Find(permissionRoot, e => e.HasClass("sh-permissions-octal")) is { } octalBox
            && Find(octalBox, e => e is InputElement) is InputElement octalInput)
            octalText = octalInput.Value;
        Check("右键远端文件打开权限对话框：显示路径、八进制权限和 9 个复选框",
            permissionDialog.Path == "/file0.txt" && permissionRoot is not null && permissionCheckboxes.Count == 9
            && UnixMode.TryParse(octalText, out int shownPermission) && shownPermission == permissionDialog.Mode,
            $"路径 {permissionDialog.Path}，八进制 {octalText}，复选框 {permissionCheckboxes.Count} 个");
        Shot("05h-permissions-dialog");
        var cancelPermissions = FindButton("取消");
        if (cancelPermissions is null) { Add("权限对话框的「取消」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(cancelPermissions);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等权限对话框关掉")) return;
        await Task.Delay(150);
        await Ui();
        Check("权限对话框点取消关掉", Find(e => e.HasClass("sh-permissions")) is null && _workspace.Dialogs.Current.Peek() is null, "对话框已关闭");

        // 4g2. 文件页的菜单、工具栏、快捷键与右键：按 Xftp 切换；查找只搜文件列表；返回原终端只切焦点
        Check("文件页菜单按 Xftp 顺序整组切换：文件、编辑、查看、命令、工具、窗口、帮助",
            _workspace.IsFileMode && MenuBar.CreateMenuTree(_workspace).Select(menu => menu.Header).SequenceEqual(new[] { "文件(F)", "编辑(E)", "查看(V)", "命令(C)", "工具(T)", "窗口(W)", "帮助(H)" }),
            string.Join("、", MenuBar.CreateMenuTree(_workspace).Select(menu => menu.Header)));
        var fileBarTitles = FindAll(e => e.HasClass("sh-toolbutton")).Select(e => e.GetAttribute("title") ?? "").ToList();
        Check("文件页工具栏是 Xftp 的一组：向左/向右传输、红终端、绿文件传输、本地选项卡，没有终端编码/字体/日志",
            fileBarTitles.Any(t => t.StartsWith("向左传输", StringComparison.Ordinal))
            && fileBarTitles.Any(t => t.StartsWith("向右传输", StringComparison.Ordinal))
            && fileBarTitles.Any(t => t.StartsWith("新建终端", StringComparison.Ordinal))
            && fileBarTitles.Any(t => t.StartsWith("新建文件传输", StringComparison.Ordinal))
            && fileBarTitles.Contains("本地选项卡")
            && !fileBarTitles.Contains("编码") && !fileBarTitles.Contains("字体")
            && !fileBarTitles.Any(t => t.StartsWith("开始记录", StringComparison.Ordinal) || t.StartsWith("停止记录", StringComparison.Ordinal)),
            "工具栏：" + string.Join(" / ", fileBarTitles));

        // 点击远端 file0.txt，确认焦点在文件列表
        if (RemotePaneNow() is { } shortcutPane && Find(shortcutPane, e => e.HasClass("sh-files-row") && RowName(e) == "file0.txt") is { } shortcutRow)
        {
            _root.Input.DispatchClick(shortcutRow);
            if (!await Until(() => files.Remote.SelectedName == "file0.txt", 3000, "等文件行被选中")) return;
        }
        await Ui();
        Press("down");
        if (!await Until(() => files.Remote.SelectedName == "file1.txt", 3000, "等方向键向下选中下一个文件")) return;
        Press("up");
        if (!await Until(() => files.Remote.SelectedName == "file0.txt", 3000, "等方向键向上选回上一个文件")) return;
        Check("文件列表方向键在当前栏选中行之间移动", files.Remote.SelectedName == "file0.txt", "下移 file0 → file1，上移回到 file0");
        await _workspace.Platform.Clipboard.SetTextAsync("");
        await Ui();
        Press("ctrl+shift+f");
        if (!await Until(() => _workspace.Notice.Value?.Contains("已复制路径", StringComparison.Ordinal) == true, 3000, "等 Ctrl+Shift+F 复制路径")) return;
        string? filePathClipboard = await _workspace.Platform.Clipboard.GetTextAsync();
        await Ui();
        Check("文件页 Ctrl+Shift+F 复制所选路径而不是打开终端查找", filePathClipboard == "/file0.txt" && session.SearchState == (0, 0),
            $"剪贴板「{filePathClipboard}」，终端查找 {session.SearchState}");
        Press("ctrl+shift+r");
        if (!await Until(() => _workspace.Notice.Value?.Contains("已复制文件夹路径", StringComparison.Ordinal) == true, 3000, "等 Ctrl+Shift+R 复制文件夹路径")) return;
        string? folderPathClipboard = await _workspace.Platform.Clipboard.GetTextAsync();
        await Ui();
        Check("文件页 Ctrl+Shift+R 复制当前文件夹路径", folderPathClipboard == "/", $"剪贴板「{folderPathClipboard}」");

        // Ctrl+F：搜索文件列表（不搜背后的终端），Esc 清除并回到文件列表
        Press("ctrl+f");
        if (!await Until(() => Find(e => e.HasClass("sh-findbar")) is { } bar && Find(bar, e => e is InputElement) is { } && _root.FocusManager.FocusedElement is InputElement, 3000, "等文件查找栏聚焦")) return;
        Type("file2");
        if (!await Until(() => files.Remote.VisibleEntries.Select(entry => entry.Name).SequenceEqual(new[] { "file2.txt" }), 3000, "等文件查找过滤列表")) return;
        var fileFindBar = Find(e => e.HasClass("sh-findbar"));
        Check("文件页查找只过滤当前文件列表并显示匹配数（不沿关联关系读取终端查找）",
            fileFindBar is not null && fileFindBar.TextContent.Contains("1 / 1")
            && session.SearchState == (0, 0),
            $"查找栏「{fileFindBar?.TextContent.Trim()}」，终端查找 {session.SearchState}");
        Press("esc");
        if (!await Until(() => files.Remote.Filter.Length == 0 && files.Remote.VisibleEntries.Count == 7
            && _root.FocusManager.FocusedElement is { } focusedList && focusedList.HasClass("sh-files-list"), 3000, "等 Esc 清掉文件查找并回到列表")) return;

        // 查找栏：清除条件与关闭整栏分开；隐藏后查找命令先显示再聚焦；简洁布局里也能退出
        Press("ctrl+f");
        if (!await Until(() => _root.FocusManager.FocusedElement is InputElement, 3000, "等文件查找栏再次聚焦")) return;
        Type("file2");
        if (!await Until(() => files.Remote.Filter == "file2", 3000, "等过滤词写入")) return;
        var clearFind = Find(e => e.HasClass("sh-findbar-button") && e.GetAttribute("title") == "清除查找");
        if (clearFind is null) { Add("查找栏的清除按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(clearFind);
        if (!await Until(() => files.Remote.Filter.Length == 0 && Find(e => e.HasClass("sh-findbar")) is not null, 3000, "等清除查找条件")) return;
        var closeFind = Find(e => e.HasClass("sh-findbar-close"));
        if (closeFind is null) { Add("查找栏的关闭按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(closeFind);
        if (!await Until(() => !_workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is null, 3000, "等关闭整条查找栏")) return;
        await Task.Delay(150);
        await Ui();
        _workspace.RunCommand(ShellCommands.Find);
        if (!await Until(() => _workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is not null, 3000, "等查找命令重新显示查找栏")) return;
        await Task.Delay(150);
        await Ui();
        Check("查找栏区分清除条件与关闭整栏，隐藏后查找命令先显示再聚焦",
            _root.FocusManager.FocusedElement is InputElement && Find(e => e.HasClass("sh-findbar")) is { } reopened && Find(reopened, e => e == _root.FocusManager.FocusedElement) is not null,
            Describe(_root.FocusManager.FocusedElement));
        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();
        _workspace.RunCommand(ShellCommands.Find);
        if (!await Until(() => _workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is not null && _root.FocusManager.FocusedElement is InputElement, 3000, "等简洁布局里显示查找栏")) return;
        Press("esc");
        await Task.Delay(150);
        await Ui();
        Check("简洁布局模式下也能显示查找栏并退出查找回到文件列表",
            _workspace.SimpleLayout.Value && files.Remote.Filter.Length == 0 && _root.FocusManager.FocusedElement is not InputElement,
            Describe(_root.FocusManager.FocusedElement));
        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();

        // F5 刷新焦点栏；Alt+←/→ 在当前栏后退 / 前进
        string refreshDir = Path.Combine(Path.GetTempPath(), "myshell-uiprobe-refresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(refreshDir);
        if (!await files.Local.NavigateAsync(refreshDir)) { Add("本地一栏跳到刷新测试目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        await Ui();
        files.SetActiveSide(FileSide.Local);
        await Ui();
        File.WriteAllText(Path.Combine(refreshDir, "refreshed-later.txt"), "x");
        Press("f5");
        if (!await Until(() => files.Local.Navigator.Entries.Any(entry => entry.Name == "refreshed-later.txt"), 5000, "等 F5 刷新本地列表")) return;
        Check("文件页 F5 刷新焦点栏（不重连）", files.Local.Navigator.Entries.Any(entry => entry.Name == "refreshed-later.txt"),
            "新放进目录的文件出现在列表里");
        files.SetActiveSide(FileSide.Remote);
        if (!await files.Remote.NavigateAsync("/子目录")) { Add("远端进入子目录", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        Press("alt+left");
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/", 3000, "等 Alt+← 在远端栏后退")) return;
        Press("alt+right");
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/子目录", 3000, "等 Alt+→ 在远端栏前进")) return;
        Check("文件页 Alt+← / Alt+→ 在当前栏后退 / 前进", files.Remote.Navigator.CurrentPath == "/子目录", files.Remote.Navigator.CurrentPath);
        Press("alt+left");
        if (!await Until(() => files.Remote.Navigator.CurrentPath == "/", 3000, "等回到根目录")) return;

        // Ctrl+C / Ctrl+V：文件列表复制粘贴（本地到本地）
        string copySrc = Path.Combine(Path.GetTempPath(), "myshell-uiprobe-copy-src-" + Guid.NewGuid().ToString("N"));
        string copyDst = Path.Combine(Path.GetTempPath(), "myshell-uiprobe-copy-dst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(copySrc);
        Directory.CreateDirectory(copyDst);
        File.WriteAllText(Path.Combine(copySrc, "copy-me.txt"), "复制内容", new UTF8Encoding(false));
        if (!await files.Local.NavigateAsync(copySrc)) { Add("本地一栏跳到复制来源目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        await Ui();
        if (LocalPaneNow() is { } copyPane && Find(copyPane, e => e.HasClass("sh-files-row") && RowName(e) == "copy-me.txt") is { } copyRow)
        {
            _root.Input.DispatchClick(copyRow);
            if (!await Until(() => files.Local.SelectedName == "copy-me.txt", 3000, "等本地文件被选中")) return;
        }
        Press("ctrl+c");
        if (!await Until(() => _workspace.Notice.Value?.Contains("已复制 1 项", StringComparison.Ordinal) == true && _workspace.FileClipboard.Count == 1, 3000, "等文件列表复制")) return;
        if (!await files.Local.NavigateAsync(copyDst)) { Add("本地一栏跳到粘贴目标目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        await Ui();
        if (LocalPaneNow() is { } pastePane && Find(pastePane, e => e.HasClass("sh-files-list")) is { } pasteList) pasteList.Focus();
        files.SetActiveSide(FileSide.Local);
        await Ui();
        Press("ctrl+v");
        if (!await Until(() => File.Exists(Path.Combine(copyDst, "copy-me.txt")), 5000, "等 Ctrl+V 粘贴文件")) return;
        Check("文件列表 Ctrl+C / Ctrl+V 复制粘贴文件项", File.ReadAllText(Path.Combine(copyDst, "copy-me.txt")) == "复制内容", "copy-me.txt 出现在目标目录");
        try { Directory.Delete(refreshDir, recursive: true); Directory.Delete(copySrc, recursive: true); Directory.Delete(copyDst, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        // 空白处右键：书签 / 刷新 / 在终端中打开当前目录 / 返回原终端
        if (!await files.Local.NavigateAsync(LocalFileSystem.DefaultDirectory())) { Add("本地一栏回到用户主目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        if (!await files.Remote.NavigateAsync("/")) { Add("远端一栏回到根目录", false, files.Remote.Navigator.Error ?? "打不开"); return; }
        await Ui();
        if (RemotePaneNow() is { } blankPane && Find(blankPane, e => e.HasClass("sh-files-list")) is { } blankList)
        {
            var blankBox = blankList.BoundingRect;
            double blankX = blankBox.Left + 40, blankY = blankBox.Bottom - 8;
            await Ui();
            Pointer(RawPointerEventType.Down, PointerButtons.Right, blankX, blankY);
            Pointer(RawPointerEventType.Up, PointerButtons.Right, blankX, blankY);
            if (!await Until(() => _workspace.ContextMenu.Peek() is not null, 3000, "等远端空白处右键菜单")) return;
            await Ui();
            var blankHeaders = _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).Select(item => item.Header).ToList();
            Check("列表空白处右键：书签、文件夹路径、刷新、在终端中打开当前目录、返回原终端",
                blankHeaders.Any(h => h.Contains("书签", StringComparison.Ordinal))
                && blankHeaders.Any(h => h.Contains("复制文件夹路径", StringComparison.Ordinal))
                && blankHeaders.Any(h => h.Contains("刷新", StringComparison.Ordinal))
                && blankHeaders.Any(h => h.Contains("在终端中打开当前目录", StringComparison.Ordinal))
                && blankHeaders.Any(h => h.Contains("返回原终端", StringComparison.Ordinal)),
                string.Join("、", blankHeaders));
            await Task.Delay(100);
            await Ui();
            Press("esc");
            if (!await Until(() => Find(e => e.HasClass("sh-context-backdrop")) is null, 3000, "等空白处右键菜单关掉")) return;
        }

        // 返回原终端：只切焦点，不改目录、不发送命令
        int cdOccurrencesBefore = Occurrences(session.ScreenText, "cd '");
        var returnToTerminalButton = Find(e => e.HasClass("sh-toolbutton") && e.GetAttribute("title") == "返回原终端");
        if (returnToTerminalButton is null) { Add("文件工具栏的「返回原终端」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(returnToTerminalButton);
        if (!await Until(() => _workspace.ActiveTab == tab, 3000, "等返回原终端")) return;
        await Task.Delay(200);
        await Ui();
        Check("返回原终端只把焦点切回终端，不发送 cd 命令、不改目录",
            _workspace.ActiveTab == tab && Occurrences(session.ScreenText, "cd '") == cdOccurrencesBefore
            && _root.FocusManager.FocusedElement is DrawingSurfaceElement,
            $"屏幕上的 cd 次数 {Occurrences(session.ScreenText, "cd '")}，焦点 {Describe(_root.FocusManager.FocusedElement)}");
        _workspace.Activate(filesTab.Id);
        await Ui();

        // 同名覆盖确认：目标已存在时先问，取消后两端不变；确认才覆盖
        string overwriteLocalDir = Path.Combine(Path.GetTempPath(), "myshell-uiprobe-overwrite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(overwriteLocalDir);
        string overwriteLocal = Path.Combine(overwriteLocalDir, "overwrite-probe.txt");
        File.WriteAllText(overwriteLocal, "版本一", new UTF8Encoding(false));
        string overwriteServer = Path.Combine(Environment.CurrentDirectory, "tools", "uiprobe", "work", "sftp", "overwrite-probe.txt");
        if (!await files.Local.NavigateAsync(overwriteLocalDir)) { Add("本地一栏跳到覆盖测试目录", false, files.Local.Navigator.Error ?? "打不开"); return; }
        await Ui();
        if (LocalPaneNow() is { } overwritePane && Find(overwritePane, e => e.HasClass("sh-files-row") && RowName(e) == "overwrite-probe.txt") is { } overwriteRow)
        {
            _root.Input.DispatchClick(overwriteRow);
            if (!await Until(() => files.Local.SelectedName == "overwrite-probe.txt", 3000, "等覆盖测试文件被选中")) return;
        }
        _root.Input.DispatchClick(FileBarButton("向右传输")!);
        if (!await Until(() => files.Transfer.Tasks.Value.Any(task => task.RemotePath == "/overwrite-probe.txt" && task.Status == TransferStatus.Done)
            && File.Exists(overwriteServer), 8000, "等首次上传完成")) return;
        File.WriteAllText(overwriteLocal, "版本二", new UTF8Encoding(false));
        await files.Local.RefreshAsync();
        await Ui();
        if (LocalPaneNow() is { } overwritePane2 && Find(overwritePane2, e => e.HasClass("sh-files-row") && RowName(e) == "overwrite-probe.txt") is { } overwriteRow2) _root.Input.DispatchClick(overwriteRow2);
        if (!await Until(() => files.Local.SelectedName == "overwrite-probe.txt", 3000, "等覆盖测试文件再次选中")) return;
        _root.Input.DispatchClick(FileBarButton("向右传输")!);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is ConfirmDialog, 3000, "等同名覆盖确认")) return;
        var overwriteDialog = (ConfirmDialog)_workspace.Dialogs.Current.Peek()!;
        Check("目标存在同名文件时先确认，说明目标路径", overwriteDialog.Description?.Contains("/overwrite-probe.txt", StringComparison.Ordinal) == true
            && overwriteDialog.Description?.Contains(overwriteLocal, StringComparison.Ordinal) == true, overwriteDialog.Description ?? "");
        _root.Input.DispatchClick(FindButton("取消")!);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null && _workspace.Notice.Value?.Contains("已取消上传", StringComparison.Ordinal) == true, 3000, "等取消覆盖")) return;
        Check("取消覆盖后远端内容不变", File.ReadAllText(overwriteServer) == "版本一", File.ReadAllText(overwriteServer));
        _root.Input.DispatchClick(FileBarButton("向右传输")!);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is ConfirmDialog, 3000, "等第二次同名覆盖确认")) return;
        _root.Input.DispatchClick(FindButton("覆盖")!);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null && File.Exists(overwriteServer) && File.ReadAllText(overwriteServer) == "版本二", 8000, "等覆盖上传完成")) return;
        Check("确认覆盖后远端文件内容更新", File.ReadAllText(overwriteServer) == "版本二", "远端内容为版本二");
        var overwriteCleanupChannel = files.TransferChannel;
        if (overwriteCleanupChannel is not null)
        {
            await Task.Run(() => overwriteCleanupChannel.DeleteRemoteFile("/overwrite-probe.txt", CancellationToken.None));
            await Ui();
        }
        await files.Remote.RefreshAsync();
        await files.Local.NavigateAsync(LocalFileSystem.DefaultDirectory());
        await Ui();
        try { Directory.Delete(overwriteLocalDir, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        // 4h. 与终端联动：右键远端目录 →「在终端中打开」，把 cd 命令发给复用的那个终端标签的会话
        var directoryMenuRow = RemotePaneNow() is { } directoryPane ? Find(directoryPane, e => e.HasClass("sh-files-row") && RowName(e) == "docs") : null;
        if (directoryMenuRow is null) { Add("远端目录 docs", false, "没找到"); return; }
        var directoryBox = directoryMenuRow.BoundingRect;
        double directoryX = directoryBox.Left + Math.Min(40, directoryBox.Width / 2), directoryY = directoryBox.Top + directoryBox.Height / 2;
        Pointer(RawPointerEventType.Down, PointerButtons.Right, directoryX, directoryY);
        Pointer(RawPointerEventType.Up, PointerButtons.Right, directoryX, directoryY);
        if (!await Until(() => _workspace.ContextMenu.Peek() is not null && Find(e => e.HasClass("sh-contextmenu")) is not null, 3000, "等远端目录右键菜单")) return;
        await Ui();
        var directoryMenu = _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).Select(item => item.Header).ToList();
        Check("远端目录右键菜单有「在终端中打开」和「权限」",
            directoryMenu.Any(header => header.Contains("在终端中打开", StringComparison.Ordinal))
            && directoryMenu.Any(header => header.Contains("权限", StringComparison.Ordinal)),
            string.Join("、", directoryMenu));
        var openInTerminalItem = Find(e => e.Role == Role.MenuItem && e.IsVisible && e.TextContent.Contains("在终端中打开"));
        if (openInTerminalItem is null) { Add("右键菜单里的「在终端中打开」", false, "没找到"); return; }
        _root.Input.DispatchClick(openInTerminalItem);
        if (!await Until(() => _workspace.ActiveTab == tab
            && session.ScreenText.Contains("cd '/docs'", StringComparison.Ordinal)
            && _workspace.Notice.Value?.Contains("cd '/docs'", StringComparison.Ordinal) == true, 5000, "等切到终端并发送 cd 命令")) return;
        Check("右键远端目录「在终端中打开」：切到目的终端并发送 cd '/docs' 命令",
            _workspace.ActiveTab == tab && session.ScreenText.Contains("cd '/docs'", StringComparison.Ordinal),
            "已切换到终端，屏幕上出现 cd '/docs'");
        await Until(() => Find(e => e.HasClass("sh-context-backdrop")) is null, 3000, "等右键菜单关掉");

        // 关掉文件标签，切回原来的终端标签
        _workspace.CloseTab(filesTab.Id);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeFiles && _workspace.ActiveTab == tab, 5000, "等文件标签关掉并切回终端标签")) return;
        tab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();
        Check("关闭文件标签后回到终端标签，终端仍然连着", _workspace.ActiveTab == tab && tab.State.Value == ConnectionState.Connected,
            $"当前标签「{_workspace.ActiveTab?.Title.Value}」，连接状态 {tab.State.Value}");

        // 4i. 终端当前目录（OSC 7）传给文件页；绿色按钮、窗口菜单、Ctrl+Alt+F 三者同目标，重复打开不建同名标签
        if (!await Until(() => session.CurrentDirectory == "/docs", 4000, "等终端当前目录 OSC 7 报告 /docs")) return;
        Check("终端通过 OSC 7 报告当前目录，打开文件页时使用它", session.CurrentDirectory == "/docs", session.CurrentDirectory);
        var greenButton = Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建文件传输", StringComparison.Ordinal));
        if (greenButton is null) { Add("工具栏绿色文件传输按钮", false, "没找到"); return; }
        Check("工具栏绿色按钮提示「新建文件传输」并可用", !greenButton.HasClass("is-disabled"), "提示：" + greenButton.GetAttribute("title"));
        int tabsBeforeGreen = _workspace.Tabs.Value.Count;
        _root.Input.DispatchClick(greenButton);
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } greenTab && greenTab.SourceTab == tab
            && greenTab.FilesState is { } && greenTab.FilesState.Connection.Value == ConnectionState.Connected
            && greenTab.FilesState.Remote.Navigator.CurrentPath == "/docs", 10000, "等绿色按钮打开文件页并定位到 /docs")) return;
        var greenFileTab = _workspace.ActiveTab!;
        Check("绿色按钮单击直接进入当前主机的文件界面，主机、端口、账户与终端一致并定位到终端当前目录",
            _workspace.Tabs.Value.Count == tabsBeforeGreen + 1 && greenFileTab.Title.Value.Contains("文件传输")
            && greenFileTab.Detail?.Contains("tester@", StringComparison.Ordinal) == true && greenFileTab.Detail.Contains("127.0.0.1", StringComparison.Ordinal)
            && Find(e => e.HasClass("sh-tab") && e.HasClass("is-active") && (e.GetAttribute("title") ?? "").Contains("tester@", StringComparison.Ordinal) && (e.GetAttribute("title") ?? "").Contains("127.0.0.1", StringComparison.Ordinal)) is not null,
            $"标签「{greenFileTab.Title.Value}」，悬停「{greenFileTab.Detail}」，远端目录 {greenFileTab.FilesState?.Remote.Navigator.CurrentPath}");
        // 文件页再点绿色按钮：返回当前文件标签，不重复建同名标签
        int afterGreen = _workspace.Tabs.Value.Count;
        var greenOnFile = Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建文件传输", StringComparison.Ordinal));
        if (greenOnFile is not null) _root.Input.DispatchClick(greenOnFile);
        await Task.Delay(200);
        await Ui();
        Check("在文件页再点绿色按钮返回当前文件标签，不重复建同名文件标签",
            _workspace.Tabs.Value.Count == afterGreen && _workspace.ActiveTab == greenFileTab,
            $"标签数 {_workspace.Tabs.Value.Count}");
        _workspace.CloseTab(greenFileTab.Id);
        if (!await Until(() => _workspace.ActiveTab == tab && _workspace.Tabs.Value.Count == tabsBeforeGreen, 3000, "等关闭绿色文件页")) return;
        // 窗口菜单 → 新建文件传输
        var windowTop = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("窗口"));
        if (windowTop is not null)
        {
            _root.Input.DispatchClick(windowTop);
            if (!await Until(() => Find(e => e.HasClass("sh-menu-surface")) is not null, 3000, "等窗口菜单展开")) return;
            await Task.Delay(80);
            await Ui();
            var menuRoot = Find(e => e.HasClass("sh-menu-surface"));
            var newTransferItem = menuRoot is null ? null : Find(menuRoot, e => e.Role == Role.MenuItem && e.TextContent.Contains("新建文件传输"));
            if (newTransferItem is not null) _root.Input.DispatchClick(newTransferItem);
        }
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } menuFileTab && menuFileTab.SourceTab == tab
            && menuFileTab.FilesState?.Connection.Value == ConnectionState.Connected
            && menuFileTab.FilesState.Remote.Navigator.CurrentPath == "/docs", 10000, "等窗口菜单打开文件页")) return;
        Check("窗口菜单「新建文件传输」与绿色按钮同目标（同一主机、定位到 /docs）",
            _workspace.ActiveTab?.SourceTab == tab && _workspace.ActiveTab?.FilesState?.Remote.Navigator.CurrentPath == "/docs",
            $"当前文件标签「{_workspace.ActiveTab?.Title.Value}」，路径 {_workspace.ActiveTab?.FilesState?.Remote.Navigator.CurrentPath}");
        _workspace.CloseTab(_workspace.ActiveTab!.Id);
        if (!await Until(() => _workspace.ActiveTab == tab, 3000, "等关闭菜单文件页")) return;
        // Ctrl+Alt+F
        Press("ctrl+alt+f");
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } keyFileTab && keyFileTab.SourceTab == tab
            && keyFileTab.FilesState?.Connection.Value == ConnectionState.Connected
            && keyFileTab.FilesState.Remote.Navigator.CurrentPath == "/docs", 10000, "等 Ctrl+Alt+F 打开文件页")) return;
        Check("Ctrl+Alt+F 与绿色按钮、窗口菜单同目标（同一主机、定位到 /docs）",
            _workspace.ActiveTab?.SourceTab == tab && _workspace.ActiveTab?.FilesState?.Remote.Navigator.CurrentPath == "/docs",
            $"当前文件标签「{_workspace.ActiveTab?.Title.Value}」，路径 {_workspace.ActiveTab?.FilesState?.Remote.Navigator.CurrentPath}");
        _workspace.CloseTab(_workspace.ActiveTab!.Id);
        if (!await Until(() => _workspace.ActiveTab == tab, 3000, "等关闭快捷键文件页")) return;

        // 4j. 红色按钮 / 窗口菜单 / Ctrl+Alt+T：从文件页按当前主机的连接信息新建远程终端并获得焦点
        first.Password = _workspace.Protector.Protect(Program.ProbePassword);
        _workspace.SaveSession(first);
        Press("ctrl+alt+f");
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } redSourceFile && redSourceFile.FilesState?.Connection.Value == ConnectionState.Connected, 10000, "等打开红色按钮测试用的文件页")) return;
        var redFileTab = _workspace.ActiveTab!;

        async Task NewRemoteTerminalAsync(string what, Action trigger)
        {
            int beforeCount = _workspace.Tabs.Value.Count;
            var beforeActive = _workspace.ActiveTab!;
            trigger();
            if (!await Until(() => _workspace.Tabs.Value.Count == beforeCount + 1
                && _workspace.ActiveTab is { Kind: TabKind.Terminal } created && created.Id != tab.Id && created.SourceTab is null
                && created.State.Value == ConnectionState.Connected, 15000, "等" + what + "新建远程终端")) return;
            var createdTab = _workspace.ActiveTab!;
            Check(what + "：按当前文件会话的主机新建远程终端（标题可辨认主机，不悄悄进入本机）",
                createdTab.Connection is TerminalConnection && createdTab.Entry.Host == "127.0.0.1" && createdTab.Entry.Port == Program.ProbePort
                && createdTab.Entry.UserName == "tester"
                && createdTab.Title.Value.Contains("127.0.0.1", StringComparison.Ordinal)
                && createdTab.Detail?.Contains("tester@", StringComparison.Ordinal) == true,
                $"新终端「{createdTab.Title.Value}」，连接 {createdTab.Connection?.GetType().Name}，主机 {createdTab.Entry.Host}:{createdTab.Entry.Port}");
            await Task.Delay(250);
            await Ui();
            Check(what + "：新远程终端拿到键盘焦点", _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));
            _workspace.CloseTab(createdTab.Id);
            if (!await Until(() => _workspace.Tabs.Value.Contains(beforeActive), 3000, "等关掉新建终端")) return;
            _workspace.Activate(beforeActive.Id);
            await Task.Delay(150);
            await Ui();
        }

        var redButton = Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建终端", StringComparison.Ordinal));
        if (redButton is null) { Add("工具栏红色终端按钮", false, "没找到"); return; }
        await NewRemoteTerminalAsync("红色终端按钮", () => _root.Input.DispatchClick(redButton));

        await Ui();
        int tabsBeforeWindowRed = _workspace.Tabs.Value.Count;
        var windowTopForRed = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("窗口"));
        if (windowTopForRed is null) { Add("菜单栏的「窗口」菜单", false, "没找到"); return; }
        _root.Input.DispatchClick(windowTopForRed);
        if (!await Until(() => Find(e => e.HasClass("sh-menu-surface")) is not null, 3000, "等窗口菜单展开")) return;
        await Task.Delay(80);
        await Ui();
        var windowMenuRoot = Find(e => e.HasClass("sh-menu-surface"));
        var newTerminalRow = windowMenuRoot is null ? null : Find(windowMenuRoot, e => e.Role == Role.MenuItem && e.TextContent.Contains("新建终端"));
        if (newTerminalRow is null) { Add("窗口菜单里的「新建终端」条目", false, "没找到"); return; }
        _root.Input.DispatchClick(newTerminalRow);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeWindowRed + 1
            && _workspace.ActiveTab is { Kind: TabKind.Terminal } windowCreated && windowCreated.Id != tab.Id && windowCreated.SourceTab is null
            && windowCreated.State.Value == ConnectionState.Connected, 15000, "等窗口菜单新建远程终端")) return;
        var windowCreatedTab = _workspace.ActiveTab!;
        Check("窗口菜单「新建终端」：按当前文件会话的主机新建远程终端（标题可辨认主机，不悄悄进入本机）",
            windowCreatedTab.Connection is TerminalConnection && windowCreatedTab.Entry.Host == "127.0.0.1" && windowCreatedTab.Entry.Port == Program.ProbePort
            && windowCreatedTab.Entry.UserName == "tester" && windowCreatedTab.Title.Value.Contains("127.0.0.1", StringComparison.Ordinal),
            $"新终端「{windowCreatedTab.Title.Value}」，连接 {windowCreatedTab.Connection?.GetType().Name}");
        await Task.Delay(250);
        await Ui();
        Check("窗口菜单「新建终端」：新远程终端拿到键盘焦点", _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));
        _workspace.CloseTab(windowCreatedTab.Id);
        if (!await Until(() => _workspace.Tabs.Value.Contains(redFileTab), 3000, "等关掉窗口菜单新建的终端")) return;
        _workspace.Activate(redFileTab.Id);
        await Task.Delay(150);
        await Ui();

        await NewRemoteTerminalAsync("Ctrl+Alt+T", () => Press("ctrl+alt+t"));

        _workspace.CloseTab(redFileTab.Id);
        if (!await Until(() => _workspace.ActiveTab == tab, 3000, "等关闭红色按钮测试文件页")) return;

        // 4k. 导入的首选文件视图（SFTP）先出现文件界面；文件页的终端入口指向同一主机；独立 FTP 不冒充远端终端
        var preferredEntry = new SessionEntry
        {
            Name = "首选文件-探针",
            Host = "127.0.0.1",
            Port = Program.ProbePort,
            UserName = "tester",
            Protocol = SessionProtocol.Ssh,
            OpenAs = PreferredView.Files,
        };
        preferredEntry.Password = _workspace.Protector.Protect(Program.ProbePassword);
        _workspace.OpenEntry(preferredEntry);
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } prefTab && prefTab.SourceTab is not null
            && prefTab.FilesState?.Connection.Value == ConnectionState.Connected, 15000, "等首选文件视图先出现文件界面")) return;
        var prefFileTab = _workspace.ActiveTab!;
        var prefSource = prefFileTab.SourceTab!;
        Check("首选文件视图的 SFTP 会话：连上后先出现文件界面，来源终端仍在，主机账户一致",
            prefSource.Entry.Host == "127.0.0.1" && prefSource.Entry.Port == Program.ProbePort && prefFileTab.Entry.UserName == "tester"
            && prefFileTab.Title.Value.Contains("文件传输") && prefFileTab.Detail?.Contains("tester@", StringComparison.Ordinal) == true,
            $"当前「{prefFileTab.Title.Value}」，来源终端「{prefSource.Title.Value}」");
        // 文件端的终端入口指向同一主机
        int prefTabsBefore = _workspace.Tabs.Value.Count;
        var prefRedButton = Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建终端", StringComparison.Ordinal));
        if (prefRedButton is null) { Add("首选文件页的红色终端按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(prefRedButton);
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Terminal } prefNewTerminal && prefNewTerminal.Id != prefSource.Id
            && _workspace.Tabs.Value.Count == prefTabsBefore + 1 && prefNewTerminal.State.Value == ConnectionState.Connected, 15000, "等首选文件页新建终端")) return;
        Check("首选文件页的红色终端按钮按同一主机新建远程终端",
            _workspace.ActiveTab?.Entry.Host == "127.0.0.1" && _workspace.ActiveTab?.Entry.Port == Program.ProbePort
            && _workspace.ActiveTab?.Connection is TerminalConnection,
            $"新终端「{_workspace.ActiveTab?.Title.Value}」主机 {_workspace.ActiveTab?.Entry.Host}:{_workspace.ActiveTab?.Entry.Port}");
        _workspace.CloseTab(_workspace.ActiveTab!.Id);
        if (!await Until(() => _workspace.Tabs.Value.Contains(prefFileTab), 3000, "等关闭首选文件页新建终端")) return;
        _workspace.CloseTab(prefFileTab.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(prefFileTab), 3000, "等关闭首选文件页");
        _workspace.CloseTab(prefSource.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(prefSource), 3000, "等关闭首选文件来源终端");
        _workspace.Activate(tab.Id);
        await Ui();

        // 独立 FTP 文件页：没有对应终端，红按钮灰显，不把本地终端冒充远端
        var ftpProbeEntry = new SessionEntry { Name = "ftp-探针", Protocol = SessionProtocol.Ftp, Host = "127.0.0.1", Port = 1, UserName = "u" };
        ftpProbeEntry.Password = _workspace.Protector.Protect("p");
        var ftpProbeTab = _workspace.OpenEntry(ftpProbeEntry);
        if (ftpProbeTab is null) { Add("打开 FTP 文件标签", false, "没打开"); return; }
        await Task.Delay(200);
        await Ui();
        var ftpRedButton = Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建终端", StringComparison.Ordinal));
        Check("独立 FTP 文件页没有对应终端：新建终端按钮灰显，窗口菜单的终端项禁用",
            _workspace.CanNewTerminal == false && ftpRedButton is not null && ftpRedButton.HasClass("is-disabled"),
            $"CanNewTerminal={_workspace.CanNewTerminal}，按钮禁用={ftpRedButton?.HasClass("is-disabled")}");
        _workspace.RunCommand(ShellCommands.NewTerminal);
        Check("独立 FTP 文件页请求新建终端时明确提示没有对应终端，不进入本机", _workspace.NoticeIsError.Value && _workspace.Notice.Value?.Contains("没有对应的终端", StringComparison.Ordinal) == true,
            _workspace.Notice.Value ?? "");
        _workspace.CloseTab(ftpProbeTab.Id);
        if (!await Until(() => !_workspace.Tabs.Value.Contains(ftpProbeTab), 3000, "等关闭 FTP 文件页")) return;
        _workspace.Activate(tab.Id);
        await Ui();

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

        // 6b. 分屏布局、简洁布局模式、标签管理器、多窗格全屏
        Check("默认是单窗格布局，只有一个终端画布",
            _workspace.PaneLayout.Value == LayoutMode.Single
            && FindAll(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100).Count == 1,
            $"布局 {_workspace.PaneLayout.Value}");
        _workspace.RunCommand(ShellCommands.ChangeLayout);
        await Task.Delay(250);
        await Ui();
        var panesTwoColumns = FindAll(e => e.HasClass("sh-pane"));
        var canvasesTwoColumns = FindAll(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100);
        Check("更改布局切到两栏：出现两个窗格、两个终端画布",
            _workspace.PaneLayout.Value == LayoutMode.TwoColumns && panesTwoColumns.Count == 2 && canvasesTwoColumns.Count == 2,
            $"{panesTwoColumns.Count} 个窗格，{canvasesTwoColumns.Count} 个画布");
        Shot("06a-layout-two-columns");
        if (panesTwoColumns.Count >= 2)
        {
            var secondPane = panesTwoColumns[1].BoundingRect;
            await Ui();
            Pointer(RawPointerEventType.Down, PointerButtons.Left, secondPane.Left + secondPane.Width / 2, secondPane.Top + secondPane.Height / 2);
            Pointer(RawPointerEventType.Up, PointerButtons.Left, secondPane.Left + secondPane.Width / 2, secondPane.Top + secondPane.Height / 2);
            await Task.Delay(200);
            await Ui();
        }
        Check("点击窗格切换到那个窗格里的标签", _workspace.ActiveIndex.Value == 1 && _workspace.ActiveTab == tab2,
            $"当前标签 {_workspace.ActiveTab?.SessionName.Value ?? ""}");
        _workspace.RunCommand(ShellCommands.ChooseLayoutUp);
        await Task.Delay(250);
        await Ui();
        Check("向上选择布局切回单窗格",
            _workspace.PaneLayout.Value == LayoutMode.Single
            && FindAll(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100).Count == 1,
            $"布局 {_workspace.PaneLayout.Value}");
        _workspace.Activate(tab.Id);
        tab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();
        Check("布局切回单窗格后键盘焦点回到终端",
            _workspace.ActiveTab == tab && _root.FocusManager.FocusedElement is DrawingSurfaceElement,
            Describe(_root.FocusManager.FocusedElement));

        // 左侧会话管理器默认收起（Xshell 8 默认没有左侧面板）：从「打开会话」命令把它打开，再验证简洁布局会把它收起来
        Check("默认不显示左侧会话管理器", !_workspace.SessionPanelOpen.Value && Find(e => e.HasClass("sh-session-panel")) is null, "左侧面板收起");
        _workspace.RunCommand(ShellCommands.FocusSessionManager);
        if (!await Until(() => Find(e => e.HasClass("sh-session-panel")) is not null, 3000, "等会话管理器打开")) return;

        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();
        Check("简洁布局模式：隐藏菜单栏、工具栏、会话管理器和状态栏",
            _workspace.SimpleLayout.Value
            && !_workspace.MenuBarVisible.Value && !_workspace.ToolBarVisible.Value
            && !_workspace.SessionPanelOpen.Value && !_workspace.StatusBarVisible.Value
            && Find(e => e.HasClass("sh-session-panel")) is null,
            "菜单栏 / 工具栏 / 会话管理器 / 状态栏都隐藏");
        Shot("06b-simple-layout");
        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();
        Check("再切一次简洁布局模式：恢复原来的栏",
            !_workspace.SimpleLayout.Value
            && _workspace.MenuBarVisible.Value && _workspace.ToolBarVisible.Value
            && _workspace.SessionPanelOpen.Value && _workspace.StatusBarVisible.Value
            && Find(e => e.HasClass("sh-session-panel")) is not null,
            "菜单栏 / 工具栏 / 会话管理器 / 状态栏都恢复");

        _workspace.RunCommand(ShellCommands.OpenTabManager);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is TabManagerDialog, 3000, "等标签管理器")) return;
        await Task.Delay(200);
        await Ui();
        Shot("06c-tab-manager");
        Check("标签管理器列出所有标签：标题、会话名、状态和当前标记",
            Find(e => e.HasClass("sh-tabmanager-row") && e.TextContent.Contains(first.Name) && e.TextContent.Contains("当前") && e.TextContent.Contains("已连接")) is not null
            && Find(e => e.HasClass("sh-tabmanager-row") && e.TextContent.Contains(second.Name) && e.TextContent.Contains("已连接")) is not null,
            "列出两个标签");
        var closeTabManager = FindButton("关闭");
        if (closeTabManager is not null) _root.Input.DispatchClick(closeTabManager);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等标签管理器关掉")) return;
        await Task.Delay(200);
        await Ui();

        _workspace.RunCommand(ShellCommands.ChangeLayout);
        await Task.Delay(250);
        await Ui();
        _workspace.RunCommand(ShellCommands.MultipaneFullScreen);
        await Task.Delay(250);
        await Ui();
        Check("多窗格全屏：当前窗格独占显示，只留一个终端画布",
            _workspace.MultipaneFullScreen.Value
            && FindAll(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100).Count == 1,
            $"全屏 {_workspace.MultipaneFullScreen.Value}");
        Shot("06d-multipane-fullscreen");
        _workspace.RunCommand(ShellCommands.MultipaneFullScreen);
        await Task.Delay(250);
        await Ui();
        Check("再按一次多窗格全屏：恢复两个窗格",
            !_workspace.MultipaneFullScreen.Value
            && FindAll(e => e is DrawingSurfaceElement && e.IsVisible && e.BoundingRect.Width > 100).Count == 2,
            $"全屏 {_workspace.MultipaneFullScreen.Value}");
        _workspace.RunCommand(ShellCommands.ChooseLayoutUp);
        await Task.Delay(250);
        await Ui();
        _workspace.Activate(tab.Id);
        tab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();

        // 7. 菜单
        var fileMenu = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("文件"));
        if (fileMenu is null) { Add("找到菜单栏的「文件」", false, "没找到"); return; }
        _root.Input.DispatchClick(fileMenu);
        if (!await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建")) is not null, 3000, "等「文件」菜单展开")) return;
        await Task.Delay(200);
        await Ui();
        Shot("06-menu");
        var exitItem = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("退出"));
        Check("菜单展开：里面有「新建」「导入」「传输」「退出」",
            exitItem is not null
            && Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("导入")) is not null
            && Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("传输")) is not null,
            "文件菜单");
        Press("esc");
        await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建")) is null, 3000);

        // 7b. 工具菜单与窗口菜单：分组、分隔线和新增的标签操作
        var toolsMenu = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("工具"));
        if (toolsMenu is not null)
        {
            _root.Input.DispatchClick(toolsMenu);
            if (!await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("用户密钥")) is not null, 3000, "等「工具」菜单展开")) return;
            await Task.Delay(150);
            await Ui();
            Shot("06-menu-tools");
            Check("工具菜单分组：密钥、外观、快速命令、隧道、选项",
                Find(e => e.TextContent.Contains("主机密钥")) is not null
                && Find(e => e.TextContent.Contains("配色方案")) is not null
                && Find(e => e.TextContent.Contains("按键对应")) is not null
                && Find(e => e.TextContent.Contains("快速命令")) is not null
                && Find(e => e.TextContent.Contains("选项")) is not null,
                "工具菜单");
            Press("esc");
            await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("用户密钥")) is null, 3000, "等「工具」菜单收起");
        }
        var windowMenu = Find(e => e.Role == Role.MenuItem && e.TextContent.Contains("窗口"));
        if (windowMenu is not null)
        {
            _root.Input.DispatchClick(windowMenu);
            if (!await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建窗口")) is not null, 3000, "等「窗口」菜单展开")) return;
            await Task.Delay(150);
            await Ui();
            Shot("06-menu-window");
            Check("窗口菜单有窗口与红绿动作：新建窗口、新建终端、新建文件传输、窗口切换",
                Find(e => e.TextContent.Contains("新建窗口")) is not null
                && Find(e => e.TextContent.Contains("新建终端")) is not null
                && Find(e => e.TextContent.Contains("新建文件传输")) is not null
                && Find(e => e.TextContent.Contains("下一个窗口")) is not null
                && Find(e => e.TextContent.Contains("上一个窗口")) is not null,
                "窗口菜单");
            Press("esc");
            await Until(() => Find(e => e.Role == Role.Menu && e.IsVisible && e.TextContent.Contains("新建窗口")) is null, 3000, "等「窗口」菜单收起");
        }

        // 7c. Xshell 8 风格的主窗口：会话栏、提示条、顶部查找栏、标签编号、状态栏和工具栏下拉
        Check("Xshell 8 的栏都在：会话栏、查找栏、带编号的标签、状态栏（无法完成的提示条不再显示）",
            Find(e => e.HasClass("sh-addressbar")) is not null
            && Find(e => e.HasClass("sh-hintbar") && e.TextContent.Contains("要添加当前会话")) is null
            && Find(e => e.HasClass("sh-findbar")) is not null
            && Find(e => e.HasClass("sh-tab-number") && e.TextContent.Trim() == "1") is not null
            && Find(e => e.HasClass("sh-statusbar")) is not null,
            "会话栏 / 查找栏 / 标签编号 / 状态栏");
        Check("状态栏显示终端尺寸（列x行）、光标位置、会话数和 CAP / NUM",
            Find(e => e.HasClass("sh-statusbar") && e.TextContent.Contains("x") && e.TextContent.Contains(", ")
                && e.TextContent.Contains("会话") && e.TextContent.Contains("CAP") && e.TextContent.Contains("NUM")) is not null,
            Find(e => e.HasClass("sh-statusbar"))?.TextContent.Trim() ?? "没找到状态栏");

        async Task ClickAndWait(Element? element, string what)
        {
            if (element is null) { Add(what, false, "没找到按钮"); return; }
            var box = element.BoundingRect;
            await Ui();
            Pointer(RawPointerEventType.Down, PointerButtons.Left, box.Left + box.Width / 2, box.Top + box.Height / 2);
            Pointer(RawPointerEventType.Up, PointerButtons.Left, box.Left + box.Width / 2, box.Top + box.Height / 2);
            await Task.Delay(150);
            await Ui();
        }
        Element? ToolbarArrow(string tip) => FindAll(e => e.HasClass("sh-toolarrow") && e.GetAttribute("title") == tip).FirstOrDefault();

        await ClickAndWait(ToolbarArrow("新建选项"), "点工具栏「新建」的下拉箭头");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("新建会话")) is not null, 3000, "等「新建」下拉打开")) return;
        Check("「新建」下拉有新建会话、本地终端、本地选项卡、新建文件夹（不再把属性选择混进新建）",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("新建会话") && e.TextContent.Contains("新建本地终端")
                && e.TextContent.Contains("新建本地选项卡") && e.TextContent.Contains("新建文件夹")) is not null,
            "新建下拉");
        Shot("06e-toolbar-new-menu");
        Press("esc");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等「新建」下拉收起")) return;

        await ClickAndWait(ToolbarArrow("打开选项"), "点工具栏「打开」的下拉箭头");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("打开(O)...")) is not null, 3000, "等「打开」下拉打开")) return;
        Check("「打开」下拉有「打开(O)...」和「会话管理器(M)」",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("打开(O)...") && e.TextContent.Contains("会话管理器")) is not null,
            "打开下拉");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等「打开」下拉收起");

        await ClickAndWait(ToolbarArrow("属性选择"), "点工具栏「属性」的下拉箭头");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("当前会话")) is not null, 3000, "等「属性」下拉打开")) return;
        Check("「属性」下拉是「当前会话」「默认会话」，不再放会话管理器",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("当前会话") && e.TextContent.Contains("默认会话")
                && !e.TextContent.Contains("会话管理器")) is not null,
            "属性下拉");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等「属性」下拉收起");

        await ClickAndWait(ToolbarArrow("编码列表"), "点工具栏「编码」下拉");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("Unicode (UTF-8)")) is not null, 3000, "等「编码」下拉打开")) return;
        Check("编码下拉有「默认语言(D)」「Unicode (UTF-8)」「其他(M)」",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("默认语言") && e.TextContent.Contains("Unicode (UTF-8)") && e.TextContent.Contains("其他(M)")) is not null,
            "编码下拉");
        var otherRow = Find(e => e.HasClass("sh-dropdown-row") && e.TextContent.Contains("其他(M)"));
        await ClickAndWait(otherRow, "点编码的「其他(M)」");
        Check("编码的「其他」子菜单列出常用编码（GBK 等）",
            Find(e => e.HasClass("sh-submenu") && e.TextContent.Contains("简体中文 (GBK)")) is not null, "其他子菜单");
        await Task.Delay(80);
        await Ui();
        Press("esc");
        if (!await Until(() => Find(e => e.HasClass("sh-submenu")) is null && Find(e => e.HasClass("sh-dropdown")) is not null, 3000, "等退出键先收编码子菜单")) return;
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等「编码」下拉收起");

        await ClickAndWait(ToolbarArrow("字体设置"), "点工具栏「字体」下拉");
        if (!await Until(() => Find(e => e.HasClass("sh-fontpopup")) is not null, 3000, "等字体面板打开")) return;
        var fontBox = Find(e => e.HasClass("sh-fontpopup"));
        Check("字体面板有字体、样式、字号三个下拉", fontBox is not null && FindAll(e => e.HasClass("aw-combobox")).Count >= 3, fontBox is null ? "没有字体面板" : "三个下拉");
        Shot("06f-toolbar-font");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-fontpopup")) is null, 3000, "等字体面板收起");

        await ClickAndWait(ToolbarArrow("新建选项卡组方向"), "点工具栏「新选项卡组」下拉");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("右(R)")) is not null, 3000, "等新选项卡组下拉打开")) return;
        Check("新选项卡组下拉有四方向：右、底部、顶、左",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("右(R)") && e.TextContent.Contains("底部(B)")
                && e.TextContent.Contains("顶(T)") && e.TextContent.Contains("左(L)")) is not null,
            "新选项卡组下拉");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等新选项卡组下拉收起");

        await ClickAndWait(ToolbarArrow("排列方式"), "点工具栏「排列」下拉");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("垂直排列")) is not null, 3000, "等排列下拉打开")) return;
        Check("排列下拉只有排列动作：垂直排列、水平排列、瓷砖排序、合并所有选项卡组",
            Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("垂直排列") && e.TextContent.Contains("水平排列")
                && e.TextContent.Contains("瓷砖排序") && e.TextContent.Contains("合并所有选项卡组")) is not null,
            "排列下拉");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等排列下拉收起");

        var addressDrop = Find(e => e.HasClass("sh-address-drop"));
        await ClickAndWait(addressDrop, "点会话栏右侧的下拉箭头");
        if (!await Until(() => Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("打开会话")) is not null, 3000, "等会话栏下拉打开")) return;
        Check("会话栏输入框有「主机,IP地址或会话名称」提示和会话下拉",
            Find(e => e.HasClass("sh-address-input")) is not null
            && Find(e => e.HasClass("sh-dropdown") && e.TextContent.Contains("本地终端") && e.TextContent.Contains("打开会话") && e.TextContent.Contains("新建会话")) is not null,
            "会话栏下拉");
        Press("esc");
        await Until(() => Find(e => e.HasClass("sh-dropdown")) is null, 3000, "等会话栏下拉收起");

        // 7d. 地址栏：左侧会话入口开选择器（取消不改标签）、下拉选会话、输入已保存会话名按名打开、sftp:// 直接进文件界面并带路径
        var addressEntryButton = Find(e => e.HasClass("sh-address-entry"));
        if (addressEntryButton is null) { Add("会话栏左侧会话入口", false, "没找到"); return; }
        var tabsBeforeChooser = _workspace.Tabs.Value.Select(t => t.Id).ToList();
        _root.Input.DispatchClick(addressEntryButton);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is SessionChooserDialog, 3000, "等会话选择对话框")) return;
        await Task.Delay(150);
        await Ui();
        Check("会话栏左侧图标打开会话选择对话框，列出已保存会话和本地终端",
            Find(e => e.HasClass("sh-chooser-row") && e.TextContent.Contains(first.Name)) is not null
            && Find(e => e.HasClass("sh-chooser-row") && e.TextContent.Contains("本地终端")) is not null,
            "会话选择对话框");
        var chooserCancel = FindButton("取消");
        if (chooserCancel is null) { Add("会话选择对话框的取消按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(chooserCancel);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等会话选择对话框取消")) return;
        await Task.Delay(100);
        await Ui();
        Check("会话选择对话框取消后已有标签不变", _workspace.Tabs.Value.Select(t => t.Id).SequenceEqual(tabsBeforeChooser), $"{_workspace.Tabs.Value.Count} 个标签");
        Check("取消会话选择后焦点回到发起操作的会话入口按钮",
            _root.FocusManager.FocusedElement is { } chooserFocus && chooserFocus.HasClass("sh-address-entry"), Describe(_root.FocusManager.FocusedElement));
        // 选择本地终端：直接打开本地终端，不要求填写新配置
        var addressEntryAgain = Find(e => e.HasClass("sh-address-entry"));
        if (addressEntryAgain is null) { Add("会话栏左侧会话入口（再次）", false, "没找到"); return; }
        _root.Input.DispatchClick(addressEntryAgain);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is SessionChooserDialog, 3000, "等会话选择对话框再次打开")) return;
        await Task.Delay(100);
        await Ui();
        var chooserLocal = Find(e => e.HasClass("sh-chooser-row") && e.TextContent.Contains("本地终端"));
        if (chooserLocal is null) { Add("会话选择对话框里的本地终端", false, "没找到"); return; }
        _root.Input.DispatchClick(chooserLocal);
        await Task.Delay(100);
        await Ui();
        var chooserOpen = FindButton("打开(O)");
        if (chooserOpen is null) { Add("会话选择对话框的打开按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(chooserOpen);
        if (!await Until(() => _workspace.ActiveTab?.Connection is MyShell.Core.Local.LocalShellConnection, 5000, "等会话选择对话框打开本地终端")) return;
        Check("会话选择对话框选本地终端直接打开本地终端（不回到新建会话表单）",
            _workspace.ActiveTab?.Entry.Protocol == SessionProtocol.LocalShell, _workspace.ActiveTab?.Title.Value ?? "");
        var chooserLocalTab = _workspace.ActiveTab!;
        _workspace.CloseTab(chooserLocalTab.Id);
        if (!await Until(() => !_workspace.Tabs.Value.Contains(chooserLocalTab), 3000, "等关闭会话选择打开的本地终端")) return;
        _workspace.Activate(tab.Id);
        await Ui();

        // 已保存的会话名：地址栏输入名字按会话直接打开，不当作主机再问用户名
        var credEntry = new SessionEntry { Name = "probe-cred", Host = "127.0.0.1", Port = Program.ProbePort, UserName = "tester" };
        credEntry.Password = _workspace.Protector.Protect(Program.ProbePassword);
        _workspace.Sessions.Save(credEntry);
        _workspace.ReloadCatalog();
        credEntry = _workspace.Sessions.Load().Sessions.First(entry => entry.Name == "probe-cred");
        int dialogsBeforeAddress = _dialogsShown;
        var addressBox = Find(e => e.HasClass("sh-address-input"));
        var addressInput = addressBox is null ? null : Find(addressBox, e => e is InputElement) as InputElement;
        if (addressInput is null) { Add("地址栏输入框", false, "没找到"); return; }
        addressInput.Focus();
        await Ui();
        Press("ctrl+a");
        Type("probe-cred");
        Press("enter");
        if (!await Until(() => _workspace.ActiveTab is { } credTab && credTab.Entry.Name == "probe-cred" && credTab.State.Value == ConnectionState.Connected, 10000, "等地址栏按会话名打开并连上")) return;
        var addrCredTab = _workspace.ActiveTab!;
        Check("地址栏输入已保存的会话名按该会话打开（不当作新主机再问用户名）",
            _dialogsShown == dialogsBeforeAddress && addrCredTab.Entry.Id == credEntry.Id,
            $"弹出对话框数 {_dialogsShown - dialogsBeforeAddress}，当前标签「{addrCredTab.Title.Value}」");
        _workspace.CloseTab(addrCredTab.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(addrCredTab), 3000, "等关闭地址栏打开的会话");
        _workspace.Activate(tab.Id);
        await Ui();

        // 地址栏下拉选会话：明确目标是已保存的会话
        var addressDropForSession = Find(e => e.HasClass("sh-address-drop"));
        if (addressDropForSession is null) { Add("地址栏下拉箭头", false, "没找到"); return; }
        _root.Input.DispatchClick(addressDropForSession);
        if (!await Until(() => Find(e => e.HasClass("sh-menu-surface") && e.TextContent.Contains("probe-cred")) is not null, 3000, "等地址栏下拉列出会话")) return;
        await Task.Delay(80);
        await Ui();
        var addressMenuRoot = Find(e => e.HasClass("sh-menu-surface"));
        var credRow = addressMenuRoot is null ? null : Find(addressMenuRoot, e => e.Role == Role.MenuItem && e.TextContent.Contains("probe-cred"));
        if (credRow is null) { Add("地址栏下拉里的已保存会话", false, "没找到"); return; }
        _root.Input.DispatchClick(credRow);
        if (!await Until(() => _workspace.ActiveTab is { } dropCredTab && dropCredTab.Entry.Name == "probe-cred" && dropCredTab.State.Value == ConnectionState.Connected, 10000, "等地址栏下拉选会话打开")) return;
        Check("地址栏下拉选择已保存会话打开同一目标", _workspace.ActiveTab?.Entry.Id == credEntry.Id && _workspace.ActiveTab?.State.Value == ConnectionState.Connected,
            _workspace.ActiveTab?.Title.Value ?? "");
        var dropCredTabOpened = _workspace.ActiveTab!;
        _workspace.CloseTab(dropCredTabOpened.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(dropCredTabOpened), 3000, "等关闭下拉打开的会话");
        _workspace.Activate(tab.Id);
        await Ui();

        // sftp:// 地址：识别文件操作意图，打开文件界面并显示远端目标与路径
        _ = _workspace.ConnectAddressAsync($"sftp://tester@127.0.0.1:{Program.ProbePort}/docs");
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is PasswordDialog or InteractiveDialog, 8000, "等 sftp:// 地址的登录认证框")) return;
        await Task.Delay(200);
        await Ui();
        Type(Program.ProbePassword);
        Press("enter");
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files } sftpTab && sftpTab.SourceTab is not null
            && sftpTab.FilesState?.Connection.Value == ConnectionState.Connected
            && sftpTab.FilesState.Remote.Navigator.CurrentPath == "/docs", 15000, "等 sftp:// 打开文件界面并定位 /docs")) return;
        var sftpFileTab = _workspace.ActiveTab!;
        Check("地址栏输入 sftp:// 地址打开文件界面，显示远端目标与路径（不静默切成终端）",
            _workspace.ActiveTab?.Kind == TabKind.Files && sftpFileTab.Title.Value.Contains("文件传输")
            && sftpFileTab.Title.Value.Contains("tester@127.0.0.1", StringComparison.Ordinal)
            && sftpFileTab.FilesState?.Remote.Navigator.CurrentPath == "/docs",
            $"当前「{sftpFileTab.Title.Value}」（{(_workspace.ActiveTab?.Kind)}），路径 {sftpFileTab.FilesState?.Remote.Navigator.CurrentPath}");
        var sftpSource = sftpFileTab.SourceTab!;
        _workspace.CloseTab(sftpFileTab.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(sftpFileTab), 3000, "等关闭 sftp 文件页");
        _workspace.CloseTab(sftpSource.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(sftpSource), 3000, "等关闭 sftp 来源终端");
        _workspace.Activate(tab.Id);
        await Ui();
        _workspace.Sessions.Delete(credEntry);
        _workspace.ReloadCatalog();

        // 7d2. 链接栏：默认整行隐藏；显示后有添加入口和已有链接
        _workspace.LinkBarVisible.Value = true;
        await Task.Delay(150);
        await Ui();
        var linkBar = Find(e => e.HasClass("sh-linkbar"));
        var addLinkButton = Find(e => e.HasClass("sh-link-add"));
        if (linkBar is null || addLinkButton is null) { Add("链接栏和添加入口", false, "没找到"); return; }
        _root.Input.DispatchClick(addLinkButton);
        if (!await Until(() => _workspace.LinkIds.Value.Contains(tab.Entry.Id)
            && Find(e => e.HasClass("sh-link-chip") && e.TextContent.Contains(first.Name)) is not null, 3000, "等链接栏出现已添加的会话")) return;
        Check("链接栏有添加入口和已有链接（默认隐藏，可从查看→工具栏→链接栏打开）",
            _workspace.LinkIds.Value.Contains(tab.Entry.Id), $"链接数 {_workspace.LinkIds.Value.Count}");
        _workspace.LinkBarVisible.Value = false;
        await Task.Delay(120);
        await Ui();
        Check("关掉链接栏后整行隐藏", Find(e => e.HasClass("sh-linkbar")) is null, "链接栏已隐藏");

        // 7e. 菜单键盘：Alt+字母展开、方向键进出子菜单、退出键逐层收起并恢复焦点
        _workspace.Activate(tab.Id);
        tab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();
        Press("alt+v");
        if (!await Until(() => _workspace.ToolPopup.Peek() is { Kind: ToolPopupKind.MainMenu } mainPopup && mainPopup.ActiveTop == 2, 3000, "等 Alt+V 展开查看菜单")) return;
        await Task.Delay(100);
        await Ui();
        Press("down");
        await Task.Delay(60);
        await Ui();
        Press("right");
        if (!await Until(() => Find(e => e.HasClass("sh-submenu")) is not null, 3000, "等方向键展开子菜单")) return;
        Check("菜单栏下拉支持键盘：向下选中条目、向右展开子菜单", Find(e => e.HasClass("sh-submenu")) is not null, "查看 → 工具栏 子菜单");
        Press("esc");
        if (!await Until(() => Find(e => e.HasClass("sh-submenu")) is null && _workspace.ToolPopup.Peek() is { Kind: ToolPopupKind.MainMenu }, 3000, "等退出键先收起子菜单")) return;
        Press("esc");
        if (!await Until(() => _workspace.ToolPopup.Peek() is null && Find(e => e.HasClass("sh-menu-surface")) is null, 3000, "等退出键收起父菜单")) return;
        await Task.Delay(150);
        await Ui();
        Check("退出键先收子菜单再收父菜单，退出后焦点回到终端且不把按键送到远端",
            _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));

        // Alt+F 展开文件菜单，按子项助记字母 N 触发「新建(N)...」
        int tabsBeforeMnemonic = _workspace.Tabs.Value.Count;
        Press("alt+f");
        if (!await Until(() => _workspace.ToolPopup.Peek() is { Kind: ToolPopupKind.MainMenu }, 3000, "等 Alt+F 展开文件菜单")) return;
        await Task.Delay(80);
        await Ui();
        Press("n");
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is SessionPropertiesDialog, 3000, "等文件菜单助记键 N 打开新建会话属性")) return;
        Check("Alt+F 展开文件菜单后按子项助记字母 N 唯一选中「新建(N)...」", true, "弹出新建会话属性对话框");
        ((SessionPropertiesDialog)_workspace.Dialogs.Current.Peek()!).Cancel();
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等新建会话属性取消")) return;
        Check("助记键打开的新建会话属性取消后不影响已有标签", _workspace.Tabs.Value.Count == tabsBeforeMnemonic, $"{_workspace.Tabs.Value.Count} 个标签");

        // 分裂按钮：主体执行主动作，箭头只展开菜单，按退出键收起不触发第一项，焦点回到箭头
        _workspace.Activate(tab.Id);
        tab.FocusRequest.Value++;
        await Task.Delay(150);
        await Ui();
        var newButton = Find(e => e.HasClass("sh-toolbutton") && !e.HasClass("sh-toolarrow") && (e.GetAttribute("title") ?? "").StartsWith("新建 (", StringComparison.Ordinal));
        if (newButton is null) { Add("工具栏「新建」主按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(newButton);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is SessionPropertiesDialog, 3000, "等工具栏新建主体打开新会话属性")) return;
        Check("分裂按钮主体执行主动作：新建直接打开新会话属性", true, "新建会话属性");
        ((SessionPropertiesDialog)_workspace.Dialogs.Current.Peek()!).Cancel();
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等新建会话属性取消（主体）")) return;
        await Task.Delay(100);
        await Ui();
        var newArrow = Find(e => e.HasClass("sh-toolarrow") && e.GetAttribute("title") == "新建选项");
        if (newArrow is null) { Add("工具栏「新建」下拉箭头", false, "没找到"); return; }
        _root.Input.DispatchClick(newArrow);
        if (!await Until(() => _workspace.ToolPopup.Peek() is { Kind: ToolPopupKind.Menu }, 3000, "等新建下拉箭头展开菜单")) return;
        await Task.Delay(100);
        await Ui();
        Press("esc");
        if (!await Until(() => _workspace.ToolPopup.Peek() is null && _workspace.Dialogs.Current.Peek() is null, 3000, "等退出键收起新建下拉且不触发第一项")) return;
        Check("分裂按钮箭头只展开下拉，按退出键收起且不触发第一项", _workspace.Dialogs.Current.Peek() is null, "下拉收起，没有弹出新建会话属性");
        await Task.Delay(150);
        await Ui();
        Check("取消下拉后焦点回到发起操作的箭头按钮",
            _root.FocusManager.FocusedElement is { } restoredArrow && restoredArrow.HasClass("sh-toolarrow") && restoredArrow.GetAttribute("title") == "新建选项",
            Describe(_root.FocusManager.FocusedElement));

        // 7f. 标签栏：加号菜单、空白处右键与双击、右键某标签只操作被点中的标签
        var tabAdd = Find(e => e.HasClass("sh-tab-add"));
        if (tabAdd is null) { Add("标签栏加号按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(tabAdd);
        if (!await Until(() => Find(e => e.HasClass("sh-menu-surface") && e.TextContent.Contains("本地终端") && e.TextContent.Contains("新建会话")) is not null, 3000, "等标签栏加号菜单")) return;
        Check("标签栏加号提供会话与本地终端选择，不直接打开新建配置",
            Find(e => e.HasClass("sh-menu-surface") && e.TextContent.Contains("本地终端(L)") && e.TextContent.Contains("打开会话(O)...") && e.TextContent.Contains("新建会话(N)...")) is not null,
            "加号菜单");
        await Task.Delay(80);
        await Ui();
        Press("esc");
        if (!await Until(() => _workspace.ToolPopup.Peek() is null, 3000, "等加号菜单收起")) return;
        var tabBarSpacer = Find(e => e.HasClass("sh-tabbar-spacer"));
        if (tabBarSpacer is null) { Add("标签栏空白区域", false, "没找到"); return; }
        var spacerBox = tabBarSpacer.BoundingRect;
        double spacerX = spacerBox.Left + Math.Min(30, Math.Max(4, spacerBox.Width / 2));
        double spacerY = spacerBox.Top + spacerBox.Height / 2;
        await Ui();
        Pointer(RawPointerEventType.Down, PointerButtons.Right, spacerX, spacerY);
        Pointer(RawPointerEventType.Up, PointerButtons.Right, spacerX, spacerY);
        if (!await Until(() => _workspace.ContextMenu.Peek() is not null, 3000, "等标签栏空白右键菜单")) return;
        await Ui();
        var tabBarHeaders = _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).Select(item => item.Header).ToList();
        Check("标签栏空白处右键显示新选项卡、新选项卡组、排列和显示开关",
            tabBarHeaders.Any(header => header.Contains("新选项卡(N)", StringComparison.Ordinal))
            && tabBarHeaders.Any(header => header.Contains("新选项卡组", StringComparison.Ordinal))
            && tabBarHeaders.Any(header => header.Contains("排列", StringComparison.Ordinal))
            && tabBarHeaders.Any(header => header.Contains("显示编号", StringComparison.Ordinal))
            && tabBarHeaders.Any(header => header.Contains("显示状态图标", StringComparison.Ordinal)),
            string.Join("、", tabBarHeaders));
        await Task.Delay(100);
        await Ui();
        Press("esc");
        if (!await Until(() => Find(e => e.HasClass("sh-context-backdrop")) is null, 3000, "等标签栏空白右键菜单关掉")) return;
        int tabsBeforeBlankDouble = _workspace.Tabs.Value.Count;
        await Ui();
        Pointer(RawPointerEventType.Down, PointerButtons.Left, spacerX, spacerY);
        Pointer(RawPointerEventType.Up, PointerButtons.Left, spacerX, spacerY);
        await Task.Delay(40);
        await Ui();
        Pointer(RawPointerEventType.Down, PointerButtons.Left, spacerX, spacerY);
        Pointer(RawPointerEventType.Up, PointerButtons.Left, spacerX, spacerY);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeBlankDouble + 1 && _workspace.ActiveTab?.Connection is MyShell.Core.Local.LocalShellConnection, 5000, "等双击标签栏空白打开本地终端")) return;
        Check("双击标签栏空白打开本地终端", _workspace.ActiveTab?.Entry.Protocol == SessionProtocol.LocalShell, _workspace.ActiveTab?.Title.Value ?? "");
        var blankLocalTab = _workspace.ActiveTab!;
        _workspace.CloseTab(blankLocalTab.Id);
        await Until(() => !_workspace.Tabs.Value.Contains(blankLocalTab), 3000, "等关闭双击空白打开的本地终端");
        _workspace.Activate(tab.Id);
        await Ui();
        // 右键非活动标签并关闭：关的是被点中的标签，不是活动标签（用一个临时本地终端做被点中的标签）
        _workspace.RunCommand(ShellCommands.NewLocalTerminal);
        if (!await Until(() => _workspace.ActiveTab?.Connection is MyShell.Core.Local.LocalShellConnection, 5000, "等临时本地终端打开")) return;
        var inactiveTab = _workspace.ActiveTab!;
        _workspace.Activate(tab.Id);
        await Task.Delay(150);
        await Ui();
        var inactiveElement = Find(e => e.HasClass("sh-tab") && !e.HasClass("is-active") && e.TextContent.Contains(inactiveTab.Title.Value));
        if (inactiveElement is not null)
        {
            var inactiveBox = inactiveElement.BoundingRect;
            double inactiveX = inactiveBox.Left + inactiveBox.Width / 2, inactiveY = inactiveBox.Top + inactiveBox.Height / 2;
            await Ui();
            Pointer(RawPointerEventType.Down, PointerButtons.Right, inactiveX, inactiveY);
            Pointer(RawPointerEventType.Up, PointerButtons.Right, inactiveX, inactiveY);
            if (!await Until(() => Find(e => e.HasClass("sh-contextmenu")) is not null, 3000, "等非活动标签右键菜单")) return;
            await Task.Delay(80);
            await Ui();
            var tabMenuRoot = Find(e => e.HasClass("sh-contextmenu"));
            var closeTabRow = tabMenuRoot is null ? null : Find(tabMenuRoot, e => e.Role == Role.MenuItem && e.TextContent.Trim().StartsWith("关闭(C)", StringComparison.Ordinal));
            if (closeTabRow is null) { Add("标签右键菜单里的「关闭(C)」", false, "没找到"); return; }
            _root.Input.DispatchClick(closeTabRow);
            if (!await Until(() => !_workspace.Tabs.Value.Contains(inactiveTab) && _workspace.Tabs.Value.Contains(tab) && _workspace.ActiveTab == tab, 3000, "等关闭被点中的标签且活动页不变")) return;
            Check("右键某标签执行关闭：操作被点中的标签，不误关活动页", _workspace.ActiveTab == tab, $"活动标签「{_workspace.ActiveTab?.Title.Value}」");
        }

        // 7c2. 工具栏空白处右键：相同的栏显隐菜单；隐藏菜单栏后还能从工具栏空白处恢复
        var toolbarForMenu = Find(e => e.HasClass("sh-toolbar"));
        if (toolbarForMenu is null) { Add("工具栏", false, "没找到"); return; }
        async Task OpenToolbarBlankMenuAsync(string what)
        {
            var currentToolbar = Find(e => e.HasClass("sh-toolbar"));
            if (currentToolbar is null) { Add(what, false, "没找到工具栏"); return; }
            var box = currentToolbar.BoundingRect;
            double x = box.Right - 20, y = box.Top + box.Height / 2;
            await Ui();
            Pointer(RawPointerEventType.Down, PointerButtons.Right, x, y);
            Pointer(RawPointerEventType.Up, PointerButtons.Right, x, y);
            await Until(() => _workspace.ContextMenu.Peek() is not null, 3000, what);
            await Task.Delay(80);
            await Ui();
        }
        await OpenToolbarBlankMenuAsync("等工具栏空白右键菜单");
        if (_workspace.ContextMenu.Peek() is not null)
        {
            var toolbarMenuHeaders = _workspace.ContextMenu.Peek()!.Items.Where(item => !item.IsSeparator).Select(item => item.Header).ToList();
            Check("工具栏空白处右键提供菜单栏、标准按钮、地址栏、链接栏、查找栏显隐开关",
                toolbarMenuHeaders.Any(h => h.Contains("菜单栏(M)", StringComparison.Ordinal))
                && toolbarMenuHeaders.Any(h => h.Contains("标准按钮(S)", StringComparison.Ordinal))
                && toolbarMenuHeaders.Any(h => h.Contains("地址栏(A)", StringComparison.Ordinal))
                && toolbarMenuHeaders.Any(h => h.Contains("链接栏(L)", StringComparison.Ordinal))
                && toolbarMenuHeaders.Any(h => h.Contains("查找栏(F)", StringComparison.Ordinal)),
                string.Join("、", toolbarMenuHeaders));
            var toolbarMenuRoot = Find(e => e.HasClass("sh-contextmenu"));
            var menuBarToggle = toolbarMenuRoot is null ? null : Find(toolbarMenuRoot, e => e.Role == Role.MenuItem && e.TextContent.Trim().StartsWith("菜单栏(M)", StringComparison.Ordinal));
            if (menuBarToggle is not null) _root.Input.DispatchClick(menuBarToggle);
            if (!await Until(() => !_workspace.MenuBarVisible.Value && Find(e => e.HasClass("sh-menubar")) is null, 3000, "等菜单栏隐藏")) return;
            await Task.Delay(120);
            await Ui();
            await OpenToolbarBlankMenuAsync("等隐藏菜单栏后的工具栏空白右键菜单");
            var restoreRoot = Find(e => e.HasClass("sh-contextmenu"));
            var restoreMenuBar = restoreRoot is null ? null : Find(restoreRoot, e => e.Role == Role.MenuItem && e.TextContent.Trim().StartsWith("菜单栏(M)", StringComparison.Ordinal));
            if (restoreMenuBar is not null) _root.Input.DispatchClick(restoreMenuBar);
            if (!await Until(() => _workspace.MenuBarVisible.Value && Find(e => e.HasClass("sh-menubar")) is not null, 3000, "等菜单栏恢复")) return;
            Check("隐藏菜单栏后可以从工具栏空白处右键原路恢复", _workspace.MenuBarVisible.Value, "菜单栏恢复显示");
        }

        // 7g. 标签单击切换、中键关闭
        _workspace.RunCommand(ShellCommands.NewLocalTerminal);
        if (!await Until(() => _workspace.ActiveTab?.Connection is MyShell.Core.Local.LocalShellConnection, 5000, "等临时本地终端打开（标签单击/中键）")) return;
        var clickMiddleTab = _workspace.ActiveTab!;
        _workspace.Activate(tab.Id);
        await Task.Delay(120);
        await Ui();
        var clickTabElement = Find(e => e.HasClass("sh-tab") && !e.HasClass("is-active") && e.TextContent.Contains(clickMiddleTab.Title.Value));
        if (clickTabElement is not null)
        {
            _root.Input.DispatchClick(clickTabElement);
            if (!await Until(() => _workspace.ActiveTab == clickMiddleTab, 3000, "等单击标签切换")) return;
            Check("单击标签切换到那个标签", _workspace.ActiveTab == clickMiddleTab, clickMiddleTab.Title.Value);
            await Ui();
            var middleElement = Find(e => e.HasClass("sh-tab") && e.HasClass("is-active") && e.TextContent.Contains(clickMiddleTab.Title.Value));
            if (middleElement is not null)
            {
                var middleBox = middleElement.BoundingRect;
                double middleX = middleBox.Left + middleBox.Width / 2, middleY = middleBox.Top + middleBox.Height / 2;
                await Ui();
                Pointer(RawPointerEventType.Down, PointerButtons.Middle, middleX, middleY);
                Pointer(RawPointerEventType.Up, PointerButtons.Middle, middleX, middleY);
                if (!await Until(() => !_workspace.Tabs.Value.Contains(clickMiddleTab), 3000, "等中键关闭标签")) return;
                Check("中键点击标签关闭那个标签", !_workspace.Tabs.Value.Contains(clickMiddleTab) && _workspace.Tabs.Value.Contains(tab), $"剩余 {_workspace.Tabs.Value.Count} 个标签");
            }
        }
        _workspace.Activate(tab.Id);
        await Ui();

        // 7c3. 帮助菜单的命令不再返回未处理：产品帮助（F1）和关于都能打开有内容的对话框
        Press("f1");
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is MessageDialog, 3000, "等产品帮助对话框")) return;
        await Task.Delay(100);
        await Ui();
        var helpDialog = (MessageDialog)_workspace.Dialogs.Current.Peek()!;
        Check("F1 打开产品帮助说明对话框（帮助命令不再返回未处理）", helpDialog.Title.Contains("帮助") && !string.IsNullOrWhiteSpace(helpDialog.Description), helpDialog.Title);
        helpDialog.Submit(true);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等产品帮助对话框关掉")) return;
        _workspace.RunCommand(ShellCommands.About);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is MessageDialog, 3000, "等关于对话框")) return;
        await Task.Delay(100);
        await Ui();
        var aboutDialog = (MessageDialog)_workspace.Dialogs.Current.Peek()!;
        Check("关于命令打开版本与项目信息对话框", aboutDialog.Title.Contains("关于 MyShell") && aboutDialog.Description?.Contains("MyShell", StringComparison.Ordinal) == true,
            aboutDialog.Description?.Replace("\n", " ") ?? "");
        aboutDialog.Submit(true);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等关于对话框关掉")) return;
        await Task.Delay(100);
        await Ui();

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
        Check("会话属性能选协议：SSH、Telnet、Rlogin、串口、本地终端",
            Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "SSH(S)") is not null
            && Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "Telnet(T)") is not null
            && Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "Rlogin(R)") is not null
            && Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "串口(E)") is not null
            && Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "本地终端(L)") is not null,
            "协议选项：SSH / Telnet / Rlogin / 串口 / 本地终端");
        var ftpChoice = Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "FTP(F)");
        var ftpsChoice = Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "FTPS(S)");
        Check("会话属性协议选项支持 FTP 与 FTPS（文件传输协议）", ftpChoice is not null && ftpsChoice is not null, "协议选项：FTP / FTPS");
        if (ftpChoice is not null)
        {
            _root.Input.DispatchClick(ftpChoice);
            await Task.Delay(150);
            await Ui();
            Check("会话属性选「FTP」显示主机、端口、用户名和密码",
                Find(e => e.TextContent.Contains("主机(H)")) is not null
                && Find(e => e.TextContent.Contains("端口(P)")) is not null
                && Find(e => e.TextContent.Contains("用户名(U)")) is not null
                && Find(e => e.TextContent.Contains("密码(P)")) is not null,
                "FTP 连接页");
            // 切回 SSH，后面的检查继续按 SSH 连接页核对
            var sshChoice = Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "SSH(S)");
            if (sshChoice is not null) _root.Input.DispatchClick(sshChoice);
            await Task.Delay(150);
            await Ui();
        }
        Check("会话属性连接页有「保活(秒)」设置", Find(e => e.TextContent.Contains("保活(秒)")) is not null, "连接页");
        Check("会话属性连接页按 Xshell 风格分组：常规 / 连接 / 说明",
            Find(e => e.TextContent.Contains("常规")) is not null
            && Find(e => e.TextContent.Contains("设置 SSH 会话的主机、端口和连接参数")) is not null
            && Find(e => e.TextContent.Contains("断了以后自动重新连接")) is not null,
            "连接页分组");
        var serialChoice = Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "串口(E)");
        if (serialChoice is not null) _root.Input.DispatchClick(serialChoice);
        await Task.Delay(200);
        await Ui();
        Shot("08-properties-serial");
        Check("会话属性选「串口」显示串口设置：端口、波特率、数据位、校验、停止位、流控",
            Find(e => e.TextContent.Contains("串口(P)")) is not null
            && Find(e => e.TextContent.Contains("波特率")) is not null
            && Find(e => e.TextContent.Contains("数据位")) is not null
            && Find(e => e.TextContent.Contains("校验")) is not null
            && Find(e => e.TextContent.Contains("停止位")) is not null
            && Find(e => e.TextContent.Contains("流控")) is not null,
            "串口设置项");
        var authPage = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("认证"));
        if (authPage is not null) _root.Input.DispatchClick(authPage);
        await Ui();
        await Task.Delay(200);
        await Ui();
        Shot("09-properties-auth");
        Check("会话属性能翻到「认证」页", Find(e => e.HasClass("sh-choice") && e.TextContent.Contains("键盘交互")) is not null, "认证页上有登录方法");
        Check("认证页按 Xshell 风格分组：登录方法 / 用户身份 / 公钥 / 跳板机",
            Find(e => e.TextContent.Contains("登录方法")) is not null
            && Find(e => e.TextContent.Contains("用户身份")) is not null
            && Find(e => e.TextContent.Contains("跳板机")) is not null,
            "认证页分组");
        var terminalNav = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("终端"));
        if (terminalNav is not null) _root.Input.DispatchClick(terminalNav);
        await Task.Delay(200);
        await Ui();
        Shot("09-properties-terminal");
        Check("会话属性有「终端」页：字体与配色、终端类型、回滚行数",
            Find(e => e.TextContent.Contains("字体与配色")) is not null
            && Find(e => e.TextContent.Contains("终端类型(T)")) is not null
            && Find(e => e.TextContent.Contains("回滚行数(B)")) is not null,
            "终端页");
        var tunnelNav = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("隧道"));
        if (tunnelNav is not null) _root.Input.DispatchClick(tunnelNav);
        await Task.Delay(200);
        await Ui();
        Shot("09-properties-tunnels");
        Check("会话属性有「隧道」页：类型、地址、端口、添加按钮和规则列表",
            Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("隧道")) is not null
            && Find(e => e.TextContent.Contains("类型(T)")) is not null
            && Find(e => e.TextContent.Contains("本地地址(L)")) is not null
            && Find(e => e.TextContent.Contains("添加(A)")) is not null
            && Find(e => e.TextContent.Contains("已添加的规则")) is not null,
            "隧道页");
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
        var terminalContextItems = _workspace.ContextMenu.Peek()!.Items;
        Check("终端里按右键弹出菜单", terminalContextItems.Any(i => i.Header.Contains("粘贴")), $"{terminalContextItems.Count} 项");
        var terminalContextHeaders = terminalContextItems.Where(item => !item.IsSeparator).Select(item => item.Header).ToList();
        Check("终端右键菜单按原版分组：传输、日志、断开/重连、复制/粘贴、查找、清屏子菜单、全屏、属性",
            terminalContextHeaders.Any(h => h.StartsWith("传输(T)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("日志(G)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("断开(D)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("重新连接(O)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("复制(C)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("粘贴(P)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("粘贴选择内容(E)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("全选(A)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("查找(F)...", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("发送中断(B)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("清屏(N)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("全屏(U)", StringComparison.Ordinal))
            && terminalContextHeaders.Any(h => h.StartsWith("当前会话属性(R)", StringComparison.Ordinal))
            && terminalContextItems.First(item => item.Header.StartsWith("传输(T)", StringComparison.Ordinal)).Children?.Any() == true
            && terminalContextItems.First(item => item.Header.StartsWith("清屏(N)", StringComparison.Ordinal)).Children?.Count == 3,
            string.Join("、", terminalContextHeaders));
        Check("终端右键菜单的无选区项同步灰显（没有选区时复制和粘贴选择内容不可用）",
            !_workspace.CanCopy
            && terminalContextItems.First(item => item.Header.StartsWith("复制(C)", StringComparison.Ordinal)).IsEnabled == false
            && terminalContextItems.First(item => item.Header.StartsWith("粘贴选择内容(E)", StringComparison.Ordinal)).IsEnabled == false,
            $"当前有选区={_workspace.CanCopy}");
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

        // 12b. 顶部查找栏：常驻显示「在终端中查找」；Ctrl+Shift+F 把焦点放进输入框，输入要找的文字，回车在匹配之间跳，Esc 清掉高亮并回到终端
        Press("ctrl+shift+f");
        if (!await Until(() => _root.FocusManager.FocusedElement is InputElement, 3000, "等焦点进查找输入框")) return;
        await Ui();
        var findBar = Find(e => e.HasClass("sh-findbar"));
        var findFocus = _root.FocusManager.FocusedElement;
        Add("快捷键 Ctrl+Shift+F 把焦点放进顶部查找栏的输入框", findBar is not null && findFocus is not null && Find(findBar, e => e == findFocus) is not null, Describe(findFocus));
        Type("回显");
        await Task.Delay(200);
        await Ui();
        Check("查找栏实时搜索：屏幕上的「回显」两处都找到了", session.SearchState == (1, 2), $"{session.SearchState.Current} / {session.SearchState.Total}");
        string summary = Find(e => e.HasClass("sh-findbar-summary"))?.TextContent.Trim() ?? "没有摘要";
        Check("查找栏显示匹配数", summary == "1 / 2", summary);
        Shot("12-find");
        Press("enter");
        await Ui();
        Check("回车跳到下一个匹配", session.SearchState == (2, 2), $"{session.SearchState.Current} / {session.SearchState.Total}");
        Press("enter");
        await Ui();
        Check("到最后一个之后再回车绕回第一个", session.SearchState == (1, 2), $"{session.SearchState.Current} / {session.SearchState.Total}");
        Press("esc");
        await Task.Delay(150);
        await Ui();
        Check("Esc 清掉查找高亮（顶部查找栏保留）", session.SearchState == (0, 0), $"{session.SearchState.Current} / {session.SearchState.Total}");
        Check("清掉查找后焦点回到终端", _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));

        // 12b1. 查找栏：清除条件与关闭整栏分开；隐藏后查找命令先显示再聚焦；简洁布局里也能退出查找
        Press("ctrl+shift+f");
        if (!await Until(() => _root.FocusManager.FocusedElement is InputElement, 3000, "等终端查找栏再次聚焦")) return;
        Type("回显");
        if (!await Until(() => session.SearchState == (1, 2), 3000, "等终端查找有匹配")) return;
        var findBarElement = Find(e => e.HasClass("sh-findbar"));
        var clearTerminalFind = findBarElement is null ? null : Find(findBarElement, e => e.HasClass("sh-findbar-button") && e.GetAttribute("title") == "清除查找");
        if (clearTerminalFind is null) { Add("查找栏的清除按钮（终端）", false, "没找到"); return; }
        _root.Input.DispatchClick(clearTerminalFind);
        if (!await Until(() => session.SearchState == (0, 0) && Find(e => e.HasClass("sh-findbar")) is not null, 3000, "等清除终端查找条件")) return;
        var closeTerminalFind = Find(e => e.HasClass("sh-findbar-close"));
        if (closeTerminalFind is null) { Add("查找栏的关闭按钮（终端）", false, "没找到"); return; }
        _root.Input.DispatchClick(closeTerminalFind);
        if (!await Until(() => !_workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is null, 3000, "等关闭整条终端查找栏")) return;
        await Task.Delay(120);
        await Ui();
        _workspace.RunCommand(ShellCommands.Find);
        if (!await Until(() => _workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is not null, 3000, "等查找命令重新显示终端查找栏")) return;
        await Task.Delay(150);
        await Ui();
        Check("终端查找栏区分清除条件与关闭整栏，隐藏后查找命令先显示再聚焦",
            _root.FocusManager.FocusedElement is InputElement && Find(e => e.HasClass("sh-findbar")) is { } reopenedTerminalFind
            && Find(reopenedTerminalFind, e => e == _root.FocusManager.FocusedElement) is not null,
            Describe(_root.FocusManager.FocusedElement));
        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();
        _workspace.RunCommand(ShellCommands.Find);
        if (!await Until(() => _workspace.FindBarVisible.Value && Find(e => e.HasClass("sh-findbar")) is not null && _root.FocusManager.FocusedElement is InputElement, 3000, "等简洁布局里显示终端查找栏")) return;
        Press("esc");
        await Task.Delay(150);
        await Ui();
        Check("简洁布局模式下也能显示查找栏并退出查找回到终端",
            _workspace.SimpleLayout.Value && session.SearchState == (0, 0) && _root.FocusManager.FocusedElement is DrawingSurfaceElement,
            Describe(_root.FocusManager.FocusedElement));
        _workspace.RunCommand(ShellCommands.SimpleLayout);
        await Task.Delay(200);
        await Ui();

        // 12b2. 撰写栏：Alt+I 打开并把焦点放进输入框；输入文字点发送，远端回显，输入框清空；关闭后焦点回终端
        Press("alt+i");
        if (!await Until(() => Find(e => e.HasClass("sh-compose")) is not null, 3000, "等撰写栏打开")) return;
        await Task.Delay(150);
        await Ui();
        var composeBar = Find(e => e.HasClass("sh-compose"));
        var composeInput = composeBar is null ? null : Find(composeBar, e => e is InputElement);
        Add("快捷键 Alt+I 打开撰写栏，焦点在多行输入框里",
            composeInput is not null && _root.FocusManager.FocusedElement == composeInput,
            Describe(_root.FocusManager.FocusedElement));
        Type("echo 撰写栏-成功");
        await Task.Delay(150);
        await Ui();
        Shot("12-compose");
        var composeSend = Find(e => e.HasClass("sh-compose-send"));
        if (composeSend is null) { Add("撰写栏里的「发送」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(composeSend);
        if (!await Until(() => Occurrences(session.ScreenText, "撰写栏-成功") >= 1, 8000, "等撰写栏内容送到远端"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 200)..].Replace("\n", "⏎"));
            return;
        }
        await Task.Delay(150);
        await Ui();
        var composeInputAfter = Find(e => e.HasClass("sh-compose")) is { } composeBarAfter ? Find(composeBarAfter, e => e is InputElement) : null;
        Check("撰写栏发送后清空输入框", composeInputAfter is InputElement emptyInput && emptyInput.Value.Length == 0,
            composeInputAfter is InputElement stillInput && stillInput.Value.Length > 0 ? $"输入框里还有「{stillInput.Value}」" : "输入框已清空");
        var composeClose = Find(e => e.HasClass("sh-compose-close"));
        if (composeClose is not null) _root.Input.DispatchClick(composeClose);
        if (!await Until(() => Find(e => e.HasClass("sh-compose")) is null, 3000, "等撰写栏关闭")) return;
        await Task.Delay(150);
        await Ui();
        // 再按回车执行刚送到命令行上的命令，确认远端真的收到并执行了
        Press("enter");
        if (!await Until(() => Occurrences(session.ScreenText, "撰写栏-成功") >= 2, 8000, "等撰写栏命令执行"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 200)..].Replace("\n", "⏎"));
            return;
        }
        Check("撰写栏发送的文字送到了远端并回显，关闭后焦点回到终端",
            _root.FocusManager.FocusedElement is DrawingSurfaceElement && Occurrences(session.ScreenText, "撰写栏-成功") >= 2,
            "echo 撰写栏-成功：命令行一次，执行输出一次");

        // 12b3. 快速命令：编辑对话框列出 12 个位置；给 1 号填上命令后点按钮、按 Ctrl+F1 都会发给当前会话并回显
        _workspace.RunCommand(ShellCommands.OpenQuickCommands);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is QuickCommandsDialog, 3000, "等编辑快速命令对话框")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-quickcommands");
        Check("编辑快速命令对话框列出 12 个位置，可改名称、文字、回车与启用",
            Find(e => e.HasClass("sh-quickcommands")) is not null
            && Find(e => e.HasClass("sh-scheme-item") && e.TextContent.Trim() == "1") is not null
            && Find(e => e.HasClass("sh-scheme-item") && e.TextContent.Trim() == "12") is not null
            && Find(e => e.Role == Role.CheckBox && e.TextContent.Contains("发送后回车")) is not null
            && Find(e => e.Role == Role.CheckBox && e.TextContent.Contains("启用")) is not null,
            "1 号到 12 号，名称 / 发送文字 / 发送后回车 / 启用");
        var quickDialogCancel = Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == "取消");
        if (quickDialogCancel is not null) _root.Input.DispatchClick(quickDialogCancel);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等编辑快速命令对话框关掉")) return;
        await Task.Delay(200);
        await Ui();
        var quickSlots = MyShell.Core.Config.QuickCommandStore.Normalize(_workspace.QuickCommands.Value);
        quickSlots[0] = new MyShell.Core.Config.QuickCommand { Name = "探针命令", Text = "echo 快速命令-成功", SendEnter = true, Enabled = true };
        _workspace.SaveQuickCommands(quickSlots);
        // 快速命令栏和 Xshell 8 一样默认不显示（查看 → 快速命令栏），这里把它打开再验证按钮
        _workspace.QuickCommandBarVisible.Value = true;
        if (!await Until(() => Find(e => e.HasClass("sh-quick-button") && e.TextContent.Contains("探针命令")) is not null, 3000, "等快速命令栏刷新")) return;
        await Task.Delay(150);
        await Ui();
        Shot("12-quickbar");
        Check("快速命令栏显示编号与名称，空位只显示编号",
            Find(e => e.HasClass("sh-quick-button") && e.TextContent.Contains("1") && e.TextContent.Contains("探针命令")) is not null
            && Find(e => e.HasClass("sh-quick-button") && e.TextContent.Trim() == "2") is not null,
            "1 号「探针命令」，2 号空位");
        var quickButton = Find(e => e.HasClass("sh-quick-button") && e.TextContent.Contains("探针命令"));
        if (quickButton is null) { Add("找到快速命令按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(quickButton);
        if (!await Until(() => Occurrences(session.ScreenText, "快速命令-成功") >= 2, 8000, "等点击快速命令的回显"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 200)..].Replace("\n", "⏎"));
            return;
        }
        Add("点快速命令按钮把文字发给当前会话并回显", true, "echo 快速命令-成功：命令行一次，远端输出一次");
        int quickBefore = Occurrences(session.ScreenText, "快速命令-成功");
        Press("ctrl+f1");
        if (!await Until(() => Occurrences(session.ScreenText, "快速命令-成功") >= quickBefore + 2, 8000, "等快捷键快速命令的回显"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 200)..].Replace("\n", "⏎"));
            return;
        }
        Check("快捷键 Ctrl+F1 执行 1 号快速命令并回显", _lastShortcut == ShellCommands.QuickCommand,
            $"快捷键 {_lastShortcut}，屏幕上有 {Occurrences(session.ScreenText, "快速命令-成功")} 处「快速命令-成功」");

        // 12b4. 发送中断信号：Pause 与 Ctrl+Pause；测试服务端收到 0x03 回显 ^C 和提示符
        int breakBefore = Occurrences(session.ScreenText, "^C");
        Press("pause");
        if (!await Until(() => Occurrences(session.ScreenText, "^C") > breakBefore, 8000, "等 Pause 的中断信号回显 ^C")) return;
        Check("快捷键 Pause 发送中断信号，测试服务端收到 0x03 回显 ^C", _lastShortcut == ShellCommands.SendBreak,
            $"快捷键 {_lastShortcut}，屏幕上出现 ^C");
        int breakMiddle = Occurrences(session.ScreenText, "^C");
        Press("ctrl+pause");
        if (!await Until(() => Occurrences(session.ScreenText, "^C") > breakMiddle, 8000, "等 Ctrl+Pause 的中断信号回显 ^C")) return;
        Check("快捷键 Ctrl+Pause 也发送中断信号", _lastShortcut == ShellCommands.SendBreak,
            $"快捷键 {_lastShortcut}，屏幕上出现 {Occurrences(session.ScreenText, "^C")} 处 ^C");

        // 12c. 选项对话框：翻页看一遍，改一项设置，点确定后生效
        _workspace.RunCommand(ShellCommands.OpenOptions);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is OptionsDialog, 3000, "等选项对话框")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-options");
        var terminalOptions = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("终端"));
        if (terminalOptions is not null) _root.Input.DispatchClick(terminalOptions);
        await Task.Delay(200);
        await Ui();
        Shot("12-options-terminal");
        Check("选项对话框：「终端」页能打开", Find(e => e.TextContent.Contains("回滚行数")) is not null, "默认外观 / 终端");
        var generalOptions = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("常规"));
        if (generalOptions is not null) _root.Input.DispatchClick(generalOptions);
        await Task.Delay(200);
        await Ui();
        var confirmCloseTabBox = Find(e => e.Role == Role.CheckBox && e.TextContent.Contains("关闭标签前确认"));
        if (confirmCloseTabBox is null) { Add("选项对话框里找到「关闭标签前确认」", false, "没找到"); return; }
        var minimizeToTrayBox = Find(e => e.Role == Role.CheckBox && e.TextContent.Contains("最小化到托盘"));
        var closeToTrayBox = Find(e => e.Role == Role.CheckBox && e.TextContent.Contains("关闭到托盘"));
        Check("选项对话框「常规」页有「最小化到托盘」「关闭到托盘」开关",
            minimizeToTrayBox is not null && closeToTrayBox is not null, "系统托盘");
        _root.Input.DispatchClick(confirmCloseTabBox);
        if (minimizeToTrayBox is not null) _root.Input.DispatchClick(minimizeToTrayBox);
        if (closeToTrayBox is not null) _root.Input.DispatchClick(closeToTrayBox);
        await Task.Delay(150);
        await Ui();
        var okButton = FindButton("确定");
        if (okButton is null) { Add("选项对话框里的「确定」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(okButton);
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等选项对话框关掉");
        await Task.Delay(300);
        await Ui();
        var savedOptions = MyShell.Core.Config.AppSettings.Load(_workspace.Paths.Settings);
        Check("选项对话框：改的设置点确定后生效并写进了设置文件", _workspace.Settings.ConfirmCloseTab && savedOptions.ConfirmCloseTab,
            $"设置文件里「关闭标签前确认」={savedOptions.ConfirmCloseTab}");
        Check("选项对话框：托盘开关点确定后生效并写进了设置文件",
            _workspace.Settings.MinimizeToTray && _workspace.Settings.CloseToTray && savedOptions.MinimizeToTray && savedOptions.CloseToTray,
            $"最小化到托盘={savedOptions.MinimizeToTray}，关闭到托盘={savedOptions.CloseToTray}");
        // 恢复原值，免得影响后面的步骤
        _workspace.Settings.ConfirmCloseTab = false;
        _workspace.Settings.MinimizeToTray = false;
        _workspace.Settings.CloseToTray = false;
        _workspace.SaveSettings();

        // 12c2. 选项 → 安全：设置主密码（会话密文改用主密码加密），再用旧主密码移除（改回 DPAPI）
        const string masterPassword = "probe-master-123";
        _workspace.RunCommand(ShellCommands.OpenOptions);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is OptionsDialog, 3000, "等选项对话框（安全页）")) return;
        await Task.Delay(250);
        await Ui();
        var securityNav = Find(e => e.HasClass("sh-props-navitem") && e.TextContent.Contains("安全"));
        if (securityNav is null) { Add("选项对话框里的「安全」页", false, "没找到"); return; }
        _root.Input.DispatchClick(securityNav);
        await Task.Delay(200);
        await Ui();
        Shot("12-options-security");
        Check("选项对话框有「安全」页：可以设置主密码",
            Find(e => e.TextContent.Contains("设置主密码(S)")) is not null,
            "安全页");
        var securityRoot = Find(e => e.HasClass("sh-props"));
        var securityInputs = new List<Element>();
        if (securityRoot is not null) Collect(securityRoot, e => e is InputElement && e.IsVisible, securityInputs);
        if (securityInputs.Count < 2) { Add("安全页的主密码输入框", false, $"只找到 {securityInputs.Count} 个输入框"); return; }
        securityInputs[0].Focus();
        await Ui();
        Type(masterPassword);
        securityInputs[1].Focus();
        await Ui();
        Type(masterPassword);
        await Task.Delay(150);
        await Ui();
        var setMasterButton = FindButton("设置主密码(S)");
        if (setMasterButton is null) { Add("安全页的「设置主密码」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(setMasterButton);
        if (!await Until(() => _workspace.Protector.HasMasterPassword && Find(e => e.TextContent.Contains("移除主密码(M)")) is not null, 8000, "等主密码设置完成")) return;
        await Task.Delay(200);
        await Ui();
        Shot("12-options-security-set");
        bool masterFileExists = File.Exists(_workspace.Paths.MasterPassword);
        string masterText = masterFileExists ? File.ReadAllText(_workspace.Paths.MasterPassword) : "";
        string sessionFilesText = string.Join("\n",
            Directory.GetFiles(_workspace.Paths.Sessions, "*.msh.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check("设置主密码：master.json 不含明文，会话密文改用主密码方案",
            masterFileExists
            && !masterText.Contains(masterPassword, StringComparison.Ordinal)
            && masterText.Contains("\"verifier\"", StringComparison.Ordinal)
            && sessionFilesText.Contains("\"scheme\": \"mp1\"", StringComparison.Ordinal)
            && sessionFilesText.Contains("\"data\": \"mp1:", StringComparison.Ordinal),
            masterFileExists ? "master.json 和会话密文已更新" : "master.json 没写出来");

        // 更改主密码：旧主密码 + 两次新主密码
        const string newMasterPassword = "probe-master-456";
        var securityRootAfter = Find(e => e.HasClass("sh-props"));
        var changeInputs = new List<Element>();
        if (securityRootAfter is not null) Collect(securityRootAfter, e => e is InputElement && e.IsVisible, changeInputs);
        if (changeInputs.Count < 3) { Add("安全页的旧/新主密码输入框", false, $"只找到 {changeInputs.Count} 个输入框"); return; }
        changeInputs[0].Focus();
        await Ui();
        Type(masterPassword);
        changeInputs[1].Focus();
        await Ui();
        Type(newMasterPassword);
        changeInputs[2].Focus();
        await Ui();
        Type(newMasterPassword);
        await Task.Delay(150);
        await Ui();
        var changeMasterButton = FindButton("更改主密码(G)");
        if (changeMasterButton is null) { Add("安全页的「更改主密码」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(changeMasterButton);
        if (!await Until(() => Find(e => e.TextContent.Contains("主密码已更改")) is not null, 8000, "等主密码更改完成")) return;
        await Task.Delay(200);
        await Ui();
        Shot("12-options-security-changed");
        string sessionsAfterChange = string.Join("\n",
            Directory.GetFiles(_workspace.Paths.Sessions, "*.msh.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check("更改主密码：旧密码失效、新密码生效，会话密文仍用主密码方案",
            !_workspace.Protector.VerifyPassword(masterPassword)
            && _workspace.Protector.VerifyPassword(newMasterPassword)
            && sessionsAfterChange.Contains("\"scheme\": \"mp1\"", StringComparison.Ordinal)
            && sessionsAfterChange.Contains("\"data\": \"mp1:", StringComparison.Ordinal),
            "主密码已更换");

        var securityRootRemove = Find(e => e.HasClass("sh-props"));
        var removeInputs = new List<Element>();
        if (securityRootRemove is not null) Collect(securityRootRemove, e => e is InputElement && e.IsVisible, removeInputs);
        if (removeInputs.Count < 1) { Add("安全页的旧主密码输入框", false, "没找到"); return; }
        removeInputs[0].Focus();
        await Ui();
        Type(newMasterPassword);
        await Task.Delay(150);
        await Ui();
        var removeMasterButton = FindButton("移除主密码(M)");
        if (removeMasterButton is null) { Add("安全页的「移除主密码」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(removeMasterButton);
        if (!await Until(() => !_workspace.Protector.HasMasterPassword && Find(e => e.TextContent.Contains("设置主密码(S)")) is not null, 8000, "等主密码移除完成")) return;
        await Task.Delay(200);
        await Ui();
        Shot("12-options-security-removed");
        string sessionFilesAfterRemove = string.Join("\n",
            Directory.GetFiles(_workspace.Paths.Sessions, "*.msh.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Check("移除主密码：master.json 删掉，会话密文改回 DPAPI",
            !File.Exists(_workspace.Paths.MasterPassword)
            && !sessionFilesAfterRemove.Contains("\"scheme\": \"mp1\"", StringComparison.Ordinal)
            && sessionFilesAfterRemove.Contains("\"scheme\": \"dpapi\"", StringComparison.Ordinal),
            "会话密文回到 dpapi");
        var cancelOptions = FindButton("取消");
        if (cancelOptions is not null) _root.Input.DispatchClick(cancelOptions);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等选项对话框（安全页）关掉")) return;
        await Task.Delay(200);
        await Ui();

        // 12d. 配色方案对话框：新建一个方案，改前景色，保存，关掉之后配色目录里有这个文件、能读出来
        _workspace.RunCommand(ShellCommands.OpenColorSchemes);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is ColorSchemesDialog, 3000, "等配色方案对话框")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-colors");
        var newSchemeButton = FindButton("新建(N)");
        if (newSchemeButton is null) { Add("配色方案对话框里的「新建」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(newSchemeButton);
        if (!await Until(() => _workspace.PalettesList.Any(p => p.Name.StartsWith("新配色")), 3000, "等新建的配色出现在列表里")) return;
        await Task.Delay(200);
        await Ui();
        // 新方案的输入框：第 1 个是名称，第 2 个是「前景」颜色
        var schemeRoot = Find(e => e.HasClass("sh-schemes"));
        var schemeInputs = new List<Element>();
        void CollectInputs(Element node)
        {
            if (node is InputElement && node.IsVisible) schemeInputs.Add(node);
            foreach (var child in node.Children) CollectInputs(child);
        }
        if (schemeRoot is not null) CollectInputs(schemeRoot);
        if (schemeInputs.Count < 3) { Add("配色方案对话框里找到颜色输入框", false, $"只找到 {schemeInputs.Count} 个输入框"); return; }
        schemeInputs[1].Focus();
        await Ui();
        Press("ctrl+a");
        Type("ff0000");
        await Task.Delay(200);
        await Ui();
        Shot("12-colors-edit");
        var saveSchemeButton = FindButton("保存(S)");
        if (saveSchemeButton is null) { Add("配色方案对话框里的「保存」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(saveSchemeButton);
        await Task.Delay(300);
        await Ui();
        var newScheme = _workspace.PalettesList.FirstOrDefault(p => p.Name.StartsWith("新配色"));
        Check("配色方案对话框：新建方案、改前景色、保存后配色目录里读得到新颜色",
            newScheme is not null && newScheme.Foreground == "#ff0000",
            newScheme is null ? "新建的方案不见了" : $"{newScheme.Name} 前景色 {newScheme.Foreground}");
        var closeSchemeButton = FindButton("关闭");
        if (closeSchemeButton is not null) _root.Input.DispatchClick(closeSchemeButton);
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等配色方案对话框关掉");
        await Task.Delay(300);
        await Ui();

        // 12e. 高亮集对话框：新建一个高亮集、加一条规则、保存，关掉之后高亮集目录里读得到
        _workspace.RunCommand(ShellCommands.OpenHighlightSets);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is HighlightSetsDialog, 3000, "等高亮集对话框")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-highlights");
        var newSetButton = FindButton("新建(N)");
        if (newSetButton is null) { Add("高亮集对话框里的「新建」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(newSetButton);
        if (!await Until(() => _workspace.HighlightSetsList.Any(s => s.Name.StartsWith("新高亮集")), 3000, "等新建的高亮集")) return;
        await Task.Delay(200);
        await Ui();
        var addRuleButton = FindButton("添加规则(A)");
        if (addRuleButton is null) { Add("高亮集对话框里的「添加规则」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(addRuleButton);
        await Task.Delay(200);
        await Ui();
        Shot("12-highlights-edit");
        var saveSetButton = FindButton("保存(S)");
        if (saveSetButton is not null) _root.Input.DispatchClick(saveSetButton);
        await Task.Delay(300);
        await Ui();
        var createdSet = _workspace.HighlightSetsList.FirstOrDefault(s => s.Name.StartsWith("新高亮集"));
        Check("高亮集对话框：新建、加规则、保存后高亮集目录里读得到", createdSet is not null && createdSet.Rules.Count == 1,
            createdSet is null ? "新建的高亮集不见了" : $"{createdSet.Name} 有 {createdSet.Rules.Count} 条规则");
        var closeSetButton = FindButton("关闭");
        if (closeSetButton is not null) _root.Input.DispatchClick(closeSetButton);
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等高亮集对话框关掉");
        await Task.Delay(300);
        await Ui();

        // 12f. 按键映射对话框：打开，选中「打开会话」录入 Ctrl+Alt+O，确定后写进设置并立即生效；再打开点「恢复默认」还原
        _workspace.RunCommand(ShellCommands.OpenKeyMap);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is KeyMapDialog, 3000, "等按键映射对话框")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-keymap");
        var keyMapRow = Find(e => e.HasClass("sh-keymap-item") && e.TextContent.Contains("打开会话"));
        Check("按键映射对话框列出操作与当前按键", keyMapRow is not null && keyMapRow.TextContent.Contains("Alt+O")
            && Find(e => e.HasClass("sh-keymap-item") && e.TextContent.Contains("快速命令")) is not null,
            keyMapRow?.TextContent.Trim() ?? "没找到「打开会话」这一行");
        if (keyMapRow is not null) _root.Input.DispatchClick(keyMapRow);
        await Task.Delay(200);
        await Ui();
        var captureBox = Find(e => e.HasClass("sh-keymap-capture"));
        Check("选中操作后焦点在按键录入区", captureBox is not null && _root.FocusManager.FocusedElement == captureBox,
            Describe(_root.FocusManager.FocusedElement));
        Press("ctrl+alt+o");
        await Task.Delay(200);
        await Ui();
        Shot("12-keymap-edit");
        Check("按下组合键录入新按键", Find(e => e.HasClass("sh-keymap-current-keys") && e.TextContent.Trim() == "Ctrl+Alt+O") is not null,
            Find(e => e.HasClass("sh-keymap-current-keys"))?.TextContent.Trim() ?? "没找到当前按键");
        var keyMapOk = Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == "确定");
        if (keyMapOk is null) { Add("按键映射对话框里的「确定」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(keyMapOk);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等按键映射对话框关掉")) return;
        await Task.Delay(300);
        await Ui();
        var keyMapSettings = MyShell.Core.Config.AppSettings.Load(_workspace.Paths.Settings);
        bool mappedInSettings = _workspace.Settings.Shortcuts.TryGetValue(ShellCommands.OpenSession, out string? mapped) && mapped == "Ctrl+Alt+O"
            && keyMapSettings.Shortcuts.TryGetValue(ShellCommands.OpenSession, out string? savedMapped) && savedMapped == "Ctrl+Alt+O";
        bool mappedLive = _workspace.Shortcuts.Find(PhysicalKey.KeyO, "o", KeyModifiers.Control | KeyModifiers.Alt)?.Id == ShellCommands.OpenSession
            && _workspace.Shortcuts.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt) is null;
        Check("按键映射对话框：确定后写进设置、立即生效", mappedInSettings && mappedLive,
            mappedInSettings ? "设置文件里是 Ctrl+Alt+O" : "设置文件里没有保存新映射");
        Check("修改按键映射后工具栏悬停提示跟着更新",
            Find(e => e.HasClass("sh-toolbutton") && !e.HasClass("sh-toolarrow") && (e.GetAttribute("title") ?? "").StartsWith("打开 (Ctrl+Alt+O)", StringComparison.Ordinal)) is not null,
            Find(e => e.HasClass("sh-toolbutton") && !e.HasClass("sh-toolarrow") && (e.GetAttribute("title") ?? "").StartsWith("打开 (", StringComparison.Ordinal))?.GetAttribute("title") ?? "没找到打开按钮");

        _workspace.RunCommand(ShellCommands.OpenKeyMap);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is KeyMapDialog, 3000, "等按键映射对话框再打开")) return;
        await Task.Delay(200);
        await Ui();
        var resetKeys = Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Contains("恢复默认"));
        if (resetKeys is not null) _root.Input.DispatchClick(resetKeys);
        await Task.Delay(200);
        await Ui();
        var keyMapOk2 = Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == "确定");
        if (keyMapOk2 is not null) _root.Input.DispatchClick(keyMapOk2);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等按键映射对话框再次关掉")) return;
        await Task.Delay(300);
        await Ui();
        var restoredSettings = MyShell.Core.Config.AppSettings.Load(_workspace.Paths.Settings);
        Check("按键映射对话框：恢复默认后设置清空、默认按键重新生效",
            !_workspace.Settings.Shortcuts.ContainsKey(ShellCommands.OpenSession) && !restoredSettings.Shortcuts.ContainsKey(ShellCommands.OpenSession)
            && _workspace.Shortcuts.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt)?.Id == ShellCommands.OpenSession
            && Find(e => e.HasClass("sh-toolbutton") && !e.HasClass("sh-toolarrow") && (e.GetAttribute("title") ?? "").StartsWith("打开 (Alt+O)", StringComparison.Ordinal)) is not null,
            "Alt+O 重新打开会话，工具栏提示也恢复成 Alt+O");

        // 12f2. 用户密钥管理器：打开，生成一把新密钥，列表里出现且密钥目录里有 OpenSSH 私钥和 .pub 公钥；复制公钥；关闭
        _workspace.RunCommand(ShellCommands.ManageUserKeys);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is UserKeysDialog, 3000, "等用户密钥管理器")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-userkeys");
        var generateKeyButton = FindButton("生成新密钥(G)");
        if (generateKeyButton is null) { Add("用户密钥管理器里的「生成新密钥」按钮", false, "按钮没找到"); return; }
        _root.Input.DispatchClick(generateKeyButton);
        if (!await Until(() => _workspace.UserKeys.List().Any(k => k.FileName.StartsWith("id_rsa", StringComparison.Ordinal) && k.IsValid && k.HasPublicKeyFile), 8000, "等新生成的密钥出现在列表里")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-userkeys-generated");
        var generatedKey = _workspace.UserKeys.List().First(k => k.FileName.StartsWith("id_rsa", StringComparison.Ordinal));
        string generatedPrivate = File.ReadAllText(generatedKey.FullPath);
        string generatedPublic = _workspace.UserKeys.GetPublicKeyText(generatedKey.FileName) ?? "";
        Check("用户密钥管理器：生成新密钥（OpenSSH 格式私钥 + .pub 公钥）并显示在列表里",
            generatedKey.Algorithm == "ssh-rsa" && !generatedKey.HasPassphrase
            && generatedPrivate.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", StringComparison.Ordinal)
            && generatedPublic.StartsWith("ssh-rsa ", StringComparison.Ordinal)
            && Find(e => e.HasClass("sh-userkey-row") && e.TextContent.Contains(generatedKey.FileName)) is not null,
            $"{generatedKey.FileName} {generatedKey.Algorithm} {generatedKey.FingerprintSha256}");
        var copyKeyButton = FindButton("复制公钥(C)");
        if (copyKeyButton is not null) _root.Input.DispatchClick(copyKeyButton);
        if (!await Until(() => Find(e => e.HasClass("sh-key-message") && e.TextContent.Contains("公钥复制到剪贴板")) is not null, 3000, "等公钥复制完成")) return;
        string? copiedPublic = await _workspace.Platform.Clipboard.GetTextAsync();
        await Ui();
        Check("用户密钥管理器：复制公钥到剪贴板", copiedPublic == generatedPublic,
            copiedPublic == generatedPublic ? "剪贴板里是完整的公钥行" : "剪贴板里不是这把密钥的公钥");
        var closeKeysButton = FindButton("关闭");
        if (closeKeysButton is null) { Add("用户密钥管理器里的「关闭」按钮", false, "按钮没找到"); return; }
        _root.Input.DispatchClick(closeKeysButton);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等用户密钥管理器关掉")) return;
        await Task.Delay(200);
        await Ui();

        // 12f3. 主机密钥管理器：打开后能看到测试主机的记录；删除一条临时记录（带确认）；清空全部点了取消不清空；关闭
        const string extraHost = "probe-host.example";
        byte[] extraKey = [0x50, 0x52, 0x4f, 0x42, 0x45];
        _workspace.HostKeys.Trust(new HostKeyInfo(extraHost, 2222, "ssh-ed25519", HostKeyStore.FingerprintSha256(extraKey), extraKey));
        string probeHostName = HostKeyStore.Name("127.0.0.1", Program.ProbePort);
        _workspace.RunCommand(ShellCommands.ManageHostKeys);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is HostKeysDialog, 3000, "等主机密钥管理器")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-hostkeys");
        var probeHostRow = Find(e => e.HasClass("sh-hostkey-row") && e.TextContent.Contains(probeHostName));
        Check("主机密钥管理器列出已记录主机，能看到测试主机的记录",
            probeHostRow is not null && probeHostRow.TextContent.Contains("SHA256:"),
            probeHostRow?.TextContent.Trim() ?? $"没找到 {probeHostName}");
        var extraHostRow = Find(e => e.HasClass("sh-hostkey-row") && e.TextContent.Contains(extraHost));
        if (extraHostRow is null) { Add("主机密钥管理器里找到临时记录", false, $"没找到 {extraHost}"); return; }
        _root.Input.DispatchClick(extraHostRow);
        await Task.Delay(200);
        await Ui();
        var deleteHostButton = FindButton("删除选中(D)");
        if (deleteHostButton is null) { Add("主机密钥管理器里的「删除选中」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(deleteHostButton);
        if (!await Until(() => FindButton("确认删除(Y)") is not null, 3000, "等删除确认出现")) return;
        await Task.Delay(150);
        await Ui();
        Shot("12-hostkeys-confirm");
        _root.Input.DispatchClick(FindButton("确认删除(Y)")!);
        if (!await Until(() => _workspace.HostKeys.List().All(h => h.Host != extraHost), 3000, "等临时记录被删除")) return;
        await Task.Delay(200);
        await Ui();
        string knownHostsText = File.ReadAllText(_workspace.Paths.KnownHosts);
        Check("主机密钥管理器：删除选中记录要确认，删除后名单文件和界面里都没有它，测试主机还在",
            !knownHostsText.Contains(extraHost, StringComparison.Ordinal)
            && Find(e => e.HasClass("sh-hostkey-row") && e.TextContent.Contains(extraHost)) is null
            && _workspace.HostKeys.List().Any(h => h.Host == "127.0.0.1" && h.Port == Program.ProbePort)
            && Find(e => e.HasClass("sh-hostkey-row") && e.TextContent.Contains(probeHostName)) is not null,
            "临时记录已删除，测试主机记录保留");
        var clearHostsButton = FindButton("清空全部(C)");
        if (clearHostsButton is null) { Add("主机密钥管理器里的「清空全部」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(clearHostsButton);
        if (!await Until(() => FindButton("确认清空(Y)") is not null, 3000, "等清空确认出现")) return;
        await Task.Delay(150);
        await Ui();
        Shot("12-hostkeys-clear-confirm");
        var cancelClear = FindButton("取消(N)");
        if (cancelClear is not null) _root.Input.DispatchClick(cancelClear);
        if (!await Until(() => FindButton("确认清空(Y)") is null, 3000, "等清空确认取消")) return;
        await Task.Delay(150);
        await Ui();
        Check("主机密钥管理器：清空全部要确认，点取消后名单不变",
            _workspace.HostKeys.List().Any(h => h.Host == "127.0.0.1" && h.Port == Program.ProbePort)
            && Find(e => e.HasClass("sh-hostkey-row") && e.TextContent.Contains(probeHostName)) is not null,
            "取消清空后测试主机的记录还在");
        var closeHostsButton = FindButton("关闭");
        if (closeHostsButton is null) { Add("主机密钥管理器里的「关闭」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(closeHostsButton);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等主机密钥管理器关掉")) return;
        await Task.Delay(200);
        await Ui();

        // 12g. 本地终端（Xshell 的「新建终端」）：菜单命令打开一个本地终端标签，等提示符出来后敲命令，
        //      本机的命令行程序收到并回显。验证完关掉这个标签并切回原来的标签，后面的标签序号与关闭确认不受影响
        int tabsBeforeLocal = _workspace.Tabs.Value.Count;
        _workspace.RunCommand(ShellCommands.NewLocalTerminal);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeLocal + 1
            && _workspace.ActiveTab?.Connection is MyShell.Core.Local.LocalShellConnection, 3000, "等本地终端标签打开")) return;
        var localTab = _workspace.ActiveTab!;
        var localSession = localTab.Connection!.Session;
        if (!await Until(() => localTab.State.Value == ConnectionState.Connected, 8000, "等本地终端连上")) return;
        if (!await Until(() => localSession.ScreenText.Contains('>'), 8000, "等本地终端的提示符")) return;
        // 切到新标签后主窗口会把焦点放进终端；这里再显式请求一次并等一帧，确保按键送到终端画布
        localTab.FocusRequest.Value++;
        await Task.Delay(200);
        await Ui();
        Check("本地终端标签的键盘焦点在终端画布上", _root.FocusManager.FocusedElement is DrawingSurfaceElement, Describe(_root.FocusManager.FocusedElement));
        Type("echo 本地终端-成功");
        Press("enter");
        if (!await Until(() => Occurrences(localSession.ScreenText, "本地终端-成功") >= 2, 8000, "等本地终端的回显"))
        {
            string screen = localSession.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 300)..].Replace("\n", "⏎"));
            Log("焦点元素：" + Describe(_root.FocusManager.FocusedElement) + "，连接状态 " + localTab.State.Value);
            return;
        }
        Check("菜单命令「新建本地终端」打开本地终端标签，键盘输入送到本机命令行并回显",
            localTab.Connection is MyShell.Core.Local.LocalShellConnection && localSession.Sender is not null,
            "echo 本地终端-成功：命令行一次，本机输出一次");
        Check("本地终端标签下：新建终端可用、新建文件传输灰显（不能悄悄换成文件页或本机）",
            Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建终端", StringComparison.Ordinal)) is { } localRed && !localRed.HasClass("is-disabled")
            && Find(e => e.HasClass("sh-toolbutton") && (e.GetAttribute("title") ?? "").StartsWith("新建文件传输", StringComparison.Ordinal)) is { } localGreen && localGreen.HasClass("is-disabled"),
            "新建终端可用 / 新建文件传输灰显");
        await Task.Delay(250);
        await Ui();
        Shot("12-local-terminal");
        _workspace.CloseTab(localTab.Id);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeLocal, 3000, "等本地终端标签关掉")) return;
        _workspace.Activate(tab.Id);
        await Task.Delay(200);
        await Ui();

        // 12h. 托盘：图标与菜单；最小化/关闭到托盘时窗口藏起来、会话保持连接，托盘菜单「显示主窗口」恢复。
        //      托盘不可用（创建失败）时降级：不隐藏窗口，探针也不失败。
        var trayWindow = _window.Window!;
        var tray = _window.Tray;
        if (tray is null)
        {
            Add("托盘图标（本次环境没有托盘，最小化/关闭到托盘按降级不启用）", true, "托盘不可用");
        }
        else
        {
            var trayMenu = tray.Menu?.Items.Where(item => !item.IsSeparator).Select(item => item.Text).ToList() ?? [];
            Check("主窗口创建了托盘图标，菜单有「显示主窗口」「退出」",
                tray.IsVisible && trayMenu.Contains("显示主窗口") && trayMenu.Contains("退出"),
                "菜单：" + string.Join("、", trayMenu));
            _workspace.Settings.MinimizeToTray = true;
            _workspace.Settings.CloseToTray = true;
            _workspace.SaveSettings();
            var showItem = tray.Menu?.Items.FirstOrDefault(item => !item.IsSeparator && item.Text == "显示主窗口");
            if (showItem is null) { Add("托盘菜单里的「显示主窗口」", false, "没找到"); return; }
            // 最小化到托盘：窗口状态变成最小化后隐藏起来
            trayWindow.WindowState = WindowState.Minimized;
            if (!await Until(() => !trayWindow.IsVisible && !trayWindow.IsClosed, 3000, "等最小化到托盘隐藏窗口")) return;
            await Task.Delay(150);
            await Ui();
            Check("最小化到托盘：窗口隐藏、不退出、会话还连着",
                !trayWindow.IsVisible && !trayWindow.IsClosed && tab.State.Value == ConnectionState.Connected,
                $"窗口可见={trayWindow.IsVisible}，会话状态 {tab.State.Value}");
            showItem.RaiseClick();
            if (!await Until(() => trayWindow.IsVisible && trayWindow.WindowState == WindowState.Normal, 3000, "等托盘菜单恢复主窗口")) return;
            await Task.Delay(200);
            await Ui();
            Shot("12-tray-restored");
            Check("托盘菜单「显示主窗口」把隐藏的窗口恢复并激活",
                trayWindow.IsVisible && trayWindow.WindowState == WindowState.Normal && !trayWindow.IsClosed,
                $"可见={trayWindow.IsVisible}，状态 {trayWindow.WindowState}");
            // 关闭到托盘：发 WM_CLOSE（和点标题栏关闭按钮同一条路），窗口藏起来而不是退出
            if (trayWindow.TryGetPlatformHandle() is { } handle && handle.Handle != IntPtr.Zero)
            {
                PostMessageW(handle.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero);
                if (!await Until(() => !trayWindow.IsVisible && !trayWindow.IsClosed, 3000, "等关闭到托盘隐藏窗口")) return;
                await Task.Delay(150);
                await Ui();
                Check("关闭到托盘：点关闭按钮后窗口隐藏不退出、会话还连着",
                    !trayWindow.IsVisible && !trayWindow.IsClosed && tab.State.Value == ConnectionState.Connected,
                    $"窗口可见={trayWindow.IsVisible}，已关闭={trayWindow.IsClosed}");
                showItem.RaiseClick();
                if (!await Until(() => trayWindow.IsVisible && trayWindow.WindowState == WindowState.Normal, 3000, "等托盘菜单再次恢复主窗口")) return;
                await Task.Delay(200);
                await Ui();
            }
            else
            {
                Add("关闭到托盘：拿不到原生窗口句柄", false, "没有句柄");
            }
            _workspace.Settings.MinimizeToTray = false;
            _workspace.Settings.CloseToTray = false;
            _workspace.SaveSettings();
        }

        // 12i. 脚本（xsh 对象模型）：脚本目录里写 JavaScript 与 Python 小脚本，用 script.run 命令在后台线程运行，
        //      等已连接的测试会话回显；再打开脚本管理器看列表、刷新，并从管理器里运行一次
        string scriptsDirectory = _workspace.Paths.Scripts;
        Directory.CreateDirectory(scriptsDirectory);
        string probeJs = Path.Combine(scriptsDirectory, "探针-js.js");
        File.WriteAllText(probeJs, """
            xsh.Session.Send("echo 脚本-JS成功\r");
            if (!xsh.Session.WaitForString("\n脚本-JS成功", 8000)) throw new Error("没有等到远端回显");
            if (xsh.Screen.GetLines().length === 0) throw new Error("读不到屏幕文字");
            """, new UTF8Encoding(false));
        string probePy = Path.Combine(scriptsDirectory, "探针-python.py");
        File.WriteAllText(probePy, """
            import xsh

            xsh.Session.Send("echo 脚本-Python成功\r")
            if not xsh.Session.WaitForString("\n脚本-Python成功", 8000):
                raise RuntimeError("没有等到远端回显")
            if not xsh.Screen.GetLines():
                raise RuntimeError("读不到屏幕文字")
            """, new UTF8Encoding(false));
        int jsBefore = Occurrences(session.ScreenText, "脚本-JS成功");
        if (!_workspace.RunCommand(ShellCommands.RunScript, scriptPath: probeJs)) { Add("命令 script.run 已实现", false, "RunCommand 返回 false"); return; }
        if (!await Until(() => Occurrences(session.ScreenText, "脚本-JS成功") >= jsBefore + 2 && !_workspace.IsScriptRunning
            && _workspace.Notice.Value?.Contains("脚本运行完成：探针-js.js") == true, 12000, "等 JavaScript 脚本运行并回显"))
        {
            string screen = session.ScreenText;
            Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 300)..].Replace("\n", "⏎"));
            Log("提示条：" + (_workspace.Notice.Value ?? ""));
            return;
        }
        await Task.Delay(250);
        await Ui();
        Shot("12-scripts-js");
        Check("命令「运行脚本文件（script.run）」运行 JavaScript 脚本：Jint 发送命令并等屏幕回显，测试会话回显两次",
            _workspace.Notice.Value?.Contains("脚本运行完成：探针-js.js") == true, _workspace.Notice.Value ?? "没有提示");

        int pyBefore = Occurrences(session.ScreenText, "脚本-Python成功");
        if (PythonInterpreter.Find() is null)
        {
            Add("Python 脚本（本机回环桥接）", true, "这台机器没有找到 Python 解释器，跳过");
        }
        else
        {
            if (!_workspace.RunCommand(ShellCommands.RunScript, scriptPath: probePy)) { Add("命令 script.run 已实现", false, "RunCommand 返回 false"); return; }
            if (!await Until(() => Occurrences(session.ScreenText, "脚本-Python成功") >= pyBefore + 2 && !_workspace.IsScriptRunning
                && _workspace.Notice.Value?.Contains("脚本运行完成：探针-python.py") == true, 15000, "等 Python 脚本运行并回显"))
            {
                string screen = session.ScreenText;
                Log("屏幕末尾：" + screen[^Math.Min(screen.Length, 300)..].Replace("\n", "⏎"));
                Log("提示条：" + (_workspace.Notice.Value ?? ""));
                return;
            }
            await Task.Delay(250);
            await Ui();
            Shot("12-scripts-python");
            Check("命令「运行脚本文件（script.run）」运行 Python 脚本：经本机回环桥接发送命令并等屏幕回显",
                File.Exists(Path.Combine(scriptsDirectory, "xsh.py")) && _workspace.Notice.Value?.Contains("脚本运行完成：探针-python.py") == true,
                _workspace.Notice.Value ?? "没有提示");
        }

        _workspace.RunCommand(ShellCommands.ScriptManager);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is ScriptsDialog, 3000, "等脚本管理器")) return;
        await Task.Delay(300);
        await Ui();
        Shot("12-scripts-manager");
        Element? ScriptButton(string caption)
        {
            var dialogRoot = Find(e => e.HasClass("sh-scripts"));
            return dialogRoot is null ? null : Find(dialogRoot, e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == caption);
        }
        Check("脚本管理器列出脚本目录里的 .js / .py（不列桥接模块 xsh.py），有运行 / 刷新 / 打开目录按钮",
            Find(e => e.HasClass("sh-script-row") && e.TextContent.Contains("探针-js.js")) is not null
            && Find(e => e.HasClass("sh-script-row") && e.TextContent.Contains("探针-python.py")) is not null
            && Find(e => e.HasClass("sh-script-row") && e.TextContent.Contains("xsh.py")) is null
            && ScriptButton("运行(R)") is not null && ScriptButton("刷新(F)") is not null && ScriptButton("打开目录(O)") is not null,
            "探针-js.js、探针-python.py；按钮：运行(R)、刷新(F)、打开目录(O)");

        string extraScript = Path.Combine(scriptsDirectory, "探针-新增.js");
        File.WriteAllText(extraScript, "// 刷新出来的一条脚本\n", new UTF8Encoding(false));
        var refreshButton = ScriptButton("刷新(F)");
        if (refreshButton is null) { Add("脚本管理器的「刷新」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(refreshButton);
        if (!await Until(() => Find(e => e.HasClass("sh-script-row") && e.TextContent.Contains("探针-新增.js")) is not null, 3000, "等脚本管理器刷新")) return;
        Check("脚本管理器点「刷新」后列出新放进脚本目录的脚本", true, "出现探针-新增.js");

        var jsRow = Find(e => e.HasClass("sh-script-row") && e.TextContent.Contains("探针-js.js"));
        if (jsRow is null) { Add("脚本管理器里的 JavaScript 脚本行", false, "没找到"); return; }
        _root.Input.DispatchClick(jsRow);
        await Task.Delay(150);
        await Ui();
        int jsManagerBefore = Occurrences(session.ScreenText, "脚本-JS成功");
        var runButton = ScriptButton("运行(R)");
        if (runButton is null) { Add("脚本管理器的「运行」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(runButton);
        if (!await Until(() => Occurrences(session.ScreenText, "脚本-JS成功") >= jsManagerBefore + 2 && !_workspace.IsScriptRunning, 12000, "等从脚本管理器运行并回显")) return;
        var closeScripts = ScriptButton("关闭");
        if (closeScripts is null) { Add("脚本管理器的「关闭」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(closeScripts);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等脚本管理器关掉")) return;
        await Task.Delay(200);
        await Ui();
        Shot("12-scripts-manager-run");
        Check("从脚本管理器选中脚本点「运行」：再次发送命令并等回显",
            !_workspace.IsScriptRunning && Occurrences(session.ScreenText, "脚本-JS成功") >= jsManagerBefore + 2,
            $"屏幕上有 {Occurrences(session.ScreenText, "脚本-JS成功")} 处「脚本-JS成功」");

        // 12j. 远程桌面（RDP）标签：探针关掉了自动连接，所以不启动真实的远程桌面宿主（不需要 RDP 服务器），只核对没连接时的卡片与按钮、
        //      留给远程桌面画面的那块位置、会话属性里的 RDP 协议与默认端口，以及点「关闭」关掉标签；嵌入与缩放在真机上验证
        int tabsBeforeRdp = _workspace.Tabs.Value.Count;
        var rdpEntry = new SessionEntry { Name = "探针-远程桌面", Protocol = SessionProtocol.Rdp, Host = "192.0.2.10", Port = 3389, UserName = "tester" };
        var rdpTab = _workspace.OpenEntry(rdpEntry);
        if (rdpTab is null || rdpTab.Kind != TabKind.Rdp) { Add("打开 RDP 会话得到 RDP 标签", false, "没打开"); return; }
        if (!await Until(() => _workspace.ActiveTab == rdpTab && Find(e => e.HasClass("sh-rdp")) is not null, 3000, "等 RDP 标签显示")) return;
        await Task.Delay(250);
        await Ui();
        Shot("12-rdp");
        var rdpRoot = Find(e => e.HasClass("sh-rdp"));
        bool RdpButton(Element root, string caption) => Find(root, e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == caption) is not null;
        Check("打开 RDP 会话显示 RDP 标签：标题用会话名，探针里不自动连接，卡片提示还没连接，有「连接」「关闭」按钮",
            rdpRoot is not null && rdpTab.Title.Value == "探针-远程桌面" && rdpTab.State.Value == ConnectionState.Idle
            && !_workspace.RdpAutoConnect && rdpTab.RdpState is { IsWindowOpen: false, ProcessId: null }
            && rdpRoot.TextContent.Contains("还没有连接远程桌面")
            && rdpRoot.TextContent.Contains("192.0.2.10")
            && RdpButton(rdpRoot, "连接") && RdpButton(rdpRoot, "关闭")
            && !RdpButton(rdpRoot, "重新连接") && !RdpButton(rdpRoot, "取消"),
            $"标签「{rdpTab.Title.Value}」，状态 {rdpTab.State.Value}");
        Check("RDP 标签里留出了放远程桌面画面的位置（铺满内容区）",
            rdpRoot is not null && Find(rdpRoot, e => e.HasClass("sh-rdp-surface")) is { BoundingRect.Width: > 200, BoundingRect.Height: > 100 },
            "占位元素");
        Check("RDP 标签的状态栏显示远程桌面与 RDP 协议",
            Find(e => e.HasClass("sh-statusbar") && e.TextContent.Contains("远程桌面") && e.TextContent.Contains("RDP")) is not null, "状态栏");

        var rdpProtocolEntry = new SessionEntry { Name = "探针-RDP协议", Protocol = SessionProtocol.Ssh, Host = "192.0.2.10", Port = 22, UserName = "tester" };
        var rdpDialog = new SessionPropertiesDialog(rdpProtocolEntry);
        _ = _workspace.ShowSessionProperties(rdpDialog);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() == rdpDialog, 3000, "等 RDP 属性对话框")) return;
        await Task.Delay(200);
        await Ui();
        var rdpChoice = Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "RDP(D)");
        if (rdpChoice is null) { Add("会话属性里的 RDP(D) 协议选项", false, "没找到"); return; }
        _root.Input.DispatchClick(rdpChoice);
        await Task.Delay(200);
        await Ui();
        Shot("12-rdp-properties");
        Check("会话属性支持 RDP（远程桌面）协议：选中后显示主机、端口（默认 3389）、用户名和密码",
            rdpDialog.Original.Port == 3389
            && Find(e => e.HasClass("sh-choice") && e.TextContent.Trim() == "RDP(D)" && e.HasClass("is-active")) is not null
            && Find(e => e.TextContent.Contains("设置远程桌面（RDP）会话")) is not null
            && Find(e => e.TextContent.Contains("主机(H)")) is not null
            && Find(e => e.TextContent.Contains("端口(P)")) is not null
            && Find(e => e.TextContent.Contains("用户名(U)")) is not null
            && Find(e => e.TextContent.Contains("密码(P)")) is not null,
            $"端口 {rdpDialog.Original.Port}，RDP 连接页");
        rdpDialog.Cancel();
        if (!await Until(() => _workspace.Dialogs.Current.Peek() is null, 3000, "等 RDP 属性对话框关掉")) return;
        await Task.Delay(200);
        await Ui();

        rdpRoot = Find(e => e.HasClass("sh-rdp"));
        var rdpCloseButton = rdpRoot is null ? null : Find(rdpRoot, e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == "关闭");
        if (rdpCloseButton is null) { Add("RDP 标签的「关闭」按钮", false, "没找到"); return; }
        _root.Input.DispatchClick(rdpCloseButton);
        if (!await Until(() => _workspace.Tabs.Value.Count == tabsBeforeRdp && _workspace.Tabs.Value.All(t => t != rdpTab) && _workspace.ActiveTab is not null, 3000, "等 RDP 标签关掉")) return;
        await Task.Delay(200);
        await Ui();
        Shot("12-rdp-closed");
        Check("RDP 标签没连接时点「关闭」：关掉标签并切到相邻标签", _workspace.Tabs.Value.All(t => t != rdpTab) && _workspace.ActiveTab is { Kind: not TabKind.Rdp },
            $"标签数 {_workspace.Tabs.Value.Count}，当前标签「{_workspace.ActiveTab?.Title.Value}」");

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

        Element? FindButton(string caption)
        {
            // 有对话框开着时先在对话框内容里找，免得点到窗口里同名按钮（例如查找栏的「关闭」）
            var dialog = Find(e => e.HasClass("aw-dialog-content") && e.IsVisible);
            if (dialog is not null && Find(dialog, e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == caption) is { } inside)
                return inside;
            return Find(e => (e.Role == Role.Button || e.HasClass("aw-button")) && e.IsVisible && e.TextContent.Trim() == caption);
        }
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

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    static extern bool PostMessageW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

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

    /// <summary>找出所有符合条件的界面元素（例如分屏后有几个终端画布）。</summary>
    List<Element> FindAll(Func<Element, bool> match)
    {
        _root.RunFrame();
        var found = new List<Element>();
        Collect(_root.RootElement, match, found);
        Collect(_root.Overlay.Element, match, found);
        return found;
    }

    static void Collect(Element root, Func<Element, bool> match, List<Element> found)
    {
        if (match(root)) found.Add(root);
        foreach (var child in root.Children) Collect(child, match, found);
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
                    "pause" => PhysicalKey.Pause,
                    "space" => PhysicalKey.Space,
                    "up" => PhysicalKey.ArrowUp,
                    "down" => PhysicalKey.ArrowDown,
                    "left" => PhysicalKey.ArrowLeft,
                    "right" => PhysicalKey.ArrowRight,
                    "home" => PhysicalKey.Home,
                    "end" => PhysicalKey.End,
                    "backspace" => PhysicalKey.Backspace,
                    "delete" => PhysicalKey.Delete,
                    "pageup" => PhysicalKey.PageUp,
                    "pagedown" => PhysicalKey.PageDown,
                    _ => part.Length >= 2 && part[0] is 'f' or 'F' && int.TryParse(part[1..], out int function) && function is >= 1 and <= 12
                        ? (PhysicalKey)((int)PhysicalKey.F1 + function - 1)
                        : part.Length == 1 && char.IsAsciiDigit(part[0]) ? (PhysicalKey)((int)PhysicalKey.Digit0 + (part[0] - '0'))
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
