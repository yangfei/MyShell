using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Config;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>配色方案对话框（工具 → 配色方案）：看、改、新建、删除配色方案。改完点保存立刻写进配色目录。</summary>
public sealed class ColorSchemesDialog : DialogRequest<bool>
{
    public ColorSchemesDialog() => Title = "配色方案";

    protected override bool CancelledResult => false;
}

/// <summary>配色方案的表单：左边是方案列表，右边是选中方案的各项颜色和预览。</summary>
public sealed partial class ColorSchemesForm : Component
{
    static readonly string[] BaseNames = ["黑", "红", "绿", "黄", "蓝", "品红", "青", "白"];
    static readonly string[] BrightNames = ["亮黑", "亮红", "亮绿", "亮黄", "亮蓝", "亮品红", "亮青", "亮白"];

    public ColorSchemesForm() { }

    public ColorSchemesForm(ColorSchemesDialog dialog) => Dialog = dialog;

    public ColorSchemesDialog Dialog { get; set; } = null!;

    [State] private string _selectedName = "";
    [State] private int _revision;

    TerminalPalette? _editing;       // 正在编辑的副本
    string _editingFor = "";         // 这份副本是从哪个名字的方案复制出来的（改名保存时要删掉旧文件）

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        _ = Revision;   // 改了颜色值以后重建：色块和预览跟着变
        var palettes = workspace.PalettesList;
        if (palettes.Count == 0)
            return new Div { Class = "sh-dialog-body", Children = { new Text("配色目录里没有可用的配色方案。"), DialogLayer.Buttons(("关闭", () => Dialog.Submit(true), true)) } };

        var selected = palettes.FirstOrDefault(p => p.Name.Equals(SelectedName, StringComparison.OrdinalIgnoreCase));
        if (selected is null || !string.Equals(_editingFor, selected.Name, StringComparison.OrdinalIgnoreCase))
        {
            selected ??= palettes[0];
            _editingFor = selected.Name;
            _editing = selected.Clone();
        }
        var editing = _editing!;

        var root = new Div { Class = "sh-schemes" };

        // 左边：方案列表
        var list = new Div { Class = "sh-scheme-list" };
        foreach (var palette in palettes)
        {
            string name = palette.Name;
            list.Children.Add(new Div
            {
                Key = name,
                Class = Cx("sh-scheme-item", ("is-active", name == selected.Name)),
                OnClick = _ => SelectedName = name,
                Children = { new Text(name) },
            });
        }
        root.Children.Add(list);

        // 右边：编辑
        var main = new Div { Class = "sh-scheme-main" };
        main.Children.Add(DialogLayer.Field("方案名称(N):", new TextBoxCtl
        {
            Key = "name:" + _editingFor,
            DefaultText = editing.Name,
            TextChanged = value => editing.Name = value.Trim(),
        }));

