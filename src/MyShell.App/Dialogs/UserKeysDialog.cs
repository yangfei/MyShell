using System.Security.Cryptography;
using System.Text;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>用户密钥管理器（工具 → 用户密钥）：查看、导入、生成、复制/保存公钥、删除密钥目录里的私钥。</summary>
public sealed class UserKeysDialog : DialogRequest<bool>
{
    public UserKeysDialog() => Title = "用户密钥";

    protected override bool CancelledResult => false;
}

/// <summary>用户密钥的表单：上面列出密钥，下面是选中密钥的详情和操作按钮。</summary>
public sealed partial class UserKeysForm : Component
{
    public UserKeysForm() { }

    public UserKeysForm(UserKeysDialog dialog) => Dialog = dialog;

    public UserKeysDialog Dialog { get; set; } = null!;

    [State] private string _selectedFile = "";
    [State] private int _revision;
    [State] private string? _pendingDelete;
    [State] private string? _message;
    [State] private bool _messageError;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;
        var keys = workspace.UserKeys.List();
        var selected = keys.FirstOrDefault(key => key.FileName == SelectedFile) ?? keys.FirstOrDefault();

        var root = new Div { Class = "sh-keymanager" };
        root.Children.Add(new Div
        {
            Class = "sh-props-caption",
            Children = { new Text($"密钥目录：{workspace.Paths.Keys}（导入的私钥会复制到这里）") },
        });

