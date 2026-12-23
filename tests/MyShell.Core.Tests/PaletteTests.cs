using System.Text;
using MyShell.Core.Config;
using MyShell.Core.Sessions;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Core.Tests;

public class PaletteTests
{
    const string XtermScs = "[Color Scheme]\r\ntext=e5e5e5\r\ncyan(bold)=55ffff\r\ntext(bold)=ffffff\r\nmagenta=bb00bb\r\ngreen=006400\r\ngreen(bold)=55ff55\r\nbackground=000000\r\ncyan=00cdcd\r\nred(bold)=ff5555\r\nyellow=c8af00\r\nmagenta(bold)=ff55ff\r\nyellow(bold)=fff555\r\nred=bb0000\r\nwhite=ebebeb\r\nblue(bold)=50beff\r\nwhite(bold)=ffffff\r\nblack=000000\r\nblue=1e90f5\r\nblack(bold)=555555\r\n";

    [Fact]
    public void 读得懂_Xshell的配色文件()
    {
        TerminalPalette palette = TerminalPalette.FromScs(XtermScs, "XTerm");

        Assert.Equal("#e5e5e5", palette.Foreground);
        Assert.Equal("#000000", palette.Background);
        Assert.Equal("#ffffff", palette.Bold);
        Assert.Equal("#bb0000", palette.Colors[1]);
        Assert.Equal("#ff5555", palette.Colors[9]);
        Assert.Equal("#1e90f5", palette.Colors[4]);
        Assert.Equal("#555555", palette.Colors[8]);
        Assert.Equal("#ffffff", palette.Colors[15]);
        Assert.Equal(TerminalPalette.Xterm.Colors, palette.Colors);
    }

    [Fact]
    public void 缺的标准色用默认的补上_认不出的行忽略()
    {
        TerminalPalette palette = TerminalPalette.FromScs("[Colors]\nred=#cc0000\nBackground=#1e1e1e\n乱写的一行\nblue=not-a-color\nCursor=00ff00\n", "小改");

        Assert.Equal("#cc0000", palette.Colors[1]);
        Assert.Equal("#1e1e1e", palette.Background);
        Assert.Equal("#00ff00", palette.Cursor);
        Assert.Equal(TerminalPalette.Xterm.Colors[4], palette.Colors[4]);
        Assert.Equal(TerminalPalette.Xterm.Foreground, palette.Foreground);
        Assert.Null(palette.Bold);
    }

    [Theory]
    [InlineData("e5e5e5", "#e5e5e5")]
    [InlineData("#E5E5E5", "#e5e5e5")]
    [InlineData("0xFF00FF", "#ff00ff")]
    [InlineData("f0f", "#ff00ff")]
    [InlineData("229, 229, 229", "#e5e5e5")]
    [InlineData("", null)]
    [InlineData("#12345", null)]
    [InlineData("hello", null)]
    public void 各种颜色写法都认(string text, string? expected)
    {
        Assert.Equal(expected, TerminalPalette.NormalizeColor(text));
    }

    [Fact]
    public void 套用到终端的调色板上()
    {
        var terminal = new Terminal(new NoopDelegate(), new TerminalOptions { Cols = 10, Rows = 4 });
        Color before = terminal.Palette[1];

        TerminalPalette.Light.ApplyTo(terminal);

        Assert.NotEqual(before.Red, terminal.Palette[1].Red);
        Assert.Equal(0xbb, terminal.Palette[1].Red);
        Assert.Equal(TerminalPalette.Light.Colors.Select(c => c.ToLowerInvariant()), terminal.Palette.Take(16).Select(c => $"#{c.Red:x2}{c.Green:x2}{c.Blue:x2}"));
        Assert.Equal(256, terminal.Palette.Length);   // 其余 240 色不受影响
    }

    sealed class NoopDelegate : TerminalDelegate
    {
        public override void Send(byte[] data) { }
    }

