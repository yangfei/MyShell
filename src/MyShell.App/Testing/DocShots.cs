using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Imaging;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Files;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using MyShell.Core.Transfer;
using MyShell.TermCore;

namespace MyShell.App.Testing;

/// <summary>
/// 说明文档用的演示截图：带 <c>--shots 目录</c> 启动时（要同时带 <c>--uiprobe 目录</c> 和测试服务端的端口），
/// 用一套虚构的演示会话把主窗口摆成几种样子，逐个截图存进那个目录。
/// <para>不连任何真实的机器：终端连的是本机测试服务端，屏幕上的内容是直接写进终端的演示文字；
/// 截图里出现的地址和用户名都是文档里保留的示例值（RFC 5737 的测试网段）。用完程序自己退出。</para>
/// </summary>
public sealed class DocShots
{
    const string Esc = "\u001b";
    const string Green = Esc + "[32m", Yellow = Esc + "[33m", Cyan = Esc + "[36m", Reset = Esc + "[0m";
    const string HighlightSetName = "运维高亮";

    readonly MainWindow _window;
    readonly WorkspaceStore _workspace;
    readonly string _output;
    readonly string _localDemo;
    readonly UIRoot _root;

    DocShots(MainWindow window, WorkspaceStore workspace, string output, string localDemo)
    {
        _window = window;
        _root = window.Root!;
        _workspace = workspace;
        _output = output;
        _localDemo = localDemo;
    }

    /// <summary>在主窗口挂载之后（界面线程上）调用。<paramref name="localDemo"/> 是本地一栏要显示的演示文件夹。</summary>
    public static void Start(MainWindow window, WorkspaceStore workspace, string output, string localDemo)
    {
        Directory.CreateDirectory(output);
        new DocShots(window, workspace, output, localDemo).Run();
    }

    async void Run()
    {
        try
        {
            await RunAsync();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[演示截图] 截图自己出错了：" + error);
        }
        Console.Error.WriteLine("[演示截图] 截图结束");
        _workspace.Settings.ConfirmOnExit = false;
        _window.Window?.Close();
        _ = Task.Delay(2000).ContinueWith(_ => Environment.Exit(0));
    }