        // 列表
        var table = new Div { Class = "sh-key-table" };
        var header = new Div { Class = "sh-key-row sh-key-head" };
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-name", Children = { new Text("文件名") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-alg", Children = { new Text("算法") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-pass", Children = { new Text("口令") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-pub", Children = { new Text("公钥文件") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-fp", Children = { new Text("指纹（SHA-256）") } });
        table.Children.Add(header);
        if (keys.Count == 0)
        {
            table.Children.Add(new Div { Class = "sh-key-empty", Children = { new Text("（还没有密钥）") } });
        }
        foreach (UserKeyInfo key in keys)
        {
            string fileName = key.FileName;
            var row = new Div
            {
                Key = fileName,
                Class = Cx("sh-key-row sh-userkey-row", ("is-active", selected is not null && fileName == selected.FileName)),
                OnClick = _ =>
                {
                    SelectedFile = fileName;
                    PendingDelete = null;
                },
            };
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-name", Children = { new Text(fileName) } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-alg", Children = { new Text(key.Algorithm) } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-pass", Children = { new Text(key.HasPassphrase ? "有" : "无") } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-pub", Children = { new Text(key.HasPublicKeyFile ? "有" : "无") } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-fp", Children = { new Text(key.FingerprintSha256.Length > 0 ? key.FingerprintSha256 : "（无法读取）") } });
            table.Children.Add(row);
        }
        root.Children.Add(table);

        // 选中密钥的详情
        if (selected is null)
        {
            root.Children.Add(new Div
            {
                Class = "sh-props-caption",
                Children = { new Text("目录里还没有密钥。点「导入」把已有的私钥复制进来，或者点「生成新密钥」生成一把 RSA-2048 密钥。") },
            });
        }
        else
        {
            var details = new Div { Class = "sh-key-details" };
            details.Children.Add(DialogLayer.Field("文件名:", selected.FileName));
            details.Children.Add(DialogLayer.Field("算法:", selected.Algorithm + (selected.IsValid ? "" : "（无法识别的文件）")));
            details.Children.Add(DialogLayer.Field("指纹:", selected.FingerprintSha256.Length > 0 ? selected.FingerprintSha256 : "（无法读取）"));
            details.Children.Add(DialogLayer.Field("口令:", selected.HasPassphrase ? "有（私钥已加密）" : "无"));
            details.Children.Add(DialogLayer.Field("公钥文件:", selected.HasPublicKeyFile ? selected.FileName + ".pub（存在）" : "没有 .pub 文件"));
            string? publicText = workspace.UserKeys.GetPublicKeyText(selected.FileName);
            if (publicText is not null)
            {
                details.Children.Add(DialogLayer.Field("公钥:", new SelectableTextBlock(publicText) { Class = "sh-dialog-code sh-key-public" }));
            }
            else
            {
                details.Children.Add(DialogLayer.Field("公钥:", new Text(selected.HasPassphrase
                    ? "推不出公钥：私钥有口令，旁边又没有 .pub 文件。"
                    : "推不出公钥：认不出这把私钥的格式。")));
            }
            root.Children.Add(details);
        }

        // 删除确认（在对话框里问一句，不另开对话框）
        if (selected is not null && PendingDelete == selected.FileName)
        {
            root.Children.Add(new Div
            {
                Class = "sh-key-confirm",
                Children =
                {
                    new Div
                    {
                        Class = "sh-key-confirm-text",
                        Children = { new Text($"确定要删除密钥「{selected.FileName}」吗？旁边的 .pub 公钥文件也会一起删掉。") },
                    },
                    new Div
                    {
                        Class = "sh-key-confirm-buttons",
                        Children =
                        {
                            new ButtonCtl { Children = [new Text("确认删除(Y)")], OnClick = _ => DeleteKey(workspace, selected.FileName) },
                            new ButtonCtl { Children = [new Text("取消(N)")], OnClick = _ => PendingDelete = null },
                        },
                    },
                },
            });
        }

        if (Message is { Length: > 0 } message)
        {
            root.Children.Add(new Div
            {
                Class = "sh-key-message",
                Style = MessageError ? "color: #b10e1e;" : "color: #0f7b0f;",
                Children = { new Text(message) },
            });
        }

        // 按钮
        var buttons = new Div { Class = "sh-scheme-buttons" };
        buttons.Children.Add(new ButtonCtl { Children = [new Text("导入(I)…")], OnClick = e => { _ = ImportAsync(workspace); } });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("生成新密钥(G)")], OnClick = e => Generate(workspace) });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("复制公钥(C)")], OnClick = e => { _ = CopyPublicAsync(workspace, selected); } });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("保存公钥(S)…")], OnClick = e => { _ = SavePublicAsync(workspace, selected); } });
        buttons.Children.Add(new ButtonCtl
        {
            Children = [new Text("删除(D)")],
            OnClick = _ =>
            {
                if (selected is null)
                {
                    Report("先在列表里选中一把密钥。", true);
                    return;
                }
                PendingDelete = SelectedFile = selected.FileName;
                Message = null;
                Revision = Revision + 1;
            },
        });
        buttons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
        root.Children.Add(buttons);
        return root;
    }

    static bool IsKeyError(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException or InvalidOperationException;

    void Report(string message, bool isError)
    {
        Message = message;
        MessageError = isError;
        Revision = Revision + 1;
    }

    void Generate(WorkspaceStore workspace)
    {
        try
        {
            UserKeyInfo info = workspace.UserKeys.Generate();
            SelectedFile = info.FileName;
            PendingDelete = null;
            Report($"已生成新密钥「{info.FileName}」（RSA-2048，OpenSSH 格式），公钥写到了 {info.FileName}.pub。", false);
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Report("生成密钥失败：" + error.Message, true);
        }
    }

    async Task ImportAsync(WorkspaceStore workspace)
    {
        var picked = await Platform.Files.PickFilesAsync(new FilePickerOptions { Title = "导入私钥文件" }, CancellationToken.None);
        await workspace.ToUi();
        if (picked.Status != PickerStatus.Ok || picked.Value is not { Count: > 0 } files) return;
        try
        {
            UserKeyInfo info = workspace.UserKeys.Import(files[0].Path);
            SelectedFile = info.FileName;
            PendingDelete = null;
            Message = info.IsValid
                ? $"已导入私钥「{info.FileName}」（复制到密钥目录）。"
                : $"已复制「{info.FileName}」到密钥目录，但认不出它的私钥格式。";
            MessageError = !info.IsValid;
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Message = "导入失败：" + error.Message;
            MessageError = true;
        }
        Revision = Revision + 1;
    }

    async Task CopyPublicAsync(WorkspaceStore workspace, UserKeyInfo? key)
    {
        if (key is null)
        {
            Report("先在列表里选中一把密钥。", true);
            return;
        }
        string? text = workspace.UserKeys.GetPublicKeyText(key.FileName);
        if (text is null)
        {
            Report("这把密钥推不出公钥：私钥有口令或者格式认不出来，旁边又没有 .pub 文件。", true);
            return;
        }
        await workspace.CopyAsync(text);
        await workspace.ToUi();
        Report($"已把「{key.FileName}」的公钥复制到剪贴板。", false);
    }

    async Task SavePublicAsync(WorkspaceStore workspace, UserKeyInfo? key)
    {
        if (key is null)
        {
            Report("先在列表里选中一把密钥。", true);
            return;
        }
        string? text = workspace.UserKeys.GetPublicKeyText(key.FileName);
        if (text is null)
        {
            Report("这把密钥推不出公钥：私钥有口令或者格式认不出来，旁边又没有 .pub 文件。", true);
            return;
        }
        var picked = await Platform.Files.PickSaveFileAsync(new FilePickerOptions
        {
            Title = "保存公钥",
            SuggestedFileName = key.FileName + ".pub",
            DefaultExtension = "pub",
        }, CancellationToken.None);
        await workspace.ToUi();
        if (picked.Status != PickerStatus.Ok || picked.Value is null || picked.Value.Path.Length == 0) return;
        try
        {
            File.WriteAllText(picked.Value.Path, text + "\n", new UTF8Encoding(false));
            Report($"公钥已保存到 {picked.Value.Path}。", false);
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Report("公钥保存不了：" + error.Message, true);
        }
    }

    void DeleteKey(WorkspaceStore workspace, string fileName)
    {
        try
        {
            workspace.UserKeys.Delete(fileName);
            SelectedFile = "";
            PendingDelete = null;
            Report($"已删除密钥「{fileName}」。", false);
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Report("删不掉：" + error.Message, true);
        }
    }
}