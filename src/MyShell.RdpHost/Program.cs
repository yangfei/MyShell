using System.Windows.Forms;
using MyShell.Core.Sessions;

namespace MyShell.RdpHost;

/// <summary>
/// 远程桌面宿主程序入口：解析命令行参数，打开承载远程桌面 ActiveX 控件的窗口。
/// 带 --embed 主窗口句柄 时这个窗口是挂在主窗口下面的子窗口（显示在 RDP 标签的内容区里），否则是独立窗口。
/// 参数不对、找不到控件、连接失败时给出提示后退出（返回非零退出码），主程序据此更新 RDP 标签的状态。
/// </summary>
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!RdpHostArguments.TryParse(args, out RdpHostOptions options, out string error,
                Environment.GetEnvironmentVariable(RdpHostOptions.PasswordEnvironmentVariable)))
        {
            ShowError(error + "\n\n用法：MyShell.RdpHost.exe --server 主机 [--port 3389] [--user 用户名] [--password 密码]"
                + " [--title 标题] [--width 1280] [--height 800] [--embed 主窗口句柄] [--status 状态文件]\n"
                + "建议用环境变量 MYSHELL_RDP_PASSWORD 传密码：命令行参数别的进程也能看到。");
            return 2;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new RdpForm(options);
        Application.Run(form);
        return form.ExitCode;
    }

    /// <summary>弹一个错误提示框（窗口还没起来或者起来之前用）。</summary>
    internal static void ShowError(string message)
    {
        try { MessageBox.Show(message, "MyShell 远程桌面", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}