    async Task RunAsync()
    {
        // 窗口放大一点，截图更清楚
        IntPtr main = _workspace.MainWindowHandle;
        double scale = _root.Host?.EffectiveRenderScale ?? 1;
        int width = (int)Math.Round(1280 * scale), height = (int)Math.Round(830 * scale);
        int screenW = GetSystemMetrics(0), screenH = GetSystemMetrics(1);
        SetWindowPos(main, IntPtr.Zero, Math.Max(0, (screenW - width) / 2), Math.Max(0, (screenH - height) / 2 - 20),
            Math.Min(width, screenW - 16), Math.Min(height, screenH - 80), 0x0004 | 0x0010);
        await Task.Delay(400);
        await _workspace.ToUi();

        // 演示用的高亮集：日志里的 error / warn、服务状态
        _workspace.HighlightSets.Save(new HighlightSet
        {
            Name = HighlightSetName,
            Rules =
            [
                new HighlightRule { Keyword = "error", TextColor = "#ff6b6b", Bold = true },
                new HighlightRule { Keyword = "warn", TextColor = "#e5b100", Bold = true },
                new HighlightRule { Keyword = "Running", TextColor = "#3fb950" },
                new HighlightRule { Keyword = "active", TextColor = "#3fb950" },
            ],
        });
        _workspace.ReloadHighlightSets();

        // 一套虚构的会话：分组和名字像日常运维用的，地址是文档里保留的示例网段
        SessionEntry Ssh(string name, string folder, string user) => new()
        {
            Name = name, Folder = folder, Protocol = SessionProtocol.Ssh,
            // 真正连的是本机测试服务端（截图前再把标签上的地址换成示例地址）
            Host = "127.0.0.1", Port = Program.ProbePort, UserName = user,
            Password = _workspace.Protector.Protect(Program.ProbePassword),
            Terminal = new TerminalSettings { HighlightSet = HighlightSetName },
        };
        var web01 = Ssh("web-01", "生产环境/华东", "deploy");
        var web02 = Ssh("web-02", "生产环境/华东", "deploy");
        var db = Ssh("db-primary", "生产环境/华东", "dba");
        var monitor = Ssh("monitor-01", "生产环境/监控", "ops");
        var jump = Ssh("跳板机", "办公网络", "ops");
        var workstation = new SessionEntry
        {
            Name = "Windows 工作站", Folder = "办公网络", Protocol = SessionProtocol.Rdp, Host = "192.0.2.44", Port = 3389, UserName = "demo",
        };
        var console = new SessionEntry { Name = "交换机控制台", Folder = "办公网络", Protocol = SessionProtocol.Serial, Host = "", Port = 22 };
        console.Serial.PortName = "COM3";
        var local = new SessionEntry { Name = "本地 PowerShell", Folder = "开发机", Protocol = SessionProtocol.LocalShell };
        var devbox = Ssh("dev-sandbox", "开发机", "dev");
        foreach (SessionEntry entry in new SessionEntry[] { web01, web02, db, monitor, jump, workstation, console, local, devbox })
            _workspace.Sessions.Save(entry);
        _workspace.ReloadCatalog();

        // 1. 一个终端：会话管理器 + 服务器上的服务状态和日志
        WorkspaceTab webTab = _workspace.OpenSession(web01)!;
        await Opened(webTab);
        Feed(webTab, WideScreen());
        Present(webTab, "203.0.113.11", "deploy");
        await Task.Delay(600);
        await _workspace.ToUi();
        Shot("terminal");

        // 2. 多窗格：四台机器同时看着
        WorkspaceTab dbTab = _workspace.OpenSession(db)!;
        await Opened(dbTab);
        Feed(dbTab, DatabaseScreen());
        Present(dbTab, "203.0.113.21", "dba");
        WorkspaceTab monitorTab = _workspace.OpenSession(monitor)!;
        await Opened(monitorTab);
        Feed(monitorTab, MonitorScreen());
        Present(monitorTab, "203.0.113.30", "ops");
        WorkspaceTab jumpTab = _workspace.OpenSession(jump)!;
        await Opened(jumpTab);
        Feed(jumpTab, JumpScreen());
        Present(jumpTab, "198.51.100.5", "ops");
        _workspace.PaneLayout.Value = LayoutMode.FourGrid;
        _workspace.Activate(webTab.Id);
        // 窗格变窄了，换成短行的内容
        await Task.Delay(500);
        await _workspace.ToUi();
        Feed(webTab, NarrowScreen());
        await Task.Delay(600);
        await _workspace.ToUi();
        Shot("multipane");
        _workspace.PaneLayout.Value = LayoutMode.Single;
        _workspace.CloseTab(dbTab.Id);
        _workspace.CloseTab(monitorTab.Id);
        _workspace.CloseTab(jumpTab.Id);

        // 3. 文件传输：在 web-01 的连接上打开文件标签（Ctrl+Alt+F 走的就是这条路）
        _workspace.Activate(webTab.Id);
        await Task.Delay(300);
        await _workspace.ToUi();
        Feed(webTab, WideScreen());
        // 模拟命令行通过 OSC 7 报告根目录，截图时不出现「未取得终端当前目录」的提示条
        webTab.Connection?.Session.Feed(Encoding.UTF8.GetBytes(Esc + "]7;file://web-01/" + Esc + "\\"));
        await Task.Delay(150);
        await _workspace.ToUi();
        _workspace.Notice.Value = null;
        _workspace.RunCommand(ShellCommands.NewFileTransfer);
        if (!await Until(() => _workspace.ActiveTab is { Kind: TabKind.Files }, 8000, "等文件标签打开")) return;
        WorkspaceTab filesTab = _workspace.ActiveTab!;
        FilesTabState files = filesTab.FilesState!;
        await files.Local.NavigateAsync(_localDemo);
        await Task.Delay(400);
        await _workspace.ToUi();
        // 传一个文件上去，传输队列里有记录
        if (files.Local.Navigator.Entries.FirstOrDefault(entry => entry.Name.EndsWith(".sh", StringComparison.Ordinal)) is { } script)
        {
            _ = files.UploadAsync(script);
            await Until(() => files.Transfer.Tasks.Value.Any(task => task.Status == TransferStatus.Done), 10000, "等上传完成");
        }
        files.Local.Select("部署文档.md");
        await Task.Delay(500);
        await _workspace.ToUi();
        Shot("files");
        _workspace.CloseTab(filesTab.Id);

        // 4. 远程桌面标签（演示不去连：显示没连接时的样子）
        _workspace.RdpAutoConnect = false;
        WorkspaceTab? rdpTab = _workspace.OpenEntry(workstation);
        if (rdpTab is not null && await Until(() => _workspace.ActiveTab == rdpTab, 3000, "等远程桌面标签显示"))
        {
            await Task.Delay(500);
            await _workspace.ToUi();
            Shot("remote-desktop");
            _workspace.CloseTab(rdpTab.Id);
        }

        // 5. 几个对话框
        _workspace.Activate(webTab.Id);
        await Dialog(new OptionsDialog(_workspace.Settings), "options");
        await Dialog(new KeyMapDialog(_workspace.Settings.Shortcuts), "keymap");
        await Dialog(new ColorSchemesDialog(), "colors");
        await Dialog(new HighlightSetsDialog(), "highlights");
        await Dialog(new TunnelsDialog(webTab), "tunnels");
    }

