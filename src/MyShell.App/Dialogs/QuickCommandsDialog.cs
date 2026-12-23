using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.App.Terminals;
using MyShell.Core.Config;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>编辑快速命令对话框：改 12 个位置（Ctrl+F1..F12）的名称、发送文字、是否回车、是否启用；确定时保存。</summary>
public sealed class QuickCommandsDialog : DialogRequest<bool>
{
    public QuickCommandsDialog(IReadOnlyList<QuickCommand> current)
    {
        Title = "编辑快速命令";
        Edited = QuickCommandStore.Normalize(current);
    }

    /// <summary>正在编辑的 12 项副本。</summary>
    public List<QuickCommand> Edited { get; }

    protected override bool CancelledResult => false;
}

/// <summary>快速命令的表单：左边是 12 个位置，右边编辑选中位置的内容。</summary>
public sealed partial class QuickCommandsForm : Component
{
    public QuickCommandsForm() { }

    public QuickCommandsForm(QuickCommandsDialog dialog) => Dialog = dialog;

    public QuickCommandsDialog Dialog { get; set; } = null!;

    [State] private int _selected;
    [State] private int _revision;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;

        var root = new Div { Class = "sh-schemes sh-quickcommands" };
        int selected = Math.Clamp(Selected, 0, QuickCommandStore.SlotCount - 1);

        // 左边：12 个位置
        var left = new Div { Class = "sh-scheme-left" };
        var list = new Div { Class = "sh-scheme-list sh-quick-list" };
        for (int i = 0; i < QuickCommandStore.SlotCount; i++)
        {
            int index = i;
            var command = Dialog.Edited[index];
            list.Children.Add(new Div
            {
                Key = index,
                Class = Cx("sh-scheme-item", ("is-active", index == selected)),
                OnClick = _ => Selected = index,
                Children = { new Text(QuickCommandBar.LabelOf(command, index + 1)) },
            });
        }
        left.Children.Add(list);
        root.Children.Add(left);

        // 右边：选中位置的内容
        var main = new Div { Class = "sh-scheme-main" };
        var editing = Dialog.Edited[selected];
        main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text($"{selected + 1} 号快速命令（Ctrl+F{selected + 1}）") } });
        main.Children.Add(DialogLayer.Field("名称(N):", new TextBoxCtl
        {
            Key = "name:" + selected,
            DefaultText = editing.Name,
            Watermark = "显示在按钮上的名字（可以不填）",
            TextChanged = value =>
            {
                editing.Name = value;
                Revision = Revision + 1;
            },
        }));
        main.Children.Add(DialogLayer.Field("发送文字(T):", new TextBoxCtl
        {
            Key = "text:" + selected,
            DefaultText = editing.Text,
            Watermark = "点击按钮或按快捷键时发给当前会话的文字",
            TextChanged = value => editing.Text = value,
        }));
        var checks = new Div { Class = "sh-rule-checks" };
        checks.Children.Add(new CheckBoxCtl
        {
            Key = "enter:" + selected,
            DefaultIsChecked = editing.SendEnter,
            IsCheckedChanged = changed => editing.SendEnter = changed == true,
            Children = [new Text("发送后回车(E)")],
        });
        checks.Children.Add(new CheckBoxCtl
        {
            Key = "enabled:" + selected,
            DefaultIsChecked = editing.Enabled,
            IsCheckedChanged = changed => editing.Enabled = changed == true,
            Children = [new Text("启用(N)")],
        });
        main.Children.Add(checks);

        var footer = new Div { Class = "sh-dialog-buttons" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("确定")], IsAccent = true, OnClick = _ => Save(workspace) });
        footer.Children.Add(new ButtonCtl { Children = [new Text("取消")], OnClick = _ => Dialog.Cancel() });
        main.Children.Add(footer);
        root.Children.Add(main);
        return root;
    }

    void Save(WorkspaceStore workspace)
    {
        try
        {
            workspace.SaveQuickCommands(Dialog.Edited);
            workspace.ShowNotice("快速命令已保存");
            Dialog.Submit(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workspace.ShowNotice("快速命令没有保存上：" + error.Message, isError: true);
        }
    }
}