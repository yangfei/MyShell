using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using AppPaths = MyShell.Core.Config.AppPaths;

namespace MyShell.App;

/// <summary>
/// 应用对象：持有工作区（会话库、设置），决定主窗口里放什么、窗口多大、上次在什么位置。
/// </summary>
public sealed class App : Application
{
    public App()
    {
        // 界面探针用自己的一份临时数据目录，不碰真实的会话库和设置
        Workspace = new WorkspaceStore(Program.UiProbeOutput is { } probe
            ? new AppPaths(Path.Combine(probe, "data", "Documents"), Path.Combine(probe, "data", "Local"))
            : AppPaths.Default);
        // 界面探针和按键测试只核对 RDP 标签的样子，不去真的启动远程桌面宿主
        Workspace.RdpAutoConnect = Program.UiProbeOutput is null && Program.KeyTestScript is null;
    }

    public WorkspaceStore Workspace { get; }

    protected override Node CreateMainView() => new MainWindow { Workspace = Workspace };

    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "MyShell";
        // 窗口图标：框架用它给任务栏和标题栏各做一个图标；主窗口挂上以后再按显示缩放换成尺寸正好的那一个（见 MainWindow.OnMount）
        if (AppIcons.Decode(64) is { } icon) options.Icon = icon;
        options.MinWidth = 640;
        options.MinHeight = 400;
        var layout = Workspace.Layout;
        if (layout.Width >= 640 && layout.Height >= 400) options.Size = new Size(layout.Width, layout.Height);
        if (layout.Maximized) options.State = WindowState.Maximized;
        else if (layout.Left is { } left && layout.Top is { } top)
        {
            options.Position = new Point(left, top);
            options.StartupLocation = WindowStartupLocation.Manual;
        }
        else options.StartupLocation = WindowStartupLocation.CenterScreen;
    }
}