    /// <summary>等一个终端标签连上。</summary>
    async Task Opened(WorkspaceTab tab)
    {
        await Until(() => tab.State.Value == ConnectionState.Connected, 15000, "等「" + tab.Title.Value + "」连上");
        await Task.Delay(250);
        await _workspace.ToUi();
    }

    /// <summary>把演示文字直接写进终端（先清屏）。服务端那边不会再来输出，因为没有人往里敲东西。</summary>
    void Feed(WorkspaceTab tab, string text)
    {
        TerminalSession session = tab.Connection!.Session;
        lock (session.Sync)
        {
            session.Feed(Encoding.UTF8.GetBytes(Esc + "[2J" + Esc + "[H"));
            session.Feed(Encoding.UTF8.GetBytes(text));
        }
    }

    /// <summary>把标签上的地址换成示例地址：状态栏里显示的是示例值，不是本机的测试服务端。</summary>
    static void Present(WorkspaceTab tab, string host, string user)
    {
        tab.Entry.Host = host;
        tab.Entry.Port = 22;
        tab.Entry.UserName = user;
        tab.ServerVersion.Value = "OpenSSH_9.6p1 Ubuntu-3ubuntu13";
    }

    async Task Dialog<TResult>(DialogRequest<TResult> request, string name)
    {
        _ = _workspace.Dialogs.ShowAsync(request, CancellationToken.None);
        if (!await Until(() => _workspace.Dialogs.Current.Peek() == request, 4000, "等对话框打开")) return;
        await Task.Delay(500);
        await _workspace.ToUi();
        Shot(name);
        request.Cancel();
        await Until(() => _workspace.Dialogs.Current.Peek() is null, 4000, "等对话框关掉");
        await Task.Delay(250);
        await _workspace.ToUi();
    }

    // ------------------------------------------------------------ 演示用的屏幕内容

    static string WideScreen() =>
        "deploy@web-01:~$ systemctl status nginx --no-pager\r\n"
        + "* nginx.service - A high performance web server and a reverse proxy server\r\n"
        + "     Loaded: loaded (/lib/systemd/system/nginx.service; enabled; preset: enabled)\r\n"
        + "     Active: " + Green + "active (running)" + Reset + " since Tue 2026-12-22 09:12:04 CST; 1 day 9h ago\r\n"
        + "    Process: 812 ExecStartPre=/usr/sbin/nginx -t -q -g daemon on; master_process on; (code=exited, status=0/SUCCESS)\r\n"
        + "   Main PID: 931 (nginx)\r\n"
        + "      Tasks: 5 (limit: 4557)\r\n"
        + "     Memory: 18.4M\r\n"
        + "        CPU: 2.731s\r\n"
        + "     CGroup: /system.slice/nginx.service\r\n"
        + "             931 nginx: master process /usr/sbin/nginx -g daemon on; master_process on;\r\n"
        + "             933 nginx: worker process\r\n"
        + "\r\n"
        + "deploy@web-01:~$ kubectl get pods -n shop\r\n"
        + "NAME                     READY   STATUS              RESTARTS   AGE\r\n"
        + "api-7d9f8c6b5-x2kpn      1/1     Running             0          3d4h\r\n"
        + "web-5b8d7c9f4d-lq8vz     1/1     Running             0          3d4h\r\n"
        + "worker-6c7d8e9f5g-mn3pq   1/1     Running             2          3d4h\r\n"
        + "postgres-0               1/1     Running             0          12d\r\n"
        + "\r\n"
        + "deploy@web-01:~$ grep -E \"error|warn\" /var/log/nginx/error.log | tail -n 3\r\n"
        + "2026/12/23 14:02:11 [warn] 203.0.113.50 upstream timed out while connecting to upstream\r\n"
        + "2026/12/23 14:03:47 [error] 203.0.113.77 open() \"/var/www/html/favicon.ico\" failed (2: No such file or directory)\r\n"
        + "2026/12/23 14:05:20 [warn] 198.51.100.9 client intended to send too large body: 10485760 bytes\r\n"
        + "\r\n"
        + "deploy@web-01:~$ ";

