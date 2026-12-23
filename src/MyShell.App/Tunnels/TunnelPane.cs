using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Tunnels;

/// <summary>
/// 隧道窗格：列出所有标签上正在跟踪的端口转发（会话名、类型、监听地址、目标地址、状态），每行可以停止。
/// 查看菜单里的「隧道窗格」开关控制它显不显示；顶部的「+」打开当前标签的「隧道」对话框。
/// </summary>
public sealed partial class TunnelPane : Component
{
    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = workspace.TunnelsVersion.Value;
        var tabs = workspace.Tabs.Value;

        var panel = new Div { Class = "sh-tunnel-pane" };
        var head = new Div { Class = "sh-panel-head" };
        head.Children.Add(new Div { Class = "sh-panel-title", Children = { new Text("隧道") } });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Plus, Tip = "管理端口转发…", Run = () => workspace.RunCommand(ShellCommands.OpenTunnels) });
        head.Children.Add(new ToolButton { Icon = ShellIcons.Close, Tip = "关闭隧道窗格", Run = () => workspace.TunnelPaneOpen.Value = false });
        panel.Children.Add(head);

        var list = new Div { Class = "sh-tunnel-list" };
        int count = 0;
        foreach (WorkspaceTab tab in tabs)
        {
            if (tab.Connection is not ITunnelHost host) continue;
            foreach (ActiveTunnel tunnel in host.Tunnels)
            {
                count++;
                WorkspaceTab tabRef = tab;
                ActiveTunnel tunnelRef = tunnel;
                string sessionName = tab.SessionName.Value.Length > 0 ? tab.SessionName.Value : tab.Entry.Name;
                var row = new Div { Class = Cx("sh-tunnel-row", ("is-error", tunnel.Error is not null)) };
                row.Children.Add(new Div { Class = "sh-tunnel-row-head", Children = { new Text($"{sessionName} · {tunnel.KindName} 转发") } });
                row.Children.Add(new Div { Class = "sh-tunnel-row-addr", Children = { new Text($"{tunnel.ListenAddress} → {tunnel.TargetAddress}") } });
                row.Children.Add(new Div { Class = "sh-tunnel-row-status", Children = { new Text(tunnel.Status) } });
                row.Children.Add(new ButtonCtl
                {
                    Key = "stop:" + tunnel.Id,
                    Class = "sh-tunnel-stop",
                    Children = [new Text(tunnel.Error is null ? "停止" : "移除")],
                    OnClick = _ => workspace.StopTunnel(tabRef, tunnelRef.Id),
                });
                list.Children.Add(row);
            }
        }
        if (count == 0) list.Children.Add(new Div { Class = "sh-tunnel-empty", Children = { new Text("没有正在进行的端口转发。") } });
        panel.Children.Add(list);
        return panel;
    }
}