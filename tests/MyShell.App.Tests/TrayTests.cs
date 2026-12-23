using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>系统托盘：创建图标、菜单项与点击回调、创建失败降级，以及什么时候把主窗口藏到托盘。</summary>
public sealed class TrayTests
{
    [Fact]
    public void 创建托盘图标_带显示主窗口和退出菜单_点击和菜单项触发回调()
    {
        var provider = new FakeTrayProvider();
        int shown = 0, exited = 0;
        TrayController? tray = TrayController.TryCreate(provider, () => shown++, () => exited++);

        Assert.NotNull(tray);
        var icon = Assert.IsType<FakeTrayIcon>(tray!.Icon);
        Assert.Equal(1, provider.CreateCount);
        Assert.True(icon.IsVisible);
        Assert.Equal("MyShell", icon.ToolTip);
        Assert.Equal(TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu, icon.ClickBehavior);

        var items = tray.Menu!.Items;
        Assert.Equal(3, items.Count);
        Assert.Equal("显示主窗口", items[0].Text);
        Assert.True(items[1].IsSeparator);
        Assert.Equal("退出", items[2].Text);

        icon.RaiseClick();
        Assert.Equal(1, shown);
        icon.RaiseDoubleClick();
        Assert.Equal(2, shown);
        items[0].RaiseClick();
        Assert.Equal(3, shown);
        items[2].RaiseClick();
        Assert.Equal(1, exited);

        tray.Dispose();
        Assert.True(icon.IsDisposed);
    }

    [Fact]
    public void 平台不支持或创建失败时返回空并释放半成品()
    {
        int shown = 0, exited = 0;
        Assert.Null(TrayController.TryCreate(new FakeTrayProvider(supported: false), () => shown++, () => exited++));
        Assert.Null(TrayController.TryCreate(new ThrowingTrayProvider(), () => shown++, () => exited++));

        // 图标建出来了但设置菜单或挂钩失败：已经建好的图标要释放掉，不能泄漏在托盘里
        var failingIcon = new FailingTrayIcon();
        Assert.Null(TrayController.TryCreate(new FakeTrayProvider(iconFactory: () => failingIcon), () => shown++, () => exited++));
        Assert.True(failingIcon.IsDisposed);
        Assert.Equal(0, shown);
        Assert.Equal(0, exited);
    }

    [Fact]
    public void 托盘隐藏策略_开关默认关_托盘不可用或程序退出时不藏窗口()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.MinimizeToTray);
        Assert.False(defaults.CloseToTray);

        var settings = new AppSettings { MinimizeToTray = true, CloseToTray = true };
        Assert.True(TrayPolicy.HideOnMinimize(settings, trayAvailable: true, WindowState.Minimized));
        Assert.False(TrayPolicy.HideOnMinimize(settings, trayAvailable: false, WindowState.Minimized));
        Assert.False(TrayPolicy.HideOnMinimize(settings, trayAvailable: true, WindowState.Normal));
        Assert.False(TrayPolicy.HideOnMinimize(defaults, trayAvailable: true, WindowState.Minimized));

        Assert.True(TrayPolicy.HideOnClose(settings, trayAvailable: true, WindowCloseReason.UserClosing));
        Assert.False(TrayPolicy.HideOnClose(settings, trayAvailable: false, WindowCloseReason.UserClosing));
        Assert.False(TrayPolicy.HideOnClose(settings, trayAvailable: true, WindowCloseReason.Programmatic));
        Assert.False(TrayPolicy.HideOnClose(defaults, trayAvailable: true, WindowCloseReason.UserClosing));
    }

    [Fact]
    public void 只有连上过的会话意外断开或重连失败才发通知()
    {
        // 连上之后掉线（没开自动重连）、自动重连最终失败：通知
        Assert.True(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connected, ConnectionState.Disconnected, disconnectedByUser: false, everConnected: true));
        Assert.True(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connecting, ConnectionState.Disconnected, disconnectedByUser: false, everConnected: true));
        Assert.True(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Reconnecting, ConnectionState.Disconnected, disconnectedByUser: false, everConnected: true));

        // 用户主动断开、关标签、没连上过、重复的断开状态、还在重连/初次失败：不通知
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connected, ConnectionState.Disconnected, disconnectedByUser: true, everConnected: true));
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connected, ConnectionState.Disconnected, disconnectedByUser: false, everConnected: false));
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Disconnected, ConnectionState.Disconnected, disconnectedByUser: false, everConnected: true));
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connected, ConnectionState.Reconnecting, disconnectedByUser: false, everConnected: true));
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connecting, ConnectionState.Failed, disconnectedByUser: false, everConnected: false));
        Assert.False(WorkspaceStore.ShouldNotifyDisconnect(ConnectionState.Connected, ConnectionState.Connecting, disconnectedByUser: false, everConnected: true));
    }

    sealed class FakeTrayIcon : TrayIcon
    {
        public override Bitmap? Icon { get; set; }
        public override string? ToolTip { get; set; }
        public override NativeMenu? Menu { get; set; }
        public override TrayIconClickBehavior ClickBehavior { get; set; } = TrayIconClickBehavior.PlatformDefault;
        public override bool IsVisible { get; set; } = true;
        public bool IsDisposed { get; private set; }

        public void RaiseClick() => OnClicked();
        public void RaiseDoubleClick() => OnDoubleClicked();
        public override void Dispose() => IsDisposed = true;
    }

    sealed class FailingTrayIcon : TrayIcon
    {
        public override Bitmap? Icon { get; set; }
        public override string? ToolTip { get; set; }
        public override NativeMenu? Menu
        {
            get => null;
            set => throw new InvalidOperationException("设置托盘菜单失败");
        }
        public override bool IsVisible { get; set; } = true;
        public bool IsDisposed { get; private set; }
        public override void Dispose() => IsDisposed = true;
    }

    sealed class FakeTrayProvider : TrayIconProvider
    {
        readonly Func<TrayIcon>? _iconFactory;

        public FakeTrayProvider(bool supported = true, Func<TrayIcon>? iconFactory = null)
        {
            IsSupported = supported;
            _iconFactory = iconFactory;
        }

        public override bool IsSupported { get; }
        public int CreateCount { get; private set; }

        public override TrayIcon Create()
        {
            CreateCount++;
            return _iconFactory?.Invoke() ?? new FakeTrayIcon();
        }
    }

    sealed class ThrowingTrayProvider : TrayIconProvider
    {
        public override TrayIcon Create() => throw new InvalidOperationException("没有托盘");
    }
}