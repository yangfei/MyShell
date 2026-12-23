using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;

namespace MyShell.App.Terminals;

/// <summary>
/// 终端标签底部的一排快速命令按钮：编号 1..12（对应 Ctrl+F1..F12）加名称，空位只显示编号。
/// 查看菜单里的「快速命令栏」开关控制它显不显示；点了按钮就把对应位置的文字发给当前会话。
/// </summary>
public sealed partial class QuickCommandBar : Component
{
    /// <summary>按钮上的文字：编号 + 名称（没有名称时用文字的第一行，空位只显示编号）。</summary>
    public static string LabelOf(QuickCommand command, int number)
    {
        string name = command.Name.Trim();
        if (name.Length == 0)
        {
            string firstLine = command.Text.Split('\n')[0].Trim();
            if (firstLine.Length == 0) return number.ToString();
            name = firstLine.Length > 12 ? firstLine[..12] + "…" : firstLine;
        }
        return $"{number} {name}";
    }

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        if (!workspace.QuickCommandBarVisible.Value) return new Div { Style = "display:none" };

        var commands = workspace.QuickCommands.Value;
        var bar = new Div { Class = "sh-quickbar" };
        for (int i = 0; i < commands.Count; i++)
        {
            int number = i + 1;
            var command = commands[i];
            bool empty = command.IsEmpty;
            var button = new Div
            {
                Key = number,
                Class = Cx("sh-quick-button", ("is-empty", empty), ("is-disabled", !command.Enabled)),
                Role = Role.Button,
                TabIndex = 0,
                AriaLabel = "快速命令 " + number + (command.Name.Length > 0 ? " " + command.Name : ""),
                Children = { new Text(LabelOf(command, number)) },
                OnClick = _ => workspace.RunCommand(ShellCommands.QuickCommand, number),
            };
            if (command.Text.Length > 0) button.Attributes["title"] = command.Text;
            bar.Children.Add(button);
        }
        return bar;
    }
}