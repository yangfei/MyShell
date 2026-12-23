using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using ComboBoxCtl = AwAUI.Controls.ComboBox;
using NumericUpDownCtl = AwAUI.Controls.NumericUpDown;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>
/// 会话属性对话框：新建或编辑一个会话条目。表单里编辑的是条目的副本，
/// 确定时把副本作为结果交出去（由工作区写进会话库），取消时什么也不改。
/// </summary>
public sealed class SessionPropertiesDialog : DialogRequest<SessionEntry?>
{
    public SessionPropertiesDialog(SessionEntry? entry, string? folder = null)
    {
        EditedId = entry?.Id;
        Original = entry?.Clone() ?? new SessionEntry { Folder = folder ?? "" };
        IsNew = entry is null;
        Title = IsNew ? "新建会话属性" : "会话属性";
    }

    /// <summary>正在编辑的副本。</summary>
    public SessionEntry Original { get; }

    /// <summary>被编辑的会话在会话库里的编号；新建时为空。确定之后结果按这个编号写回原来的会话文件。</summary>
    public string? EditedId { get; }

    public bool IsNew { get; }

    protected override SessionEntry? CancelledResult => null;
}

/// <summary>
/// 会话属性的表单：左边是类别，右边是这一类的设置，最下面是确定和取消。
/// 文字类的字段直接写回条目的副本；选中哪个类别、认证方法、两个「记住」复选框是表单自己的状态。
/// </summary>
public sealed partial class PropertiesForm : Component
{
    const int ConnectionPage = 0, AuthenticationPage = 1, TerminalPage = 2;
    static readonly string[] PageNames = ["连接", "认证", "终端"];

    public PropertiesForm()
    {
        _savedPassword = _savedPassphrase = Secret.Empty;
    }

    public PropertiesForm(SessionPropertiesDialog dialog)
    {
        Dialog = dialog;
        _method = dialog.Original.AuthMethod;
        _rememberPassword = !dialog.Original.Password.IsEmpty;
        _rememberPassphrase = !dialog.Original.KeyPassphrase.IsEmpty;
        _savedPassword = dialog.Original.Password;
        _savedPassphrase = dialog.Original.KeyPassphrase;
    }

    public SessionPropertiesDialog Dialog { get; set; } = null!;

    // 打开对话框时保存着的密文：输入框被清空时恢复成它
    readonly Secret _savedPassword, _savedPassphrase;

    [State] private int _page;
    [State] private AuthMethod _method;
    [State] private bool _rememberPassword;
    [State] private bool _rememberPassphrase;

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var entry = Dialog.Original;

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
        footer.Children.Add(new ButtonCtl { Children = [new Text("确定")], IsAccent = true, OnClick = _ => Submit(workspace) });
        footer.Children.Add(new ButtonCtl { Children = [new Text("取消")], OnClick = _ => Dialog.Cancel() });

        Node page = Page switch
        {
            AuthenticationPage => BuildAuthenticationPage(entry, workspace),
            TerminalPage => BuildTerminalPage(entry, workspace),
            _ => BuildConnectionPage(entry),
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

    // ------------------------------------------------------------ 连接

    Node BuildConnectionPage(SessionEntry entry) => Stack(
        Group("常规",
            DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value)),
            DialogLayer.Field("主机(H):", Text(entry.Host, value => entry.Host = value, "主机名或 IP 地址")),
            DialogLayer.Field("端口(P):", Number(entry.Port, 1, 65535, value => entry.Port = (int)(value ?? 22))),
            DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东"))),
        Group("连接",
            DialogLayer.Field("超时(秒)(T):", Number(entry.ConnectTimeoutSeconds, 1, 600, value => entry.ConnectTimeoutSeconds = (int)(value ?? 20))),
            Row(
                new CheckBoxCtl { IsChecked = entry.AutoReconnect, IsCheckedChanged = value => entry.AutoReconnect = value == true, Children = [new Text("断了以后自动重新连接(R)")] },
                DialogLayer.Field("最多试(次)(M):", Number(entry.ReconnectLimit, 0, 100, value => entry.ReconnectLimit = (int)(value ?? 5))))),
        Group("说明",
            new TextBoxCtl { DefaultText = entry.Note ?? "", AcceptsReturn = true, Watermark = "这台机器是做什么的、怎么登录……", TextChanged = value => entry.Note = value }));

