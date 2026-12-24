using AwAUI.Platform;
using MyShell.App.Dialogs;
using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>按键文字的解析、按设置覆盖/追加快捷键、按键映射对话框的编辑逻辑。</summary>
public sealed class ShortcutMapTests
{
    // ------------------------------------------------------------ 按键文字解析

    [Theory]
    [InlineData("Ctrl+Shift+T", PhysicalKey.KeyT, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData("Alt+1", PhysicalKey.Digit1, KeyModifiers.Alt)]
    [InlineData("Pause", PhysicalKey.Pause, KeyModifiers.None)]
    [InlineData("F1", PhysicalKey.F1, KeyModifiers.None)]
    [InlineData("Ctrl+Alt+]", PhysicalKey.BracketRight, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData("Ctrl+Shift+Alt+[", PhysicalKey.BracketLeft, KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt)]
    [InlineData("Ctrl+Shift+Tab", PhysicalKey.Tab, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData("Shift+Insert", PhysicalKey.Insert, KeyModifiers.Shift)]
    [InlineData("Shift+PageUp", PhysicalKey.PageUp, KeyModifiers.Shift)]
    [InlineData("Alt+Left", PhysicalKey.ArrowLeft, KeyModifiers.Alt)]
    [InlineData("Ctrl+,", PhysicalKey.Comma, KeyModifiers.Control)]
    [InlineData("Ctrl+Shift+F4", PhysicalKey.F4, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData("ctrl+alt+o", PhysicalKey.KeyO, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData("Alt+KeyO", PhysicalKey.KeyO, KeyModifiers.Alt)]
    [InlineData("Shift+Alt+Enter", PhysicalKey.Enter, KeyModifiers.Shift | KeyModifiers.Alt)]
    [InlineData("Meta+Space", PhysicalKey.Space, KeyModifiers.Meta)]
    public void 按键文字解析回物理键与修饰键(string text, PhysicalKey expectedKey, KeyModifiers expectedModifiers)
    {
        Assert.True(ShortcutMap.TryParseKeys(text, out var key, out var modifiers));
        Assert.Equal(expectedKey, key);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal((expectedKey, expectedModifiers), ShortcutMap.ParseKeys(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("不认识")]
    [InlineData("A+B")]
    [InlineData("123")]
    public void 认不出的按键文字解析失败(string? text)
    {
        Assert.False(ShortcutMap.TryParseKeys(text, out _, out _));
    }

    [Fact]
    public void 默认表里的每个快捷键文字都能解析回原来的按键()
    {
        foreach (var shortcut in ShellCommands.XshellDefaults)
        {
            Assert.True(ShortcutMap.TryParseKeys(shortcut.Keys, out var key, out var modifiers), shortcut.Keys);
            Assert.Equal(shortcut.Key, key);
            Assert.Equal(shortcut.Modifiers, modifiers);
        }
    }

    // ------------------------------------------------------------ 按设置覆盖/追加

    [Fact]
    public void 覆盖已有操作的快捷键_原来的默认按键不再生效()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        map.ApplyOverrides(new Dictionary<string, string> { [ShellCommands.OpenSession] = "Ctrl+Alt+O" });

        Assert.Equal(ShellCommands.OpenSession, map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Control | KeyModifiers.Alt)?.Id);
        Assert.Null(map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt));
        Assert.Equal("Ctrl+Alt+O", map.GestureFor(ShellCommands.OpenSession));
        // 其他操作的默认按键不受影响
        Assert.Equal(ShellCommands.NewSession, map.Find(PhysicalKey.KeyN, "n", KeyModifiers.Alt)?.Id);
        Assert.Equal(ShellCommands.OpenSession, Assert.Single(map.All, s => s.Id == ShellCommands.OpenSession).Id);
    }

    [Fact]
    public void 给没有默认快捷键的操作追加快捷键()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        Assert.Null(map.GestureFor(ShellCommands.OpenKeyMap));

        map.ApplyOverrides(new Dictionary<string, string> { [ShellCommands.OpenKeyMap] = "Ctrl+Alt+K" });

        Assert.Equal(ShellCommands.OpenKeyMap, map.Find(PhysicalKey.KeyK, "k", KeyModifiers.Control | KeyModifiers.Alt)?.Id);
        Assert.Equal("Ctrl+Alt+K", map.GestureFor(ShellCommands.OpenKeyMap));
    }

    [Fact]
    public void 覆盖参数化操作时沿用原来的参数()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        map.ApplyOverrides(new Dictionary<string, string>
        {
            [ShellCommands.QuickCommand] = "Ctrl+Alt+F1",
            [ShellCommands.MoveSessionTab] = "Ctrl+Alt+1",
        });

        var quick = map.Find(PhysicalKey.F1, "F1", KeyModifiers.Control | KeyModifiers.Alt);
        Assert.Equal(ShellCommands.QuickCommand, quick?.Id);
        Assert.Equal(1, quick?.Argument);
        var move = map.Find(PhysicalKey.Digit1, "1", KeyModifiers.Control | KeyModifiers.Alt);
        Assert.Equal(ShellCommands.MoveSessionTab, move?.Id);
        Assert.Equal(1, move?.Argument);
        Assert.Null(map.Find(PhysicalKey.F2, "F2", KeyModifiers.Control));
        Assert.Null(map.Find(PhysicalKey.Digit2, "2", KeyModifiers.Alt));
    }

    [Fact]
    public void 覆盖表里的写法认不出时忽略_照用默认表()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        map.ApplyOverrides(new Dictionary<string, string>
        {
            [ShellCommands.OpenSession] = "不是按键",
            [ShellCommands.NewSession] = "",
        });

        Assert.Equal(ShellCommands.OpenSession, map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt)?.Id);
        Assert.Equal(ShellCommands.NewSession, map.Find(PhysicalKey.KeyN, "n", KeyModifiers.Alt)?.Id);
    }

