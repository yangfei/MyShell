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
    }

    public WorkspaceStore Workspace { get; }

    protected override Node CreateMainView() => new MainWindow { Workspace = Workspace };

    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "MyShell";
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