    [Fact]
    public void 配色库里目录里的覆盖内置的_scs与json都能读()
    {
        using var scratch = new Scratch();
        string directory = Path.Combine(scratch.Directory, "ColorSchemes");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "XTerm.scs"), XtermScs.Replace("background=000000", "background=101010"), Encoding.UTF8);
        File.WriteAllText(Path.Combine(directory, "我的.json"), "{\"foreground\":\"#123456\",\"background\":\"#654321\",\"colors\":[\"#000000\",\"#111111\",\"#222222\",\"#333333\",\"#444444\",\"#555555\",\"#666666\",\"#777777\",\"#888888\",\"#999999\",\"#aaaaaa\",\"#bbbbbb\",\"#cccccc\",\"#dddddd\",\"#eeeeee\",\"#ffffff\"]}", Encoding.UTF8);
        File.WriteAllText(Path.Combine(directory, "坏的.json"), "{ 不是 JSON");
        var store = new PaletteStore(directory);

        var palettes = store.LoadAll();

        Assert.Equal(new[] { "XTerm", "我的", "白底黑字" }, palettes.Select(p => p.Name));
        Assert.Equal("#101010", palettes.Single(p => p.Name == "XTerm").Background);
        Assert.Equal("#654321", palettes.Single(p => p.Name == "我的").Background);
        Assert.Equal("#ffffff", palettes.Single(p => p.Name == "我的").Colors[15]);
        Assert.Equal("#101010", palettes.Single(p => p.Name == "XTerm").Background);

        // 存一份再读回来；导入一个 .scs
        var custom = TerminalPalette.Xterm.Clone();
        custom.Name = "自定义/A:B";
        store.Save(custom);
        File.WriteAllText(scratch.File("导入测试.scs"), XtermScs, Encoding.UTF8);
        Assert.Equal("导入测试", store.ImportScs(scratch.File("导入测试.scs")));
        // 已经有同名的就不再动它：用户可能改过，别的版本再导一遍也不该盖掉
        File.WriteAllText(scratch.File("导入测试.scs"), XtermScs.Replace("text=e5e5e5", "text=ff0000"), Encoding.UTF8);
        Assert.Null(store.ImportScs(scratch.File("导入测试.scs")));
        var reloaded = store.LoadAll();
        Assert.Equal("#e5e5e5", reloaded.Single(p => p.Name == "自定义_A_B").Foreground);
        Assert.Equal("#e5e5e5", reloaded.Single(p => p.Name == "导入测试").Foreground);
        store.Delete("导入测试");
        store.Delete("XTerm");   // 内置的删不掉
        Assert.DoesNotContain(store.LoadAll(), p => p.Name == "导入测试");
        Assert.Single(store.LoadAll(), p => p.Name == "XTerm");
    }
}

public class AppSettingsTests
{
    [Fact]
    public void 设置读写往返_坏文件不丢()
    {
        using var scratch = new Scratch();
        string path = scratch.File("settings.json");
        Assert.False(System.IO.File.Exists(path));

        var freshDefaults = new AppSettings();
        Assert.False(freshDefaults.MinimizeToTray);
        Assert.False(freshDefaults.CloseToTray);

        var settings = new AppSettings
        {
            ColorScheme = "Solarized", CopyOnSelect = false, ImportPrompted = true,
            MinimizeToTray = true, CloseToTray = true,
        };
        settings.Shortcuts["session.new"] = "Ctrl+Alt+N";
        settings.Save(path);

        AppSettings loaded = AppSettings.Load(path);
        Assert.Equal("Solarized", loaded.ColorScheme);
        Assert.False(loaded.CopyOnSelect);
        Assert.True(loaded.ImportPrompted);
        Assert.True(loaded.MinimizeToTray);
        Assert.True(loaded.CloseToTray);
        Assert.Equal("Ctrl+Alt+N", loaded.Shortcuts["session.new"]);
        Assert.Equal("Consolas", loaded.Terminal.FontFamily);

        System.IO.File.WriteAllText(path, "{ 坏了");
        var fresh = AppSettings.Load(path);
        Assert.Equal("Xterm", fresh.ColorScheme);
        Assert.False(fresh.MinimizeToTray);
        Assert.False(fresh.CloseToTray);
        Assert.True(System.IO.File.Exists(path + ".broken"), "坏文件应另存一份");
    }

    [Fact]
    public void 会话里没设的外观项按全局默认补上()
    {
        var session = new TerminalSettings { FontSize = 16, Cursor = CursorShape.Bar };

        TerminalSettings resolved = session.ResolvedWith(TerminalSettings.Defaults);

        Assert.Equal((16.0, "Consolas", CursorShape.Bar, 1024, "xterm-256color", true), (resolved.FontSize, resolved.FontFamily, resolved.Cursor, resolved.ScrollbackLines, resolved.TerminalType, resolved.CursorBlink));
        Assert.Null(session.FontFamily);
    }

    [Fact]
    public void 窗口布局记住上次的样子()
    {
        using var scratch = new Scratch();
        string path = scratch.File("window.json");
        new WindowLayout { Width = 1300, Height = 800, Maximized = true, SessionPanelOpen = false, SessionPanelWidth = 300 }.Save(path);

        var layout = WindowLayout.Load(path);

        Assert.Equal((1300, 800, true, false, 300.0), (layout.Width, layout.Height, layout.Maximized, layout.SessionPanelOpen, layout.SessionPanelWidth));
        Assert.Equal(new WindowLayout().Width, WindowLayout.Load(scratch.File("不存在.json")).Width);
    }
}
