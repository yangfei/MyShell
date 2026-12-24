using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>高亮集对话框（工具 → 高亮集）：看、改、新建、删除关键字高亮集。改完点保存立刻写进高亮集目录。</summary>
public sealed class HighlightSetsDialog : DialogRequest<bool>
{
    public HighlightSetsDialog() => Title = "突出显示集";

    protected override bool CancelledResult => false;
}

/// <summary>高亮集的表单：左边是高亮集列表，右边是选中集合的规则列表和选中规则的编辑框。</summary>
public sealed partial class HighlightSetsForm : Component
{
    public HighlightSetsForm() { }

    public HighlightSetsForm(HighlightSetsDialog dialog) => Dialog = dialog;

    public HighlightSetsDialog Dialog { get; set; } = null!;

    [State] private string _selectedSetName = "";
    [State] private int _selectedRule = -1;
    [State] private int _revision;

    HighlightSet? _editing;      // 正在编辑的集合副本
    string _editingFor = "";     // 这份副本是从哪个名字的集合复制出来的（改名保存时要删掉旧文件）

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;   // 规则内容改了以后重建：列表和标题跟着变
        var sets = workspace.HighlightSetsList;
        var selected = sets.FirstOrDefault(set => set.Name.Equals(SelectedSetName, StringComparison.OrdinalIgnoreCase)) ?? sets.FirstOrDefault();
        if (selected is not null && (_editing is null || !string.Equals(_editingFor, selected.Name, StringComparison.OrdinalIgnoreCase)))
        {
            _editingFor = selected.Name;
            _editing = selected.Clone();
        }

        var root = new Div { Class = "sh-schemes" };

        // 左边：高亮集列表
        var left = new Div { Class = "sh-scheme-left" };
        var list = new Div { Class = "sh-scheme-list" };
        foreach (var set in sets)
        {
            string name = set.Name;
            list.Children.Add(new Div
            {
                Key = name,
                Class = Cx("sh-scheme-item", ("is-active", selected is not null && name == selected.Name)),
                OnClick = _ =>
                {
                    SelectedSetName = name;
                    SelectedRule = -1;
                    _editing = null;
                },
                Children = { new Text(name) },
            });
        }
        if (sets.Count == 0) list.Children.Add(new Div { Class = "sh-scheme-item", Children = { new Text("（还没有高亮集）") } });
        left.Children.Add(list);
        var setButtons = new Div { Class = "sh-scheme-buttons" };
        setButtons.Children.Add(new ButtonCtl { Children = [new Text("新建(N)")], OnClick = _ => CreateSet(workspace) });
        setButtons.Children.Add(new ButtonCtl { Children = [new Text("删除(D)")], OnClick = _ => { if (selected is not null) DeleteSet(workspace, selected); } });
        left.Children.Add(setButtons);
        root.Children.Add(left);

