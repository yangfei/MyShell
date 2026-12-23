using AwAUI;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Terminals;

/// <summary>
/// 远程桌面（RDP）标签的内容。远程桌面画面来自另一个进程里的子窗口，盖在这个组件留出的那块位置上（见 <see cref="RdpTabState"/>）：
/// 画面不在这里画，这里只负责量出那块位置，并在没连上的时候显示状态卡片（连接中、已断开、失败）和按钮。
/// 连上以后整个内容区都是远程桌面；切到别的标签时这个组件被收掉，子窗口跟着藏起来，连接不断。
/// </summary>
public sealed partial class RdpTab : Component
{
    public WorkspaceTab Tab { get; set; } = null!;

    /// <summary>留给远程桌面画面的那块位置。</summary>
    readonly Ref<Element> _surface = new();
    RdpView? _view;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tab = Tab;
        var entry = tab.Entry;
        var rdp = tab.RdpState;
        _ = rdp?.Revision.Value;
        var state = tab.State.Value;
        string? message = tab.Message.Value;
        string target = HostName(entry);
        // 嵌在标签里而且连上了：画面盖满内容区，不再画卡片
        bool live = rdp?.IsEmbedded == true && state == ConnectionState.Connected;
        bool canEmbed = workspace.MainWindowHandle != IntPtr.Zero;

        var root = new Div { Class = "sh-rdp" };
        root.Children.Add(new Div { Class = "sh-rdp-surface", Ref = _surface });

        if (!live)
        {
            string title = string.IsNullOrWhiteSpace(entry.Name) ? target : entry.Name;
            var card = new Div { Class = "sh-rdp-card" };
            card.Children.Add(new Icon(ShellIcons.Desktop) { Size = "42px", Class = "sh-rdp-icon" });
            card.Children.Add(new Div { Class = "sh-rdp-title", Children = { new Text(title) } });
            card.Children.Add(new Div { Class = "sh-rdp-target", Children = { new Text($"{target}（RDP，端口 {entry.Port}，用户 {(string.IsNullOrWhiteSpace(entry.UserName) ? "未指定" : entry.UserName)}）") } });

            bool failed = state == ConnectionState.Failed;
            bool dropped = state == ConnectionState.Disconnected && !tab.DisconnectedByUser;
            card.Children.Add(new Div
            {
                Class = "sh-rdp-status" + (failed || dropped ? " is-error" : ""),
                Children = { new Text(StatusOf(tab, state, message, canEmbed)) },
            });

            var actions = new Div { Class = "sh-rdp-actions" };
            if (state == ConnectionState.Connecting)
            {
                actions.Children.Add(new ButtonCtl
                {
                    Class = "sh-rdp-cancel",
                    Children = [new Text("取消")],
                    OnClick = _ => workspace.Disconnect(tab),
                });
            }
            else if (state == ConnectionState.Connected && !canEmbed)
            {
                // 拿不到主窗口句柄时远程桌面开在独立窗口里：这里给一个断开按钮
                actions.Children.Add(new ButtonCtl
                {
                    Class = "sh-rdp-cancel",
                    Children = [new Text("断开连接")],
                    OnClick = _ => workspace.Disconnect(tab),
                });
            }
            else
            {
                actions.Children.Add(new ButtonCtl
                {
                    Class = "sh-rdp-open",
                    IsAccent = true,
                    Children = [new Text(state == ConnectionState.Idle ? "连接" : "重新连接")],
                    OnClick = _ => workspace.OpenRdpWindow(tab),
                });
            }
            actions.Children.Add(new ButtonCtl
            {
                Class = "sh-rdp-close",
                Children = [new Text("关闭")],
                OnClick = _ => workspace.CloseTab(tab.Id),
            });
            card.Children.Add(actions);
            if (failed)
            {
                card.Children.Add(new Div
                {
                    Class = "sh-rdp-note",
                    Children = { new Text("请检查主机、端口、用户名和密码，并确认远程服务器允许这个用户远程桌面登录。") },
                });
            }
            else if (state == ConnectionState.Connected && !canEmbed)
            {
                card.Children.Add(new Div
                {
                    Class = "sh-rdp-note",
                    Children = { new Text("远程桌面在独立的 MyShell.RdpHost 窗口中打开。" ) },
                });
            }
            root.Children.Add(card);
        }

