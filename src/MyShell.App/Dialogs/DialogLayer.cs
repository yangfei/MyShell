using AwAUI.Controls;
using AwAUI.UI;
using SelectableTextBlock = AwAUI.UI.SelectableTextBlock;
using MyShell.App.Shell;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;

namespace MyShell.App.Dialogs;

/// <summary>
/// 对话框层：按 <see cref="DialogService.Current"/> 显示当前的那个对话框。放在主窗口的最外层，遮罩盖住整个窗口。
/// </summary>
public sealed partial class DialogLayer : Component
{
    Element? _previousFocus;
    bool _wasOpen;

    protected override Node Build()
    {
        var dialogs = Use<WorkspaceStore>().Dialogs;
        var request = dialogs.Current.Value;
        // 打开对话框前记下焦点所在的控件，对话框关掉（取消或确认）后回到发起操作的控件
        if (request is not null)
        {
            if (!_wasOpen)
            {
                _wasOpen = true;
                _previousFocus = Root?.FocusManager.FocusedElement;
            }
        }
        else if (_wasOpen)
        {
            _wasOpen = false;
            var target = _previousFocus;
            _previousFocus = null;
            if (target is { IsVisible: true, IsFocusable: true })
            {
                Root?.RequestAfterLayout(() =>
                {
                    if (Root?.FocusManager.FocusedElement is null && target.IsVisible && target.IsFocusable) target.Focus();
                });
            }
        }
        var host = new DialogHost
        {
            Title = request?.Title ?? "",
            // 主机密钥的警告由表单画成红色警示框，这里不再重复一遍
            Description = request is HostKeyDialog ? null : request?.Description,
            IsOpen = request is not null,
            ShowCloseButton = false,
            // Esc 键或点遮罩：当作用户取消
            IsOpenChanged = open => { if (!open) dialogs.Dismiss(); },
        };
        if (request is null) return host;
        // 每个请求一个新的表单：上一个对话框里输入的文字不会留到下一个
        Node form = request switch
        {
            PasswordDialog password => new PasswordForm(password) { Key = request },
            InteractiveDialog interactive => new InteractiveForm(interactive) { Key = request },
            HostKeyDialog hostKey => new HostKeyForm(hostKey) { Key = request },
            InputDialog input => new InputForm(input) { Key = request },
            SessionChooserDialog chooser => new SessionChooserForm(chooser) { Key = request },
            ConfirmDialog confirm => new ConfirmForm(confirm) { Key = request },
            MessageDialog message => new MessageForm(message) { Key = request },
            ScriptsDialog scripts => new ScriptsForm(scripts) { Key = request },
            SessionPropertiesDialog properties => new PropertiesForm(properties) { Key = request },
            OptionsDialog options => new OptionsForm(options) { Key = request },
            ColorSchemesDialog schemes => new ColorSchemesForm(schemes) { Key = request },
            HighlightSetsDialog highlightSets => new HighlightSetsForm(highlightSets) { Key = request },
            KeyMapDialog keyMap => new KeyMapForm(keyMap) { Key = request },
            QuickCommandsDialog quickCommands => new QuickCommandsForm(quickCommands) { Key = request },
            TunnelsDialog tunnels => new TunnelsForm(tunnels) { Key = request },
            TabManagerDialog tabManager => new TabManagerForm(tabManager) { Key = request },
            UserKeysDialog userKeys => new UserKeysForm(userKeys) { Key = request },
            HostKeysDialog hostKeys => new HostKeysForm(hostKeys) { Key = request },
            PermissionsDialog permissions => new PermissionsForm(permissions) { Key = request },
            MasterUnlockDialog unlock => new MasterUnlockForm(unlock) { Key = request },
            ImportWizardDialog import => new ImportWizardForm(import) { Key = request },
            _ => new Div { Class = "sh-dialog-text", Children = { new Text("这个对话框还没有做。") } },
        };
        host.Children = [form, new FocusFirstInput { Key = ("focus", request) }];
        return host;
    }

    // ------------------------------------------------------------ 表单的公共零件

    /// <summary>一行「标签: 输入框」。</summary>
    internal static Div Field(string label, Node input)
    {
        var row = new Div { Class = "sh-dialog-row" };
        row.Children.Add(new Div { Class = "sh-dialog-label", Children = { new Text(label) } });
        row.Children.Add(input);
        return row;
    }

    /// <summary>一行「标签: 只读的文字」。</summary>
    internal static Div Field(string label, string value) => Field(label, new SelectableTextBlock(value) { Class = "sh-dialog-value" });

    /// <summary>右下角的按钮行。</summary>
    internal static Node Buttons(params (string Text, Action Run, bool Accent)[] buttons)
    {
        var row = new Div { Class = "sh-dialog-buttons" };
        foreach (var (text, run, accent) in buttons)
        {
            var action = run;
            row.Children.Add(new ButtonCtl { Children = [new Text(text)], IsAccent = accent, OnClick = _ => action() });
        }
        return row;
    }
}

