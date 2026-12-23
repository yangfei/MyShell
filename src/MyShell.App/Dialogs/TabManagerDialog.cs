using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>标签管理器对话框：列出所有打开的标签（标题、会话名、状态、是否当前），可以切换过去或关掉。</summary>
public sealed class TabManagerDialog : DialogRequest<bool>
{
    public TabManagerDialog()
    {
        Title = "标签管理器";
        Description = "查看所有打开的标签，可以切换过去，或者把标签关掉。";
    }

    protected override bool CancelledResult => false;
}

/// <summary>标签管理器的表单：每行一个标签，带「切换」和「关闭标签」按钮。</summary>
public sealed partial class TabManagerForm : Component
{
    public TabManagerForm() { }

    public TabManagerForm(TabManagerDialog dialog) => Dialog = dialog;

    public TabManagerDialog Dialog { get; set; } = null!;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var tabs = workspace.Tabs.Value;
        int active = workspace.ActiveIndex.Value;
        var root = new Div { Class = "sh-dialog-body sh-tabmanager" };
        var list = new Div { Class = "sh-tabmanager-list" };
        if (tabs.Count == 0) list.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("没有打开的标签。") } });
        for (int i = 0; i < tabs.Count; i++)
        {
            WorkspaceTab tab = tabs[i];
            bool isActive = i == active;
            string stateText = StateName(tab);
            var row = new Div { Key = tab.Id, Class = Cx("sh-tabmanager-row", ("is-active", isActive)) };
            row.Children.Add(new Div { Class = "sh-tabmanager-title", Children = { new Text(tab.Title.Value) } });
            row.Children.Add(new Div { Class = "sh-tabmanager-name", Children = { new Text(tab.SessionName.Value) } });
            row.Children.Add(new Div { Class = "sh-tabmanager-state", Children = { new Text((isActive ? "当前 · " : "") + stateText) } });
            row.Children.Add(new ButtonCtl
            {
                Key = "switch:" + tab.Id,
                Class = "sh-tabmanager-action",
                Children = [new Text("切换")],
                OnClick = _ =>
                {
                    workspace.Activate(tab.Id);
                    Dialog.Submit(true);
                },
            });
            row.Children.Add(new ButtonCtl
            {
                Key = "close:" + tab.Id,
                Class = "sh-tabmanager-action",
                Children = [new Text("关闭标签")],
                OnClick = _ => workspace.CloseTab(tab.Id),
            });
            list.Children.Add(row);
        }
        root.Children.Add(list);
        var footer = new Div { Class = "sh-dialog-buttons" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("关闭")], IsAccent = true, OnClick = _ => Dialog.Submit(true) });
        root.Children.Add(footer);
        return root;
    }

    static string StateName(WorkspaceTab tab) => tab.State.Value switch
    {
        ConnectionState.Connected => "已连接",
        ConnectionState.Connecting => "正在连接",
        ConnectionState.Reconnecting => "正在重连",
        ConnectionState.Failed => "连接失败",
        ConnectionState.Disconnected => "已断开",
        _ => "空闲",
    };
}