        // 第一次排完版把这块位置交给 RDP 状态：由它启动宿主、跟着窗口大小同步子窗口的位置；收掉时交还
        UseEffect(() =>
        {
            Root?.RequestAfterLayout(() => Attach(workspace, rdp));
            return () =>
            {
                if (_view is { } view) rdp?.DetachView(view);
                if (Root is { } root) root.LayoutCompleted -= OnLayoutCompleted;
            };
        }, rdp);
        return root;
    }

    /// <summary>把占位元素的位置交给 <see cref="RdpTabState"/>，并且以后每排完一次版就让它马上对一次位置（拖动窗口时跟手）。</summary>
    void Attach(WorkspaceStore workspace, RdpTabState? rdp)
    {
        if (rdp is null || Root is not { } root) return;
        _view ??= new RdpView
        {
            Bounds = () => _surface.Current?.BoundingRect,
            // 一个逻辑像素对应的屏幕像素：主窗口的客户区是按这个倍数画的
            Scale = () => root.Host is { EffectiveRenderScale: > 0 and var scale } ? scale : 1.0,
            Covered = () => RdpOverlay.IsCovered(root, workspace),
        };
        rdp.AttachView(_view);
        root.LayoutCompleted -= OnLayoutCompleted;
        root.LayoutCompleted += OnLayoutCompleted;
    }

    void OnLayoutCompleted(UIRoot root) => Tab.RdpState?.SyncNow();

    static string HostName(SessionEntry entry)
    {
        string host = string.IsNullOrWhiteSpace(entry.Host) ? "（未填写主机）" : entry.Host.Trim();
        return entry.Port == 3389 ? host : host + ":" + entry.Port;
    }

    /// <summary>把状态与最近一次说明变成给人看的一句话。</summary>
    static string StatusOf(WorkspaceTab tab, ConnectionState state, string? message, bool canEmbed) => state switch
    {
        ConnectionState.Idle => message ?? "还没有连接远程桌面。点「连接」开始。",
        ConnectionState.Connecting => message ?? "正在连接远程桌面…",
        ConnectionState.Connected => message ?? (canEmbed ? "远程桌面已连接。" : "远程桌面窗口已打开。"),
        ConnectionState.Disconnected when tab.DisconnectedByUser => message ?? "远程桌面已断开。",
        ConnectionState.Disconnected => message ?? "远程桌面连接已断开。",
        ConnectionState.Failed => message ?? "远程桌面连接失败。",
        _ => message ?? "",
    };
}

/// <summary>窗口里有没有东西盖在标签内容上面。对话框、右键菜单、菜单栏的下拉和各种弹出层都是主窗口自己画的，
/// 盖不住另一个进程的远程桌面子窗口，所以有这些东西打开时远程桌面要先藏起来。</summary>
public static class RdpOverlay
{
    public static bool IsCovered(UIRoot root, WorkspaceStore workspace)
    {
        if (workspace.Dialogs.Current.Peek() is not null || workspace.ContextMenu.Peek() is not null || workspace.ToolPopup.Peek() is not null) return true;
        IReadOnlyList<Element> layers = root.Overlay.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (!ContainsTooltip(layers[i])) return true;
        return false;
    }

    /// <summary>工具提示盖不住也无所谓：不为它藏远程桌面，否则鼠标划过工具栏时画面会闪。</summary>
    static bool ContainsTooltip(Element layer)
    {
        if (layer.HasClass("aw-tooltip")) return true;
        IReadOnlyList<Element> children = layer.ElementChildren;
        for (int i = 0; i < children.Count; i++)
            if (ContainsTooltip(children[i])) return true;
        return false;
    }
}
