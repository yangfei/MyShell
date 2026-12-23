using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Dialogs;

/// <summary>按键映射里的一个操作：操作标识、显示名称、默认按键文字。</summary>
public sealed record KeyMapOperation(string Id, string Title, string DefaultKeys);

/// <summary>
/// 按键映射对话框（工具 → 按键映射）：列出全部操作，可以按下组合键录入新按键或恢复默认。
/// 确定时交出一份「与默认不同」的按键映射（操作标识 → 按键文字），由工作区写进设置并立即生效。
/// </summary>
public sealed class KeyMapDialog : DialogRequest<Dictionary<string, string>?>
{
    readonly Dictionary<string, string> _edited = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _extras = new(StringComparer.Ordinal);
    readonly HashSet<string> _knownIds;

    /// <param name="current">设置里现有的按键映射；为空时全部按默认表。</param>
    public KeyMapDialog(IReadOnlyDictionary<string, string>? current = null)
    {
        Title = "按键映射";
        // 按 XshellDefaults 的先后顺序去重：同一个操作（切换标签、快速命令等）只列一次
        var operations = new List<KeyMapOperation>();
        var defaults = new ShortcutMap(ShellCommands.XshellDefaults);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shortcut in ShellCommands.XshellDefaults)
        {
            if (!seen.Add(shortcut.Id)) continue;
            operations.Add(new KeyMapOperation(shortcut.Id, shortcut.Title, defaults.GestureFor(shortcut.Id) ?? ""));
        }
        Operations = operations;
        _knownIds = seen;

        if (current is null) return;
        foreach (var (id, text) in current)
        {
            if (!TryCanonical(text, out string canonical)) continue;
            if (_knownIds.Contains(id))
            {
                if (!string.Equals(canonical, DefaultKeysFor(id), StringComparison.Ordinal)) _edited[id] = canonical;
            }
            else
            {
                // 会话表里认不得的操作（别的版本留下的）：原样保留，不要因为保存一次映射就丢掉
                _extras[id] = canonical;
            }
        }
    }

    /// <summary>可以映射的操作（按默认快捷键表的顺序，按操作标识去重）。</summary>
    public IReadOnlyList<KeyMapOperation> Operations { get; }

    /// <summary>某个操作的默认按键文字。</summary>
    public string DefaultKeysFor(string id) =>
        Operations.FirstOrDefault(op => op.Id == id)?.DefaultKeys ?? "";

    /// <summary>某个操作现在生效的按键文字（改过的优先，否则是默认）。</summary>
    public string KeysFor(string id) =>
        _edited.TryGetValue(id, out string? custom) ? custom : DefaultKeysFor(id);

    /// <summary>这个操作是否改成了默认以外的按键。</summary>
    public bool IsCustom(string id) => _edited.ContainsKey(id);

    /// <summary>
    /// 给一个操作录入新按键；成功时返回空，失败（按键不可用、和别的操作冲突）时返回给用户看的说明。
    /// 录入的正好是默认按键时，等同于恢复默认。
    /// </summary>
    public string? TrySetKey(string id, PhysicalKey key, KeyModifiers modifiers)
    {
        if (key == PhysicalKey.Unknown || PhysicalKeys.IsModifier(key)) return "这个键不能用作快捷键。";
        if (!_knownIds.Contains(id)) return "没有这个操作。";
        string text = KeyText(key, modifiers);
        foreach (var operation in Operations)
        {
            if (operation.Id == id) continue;
            if (string.Equals(KeysFor(operation.Id), text, StringComparison.Ordinal))
                return $"按键「{text}」已经分配给「{operation.Title}」，请换一个组合。";
        }
        if (string.Equals(text, DefaultKeysFor(id), StringComparison.Ordinal)) _edited.Remove(id);
        else _edited[id] = text;
        return null;
    }

    /// <summary>清除某个操作的自定义按键，恢复成默认。</summary>
    public void ClearKey(string id) => _edited.Remove(id);

    /// <summary>全部恢复成默认按键。</summary>
    public void ResetAll() => _edited.Clear();

    /// <summary>与默认不同的项（操作标识 → 按键文字）；确定后写进设置。</summary>
    public Dictionary<string, string> BuildOverrides()
    {
        var result = new Dictionary<string, string>(_extras, StringComparer.Ordinal);
        foreach (var (id, text) in _edited)
        {
            if (!string.Equals(text, DefaultKeysFor(id), StringComparison.Ordinal)) result[id] = text;
        }
        return result;
    }

    protected override Dictionary<string, string>? CancelledResult => null;

    /// <summary>按键与修饰键写成设置里保存的文字（修饰键按 Ctrl、Shift、Alt、Meta 的顺序）。</summary>
    public static string KeyText(PhysicalKey key, KeyModifiers modifiers) =>
        new Shortcut("", "", key, Normalize(modifiers)).Keys;

    static KeyModifiers Normalize(KeyModifiers modifiers) =>
        (ShortcutMap.NormalizeModifiers(modifiers) & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta));

    static bool TryCanonical(string? text, out string canonical)
    {
        if (ShortcutMap.TryParseKeys(text, out var key, out var modifiers))
        {
            canonical = KeyText(key, modifiers);
            return true;
        }
        canonical = "";
        return false;
    }
}

