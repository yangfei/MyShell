using AwAUI.Controls;
using AwAUI.UI;

namespace MyShell.App.Dialogs;

/// <summary>启动时输入主密码解锁：取消或关闭则退出程序，输错可以重试（最多 3 次）。</summary>
public sealed class MasterUnlockDialog : DialogRequest<string?>
{
    public MasterUnlockDialog()
    {
        Title = "输入主密码";
        Description = "这个程序设置了主密码。请输入主密码解锁会话里保存的凭据；取消或关闭对话框会退出程序。";
    }

    /// <summary>还可以试几次。</summary>
    public int AttemptsLeft { get; init; } = 3;

    /// <summary>上一次输错时的提示。</summary>
    public string? Error { get; init; }

    protected override string? CancelledResult => null;
}

/// <summary>输入主密码的表单：密码框、解锁按钮、退出按钮。</summary>
public sealed partial class MasterUnlockForm : Component
{
    readonly MasterUnlockDialog _dialog;
    string _password = "";

    public MasterUnlockForm() => _dialog = null!;

    public MasterUnlockForm(MasterUnlockDialog dialog) => _dialog = dialog;

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children =
        {
            _dialog.Error is { Length: > 0 } error
                ? new Div { Class = "sh-dialog-warn", Children = { new Text($"{error}（还可以试 {_dialog.AttemptsLeft} 次）") } }
                : new Div { Class = "sh-dialog-text", Children = { new Text($"请输入主密码（最多可以试 {_dialog.AttemptsLeft} 次）。") } },
            DialogLayer.Field("主密码(M):", new TextBox
            {
                IsPassword = true,
                TextChanged = value => _password = value,
                OnSubmit = _ => Submit(),
            }),
            DialogLayer.Buttons(("解锁", Submit, true), ("退出", Cancel, false)),
        },
    };

    void Submit()
    {
        if (_password.Length == 0) return;
        _dialog.Submit(_password);
    }

    void Cancel() => _dialog.Cancel();
}