using System.Text;
using AwAUI.Desktop;

namespace MyShell.App;

public static class Program
{
    /// <summary>带 <c>--keytest 路径</c> 启动时，主窗口打开后回放这份按键脚本然后退出（测试快捷键表与终端按键用）。</summary>
    public static string? KeyTestScript { get; private set; }

    /// <summary>带 <c>--uiprobe 目录</c> 启动时，主窗口打开后跑界面探针并把截图与结果放进这个目录，然后退出。</summary>
    public static string? UiProbeOutput { get; private set; }

    /// <summary>界面探针连的测试服务端（本机的测试服务端）。</summary>
    public static int ProbePort { get; private set; }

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
            ProbePort = IntArgument(args, "--port", 0);
            ProbePassword = StringArgument(args, "--password", "secret");
        }
        return Task.FromResult(AwAppBuilder.Create().Run<App>(args));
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