/// <summary>
/// 对话框打开后把键盘焦点放进它的第一个输入框。
/// 对话框宿主默认聚焦第一个能聚焦的东西，而表单里排在输入框前面的只读文字也能聚焦，所以要在这里纠正。
/// </summary>
sealed partial class FocusFirstInput : Component
{
    protected override Node Build()
    {
        UseEffect(() =>
        {
            Root?.RequestAfterLayout(() =>
            {
                var content = Find(Root!.RootElement, e => e.HasClass("aw-dialog-content") && e.IsVisible);
                if (content is not null) Find(content, e => e is InputElement { IsVisible: true })?.Focus();
            });
            return null;
        });
        return new Div { Style = "display:none" };
    }

    static Element? Find(Element root, Func<Element, bool> match)
    {
        if (match(root)) return root;
        foreach (var child in root.Children)
            if (Find(child, match) is { } found) return found;
        return null;
    }
}

/// <summary>要密码：向用户要登录某台主机用的密码。</summary>
sealed partial class PasswordForm : Component
{
    readonly PasswordDialog _dialog;
    string _password = "";

    public PasswordForm(PasswordDialog dialog) => _dialog = dialog;

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children =
        {
            new Div
            {
                Class = "sh-dialog-text",
                Children = { new Text(_dialog.Reason is { Length: > 0 } reason ? reason : $"请输入 {_dialog.UserName} 在 {_dialog.Host} 上用的密码。") },
            },
            DialogLayer.Field("主机(H):", _dialog.Host),
            DialogLayer.Field("用户名(U):", _dialog.UserName),
            DialogLayer.Field("密码(P):", new TextBox { IsPassword = true, TextChanged = value => _password = value, OnSubmit = _ => Submit() }),
            new CheckBoxCtl { IsCheckedChanged = value => _remember = value == true, Children = [new Text("记住密码(R)")] },
            DialogLayer.Buttons(("确定", Submit, true), ("取消", Cancel, false)),
        },
    };

    bool _remember;

    void Submit() => _dialog.Submit(new PasswordAnswer(_password, _remember));

    void Cancel() => _dialog.Cancel();
}

/// <summary>键盘交互式认证：服务器的一段说明和若干问题。</summary>
sealed partial class InteractiveForm : Component
{
    readonly InteractiveDialog _dialog;
    readonly string?[] _answers;

    public InteractiveForm(InteractiveDialog dialog)
    {
        _dialog = dialog;
        _answers = new string?[dialog.Questions.Count];
    }

    protected override Node Build()
    {
        var body = new Div { Class = "sh-dialog-body" };
        if (_dialog.Instruction is { Length: > 0 } instruction)
            body.Children.Add(new Div { Class = "sh-dialog-text", Children = { new Text(instruction) } });
        for (int i = 0; i < _dialog.Questions.Count; i++)
        {
            int index = i;
            string prompt = _dialog.Questions[i].Prompt;
            body.Children.Add(DialogLayer.Field(prompt.Length > 0 ? prompt : $"回答 {i + 1}",
                new TextBox { IsPassword = !_dialog.Questions[i].Echo, TextChanged = value => _answers[index] = value, OnSubmit = _ => Submit() }));
        }
        body.Children.Add(DialogLayer.Buttons(("确定", Submit, true), ("取消", _dialog.Cancel, false)));
        return body;
    }

    void Submit() => _dialog.Submit(_answers.Select(answer => answer ?? "").ToArray());
}

/// <summary>要不要信任服务器出示的主机密钥。</summary>
sealed partial class HostKeyForm : Component
{
    readonly HostKeyDialog _dialog;

    public HostKeyForm(HostKeyDialog dialog) => _dialog = dialog;

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children =
        {
            new Div { Class = "sh-dialog-warn", Children = { new Text(_dialog.Description ?? "") } },
            DialogLayer.Field("名称(N):", _dialog.Host),
            DialogLayer.Field("密钥算法(A):", _dialog.Key.Algorithm),
            new Div { Class = "sh-dialog-code", Children = { new SelectableTextBlock(_dialog.Sha256 + (_dialog.Md5 is { } md5 ? "\n" + md5 : "")) } },
            // 密钥变了是危险的情形：不把「接受」画成默认按钮
            DialogLayer.Buttons(
                ("接受并保存(S)", () => _dialog.Submit(HostKeyChoice.AcceptAndSave), !_dialog.Changed),
                ("一次性接受(O)", () => _dialog.Submit(HostKeyChoice.AcceptOnce), false),
                ("取消", _dialog.Cancel, false)),
        },
    };
}

/// <summary>问一个是或否的问题。</summary>
sealed partial class ConfirmForm : Component
{
    readonly ConfirmDialog _dialog;

    public ConfirmForm(ConfirmDialog dialog) => _dialog = dialog;

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children =
        {
            DialogLayer.Buttons((_dialog.YesText, () => _dialog.Submit(true), true), ("取消", _dialog.Cancel, false)),
        },
    };
}

/// <summary>消息框：只有一段说明（显示在对话框标题下面）和一个「确定」按钮。</summary>
sealed partial class MessageForm : Component
{
    readonly MessageDialog _dialog;

