using AwAUI.UI;
using MyShell.Core.Files;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>权限对话框：显示并编辑远端文件 / 目录的 POSIX 权限（八进制文字加 9 个读 / 写 / 执行复选框）。</summary>
public sealed class PermissionsDialog : DialogRequest<int?>
{
    /// <summary>要改权限的文件或目录的完整路径。</summary>
    public required string Path { get; init; }

    /// <summary>现在的权限位（POSIX，例如 0o755）。</summary>
    public required int Mode { get; init; }

    public PermissionsDialog() => Title = "权限";

    protected override int? CancelledResult => null;
}

/// <summary>权限对话框的表单：路径、八进制权限输入框、所有者 / 组 / 其他三组读 / 写 / 执行复选框。</summary>
public sealed partial class PermissionsForm : Component
{
    public PermissionsForm() { }

    public PermissionsForm(PermissionsDialog dialog)
    {
        Dialog = dialog;
        _mode = dialog.Mode & 0xFFF;
        _octal = UnixMode.Format(_mode);
    }

    public PermissionsDialog Dialog { get; set; } = null!;

    [State] private int _mode;
    [State] private string _octal = "";
    [State] private string? _error;

    protected override Node Build()
    {
        var root = new Div { Class = "sh-dialog-body sh-permissions" };
        root.Children.Add(new Div
        {
            Class = "sh-dialog-text",
            Children = { new Text("要修改权限的路径：" + Dialog.Path) },
        });

        var octalRow = new Div { Class = "sh-dialog-row" };
        octalRow.Children.Add(new Div { Class = "sh-dialog-label", Children = { new Text("八进制权限(O):") } });
        octalRow.Children.Add(new TextBoxCtl
        {
            Class = "sh-permissions-octal",
            AriaLabel = "八进制权限",
            Text = Octal,
            Watermark = "例如 0755",
            TextChanged = value =>
            {
                Octal = value;
                if (UnixMode.TryParse(value, out int parsed))
                {
                    Mode = parsed;
                    Error = null;
                }
                else
                {
                    Error = "八进制权限要写成 0 到 7777 之间的 3~4 位八进制数字，例如 0755";
                }
            },
        });
        root.Children.Add(octalRow);
        if (Error is { Length: > 0 } error)
            root.Children.Add(new Div { Class = "sh-dialog-warn", Children = { new Text(error) } });

        var grid = new Div { Class = "sh-permissions-grid" };
        grid.Children.Add(new Div { Class = "sh-permissions-head" });
        foreach (string group in new[] { "所有者", "组", "其他" })
            grid.Children.Add(new Div { Class = "sh-permissions-head", Children = { new Text(group) } });
        string[] actions = ["读", "写", "执行"];
        for (int action = 0; action < actions.Length; action++)
        {
            grid.Children.Add(new Div { Class = "sh-permissions-head", Children = { new Text(actions[action]) } });
            for (int group = 0; group < 3; group++)
            {
                int bit = 1 << (8 - group * 3 - action);
                grid.Children.Add(new Div
                {
                    Class = "sh-permissions-cell",
                    Children =
                    {
                        new CheckBoxCtl
                        {
                            IsChecked = (Mode & bit) != 0,
                            IsCheckedChanged = value => SetBit(bit, value == true),
                            Children = [new Text("")],
                        },
                    },
                });
            }
        }
        root.Children.Add(grid);
        root.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("当前权限：" + UnixMode.Format(Mode)) } });
        root.Children.Add(DialogLayer.Buttons(
            ("确定", Submit, true),
            ("取消", () => Dialog.Cancel(), false)));
        return root;
    }

    void SetBit(int bit, bool on)
    {
        Mode = on ? Mode | bit : Mode & ~bit;
        Octal = UnixMode.Format(Mode);
        Error = null;
    }

    void Submit()
    {
        if (!UnixMode.TryParse(Octal, out int mode))
        {
            Error = "八进制权限要写成 0 到 7777 之间的 3~4 位八进制数字，例如 0755";
            return;
        }
        Dialog.Submit(mode);
    }
}