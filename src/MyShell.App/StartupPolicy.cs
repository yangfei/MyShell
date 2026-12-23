namespace MyShell.App;

/// <summary>
/// 启动模式判断：正常启动参与单实例检查（第二个实例激活已有窗口后退出）；
/// 探针、自测、基准测试、按键回放这些自动运行模式，以及「窗口 → 新建窗口」显式启动的多窗口进程，
/// 都不抢单实例锁——有正常实例在跑的时候它们也必须能运行。
/// </summary>
public static class StartupPolicy
{
    /// <summary>单实例通道标识（互斥量与命名管道都用它，改了就变成另一套单实例）。</summary>
    public const string InstanceAppId = "com.myshell.app";

    /// <summary>「新建窗口」启动新进程时设置这个环境变量为 <c>1</c>，允许它作为第二个窗口运行。</summary>
    public const string MultiInstanceEnvironmentVariable = "MYSHELL_ALLOW_MULTI_INSTANCE";

    /// <summary>是不是探针 / 自测 / 基准测试 / 按键回放这类自动运行模式（这些模式不受单实例限制）。</summary>
    public static bool IsAutomationMode(IReadOnlyList<string> args)
    {
        if (args is null || args.Count == 0) return false;
        if (args[0] == "--bench") return true;
        // 与 Main 里的判断保持一致：--sshtest 要带端口和工作目录两个参数才算自测
        if (args[0] == "--sshtest" && args.Count >= 3) return true;
        return args.Contains("--keytest") || args.Contains("--uiprobe");
    }

    /// <summary>这次启动要不要走单实例检查：正常启动要；自动运行模式和「新建窗口」显式多实例不要。</summary>
    public static bool UsesSingleInstance(IReadOnlyList<string> args, string? multiInstanceEnvironment)
    {
        if (IsAutomationMode(args)) return false;
        return multiInstanceEnvironment != "1";
    }
}