        var main = new Div { Class = "sh-scheme-main" };
        root.Children.Add(main);
        if (selected is null || _editing is null)
        {
            main.Children.Add(new Div { Class = "sh-dialog-text", Children = { new Text("点左边的「新建」建一个高亮集，然后添加关键词和颜色。") } });
            var emptyButtons = new Div { Class = "sh-scheme-buttons" };
            emptyButtons.Children.Add(new ButtonCtl { Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
            main.Children.Add(emptyButtons);
            return root;
        }
        var editing = _editing;
        int ruleIndex = SelectedRule >= 0 && SelectedRule < editing.Rules.Count ? SelectedRule : -1;

        main.Children.Add(DialogLayer.Field("集合名称(N):", new TextBoxCtl
        {
            Key = "setname:" + _editingFor,
            DefaultText = editing.Name,
            TextChanged = value => editing.Name = value.Trim(),
        }));

        // 规则列表
        main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("规则（从上到下按顺序匹配，同一个格子先匹配上的规则算数）") } });
        var rules = new Div { Class = "sh-scheme-list sh-rule-list" };
        for (int i = 0; i < editing.Rules.Count; i++)
        {
            int index = i;
            var rule = editing.Rules[index];
            string label = (rule.Enabled ? "" : "（停用）") + (rule.Keyword.Length == 0 ? "（新规则）" : rule.Keyword)
                + (string.IsNullOrWhiteSpace(rule.Description) ? "" : " — " + rule.Description);
            rules.Children.Add(new Div
            {
                Key = index,
                Class = Cx("sh-scheme-item", ("is-active", index == ruleIndex)),
                OnClick = _ => SelectedRule = index,
                Children = { new Text(label) },
            });
        }
        if (editing.Rules.Count == 0) rules.Children.Add(new Div { Class = "sh-scheme-item", Children = { new Text("（还没有规则）") } });
        main.Children.Add(rules);
        var ruleButtons = new Div { Class = "sh-scheme-buttons" };
        ruleButtons.Children.Add(new ButtonCtl
        {
            Children = [new Text("添加规则(A)")],
            OnClick = _ =>
            {
                editing.Rules.Add(new HighlightRule { Keyword = "", TextColor = "#ff5555", Bold = true });
                SelectedRule = editing.Rules.Count - 1;
                Revision = Revision + 1;
            },
        });
        ruleButtons.Children.Add(new ButtonCtl
        {
            Children = [new Text("删除规则(R)")],
            OnClick = _ =>
            {
                if (ruleIndex < 0) return;
                editing.Rules.RemoveAt(ruleIndex);
                SelectedRule = -1;
                Revision = Revision + 1;
            },
        });
        main.Children.Add(ruleButtons);

        // 选中规则的编辑框
        if (ruleIndex >= 0)
        {
            var rule = editing.Rules[ruleIndex];
            main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("选中的规则") } });
            main.Children.Add(DialogLayer.Field("关键字(K):", new TextBoxCtl
            {
                Key = "kw:" + _editingFor + ":" + ruleIndex,
                DefaultText = rule.Keyword,
                Watermark = rule.UseRegex ? @"例如 \d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}" : "要标出来的文字",
                TextChanged = value => { rule.Keyword = value; Revision = Revision + 1; },
            }));
            main.Children.Add(DialogLayer.Field("描述(D):", new TextBoxCtl
            {
                Key = "desc:" + _editingFor + ":" + ruleIndex,
                DefaultText = rule.Description ?? "",
                Watermark = "这条规则是干什么的（可以不填）",
                TextChanged = value => rule.Description = value.Length > 0 ? value : null,
            }));
            var colors = new Div { Class = "sh-dialog-row" };
            colors.Children.Add(new Div { Class = "sh-dialog-label", Children = { new Text("文字颜色(T):") } });
            colors.Children.Add(ColorInput("text:" + ruleIndex, rule.TextColor, "不改", value => rule.TextColor = value));
            colors.Children.Add(new Div { Class = "sh-dialog-label", Style = "margin-left: 14px;", Children = { new Text("背景颜色(B):") } });
            colors.Children.Add(ColorInput("back:" + ruleIndex, rule.BackColor, "不改", value => rule.BackColor = value));
            main.Children.Add(colors);
            main.Children.Add(new Div
            {
                Class = "sh-rule-checks",
                Children =
                {
                    Toggle("正则表达式(X)", rule.UseRegex, value => rule.UseRegex = value),
                    Toggle("区分大小写(C)", rule.CaseSensitive, value => rule.CaseSensitive = value),
                    Toggle("加粗(B)", rule.Bold, value => rule.Bold = value),
                    Toggle("斜体(I)", rule.Italic, value => rule.Italic = value),
                    Toggle("下划线(U)", rule.Underline, value => rule.Underline = value),
                    Toggle("删除线(S)", rule.Strikeout, value => rule.Strikeout = value),
                    Toggle("启用(E)", rule.Enabled, value => rule.Enabled = value),
                },
            });
        }

        var buttons = new Div { Class = "sh-scheme-buttons" };
        buttons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("保存(S)")], IsAccent = true, OnClick = _ => SaveSet(workspace, editing) });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
        main.Children.Add(buttons);
        return root;
    }

    TextBoxCtl ColorInput(string id, string? value, string placeholder, Action<string?> set) => new()
    {
        Key = "color:" + _editingFor + ":" + id,
        Class = "sh-rule-color",
        DefaultText = value ?? "",
        Watermark = placeholder,
        TextChanged = text =>
        {
            string trimmed = text.Trim();
            if (trimmed.Length == 0) { set(null); Revision = Revision + 1; return; }
            if (TerminalPalette.NormalizeColor(trimmed) is { } hex) { set(hex); Revision = Revision + 1; }
        },
    };

    static CheckBoxCtl Toggle(string text, bool value, Action<bool> set) =>
        new() { DefaultIsChecked = value, IsCheckedChanged = changed => set(changed == true), Children = [new Text(text)] };

    void CreateSet(WorkspaceStore workspace)
    {
        string name = "新高亮集";
        for (int i = 2; workspace.HighlightSetsList.Any(set => set.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = "新高亮集 " + i;
        try
        {
            workspace.HighlightSets.Save(new HighlightSet { Name = name });
            workspace.ReloadHighlightSets();
            _editingFor = "";
            _editing = null;
            SelectedSetName = name;
            SelectedRule = -1;
            workspace.ShowNotice($"已新建高亮集「{name}」，添加规则后点「保存」");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workspace.ShowNotice("高亮集存不了：" + error.Message, isError: true);
        }
    }

    void DeleteSet(WorkspaceStore workspace, HighlightSet selected)
    {
        try
        {
            workspace.HighlightSets.Delete(selected.Name);
            workspace.ReloadHighlightSets();
            workspace.SettingsVersion.Update(version => version + 1);
            _editingFor = "";
            _editing = null;
            SelectedSetName = "";
            SelectedRule = -1;
            workspace.ShowNotice($"已删除高亮集「{selected.Name}」");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            workspace.ShowNotice("删不掉：" + error.Message, isError: true);
        }
    }

    void SaveSet(WorkspaceStore workspace, HighlightSet editing)
    {
        string name = editing.Name.Trim();
        if (name.Length == 0)
        {
            workspace.ShowNotice("高亮集需要名字", isError: true);
            return;
        }
        editing.Name = name;
        try
        {
            string oldName = _editingFor;
            workspace.HighlightSets.Save(editing);
            if (!name.Equals(oldName, StringComparison.OrdinalIgnoreCase)) workspace.HighlightSets.Delete(oldName);
            workspace.ReloadHighlightSets();
            workspace.SettingsVersion.Update(version => version + 1);
            _editingFor = name;
            SelectedSetName = name;
            workspace.ShowNotice($"高亮集「{name}」已保存");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workspace.ShowNotice("高亮集存不了：" + error.Message, isError: true);
        }
    }
}