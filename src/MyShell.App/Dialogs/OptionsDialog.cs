using System.Security.Cryptography;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.Core.Sessions;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using ComboBoxCtl = AwAUI.Controls.ComboBox;
using NumericUpDownCtl = AwAUI.Controls.NumericUpDown;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>选项对话框（工具 → 选项）：改全局设置。确定时把改好的设置副本交出去，由工作区保存。</summary>
public sealed class OptionsDialog : DialogRequest<AppSettings?>
{
    public OptionsDialog(AppSettings current, bool defaultProperties = false)
    {
        Edited = Clone(current);
        Title = defaultProperties ? "默认会话属性" : "选项";
    }

    /// <summary>正在编辑的那份设置（副本）。</summary>
    public AppSettings Edited { get; }

    protected override AppSettings? CancelledResult => null;

    static AppSettings Clone(AppSettings source) => new()
    {
        Terminal = source.Terminal.Clone(),
        ColorScheme = source.ColorScheme,
        ShowSessionPanel = source.ShowSessionPanel,
        CopyOnSelect = source.CopyOnSelect,
        RightClickPastes = source.RightClickPastes,
        MiddleClickPastes = source.MiddleClickPastes,
        ConfirmCloseTab = source.ConfirmCloseTab,
        ConfirmOnExit = source.ConfirmOnExit,
        MinimizeToTray = source.MinimizeToTray,
        CloseToTray = source.CloseToTray,
        LogIncludeTerminalCode = source.LogIncludeTerminalCode,
        Shortcuts = new Dictionary<string, string>(source.Shortcuts, StringComparer.Ordinal),
        ImportPrompted = source.ImportPrompted,
    };
}

/// <summary>选项的表单：左边是类别，右边是这一类的设置，最下面是确定和取消。</summary>
public sealed partial class OptionsForm : Component
{
    const int GeneralPage = 0, TerminalPage = 1, InputPage = 2, LogPage = 3, SecurityPage = 4;
    static readonly string[] PageNames = ["常规", "终端", "键盘和鼠标", "日志记录", "安全"];

    public OptionsForm() { }

    public OptionsForm(OptionsDialog dialog) => Dialog = dialog;

    public OptionsDialog Dialog { get; set; } = null!;

    [State] private int _page;
    [State] private string? _securityMessage;
    [State] private bool _securityError;
    [State] private int _securityRevision;
    string _securityOld = "", _securityNew = "", _securityConfirm = "";

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var settings = Dialog.Edited;

        var nav = new Div { Class = "sh-props-nav" };
        for (int i = 0; i < PageNames.Length; i++)
        {
            int index = i;
            nav.Children.Add(new Div
            {
                Class = Cx("sh-props-navitem", ("is-active", index == Page)),
                OnClick = _ => Page = index,
                Children = { new Text(PageNames[i]) },
            });
        }