        main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("界面颜色") } });
        var ui = new Div { Class = "sh-scheme-grid" };
        ui.Children.Add(ColorField("前景", "foreground", editing.Foreground, "", value => editing.Foreground = value ?? "#e5e5e5"));
        ui.Children.Add(ColorField("背景", "background", editing.Background, "", value => editing.Background = value ?? "#000000"));
        ui.Children.Add(ColorField("光标", "cursor", editing.Cursor, "跟随前景", value => editing.Cursor = value));
        ui.Children.Add(ColorField("加粗", "bold", editing.Bold, "跟随前景", value => editing.Bold = value));
        ui.Children.Add(ColorField("选区背景", "selection", editing.SelectionBackground, "默认", value => editing.SelectionBackground = value));
        main.Children.Add(ui);

        main.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("标准色（16 色）") } });
        var colors = new Div { Class = "sh-scheme-grid" };
        for (int i = 0; i < 16; i++)
        {
            int index = i;
            string label = i < 8 ? BaseNames[i] : BrightNames[i - 8];
            colors.Children.Add(ColorField(label, "color" + i, editing.Colors[i], "#000000", value => editing.Colors[index] = value ?? "#000000"));
        }
        main.Children.Add(colors);

        // 预览
        var preview = new Div
        {
            Class = "sh-scheme-preview",
            Style = $"background: {CssColor(editing.Background, "#000000")}; color: {CssColor(editing.Foreground, "#e5e5e5")};",
        };
        preview.Children.Add(new Text("示例文本：The quick brown fox 0123456789 · 你好，世界"));
        preview.Children.Add(new Div
        {
            Style = $"color: {CssColor(editing.Bold ?? editing.Foreground, "#ffffff")}; font-weight: bold;",
            Children = { new Text("加粗示例 Bold Text") },
        });
        var blocks = new Div { Class = "sh-scheme-preview-colors" };
        for (int i = 0; i < 16; i++)
            blocks.Children.Add(new Div { Style = $"background: {CssColor(editing.Colors[i], "#000000")};" });
        preview.Children.Add(blocks);
        main.Children.Add(preview);

        // 按钮
        var buttons = new Div { Class = "sh-scheme-buttons" };
        buttons.Children.Add(new ButtonCtl { Children = [new Text("新建(N)")], OnClick = _ => CreatePalette(workspace, selected) });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("删除(D)")], OnClick = _ => DeletePalette(workspace, selected) });
        buttons.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("保存(S)")], IsAccent = true, OnClick = _ => SavePalette(workspace, editing) });
        buttons.Children.Add(new ButtonCtl { Children = [new Text("关闭")], OnClick = _ => Dialog.Submit(true) });
        main.Children.Add(buttons);
        root.Children.Add(main);
        return root;
    }

    /// <summary>一项颜色：名字、色块、十六进制输入框。输入合法的颜色就更新色块与预览；清空表示用默认（<paramref name="set"/> 收到空）。</summary>
    Div ColorField(string label, string id, string? value, string placeholder, Action<string?> set)
    {
        var field = new Div { Class = "sh-color-field" };
        field.Children.Add(new Div { Class = "sh-color-label", Children = { new Text(label) } });
        field.Children.Add(new Div { Class = "sh-color-swatch", Style = $"background: {CssColor(value, "#808080")};" });
        field.Children.Add(new TextBoxCtl
        {
            Key = "color:" + _editingFor + ":" + id,
            DefaultText = value ?? "",
            Watermark = placeholder,
            TextChanged = text =>
            {
                string trimmed = text.Trim();
                if (trimmed.Length == 0) { set(null); Revision = Revision + 1; return; }
                if (TerminalPalette.NormalizeColor(trimmed) is { } hex) { set(hex); Revision = Revision + 1; }
            },
        });
        return field;
    }

    static string CssColor(string? value, string fallback) => TerminalPalette.NormalizeColor(value ?? "") ?? fallback;

    void SavePalette(WorkspaceStore workspace, TerminalPalette editing)
    {
        string name = editing.Name.Trim();
        if (name.Length == 0)
        {
            workspace.ShowNotice("配色方案需要名字", isError: true);
            return;
        }
        editing.Name = name;
        try
        {
            string oldName = _editingFor;
            workspace.Palettes.Save(editing);
            // 改了名字：把原来那份删掉（内置的删不掉也不用删）
            if (!name.Equals(oldName, StringComparison.OrdinalIgnoreCase)) workspace.Palettes.Delete(oldName);
            workspace.ReloadPalettes();
            workspace.SettingsVersion.Update(version => version + 1);
            _editingFor = name;
            SelectedName = name;
            workspace.ShowNotice($"配色方案「{name}」已保存");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workspace.ShowNotice("配色保存不了：" + error.Message, isError: true);
        }
    }

    void CreatePalette(WorkspaceStore workspace, TerminalPalette basis)
    {
        var copy = basis.Clone();
        string name = "新配色";
        for (int i = 2; workspace.PalettesList.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = "新配色 " + i;
        copy.Name = name;
        try
        {
            workspace.Palettes.Save(copy);
            workspace.ReloadPalettes();
            _editingFor = "";
            SelectedName = name;
            workspace.ShowNotice($"已新建配色方案「{name}」，改好之后点「保存」");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workspace.ShowNotice("配色保存不了：" + error.Message, isError: true);
        }
    }

    void DeletePalette(WorkspaceStore workspace, TerminalPalette selected)
    {
        if (PaletteStore.BuiltIn.Any(p => p.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase)))
        {
            workspace.ShowNotice("内置的配色方案不能删除", isError: true);
            return;
        }
        try
        {
            workspace.Palettes.Delete(selected.Name);
            workspace.ReloadPalettes();
            workspace.SettingsVersion.Update(version => version + 1);
            _editingFor = "";
            SelectedName = "";
            workspace.ShowNotice($"已删除配色方案「{selected.Name}」");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            workspace.ShowNotice("删不掉：" + error.Message, isError: true);
        }
    }
}