using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>「隧道」对话框：查看、添加、停止当前标签的临时端口转发。</summary>
public sealed class TunnelsDialog : DialogRequest<bool>
{
    public TunnelsDialog(WorkspaceTab tab)
    {
        Tab = tab;
        Title = "隧道 - " + (tab.SessionName.Value.Length > 0 ? tab.SessionName.Value : tab.Entry.Name);
        Description = "管理当前标签的临时端口转发；关闭对话框不会停止已经添加的转发。";
    }

    public WorkspaceTab Tab { get; }

    protected override bool CancelledResult => false;
}

/// <summary>「隧道」表单：上面列出当前标签的转发（每行可停止），下面是添加临时端口转发。</summary>
public sealed partial class TunnelsForm : Component
{
    public TunnelsForm() { }

    public TunnelsForm(TunnelsDialog dialog) => Dialog = dialog;

    public TunnelsDialog Dialog { get; set; } = null!;

    readonly TunnelDraft _draft = new();
    [State] private int _revision;
    [State] private string? _error;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;
        _ = workspace.TunnelsVersion.Value;
        _ = workspace.Tabs.Value;
        var tab = Dialog.Tab;

        var root = new Div { Class = "sh-dialog-body sh-tunnels" };
        root.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("当前标签的端口转发") } });
        var list = new Div { Class = "sh-tunnel-list" };
        if (tab.Connection is ITunnelHost host)
        {
            var tunnels = host.Tunnels;
            if (tunnels.Count == 0) list.Children.Add(new Div { Class = "sh-tunnel-empty", Children = { new Text("还没有端口转发。") } });
            foreach (ActiveTunnel tunnel in tunnels)
            {
                var current = tunnel;
                var row = new Div { Class = Cx("sh-tunnel-row", ("is-error", current.Error is not null)) };
                row.Children.Add(new Div { Class = "sh-tunnel-row-head", Children = { new Text(current.KindName + " 转发") } });
                row.Children.Add(new Div { Class = "sh-tunnel-row-addr", Children = { new Text($"{current.ListenAddress} → {current.TargetAddress}") } });
                row.Children.Add(new Div { Class = "sh-tunnel-row-status", Children = { new Text(current.Status) } });
                row.Children.Add(new ButtonCtl
                {
                    Key = "stop:" + current.Id,
                    Class = "sh-tunnel-stop",
                    Children = [new Text(current.Error is null ? "停止" : "移除")],
                    OnClick = _ =>
                    {
                        workspace.StopTunnel(Dialog.Tab, current.Id);
                        Revision = Revision + 1;
                    },
                });
                list.Children.Add(row);
            }
        }
        else
        {
            list.Children.Add(new Div { Class = "sh-tunnel-empty", Children = { new Text("当前标签不是安全外壳协议连接，不能管理端口转发。") } });
        }
        root.Children.Add(list);

        root.Children.Add(new Div { Style = "height: 1px; background: #d7d7d7;" });
        root.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("添加临时端口转发") } });
        root.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text(TunnelEditor.Hint) } });
        root.Children.Add(TunnelEditor.Build(_draft, () => Revision = Revision + 1));
        root.Children.Add(new Div
        {
            Class = "sh-dialog-row",
            Children = { new ButtonCtl { Children = [new Text("添加(A)")], IsAccent = true, OnClick = _ => Add(workspace) } },
        });
        if (Error is { Length: > 0 } error)
            root.Children.Add(new Div { Class = "sh-props-caption", Style = "color: #b10e1e;", Children = { new Text(error) } });
        var footer = new Div { Class = "sh-dialog-buttons" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("关闭")], IsAccent = true, OnClick = _ => Dialog.Submit(true) });
        root.Children.Add(footer);
        return root;
    }

    void Add(WorkspaceStore workspace)
    {
        TunnelRule rule = _draft.ToRule();
        if (rule.Validate() is { } problem)
        {
            Error = problem;
            Revision = Revision + 1;
            return;
        }
        try
        {
            workspace.AddTunnel(Dialog.Tab, rule);
            Error = null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Error = "添加失败：" + error.Message;
        }
        Revision = Revision + 1;
    }
}