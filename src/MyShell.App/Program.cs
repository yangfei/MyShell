using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace MyShell.App;

public static class Program
{
    static readonly object ActivationGate = new();
    static IDispatcher? _uiDispatcher;
    static bool _activationPending;
    /// <summary>带 <c>--keytest 路径</c> 启动时，主窗口打开后回放这份按键脚本然后退出（测试快捷键表与终端按键用）。</summary>
    public static string? KeyTestScript { get; private set; }

    /// <summary>带 <c>--uiprobe 目录</c> 启动时，主窗口打开后跑界面探针并把截图与结果放进这个目录，然后退出。</summary>
    public static string? UiProbeOutput { get; private set; }

    /// <summary>界面探针连的测试服务端（本机的测试服务端）。</summary>
    public static int ProbePort { get; private set; }

    /// <summary>带 <c>--rdpcheck 服务器</c> 启动时，主窗口打开后连这台远程桌面服务器跑真机自检然后退出（要同时带 --uiprobe 目录）。</summary>
    public static string? RdpCheckServer { get; private set; }

    /// <summary>远程桌面真机自检登录用的用户名与端口（--rdpuser、--port）；密码取环境变量 MYSHELL_PROBE_PASSWORD。</summary>
    public static string? RdpCheckUser { get; private set; }

    /// <summary>带 <c>--shots 目录</c> 启动时，主窗口打开后用演示会话截一组说明文档用的图然后退出（要同时带 --uiprobe 目录）。</summary>
    public static string? ShotOutput { get; private set; }

    /// <summary>演示截图里本地一栏显示的文件夹（--local-demo）。</summary>
    public static string? ShotLocalDemo { get; private set; }

    public static string ProbePassword { get; private set; } = "secret";

