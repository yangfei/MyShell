using AwAUI.Platform;
using AwAUI.UI;
using MyShell.Core.Config;

namespace MyShell.App.Shell;

/// <summary>
/// 系统托盘图标：创建图标，挂上「显示主窗口」「退出」菜单，并接住点击/双击显示主窗口。
/// 平台没有托盘或者创建失败时返回空，主窗口照常工作（也不会把窗口藏进托盘里找不回来）。
/// </summary>
public sealed class TrayController : IDisposable
{
    TrayController(TrayIcon icon) => Icon = icon;

    /// <summary>底层托盘图标（测试与探针用来查看菜单、模拟点击）。</summary>
    public TrayIcon Icon { get; }

    /// <summary>托盘菜单：显示主窗口、分隔线、退出。</summary>
    public NativeMenu? Menu => Icon.Menu;

    public bool IsVisible
    {
        get => Icon.IsVisible;
        set => Icon.IsVisible = value;
    }

    /// <summary>创建一个托盘图标；平台不支持、创建失败或挂钩失败时把已经建好的图标释放掉并返回空。</summary>
    public static TrayController? TryCreate(PlatformServices platform, Action showMainWindow, Action exit)
        => TryCreate(platform.Tray, showMainWindow, exit);

    /// <summary>同上，直接给定托盘提供者（单元测试用替身）。</summary>
    public static TrayController? TryCreate(TrayIconProvider provider, Action showMainWindow, Action exit)
    {
        TrayIcon? icon = null;
        try
        {
            if (!provider.IsSupported) return null;
            icon = provider.Create();
            var menu = new NativeMenu();
            menu.Items.Add(new NativeMenuItem("显示主窗口", showMainWindow));
            menu.Items.Add(NativeMenuItem.Separator());
            menu.Items.Add(new NativeMenuItem("退出", exit));
            icon.Menu = menu;
            icon.ToolTip = "MyShell";
            icon.ClickBehavior = TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu;
            icon.Clicked += showMainWindow;
            icon.DoubleClicked += showMainWindow;
            return new TrayController(icon);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 托盘是锦上添花：建不起来就当没有托盘，不能影响主窗口
            try { icon?.Dispose(); }
            catch (Exception disposeError) when (disposeError is not OutOfMemoryException) { }
            return null;
        }
    }

    public void Dispose()
    {
        try { Icon.Dispose(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}

/// <summary>主窗口什么时候该藏到托盘：开关打开、托盘确实可用，并且是用户自己的最小化或关闭操作。</summary>
public static class TrayPolicy
{
    public static bool HideOnMinimize(AppSettings settings, bool trayAvailable, WindowState state) =>
        settings.MinimizeToTray && trayAvailable && state == WindowState.Minimized;

    /// <summary>只有用户点窗口的关闭按钮（不是程序自己退出、也不是托盘菜单的「退出」）才藏起来。</summary>
    public static bool HideOnClose(AppSettings settings, bool trayAvailable, WindowCloseReason reason) =>
        settings.CloseToTray && trayAvailable && reason == WindowCloseReason.UserClosing;
}