/// <summary>按键映射的表单：左边是操作列表，右边显示选中操作的当前按键并接收新的组合键。</summary>
public sealed partial class KeyMapForm : Component
{
    public KeyMapForm() { }

    public KeyMapForm(KeyMapDialog dialog)
    {
        Dialog = dialog;
        _selectedId = dialog.Operations.Count > 0 ? dialog.Operations[0].Id : "";
    }

    public KeyMapDialog Dialog { get; set; } = null!;

    [State] private string _selectedId = "";
    [State] private int _revision;
    readonly Ref<Element> _capture = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;

        var root = new Div { Class = "sh-keymap" };

        // 左边：全部操作（名称 + 当前按键）
        var list = new Div { Class = "sh-scheme-list sh-keymap-list" };
        foreach (var operation in Dialog.Operations)
        {
            var op = operation;
            var row = new Div
            {
                Key = op.Id,
                Class = Cx("sh-keymap-item", ("is-active", op.Id == SelectedId)),
                Role = Role.Option,
                OnClick = _ => Select(op.Id),
            };
            row.Children.Add(new Div { Class = "sh-keymap-name", Children = { new Text(op.Title) } });
            var keys = new Div
            {
                Class = Cx("sh-keymap-keys", ("is-custom", Dialog.IsCustom(op.Id))),
                Children = { new Text(Dialog.KeysFor(op.Id)) },
            };
            row.Children.Add(keys);
            list.Children.Add(row);
        }
        root.Children.Add(list);

        // 右边：选中的操作、当前按键、录入区
        var main = new Div { Class = "sh-scheme-main sh-keymap-main" };
        var selected = Dialog.Operations.FirstOrDefault(op => op.Id == SelectedId);
        if (selected is null)
        {
            main.Children.Add(new Div { Class = "sh-dialog-text", Children = { new Text("在左边选一个操作，然后按下新的组合键。") } });
        }
        else
        {
            main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("选中的操作") } });
            main.Children.Add(new Div { Class = "sh-keymap-title", Children = { new Text(selected.Title) } });
            string current = Dialog.KeysFor(selected.Id);
            var currentRow = new Div { Class = "sh-keymap-current" };
            currentRow.Children.Add(new Text("当前按键："));
            currentRow.Children.Add(new Div
            {
                Class = Cx("sh-keymap-current-keys", ("is-custom", Dialog.IsCustom(selected.Id))),
                Children = { new Text(current) },
            });
            currentRow.Children.Add(new Text(Dialog.IsCustom(selected.Id) ? "（自定义）" : "（默认）"));
            main.Children.Add(currentRow);

            var capture = new Div
            {
                Ref = _capture,
                Class = "sh-keymap-capture",
                Role = Role.Button,
                TabIndex = 0,
                AriaLabel = "按下新的组合键",
                OnKeyDown = e => Capture(e, workspace, selected.Id),
                Children = { new Text("点击这里，然后按下新的组合键（例如 Ctrl+Alt+K）") },
            };
            main.Children.Add(capture);

            var actionButtons = new Div { Class = "sh-scheme-buttons" };
            actionButtons.Children.Add(new ButtonCtl
            {
                Children = [new Text("清除(C)")],
                OnClick = _ =>
                {
                    Dialog.ClearKey(selected.Id);
                    Revision = Revision + 1;
                    FocusCapture();
                },
            });
            actionButtons.Children.Add(new ButtonCtl
            {
                Children = [new Text("恢复默认(R)")],
                OnClick = _ =>
                {
                    Dialog.ResetAll();
                    Revision = Revision + 1;
                    FocusCapture();
                },
            });
            actionButtons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
            main.Children.Add(actionButtons);
        }

        var footer = new Div { Class = "sh-dialog-buttons" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("确定")], IsAccent = true, OnClick = _ => Dialog.Submit(Dialog.BuildOverrides()) });
        footer.Children.Add(new ButtonCtl { Children = [new Text("取消")], OnClick = _ => Dialog.Cancel() });
        main.Children.Add(footer);
        root.Children.Add(main);

        string selectedId = SelectedId;
        UseEffect(() =>
        {
            if (selectedId.Length > 0) FocusCapture();
            return null;
        }, selectedId);
        return root;
    }

    void Select(string id)
    {
        SelectedId = id;
        FocusCapture();
    }

    void FocusCapture() => Root?.RequestAfterLayout(() => _capture.Current?.Focus());

    void Capture(KeyEvent e, WorkspaceStore workspace, string id)
    {
        // Esc 留给对话框自己处理（关闭对话框），不当成快捷键
        if (e.Key == "Escape") return;
        if (PhysicalKeys.IsModifier(e.PhysicalKey)) return;
        // 字母按当前布局的逻辑键记（与快捷键表的查表方式一致）
        var key = Shortcuts.ShortcutKey(e.PhysicalKey, e.Key);
        if (key == PhysicalKey.Unknown) return;
        var modifiers = ShortcutMap.NormalizeModifiers(e.Modifiers) & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);
        string? error = Dialog.TrySetKey(id, key, modifiers);
        if (error is not null) workspace.ShowNotice(error, isError: true);
        Revision = Revision + 1;
        FocusCapture();
        e.PreventDefault();
        e.StopPropagation();
    }
}