        var footer = new Div { Class = "sh-props-foot" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("确定")], IsAccent = true, OnClick = _ => Dialog.Submit(settings) });
        footer.Children.Add(new ButtonCtl { Children = [new Text("取消")], OnClick = _ => Dialog.Cancel() });

        Node page = Page switch
        {
            TerminalPage => BuildTerminalPage(settings, workspace),
            InputPage => BuildInputPage(settings),
            LogPage => BuildLogPage(settings),
            SecurityPage => BuildSecurityPage(workspace),
            _ => BuildGeneralPage(settings),
        };
        return new Div
        {
            Class = "sh-props",
            Children =
            {
                nav,
                new Div { Class = "sh-props-page", Children = { page, footer } },
            },
        };
    }

    // ------------------------------------------------------------ 各页

    static Node BuildGeneralPage(AppSettings settings) => Stack(
        Group("关闭",
            Check("还有会话连着时，关闭窗口前先确认", settings.ConfirmOnExit, value => settings.ConfirmOnExit = value),
            Check("关闭标签前确认", settings.ConfirmCloseTab, value => settings.ConfirmCloseTab = value)),
        Group("系统托盘",
            Check("最小化到托盘(M)", settings.MinimizeToTray, value => settings.MinimizeToTray = value),
            Check("关闭到托盘(C)", settings.CloseToTray, value => settings.CloseToTray = value),
            new Div
            {
                Class = "sh-props-caption",
                Children = { new Text("开启后最小化或关闭主窗口会隐藏到系统托盘；单击托盘图标恢复窗口，托盘菜单的「退出」才真正退出程序。") },
            }));

    static Node BuildTerminalPage(AppSettings settings, WorkspaceStore workspace)
    {
        var palettes = workspace.PalettesList;
        int index = -1;
        for (int i = 0; i < palettes.Count; i++)
            if (palettes[i].Name.Equals(settings.ColorScheme, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        var scheme = new ComboBoxCtl
        {
            ItemsSource = palettes,
            ItemText = item => item is TerminalPalette palette ? palette.Name : "",
            SelectedIndex = index,
            SelectedIndexChanged = selected => settings.ColorScheme = selected >= 0 && selected < palettes.Count ? palettes[selected].Name : settings.ColorScheme,
        };
        var cursor = new ComboBoxCtl
        {
            ItemsSource = new[] { "块", "下划线", "竖线" },
            SelectedIndex = settings.Terminal.Cursor switch { CursorShape.Underline => 1, CursorShape.Bar => 2, _ => 0 },
            SelectedIndexChanged = selected => settings.Terminal.Cursor = selected switch { 1 => CursorShape.Underline, 2 => CursorShape.Bar, _ => CursorShape.Block },
        };
        var highlightNames = workspace.HighlightSetsList.Select(set => set.Name).ToList();
        var highlight = new ComboBoxCtl
        {
            Placeholder = "不使用",
            ItemsSource = highlightNames,
            SelectedIndex = highlightNames.FindIndex(name => name.Equals(settings.Terminal.HighlightSet, StringComparison.OrdinalIgnoreCase)),
            SelectedIndexChanged = index => settings.Terminal.HighlightSet = index >= 0 && index < highlightNames.Count ? highlightNames[index] : null,
        };
        return Stack(
            Group("新建会话时的默认外观",
                DialogLayer.Field("字体(Y):", Text(settings.Terminal.FontFamily, value => settings.Terminal.FontFamily = value.Length > 0 ? value : null, "Consolas")),
                DialogLayer.Field("双字体(W):", Text(settings.Terminal.WideFontFamily, value => settings.Terminal.WideFontFamily = value.Length > 0 ? value : null, "Microsoft YaHei（中日韩文字用的字体）")),
                DialogLayer.Field("字号(S):", Number(settings.Terminal.FontSize ?? 14, 6, 72, value => settings.Terminal.FontSize = value is > 0 ? value : 14)),
                DialogLayer.Field("配色方案(C):", scheme),
                DialogLayer.Field("突出显示集(G):", highlight)),
            Group("终端",
                DialogLayer.Field("终端类型(T):", Text(settings.Terminal.TerminalType, value => settings.Terminal.TerminalType = value.Length > 0 ? value : null, "xterm-256color")),
                DialogLayer.Field("回滚行数(B):", Number(settings.Terminal.ScrollbackLines ?? 1000, 0, 1000000, value => settings.Terminal.ScrollbackLines = (int)(value ?? 1000))),
                DialogLayer.Field("光标形状(U):", cursor),
                Check("光标闪烁(N)", settings.Terminal.CursorBlink ?? true, value => settings.Terminal.CursorBlink = value)));
    }

    static Node BuildInputPage(AppSettings settings) => Stack(
        Group("鼠标",
            Check("选中文字就自动复制(S)", settings.CopyOnSelect, value => settings.CopyOnSelect = value),
            Check("在终端里按鼠标中键就粘贴(M)", settings.MiddleClickPastes, value => settings.MiddleClickPastes = value),
            Check("在终端里按右键就粘贴(P)（不勾时右键弹出菜单）", settings.RightClickPastes, value => settings.RightClickPastes = value)));

    static Node BuildLogPage(AppSettings settings) => Stack(
        Group("日志",
            Check("日志里包括终端代码(C)（颜色等控制序列也写进去）", settings.LogIncludeTerminalCode, value => settings.LogIncludeTerminalCode = value)));

    // ------------------------------------------------------------ 安全

    Node BuildSecurityPage(WorkspaceStore workspace)
    {
        _ = SecurityRevision;
        var stack = new List<Node>
        {
            new Div
            {
                Class = "sh-props-caption",
                Children = { new Text("主密码用来加密保存会话里的密码和私钥口令；设置了主密码后，每次启动都要先输入主密码解锁。下面的操作立即生效。") },
            },
        };
        if (!workspace.Protector.HasMasterPassword)
        {
            stack.Add(Group("设置主密码",
                DialogLayer.Field("新主密码(N):", PasswordBox("new:" + SecurityRevision, _securityNew, value => _securityNew = value)),
                DialogLayer.Field("确认主密码(C):", PasswordBox("confirm:" + SecurityRevision, _securityConfirm, value => _securityConfirm = value)),
                new Div
                {
                    Class = "sh-dialog-row",
                    Children = { new ButtonCtl { Children = [new Text("设置主密码(S)")], IsAccent = true, OnClick = _ => SetMasterPassword(workspace) } },
                }));
        }
        else
        {
            stack.Add(Group("更改或移除主密码",
                DialogLayer.Field("旧主密码(O):", PasswordBox("old:" + SecurityRevision, _securityOld, value => _securityOld = value)),
                DialogLayer.Field("新主密码(N):", PasswordBox("new:" + SecurityRevision, _securityNew, value => _securityNew = value)),
                DialogLayer.Field("确认新主密码(C):", PasswordBox("confirm:" + SecurityRevision, _securityConfirm, value => _securityConfirm = value)),
                new Div
                {
                    Class = "sh-dialog-row",
                    Children =
                    {
                        new ButtonCtl { Children = [new Text("更改主密码(G)")], IsAccent = true, OnClick = _ => ChangeMasterPassword(workspace) },
                        new ButtonCtl { Children = [new Text("移除主密码(M)")], OnClick = _ => RemoveMasterPassword(workspace) },
                    },
                }));
        }
        if (SecurityMessage is { Length: > 0 } message)
        {
            stack.Add(new Div
            {
                Class = "sh-props-caption",
                Style = SecurityError ? "color: #b10e1e;" : "color: #0f7b0f;",
                Children = { new Text(message) },
            });
        }
        var page = new Div { Class = "sh-props-stack" };
        foreach (Node node in stack) page.Children.Add(node);
        return page;
    }

    static TextBoxCtl PasswordBox(string key, string value, Action<string> set) => new()
    {
        Key = key,
        IsPassword = true,
        DefaultText = value,
        TextChanged = set,
    };

    static bool IsSecurityError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or CryptographicException;

    void ReportSecurity(string message, bool isError)
    {
        SecurityMessage = message;
        SecurityError = isError;
        SecurityRevision = SecurityRevision + 1;
    }

    void SetMasterPassword(WorkspaceStore workspace)
    {
        if (_securityNew.Length == 0) { ReportSecurity("新主密码不能是空的。", true); return; }
        if (_securityNew != _securityConfirm) { ReportSecurity("两次输入的新主密码不一样。", true); return; }
        try
        {
            int count = workspace.SetMasterPassword(_securityNew);
            _securityOld = _securityNew = _securityConfirm = "";
            ReportSecurity($"主密码已设置，{count} 个会话的密码改用主密码加密。", false);
        }
        catch (Exception error) when (IsSecurityError(error))
        {
            ReportSecurity("设置主密码失败：" + error.Message, true);
        }
    }

    void ChangeMasterPassword(WorkspaceStore workspace)
    {
        if (_securityOld.Length == 0) { ReportSecurity("请输入旧主密码。", true); return; }
        if (_securityNew.Length == 0) { ReportSecurity("新主密码不能是空的。", true); return; }
        if (_securityNew != _securityConfirm) { ReportSecurity("两次输入的新主密码不一样。", true); return; }
        try
        {
            int count = workspace.ChangeMasterPassword(_securityOld, _securityNew);
            _securityOld = _securityNew = _securityConfirm = "";
            ReportSecurity($"主密码已更改，{count} 个会话的密码重新加密。", false);
        }
        catch (Exception error) when (IsSecurityError(error))
        {
            ReportSecurity("更改主密码失败：" + error.Message, true);
        }
    }

    void RemoveMasterPassword(WorkspaceStore workspace)
    {
        if (_securityOld.Length == 0) { ReportSecurity("请输入旧主密码。", true); return; }
        try
        {
            int count = workspace.RemoveMasterPassword(_securityOld);
            _securityOld = _securityNew = _securityConfirm = "";
            ReportSecurity($"主密码已移除，{count} 个会话的密码改回用 Windows 数据保护接口（DPAPI）加密。", false);
        }
        catch (Exception error) when (IsSecurityError(error))
        {
            ReportSecurity("移除主密码失败：" + error.Message, true);
        }
    }

    // ------------------------------------------------------------ 表单零件

    static CheckBoxCtl Check(string text, bool value, Action<bool> set) =>
        new() { DefaultIsChecked = value, IsCheckedChanged = changed => set(changed == true), Children = [new Text(text)] };

    static Div Stack(params Node[] groups)
    {
        var stack = new Div { Class = "sh-props-stack" };
        foreach (var group in groups) stack.Children.Add(group);
        return stack;
    }

    static Div Group(string caption, params Node[] rows)
    {
        var group = new Div { Class = "sh-props-group" };
        if (caption.Length > 0) group.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text(caption) } });
        foreach (var row in rows) group.Children.Add(row);
        return group;
    }

    static TextBoxCtl Text(string? current, Action<string> set, string? watermark = null) => new()
    {
        DefaultText = current ?? "",
        Watermark = watermark,
        TextChanged = set,
    };

    static NumericUpDownCtl Number(double? current, double minimum, double maximum, Action<double?> set) => new()
    {
        Class = "sh-number",
        DefaultValue = current,
        Minimum = minimum,
        Maximum = maximum,
        Increment = 1,
        ClipValueToMinMax = true,
        ValueChanged = set,
    };
}