    [Fact]
    public void 清掉覆盖表后恢复默认按键()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        map.ApplyOverrides(new Dictionary<string, string> { [ShellCommands.OpenSession] = "Ctrl+Alt+O" });
        map.ApplyOverrides(new Dictionary<string, string>());

        Assert.Equal(ShellCommands.OpenSession, map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt)?.Id);
        Assert.Null(map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Control | KeyModifiers.Alt));
        Assert.Equal("Alt+O", map.GestureFor(ShellCommands.OpenSession));
    }

    [Fact]
    public void 构造时就能带入覆盖表_覆盖项顶掉和它冲突的默认按键()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults, new Dictionary<string, string>
        {
            [ShellCommands.NewSession] = "Alt+O",   // Alt+O 原本是「打开会话」
        });

        Assert.Equal(ShellCommands.NewSession, map.Find(PhysicalKey.KeyO, "o", KeyModifiers.Alt)?.Id);
        Assert.Null(map.Find(PhysicalKey.KeyN, "n", KeyModifiers.Alt));
    }

    // ------------------------------------------------------------ 按键映射对话框

    [Fact]
    public void 按键映射对话框按操作去重列出默认按键()
    {
        var dialog = new KeyMapDialog();

        Assert.Equal(ShellCommands.XshellDefaults.Select(s => s.Id).Distinct().Count(), dialog.Operations.Count);
        Assert.Single(dialog.Operations, op => op.Id == ShellCommands.QuickCommand);
        Assert.Single(dialog.Operations, op => op.Id == ShellCommands.MoveSessionTab);
        Assert.Equal("移到到第 1 个会话标签".Replace("移到到", "移动到"), dialog.Operations.First(op => op.Id == ShellCommands.MoveSessionTab).Title);
        Assert.Equal("Alt+1", dialog.DefaultKeysFor(ShellCommands.MoveSessionTab));
        Assert.Equal("Ctrl+F1", dialog.DefaultKeysFor(ShellCommands.QuickCommand));
        Assert.Equal("Alt+O", dialog.KeysFor(ShellCommands.OpenSession));
        Assert.False(dialog.IsCustom(ShellCommands.OpenSession));
    }

    [Fact]
    public void 按键映射对话框录入新按键_冲突时拒绝并给出说明()
    {
        var dialog = new KeyMapDialog();

        Assert.Null(dialog.TrySetKey(ShellCommands.OpenSession, PhysicalKey.KeyO, KeyModifiers.Control | KeyModifiers.Alt));
        Assert.Equal("Ctrl+Alt+O", dialog.KeysFor(ShellCommands.OpenSession));
        Assert.True(dialog.IsCustom(ShellCommands.OpenSession));
        Assert.Equal("Ctrl+Alt+O", dialog.BuildOverrides()[ShellCommands.OpenSession]);

        // Alt+A 已经分配给「总在最前」
        string? error = dialog.TrySetKey(ShellCommands.NewSession, PhysicalKey.KeyA, KeyModifiers.Alt);
        Assert.NotNull(error);
        Assert.Contains("总在最前", error);
        Assert.Equal("Alt+N", dialog.KeysFor(ShellCommands.NewSession));

        // 录入的正好是默认按键：等于恢复默认
        Assert.Null(dialog.TrySetKey(ShellCommands.OpenSession, PhysicalKey.KeyO, KeyModifiers.Alt));
        Assert.False(dialog.IsCustom(ShellCommands.OpenSession));
        Assert.Empty(dialog.BuildOverrides());
    }

    [Fact]
    public void 按键映射对话框清除与全部恢复默认()
    {
        var dialog = new KeyMapDialog();
        dialog.TrySetKey(ShellCommands.OpenSession, PhysicalKey.KeyO, KeyModifiers.Control | KeyModifiers.Alt);
        Assert.Null(dialog.TrySetKey(ShellCommands.NewSession, PhysicalKey.KeyN, KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt));
        Assert.Equal(2, dialog.BuildOverrides().Count);

        dialog.ClearKey(ShellCommands.OpenSession);
        Assert.Equal("Alt+O", dialog.KeysFor(ShellCommands.OpenSession));
        Assert.Single(dialog.BuildOverrides());

        dialog.ResetAll();
        Assert.Empty(dialog.BuildOverrides());
        Assert.Equal("Alt+N", dialog.KeysFor(ShellCommands.NewSession));
    }

    [Fact]
    public void 按键映射对话框确定结果只保留与默认不同和认不得的旧项()
    {
        var dialog = new KeyMapDialog(new Dictionary<string, string>
        {
            [ShellCommands.OpenSession] = "ctrl+alt+o",
            [ShellCommands.NewSession] = "Alt+N",         // 和默认一样：不写回去
            [ShellCommands.CloseTab] = "认不出",
            ["别的版本留下的"] = "Ctrl+F9",
        });
        dialog.TrySetKey(ShellCommands.Copy, PhysicalKey.KeyC, KeyModifiers.Control | KeyModifiers.Alt);

        var overrides = dialog.BuildOverrides();

        Assert.Equal("Ctrl+Alt+O", overrides[ShellCommands.OpenSession]);
        Assert.Equal("Ctrl+Alt+C", overrides[ShellCommands.Copy]);
        Assert.Equal("Ctrl+F9", overrides["别的版本留下的"]);
        Assert.False(overrides.ContainsKey(ShellCommands.NewSession));
        Assert.False(overrides.ContainsKey(ShellCommands.CloseTab));
    }

    [Fact]
    public async Task 按键映射对话框取消时没有结果()
    {
        var dialog = new KeyMapDialog();
        Assert.Equal("按键对应", dialog.Title);
        dialog.Cancel();
        Assert.Null(await dialog.Result);
    }
}