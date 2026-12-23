using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>主机密钥管理器（工具 → 主机密钥）：列出受信任的主机密钥名单，可删除选中记录或清空全部（都要确认）。</summary>
public sealed class HostKeysDialog : DialogRequest<bool>
{
    public HostKeysDialog() => Title = "主机密钥";

    protected override bool CancelledResult => false;
}

/// <summary>主机密钥名单的表单：上面是记录列表，下面是删除、清空和关闭按钮。</summary>
public sealed partial class HostKeysForm : Component
{
    public HostKeysForm() { }

    public HostKeysForm(HostKeysDialog dialog) => Dialog = dialog;

    public HostKeysDialog Dialog { get; set; } = null!;

    [State] private string _selectedKey = "";
    [State] private string? _pendingConfirm;
    [State] private string? _message;
    [State] private bool _messageError;
    [State] private int _revision;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;
        var hosts = workspace.HostKeys.List();
        KnownHostEntry? selected = hosts.FirstOrDefault(entry => KeyOf(entry) == SelectedKey);

        var root = new Div { Class = "sh-keymanager" };
        root.Children.Add(new Div
        {
            Class = "sh-props-caption",
            Children = { new Text("这里记录的是已经信任的服务器主机密钥。删除之后再次连接这台主机会重新询问是否信任。") },
        });

        var table = new Div { Class = "sh-key-table sh-hostkeys-table" };
        var header = new Div { Class = "sh-key-row sh-key-head" };
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-host", Children = { new Text("主机:端口") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-hostalg", Children = { new Text("算法") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-hostfp", Children = { new Text("指纹（SHA-256）") } });
        table.Children.Add(header);
        if (hosts.Count == 0)
        {
            table.Children.Add(new Div { Class = "sh-key-empty", Children = { new Text("（名单里还没有记录）") } });
        }
        foreach (KnownHostEntry entry in hosts)
        {
            KnownHostEntry current = entry;
            string key = KeyOf(current);
            var row = new Div
            {
                Key = key,
                Class = Cx("sh-key-row sh-hostkey-row", ("is-active", key == SelectedKey)),
                OnClick = _ =>
                {
                    SelectedKey = key;
                    PendingConfirm = null;
                },
            };
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-host", Children = { new Text(current.Name) } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-hostalg", Children = { new Text(current.Algorithm) } });
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-hostfp", Children = { new Text(current.FingerprintSha256) } });
            table.Children.Add(row);
        }
        root.Children.Add(table);

        root.Children.Add(new Div
        {
            Class = "sh-props-caption",
            Children = { new Text($"共 {hosts.Count} 条记录，保存在：{workspace.Paths.KnownHosts}") },
        });

        // 删除确认（在对话框里问一句，不另开对话框）
        if (PendingConfirm == "clear" && hosts.Count > 0)
        {
            root.Children.Add(new Div
            {
                Class = "sh-key-confirm",
                Children =
                {
                    new Div
                    {
                        Class = "sh-key-confirm-text",
                        Children = { new Text($"确定要清空全部 {hosts.Count} 条主机密钥记录吗？清空后再次连接这些主机会重新询问是否信任。") },
                    },
                    new Div
                    {
                        Class = "sh-key-confirm-buttons",
                        Children =
                        {
                            new ButtonCtl { Children = [new Text("确认清空(Y)")], OnClick = _ => ClearAll(workspace) },
                            new ButtonCtl { Children = [new Text("取消(N)")], OnClick = _ => PendingConfirm = null },
                        },
                    },
                },
            });
        }
        else if (selected is not null && PendingConfirm == "delete:" + KeyOf(selected))
        {
            KnownHostEntry target = selected;
            root.Children.Add(new Div
            {
                Class = "sh-key-confirm",
                Children =
                {
                    new Div
                    {
                        Class = "sh-key-confirm-text",
                        Children = { new Text($"确定要删除「{target.Name}」的主机密钥记录吗？再次连接这台主机会重新询问是否信任。") },
                    },
                    new Div
                    {
                        Class = "sh-key-confirm-buttons",
                        Children =
                        {
                            new ButtonCtl { Children = [new Text("确认删除(Y)")], OnClick = _ => DeleteSelected(workspace, target) },
                            new ButtonCtl { Children = [new Text("取消(N)")], OnClick = _ => PendingConfirm = null },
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

        var buttons = new Div { Class = "sh-scheme-buttons" };
        buttons.Children.Add(new ButtonCtl
        {
            Children = [new Text("删除选中(D)")],
            OnClick = _ =>
            {
                if (selected is null)
                {
                    Report("先在列表里选中一条主机密钥记录。", true);
                    return;
                }
                PendingConfirm = "delete:" + SelectedKey;
                Message = null;
                Revision = Revision + 1;
            },
        });
        buttons.Children.Add(new ButtonCtl
        {
            Children = [new Text("清空全部(C)")],
            OnClick = _ =>
            {
                if (hosts.Count == 0)
                {
                    Report("名单里没有记录。", true);
                    return;
                }
                PendingConfirm = "clear";
                Message = null;
                Revision = Revision + 1;
            },
        });
        buttons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
        root.Children.Add(buttons);
        return root;
    }

    static string KeyOf(KnownHostEntry entry) => entry.Host + "\n" + entry.Port + "\n" + entry.FingerprintSha256;

    static bool IsKeyError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    void Report(string message, bool isError)
    {
        Message = message;
        MessageError = isError;
        Revision = Revision + 1;
    }

    void DeleteSelected(WorkspaceStore workspace, KnownHostEntry entry)
    {
        try
        {
            workspace.HostKeys.Forget(entry.Host, entry.Port);
            SelectedKey = "";
            PendingConfirm = null;
            Report($"已删除主机密钥记录：{entry.Name}。", false);
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Report("删不掉：" + error.Message, true);
        }
    }

    void ClearAll(WorkspaceStore workspace)
    {
        try
        {
            workspace.HostKeys.Clear();
            SelectedKey = "";
            PendingConfirm = null;
            Report("已清空全部主机密钥记录。", false);
        }
        catch (Exception error) when (IsKeyError(error))
        {
            Report("清空失败：" + error.Message, true);
        }
    }
}