    /// <summary>入口。带 --bench 参数时跑终端绘制性能实验，不打开窗口；带 --sshtest 时对测试服务端跑连接层自测；
    /// 带 --uiprobe 时打开主窗口跑界面探针；否则正常启动。</summary>
    public static Task<int> Main(string[] args)
    {
        // 重定向到文件时按 UTF-8 写日志，脚本读取不用再猜编码
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0 && args[0] == "--bench") return Task.FromResult(TerminalUi.TerminalBench.Run(args));
        if (args.Length >= 3 && args[0] == "--sshtest") return RunSshSelfTest(args);
        int index = Array.IndexOf(args, "--keytest");
        if (index >= 0 && index + 1 < args.Length) KeyTestScript = Path.GetFullPath(args[index + 1]);
        index = Array.IndexOf(args, "--uiprobe");
        if (index >= 0 && index + 1 < args.Length)
        {
            UiProbeOutput = Path.GetFullPath(args[index + 1]);
            index = Array.IndexOf(args, "--rdpcheck");
            if (index >= 0 && index + 1 < args.Length)
            {
                RdpCheckServer = args[index + 1];
                RdpCheckUser = StringArgument(args, "--rdpuser", "");
            }
            index = Array.IndexOf(args, "--shots");
            if (index >= 0 && index + 1 < args.Length)
            {
                ShotOutput = Path.GetFullPath(args[index + 1]);
                ShotLocalDemo = StringArgument(args, "--local-demo", "");
            }
            ProbePort = IntArgument(args, "--port", 0);
            ProbePassword = StringArgument(args, "--password", "secret");
        }
        // 探针 / 自测 / 按键回放 / 基准，以及「新建窗口」显式启动的多窗口进程，不参与单实例
        if (!StartupPolicy.UsesSingleInstance(args, Environment.GetEnvironmentVariable(StartupPolicy.MultiInstanceEnvironmentVariable)))
            return Task.FromResult(AwAppBuilder.Create().Run<App>(args));
        return Task.FromResult(RunSingleInstance(args));
    }

    /// <summary>
    /// 正常启动的单实例检查：第一个实例拿到锁并运行主窗口；之后的实例把启动参数转发给主实例（主实例把已有窗口带到前台）后退出。
    /// 转发失败（主实例忙或者管道不通）时弹提示再退出，退出码 1。
    /// </summary>
    static int RunSingleInstance(string[] args)
    {
        SingleInstanceGuard guard;
        try
        {
            guard = SingleInstanceGuard.TryAcquire(StartupPolicy.InstanceAppId, args, _ => RequestActivateMainWindow());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 单实例通道建不起来（例如权限受限）：照常启动，不让程序打不开
            return AwAppBuilder.Create().Run<App>(args);
        }
        if (!guard.IsPrimaryInstance)
        {
            bool forwarded = guard.ForwardedToPrimary;
            guard.Dispose();
            if (!forwarded) ShowAlreadyRunningMessage();
            return forwarded ? 0 : 1;
        }
        try
        {
            return AwAppBuilder.Create().Run<App>(args);
        }
        finally
        {
            guard.Dispose();
        }
    }

    /// <summary>主窗口挂载好了：记下界面线程调度器，并补上启动期间收到的「激活已有窗口」请求（由 MainWindow.OnMount 调用）。</summary>
    internal static void MainWindowMounted(IDispatcher? dispatcher)
    {
        Volatile.Write(ref _uiDispatcher, dispatcher);
        FlushPendingActivation();
    }

    /// <summary>主窗口卸载了：清掉界面线程调度器（由 MainWindow.OnUnmount 调用）。</summary>
    internal static void MainWindowUnmounted() => Volatile.Write(ref _uiDispatcher, null);

    static void RequestActivateMainWindow()
    {
        IDispatcher? dispatcher = Volatile.Read(ref _uiDispatcher);
        if (dispatcher is null)
        {
            lock (ActivationGate) _activationPending = true;
            return;
        }
        if (dispatcher.CheckAccess()) ActivateMainWindow();
        else dispatcher.Post(ActivateMainWindow);
    }

    static void FlushPendingActivation()
    {
        bool pending;
        lock (ActivationGate)
        {
            pending = _activationPending;
            _activationPending = false;
        }
        if (!pending) return;
        IDispatcher? dispatcher = Volatile.Read(ref _uiDispatcher);
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) ActivateMainWindow();
        else dispatcher.Post(ActivateMainWindow);
    }

    static void ActivateMainWindow() => AwAUI.UI.Application.Current?.WindowManager?.MainWindow?.BringToFront();

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static void ShowAlreadyRunningMessage()
    {
        try
        {
            MessageBoxW(IntPtr.Zero, "MyShell 已经在运行，但没能激活已有窗口。请手动切换到已经打开的 MyShell 窗口。", "MyShell", 0x40);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    static int IntArgument(string[] args, string name, int fallback)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out int value) ? value : fallback;
    }

    static string StringArgument(string[] args, string name, string fallback)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }

    /// <summary>--sshtest 端口 工作目录 [--out 结果文件] [--only 名字关键字]：对测试服务端把连接层跑一遍，逐条打印结果；有失败时返回 1。</summary>
    static Task<int> RunSshSelfTest(string[] args)
    {
        string? resultFile = StringArgument(args, "--out", "") is { Length: > 0 } file ? file : null;
        string? only = StringArgument(args, "--only", "") is { Length: > 0 } keyword ? keyword : null;
        return Report(int.Parse(args[1]), Path.GetFullPath(args[2]), only, resultFile);

        static async Task<int> Report(int port, string work, string? only, string? resultFile)
        {
            var results = await Core.Testing.SshSelfTest.RunAsync(port, work, only);
            foreach (var result in results)
                Console.WriteLine($"{(result.Passed ? "通过" : "失败")}  {result.Name}：{result.Detail}");
            if (resultFile is not null) File.WriteAllText(resultFile, Core.Testing.SshSelfTest.ToJson(results));
            int failed = results.Count(r => !r.Passed);
            Console.WriteLine($"共 {results.Count} 项，失败 {failed} 项");
            return failed == 0 && results.Count > 0 ? 0 : 1;
        }
    }
}
