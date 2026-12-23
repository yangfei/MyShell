using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Scripting;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>脚本管理器（工具 → 脚本 → 脚本管理器）：列出脚本目录里的 .js / .py 脚本，可以运行、刷新、打开目录。</summary>
public sealed class ScriptsDialog : DialogRequest<bool>
{
    public ScriptsDialog()
    {
        Title = "脚本管理器";
        Description = "脚本放在「文档\\MyShell\\Scripts」目录里；支持 JavaScript（.js）与 Python（.py）。";
    }

    protected override bool CancelledResult => false;
}

/// <summary>脚本管理器的表单：上面是脚本列表（名称 / 语言 / 修改时间），下面是提示与按钮。</summary>
public sealed partial class ScriptsForm : Component
{
    public ScriptsForm() { }

    public ScriptsForm(ScriptsDialog dialog) => Dialog = dialog;

    public ScriptsDialog Dialog { get; set; } = null!;

    [State] private int _revision;
    [State] private string? _selected;
    [State] private string? _message;
    [State] private bool _messageError;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;
        var scripts = ScriptLibrary.List(workspace.Paths.Scripts);
        var selected = scripts.FirstOrDefault(script => script.Path == Selected);

        var root = new Div { Class = "sh-keymanager sh-scripts" };
        root.Children.Add(new Div
        {
            Class = "sh-props-caption",
            Children = { new Text($"脚本目录：{workspace.Paths.Scripts}") },
        });

        var table = new Div { Class = "sh-key-table" };
        var header = new Div { Class = "sh-key-row sh-key-head" };
        header.Children.Add(new Div { Class = "sh-key-col sh-key-col-name", Children = { new Text("脚本文件") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-script-col-lang", Children = { new Text("语言") } });
        header.Children.Add(new Div { Class = "sh-key-col sh-script-col-time", Children = { new Text("修改时间") } });
        table.Children.Add(header);
        if (scripts.Count == 0)
        {
            table.Children.Add(new Div { Class = "sh-key-empty", Children = { new Text("（目录里还没有 .js 或 .py 脚本）") } });
        }
        foreach (ScriptFileInfo script in scripts)
        {
            string path = script.Path;
            var row = new Div
            {
                Key = path,
                Class = Cx("sh-key-row sh-script-row", ("is-active", selected is not null && path == selected.Path)),
                OnClick = _ =>
                {
                    Selected = path;
                    Message = null;
                },
            };
            row.Children.Add(new Div { Class = "sh-key-col sh-key-col-name", Children = { new Text(script.Name) } });
            row.Children.Add(new Div { Class = "sh-key-col sh-script-col-lang", Children = { new Text(script.Language) } });
            row.Children.Add(new Div
            {
                Class = "sh-key-col sh-script-col-time",
                Children = { new Text(script.Modified == DateTime.MinValue ? "" : script.Modified.ToString("yyyy-MM-dd HH:mm")) },
            });
            table.Children.Add(row);
        }
        root.Children.Add(table);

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
            Class = "sh-script-run",
            IsAccent = true,
            Children = [new Text("运行(R)")],
            OnClick = _ => RunSelected(workspace),
        });
        buttons.Children.Add(new ButtonCtl
        {
            Class = "sh-script-refresh",
            Children = [new Text("刷新(F)")],
            OnClick = _ =>
            {
                Message = null;
                Revision = Revision + 1;
            },
        });
        buttons.Children.Add(new ButtonCtl
        {
            Class = "sh-script-folder",
            Children = [new Text("打开目录(O)")],
            OnClick = _ => workspace.OpenWithShell(workspace.Paths.Scripts),
        });
        buttons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        buttons.Children.Add(new ButtonCtl { Class = "sh-script-close", Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
        root.Children.Add(buttons);
        return root;
    }

    void RunSelected(WorkspaceStore workspace)
    {
        var script = ScriptLibrary.List(workspace.Paths.Scripts).FirstOrDefault(item => item.Path == Selected);
        if (script is null)
        {
            Message = "先在列表里选中一个脚本。";
            MessageError = true;
            Revision = Revision + 1;
            return;
        }
        if (workspace.IsScriptRunning)
        {
            Message = "已经有脚本在运行，请等它结束。";
            MessageError = true;
            Revision = Revision + 1;
            return;
        }
        if (workspace.StartScript(script.Path))
        {
            Message = $"正在运行「{script.Name}」……";
            MessageError = false;
        }
        else
        {
            Message = "脚本没能启动。";
            MessageError = true;
        }
        Revision = Revision + 1;
    }
}