    // ------------------------------------------------------------ 认证

    Node BuildAuthenticationPage(SessionEntry entry, WorkspaceStore workspace)
    {
        var methods = new Div { Class = "sh-dialog-row sh-choices" };
        foreach (var (method, label) in new[] { (AuthMethod.Password, "密码(W)"), (AuthMethod.PublicKey, "公钥(K)"), (AuthMethod.KeyboardInteractive, "键盘交互(I)") })
        {
            var choice = method;
            methods.Children.Add(new Div
            {
                Class = Cx("sh-choice", ("is-active", choice == Method)),
                OnClick = _ => Method = choice,
                Children = { new Text(label) },
            });
        }

        // 能当跳板机的是会话库里的其它连接类会话（不含正在编辑的这个：表单里的副本编号已经变了，按原来的编号比）
        var jumps = new Div { Class = "sh-checklist" };
        bool any = false;
        foreach (var candidate in workspace.Catalog.Value.Sessions.OrderBy(s => s.Name, StringComparer.CurrentCulture))
        {
            if (candidate.Id == Dialog.EditedId || candidate.Protocol is not (SessionProtocol.Ssh or SessionProtocol.Telnet)) continue;
            any = true;
            var jump = candidate;
            jumps.Children.Add(new CheckBoxCtl
            {
                Key = jump.Id,
                DefaultIsChecked = entry.JumpSessionIds.Contains(jump.Id),
                IsCheckedChanged = value =>
                {
                    var ids = entry.JumpSessionIds.ToHashSet();
                    if (value == true) ids.Add(jump.Id);
                    else ids.Remove(jump.Id);
                    entry.JumpSessionIds = ids.ToList();
                },
                Children = [new Text(jump.Name)],
            });
        }
        if (!any) jumps.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("会话库里还没有别的会话可以当跳板机。") } });

        var keyFile = DialogLayer.Field("私钥文件(K):", Text(entry.PrivateKeyPath, value => entry.PrivateKeyPath = value));
        keyFile.Children.Add(new ButtonCtl { Children = [new Text("浏览(B)…")], OnClick = _ => BrowseKey(entry, workspace) });

        return Stack(
            DialogLayer.Field("方法(M):", methods),
            Group("用户身份",
                DialogLayer.Field("用户名(U):", Text(entry.UserName, value => entry.UserName = value)),
                SecretField("密码(P):", _savedPassword, value => entry.Password = value is null ? _savedPassword : workspace.Protector.Protect(value),
                    RememberPassword, value => RememberPassword = value)),
            Group("公钥",
                keyFile,
                SecretField("口令(H):", _savedPassphrase, value => entry.KeyPassphrase = value is null ? _savedPassphrase : workspace.Protector.Protect(value),
                    RememberPassphrase, value => RememberPassphrase = value)),
            Group("跳板机", jumps));
    }

    void BrowseKey(SessionEntry entry, WorkspaceStore workspace) => _ = BrowseKeyAsync(entry, workspace);

    async Task BrowseKeyAsync(SessionEntry entry, WorkspaceStore workspace)
    {
        var picked = await Platform.Files.PickFilesAsync(new FilePickerOptions { Title = "选择私钥文件" }, CancellationToken.None);
        if (picked.Status == PickerStatus.Ok && picked.Value is { Count: > 0 } files) entry.PrivateKeyPath = files[0].Path;
        // 条目不是状态，改了它界面不会自己动：回到界面线程上让表单重建一次，输入框里才显示选中的文件
        await workspace.ToUi();
        Invalidate();
    }

    // ------------------------------------------------------------ 终端

    Node BuildTerminalPage(SessionEntry entry, WorkspaceStore workspace)
    {
        var palettes = workspace.PalettesList;
        var scheme = new ComboBoxCtl
        {
            Placeholder = "跟随全局设置",
            ItemsSource = palettes,
            ItemText = item => item is TerminalPalette palette ? palette.Name : "",
            SelectedIndex = IndexOfScheme(palettes, entry.Terminal.ColorScheme),
            SelectedIndexChanged = index => entry.Terminal.ColorScheme = index >= 0 && index < palettes.Count ? palettes[index].Name : "",
        };
        return Stack(
            Group("外观",
                DialogLayer.Field("字体(Y):", Text(entry.Terminal.FontFamily, value => entry.Terminal.FontFamily = value.Length > 0 ? value : null, "跟随全局设置")),
                DialogLayer.Field("字号(S):", Number(entry.Terminal.FontSize ?? 0, 0, 72, value => entry.Terminal.FontSize = value is > 0 ? value : null)),
                DialogLayer.Field("配色方案(C):", scheme)),
            Group("行为",
                DialogLayer.Field("终端类型(T):", Text(entry.Terminal.TerminalType, value => entry.Terminal.TerminalType = value.Length > 0 ? value : null, "xterm-256color")),
                DialogLayer.Field("回滚行数(B):", Number(entry.Terminal.ScrollbackLines ?? 1024, 0, 1000000, value => entry.Terminal.ScrollbackLines = (int)(value ?? 1024)))));
    }

    static int IndexOfScheme(IReadOnlyList<TerminalPalette> palettes, string? name)
    {
        for (int i = 0; i < palettes.Count; i++)
            if (palettes[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // ------------------------------------------------------------ 确定

    /// <summary>检查必填项；都填了就把副本交出去。</summary>
    void Submit(WorkspaceStore workspace)
    {
        var entry = Dialog.Original;
        entry.Name = entry.Name.Trim();
        entry.Host = entry.Host.Trim();
        entry.UserName = entry.UserName.Trim();
        entry.AuthMethod = Method;
        if (entry.Name.Length == 0)
        {
            workspace.ShowNotice("会话需要一个名字", isError: true);
            return;
        }
        if (entry.Host.Length == 0)
        {
            workspace.ShowNotice("主机不能是空的", isError: true);
            return;
        }
        // 没勾「记住」的不保存：连接的时候再问
        if (!RememberPassword) entry.Password = Secret.Empty;
        if (!RememberPassphrase) entry.KeyPassphrase = Secret.Empty;
        Dialog.Submit(entry);
    }

    // ------------------------------------------------------------ 表单零件

    /// <summary>几组设置上下排开。</summary>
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

    static Div Row(params Node[] cells)
    {
        var row = new Div { Class = "sh-dialog-row" };
        foreach (var cell in cells) row.Children.Add(cell);
        return row;
    }

    /// <summary>单行文字输入；初值是 <paramref name="current"/>，输入时写回 <paramref name="set"/>。</summary>
    static TextBoxCtl Text(string? current, Action<string> set, string? watermark = null) => new()
    {
        DefaultText = current ?? "",
        Watermark = watermark,
        TextChanged = set,
    };

    /// <summary>整数输入；初值是 <paramref name="current"/>，可以留空（留空时交给 <paramref name="set"/> 的是 <c>null</c>）。</summary>
    static NumericUpDownCtl Number(double? current, double minimum, double maximum, Action<double?> set) => new()
    {
        DefaultValue = current,
        Minimum = minimum,
        Maximum = maximum,
        Increment = 1,
        ClipValueToMinMax = true,
        ValueChanged = set,
    };

    /// <summary>
    /// 一个密码项：输入框和旁边的「记住」复选框。已经保存的密文不能还原成明文放进输入框（这是有意的），
    /// 所以输入框一开始是空的，不动它就保持原来保存的值；输入了新的就替换，清空又回到原来的。
    /// <paramref name="setSecret"/> 收到的是新密码的明文；输入框被清空时是 <c>null</c>，表示恢复 <paramref name="saved"/>。
    /// </summary>
    static Div SecretField(string label, Secret saved, Action<string?> setSecret, bool remember, Action<bool> setRemember)
    {
        var box = new TextBoxCtl
        {
            IsPassword = true,
            Watermark = saved.IsEmpty ? "" : "已保存（输入新的可以替换）",
            TextChanged = value => setSecret(value.Length > 0 ? value : null),
        };
        var row = DialogLayer.Field(label, box);
        row.Children.Add(new CheckBoxCtl { IsChecked = remember, IsCheckedChanged = value => setRemember(value == true), Children = [new Text("记住(R)")] });
        return row;
    }
}