    static string NarrowScreen() =>
        "deploy@web-01:~$ systemctl is-active nginx\r\n"
        + Green + "active" + Reset + "\r\n"
        + "deploy@web-01:~$ journalctl -u nginx -n 3 --no-pager\r\n"
        + "14:02:11 nginx[931]: [warn] upstream timed out\r\n"
        + "14:03:47 nginx[931]: [error] favicon.ico not found\r\n"
        + "14:05:20 nginx[931]: [warn] body too large\r\n"
        + "deploy@web-01:~$ kubectl get pods -n shop\r\n"
        + "NAME                 READY  STATUS   AGE\r\n"
        + "api-7d9f8c6b5-x2kpn  1/1    Running  3d4h\r\n"
        + "web-5b8d7c9f4d-lq8vz 1/1    Running  3d4h\r\n"
        + "postgres-0           1/1    Running  12d\r\n"
        + "deploy@web-01:~$ ";

    static string DatabaseScreen() =>
        "dba@db-primary:~$ pg_isready\r\n"
        + "/tmp:5432 - " + Green + "accepting connections" + Reset + "\r\n"
        + "dba@db-primary:~$ psql -At -c \"select count(*) from orders\"\r\n"
        + " 128394\r\n"
        + "dba@db-primary:~$ pg_dump -Fc shop -f /tmp/shop.dump\r\n"
        + "dba@db-primary:~$ ls -lh /tmp/shop.dump\r\n"
        + "-rw-r--r-- 1 dba dba 418M Dec 23 14:06 shop.dump\r\n"
        + "dba@db-primary:~$ ";

    static string MonitorScreen() =>
        "ops@monitor-01:~$ uptime\r\n"
        + " 14:06:02 up 41 days,  3:12,  load average: 0.42\r\n"
        + "ops@monitor-01:~$ docker ps\r\n"
        + "CONTAINER ID  NAMES          STATUS\r\n"
        + "a1b2c3d4e5f6  grafana        " + Green + "Up 12 days" + Reset + "\r\n"
        + "7f8e9d0c1b2a  prometheus     " + Green + "Up 12 days" + Reset + "\r\n"
        + "3c4d5e6f7a8b  alertmanager   " + Yellow + "Up 2 days" + Reset + "\r\n"
        + "ops@monitor-01:~$ free -h\r\n"
        + "              total    used    free\r\n"
        + "Mem:           7.6G    3.1G    2.9G\r\n"
        + "Swap:          2.0G      0B    2.0G\r\n"
        + "ops@monitor-01:~$ ";

    static string JumpScreen() =>
        "ops@jump:~$ ssh-add -l\r\n"
        + "256 ED25519 ops@laptop\r\n"
        + "ops@jump:~$ grep -A3 Host ~/.ssh/config\r\n"
        + "Host web-01 web-02 db-primary\r\n"
        + "    ProxyJump " + Cyan + "ops@198.51.100.5" + Reset + "\r\n"
        + "    User deploy\r\n"
        + "    IdentityFile ~/.ssh/id_ed25519\r\n"
        + "ops@jump:~$ ";

    // ------------------------------------------------------------ 工具

    void Shot(string name)
    {
        try
        {
            _root.RunFrame();
            using var bitmap = _root.CaptureSnapshot();
            if (bitmap is null) return;
            PngCodec.Save(bitmap, Path.Combine(_output, name + ".png"));
            Console.Error.WriteLine($"[演示截图] 截图 {name}.png {bitmap.Width}×{bitmap.Height}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("[演示截图] 截图 " + name + " 失败：" + error.Message);
        }
    }

    async Task<bool> Until(Func<bool> condition, int milliseconds, string what)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            // 第一次连本机测试服务端会弹主机密钥确认：这是我们自己刚起的服务端，直接接受并保存
            if (_workspace.Dialogs.Current.Peek() is HostKeyDialog hostKey) hostKey.Submit(HostKeyChoice.AcceptAndSave);
            if (Environment.TickCount64 > deadline)
            {
                await _workspace.ToUi();
                Console.Error.WriteLine("[演示截图] 等到超时：" + what);
                return false;
            }
            await Task.Delay(50);
            await _workspace.ToUi();
        }
        await _workspace.ToUi();
        return true;
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
}