    public MessageForm(MessageDialog dialog) => _dialog = dialog;

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children = { DialogLayer.Buttons((_dialog.YesText, () => _dialog.Submit(true), true)) },
    };
}


/// <summary>会话选择对话框：搜索框、会话列表、本地终端入口和打开/新建/取消按钮；双击会话直接打开。</summary>
sealed partial class SessionChooserForm : Component
{
    readonly SessionChooserDialog _dialog;
    [State] private string _filter = "";
    [State] private string? _selectedId;

    public SessionChooserForm(SessionChooserDialog dialog) => _dialog = dialog;

    IEnumerable<SessionEntry> Matches()
    {
        string filter = Filter.Trim();
        return _dialog.Sessions.Where(entry => filter.Length == 0
            || entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.Host.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.Folder.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    protected override Node Build()
    {
        var body = new Div { Class = "sh-dialog-body sh-chooser" };
        body.Children.Add(new TextBox
        {
            Class = "sh-chooser-search",
            Watermark = "搜索会话名称、主机或分组",
            TextChanged = value => Filter = value,
            OnSubmit = _ => SubmitSelected(),
        });
        var list = new Div { Class = "sh-chooser-list" };
        var sessions = Matches().ToList();
        if (sessions.Count == 0)
            list.Children.Add(new Div { Class = "sh-chooser-empty", Children = { new Text(_dialog.Sessions.Count == 0 ? "还没有已保存的会话。" : "没有匹配的会话。") } });
        foreach (var entry in sessions)
        {
            var item = entry;
            bool selected = item.Id == SelectedId;
            var row = new Div
            {
                Key = item.Id,
                Class = Cx("sh-chooser-row", ("is-selected", selected)),
                Role = Role.Button,
                TabIndex = 0,
                AriaLabel = item.Name,
            };
            row.OnClick = _ => SelectedId = item.Id;
            row.OnDoubleClick = _ => { SelectedId = item.Id; _dialog.Submit(SessionChoice.For(item)); };
            row.Children.Add(new Icon(ShellIcons.ForSession(item)) { Key = "icon:" + item.Id, Size = "15px", Class = "sh-chooser-icon" });
            row.Children.Add(new Div { Class = "sh-chooser-name", Children = { new Text(item.Name) } });
            string detail = item.Host.Length > 0 ? $"{(item.UserName.Length > 0 ? item.UserName + "@" : "")}{HostKeyStore.Name(item.Host, item.Port)}" : "";
            if (item.Folder.Length > 0) detail = item.Folder + (detail.Length > 0 ? "  ·  " + detail : "");
            row.Children.Add(new Div { Class = "sh-chooser-detail", Children = { new Text(detail) } });
            list.Children.Add(row);
        }
        // 本地终端
        var localRow = new Div
        {
            Key = "local",
            Class = Cx("sh-chooser-row", ("is-selected", SelectedId == "local")),
            Role = Role.Button,
            TabIndex = 0,
            AriaLabel = "本地终端",
        };
        localRow.OnClick = _ => SelectedId = "local";
        localRow.OnDoubleClick = _ => _dialog.Submit(SessionChoice.Local);
        localRow.Children.Add(new Icon(ShellIcons.LocalTerminal) { Size = "15px", Class = "sh-chooser-icon" });
        localRow.Children.Add(new Div { Class = "sh-chooser-name", Children = { new Text("本地终端") } });
        localRow.Children.Add(new Div { Class = "sh-chooser-detail", Children = { new Text("本机命令行") } });
        list.Children.Add(localRow);
        body.Children.Add(list);
        body.Children.Add(DialogLayer.Buttons(
            ("打开(O)", SubmitSelected, true),
            ("新建会话(N)...", () => _dialog.Submit(SessionChoice.New), false),
            ("取消", _dialog.Cancel, false)));
        return body;
    }

    void SubmitSelected()
    {
        if (SelectedId == "local")
        {
            _dialog.Submit(SessionChoice.Local);
            return;
        }
        var entry = _dialog.Sessions.FirstOrDefault(item => item.Id == SelectedId);
        if (entry is not null) _dialog.Submit(SessionChoice.For(entry));
    }
}

/// <summary>要一段文字。</summary>
sealed partial class InputForm : Component
{
    readonly InputDialog _dialog;
    string _value;

    public InputForm(InputDialog dialog) => (_dialog, _value) = (dialog, dialog.Value);

    protected override Node Build() => new Div
    {
        Class = "sh-dialog-body",
        Children =
        {
            DialogLayer.Field(_dialog.Label, new TextBox { DefaultText = _dialog.Value, Watermark = _dialog.Watermark, TextChanged = value => _value = value, OnSubmit = _ => Submit() }),
            DialogLayer.Buttons(("确定", Submit, true), ("取消", _dialog.Cancel, false)),
        },
    };

    void Submit()
    {
        string value = _value.Trim();
        if (_dialog.Required && value.Length == 0) return;   // 必填的还空着：不关对话框
        _dialog.Submit(value);
    }
}
