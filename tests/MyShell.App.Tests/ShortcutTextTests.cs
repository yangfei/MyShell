using AwAUI.Platform;
using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>快捷键写成给人看的文字（菜单右侧显示）。</summary>
public sealed class ShortcutTextTests
{
    [Theory]
    [InlineData(PhysicalKey.KeyO, KeyModifiers.Alt, "Alt+O")]
    [InlineData(PhysicalKey.KeyT, KeyModifiers.Alt, "Alt+T")]
    [InlineData(PhysicalKey.F4, KeyModifiers.Control | KeyModifiers.Shift, "Ctrl+Shift+F4")]
    [InlineData(PhysicalKey.Digit2, KeyModifiers.Alt, "Alt+2")]
    [InlineData(PhysicalKey.BracketRight, KeyModifiers.Control | KeyModifiers.Alt, "Ctrl+Alt+]")]
    [InlineData(PhysicalKey.BracketLeft, KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt, "Ctrl+Shift+Alt+[")]
    [InlineData(PhysicalKey.Tab, KeyModifiers.Control | KeyModifiers.Shift, "Ctrl+Shift+Tab")]
    [InlineData(PhysicalKey.Insert, KeyModifiers.Shift, "Shift+Insert")]
    [InlineData(PhysicalKey.PageUp, KeyModifiers.Shift, "Shift+PageUp")]
    [InlineData(PhysicalKey.Enter, KeyModifiers.Alt, "Alt+Enter")]
    [InlineData(PhysicalKey.Comma, KeyModifiers.Control, "Ctrl+,")]
    [InlineData(PhysicalKey.ArrowLeft, KeyModifiers.Alt, "Alt+Left")]
    [InlineData(PhysicalKey.ArrowUp, KeyModifiers.Shift, "Shift+Up")]
    public void 按键写成_Xshell_里的样子(PhysicalKey key, KeyModifiers modifiers, string text)
    {
        Assert.Equal(text, new Shortcut("test", "测试", key, modifiers).Keys);
    }

    [Fact]
    public void 默认表里的快捷键文字里没有枚举的名字()
    {
        // 以前字母键写成 KeyO、数字键写成 Digit2
        Assert.DoesNotContain(ShellCommands.XshellDefaults, s => s.Keys.Contains("Key") || s.Keys.Contains("Digit") || s.Keys.Contains("Arrow"));
    }

    [Fact]
    public void 菜单项上的快捷键文字_一个操作有几个键时写修饰键最少的()
    {
        var map = new ShortcutMap(ShellCommands.XshellDefaults);

        // Xshell 的菜单里「复制」写 Ctrl+Insert、「粘贴」写 Shift+Insert，不写另外那对 Ctrl+Shift+C / V
        Assert.Equal("Ctrl+Insert", map.GestureFor(ShellCommands.Copy));
        Assert.Equal("Shift+Insert", map.GestureFor(ShellCommands.Paste));
        Assert.Equal("Pause", map.GestureFor(ShellCommands.SendBreak));
        // 「Alt+数字」是同一个操作带参数：写参数最小的那个
        Assert.Equal("Alt+1", map.GestureFor(ShellCommands.MoveSessionTab));
        Assert.Equal("Ctrl+F1", map.GestureFor(ShellCommands.QuickCommand));
        Assert.Equal("Alt+O", map.GestureFor(ShellCommands.OpenSession));
        Assert.Equal("Alt+N", map.GestureFor(ShellCommands.NewSession));
        Assert.Equal("Ctrl+Alt+]", map.GestureFor(ShellCommands.ExitToLocalPrompt));
        Assert.Null(map.GestureFor("没有这个操作"));
    }
}
