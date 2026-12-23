using System.Text.Json;
using AwAUI.Platform;
using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>默认快捷键表与「从 Xshell / Xftp 程序资源提取的基线」是否一致。</summary>
public sealed class ShortcutTableTests
{
    static JsonDocument Load(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "baseline", name)));

    [Fact]
    public void XshellDefaults_HasNoDuplicateKeys()
    {
        var seen = new HashSet<(PhysicalKey, KeyModifiers)>();
        foreach (var shortcut in ShellCommands.XshellDefaults)
            Assert.True(seen.Add((shortcut.Key, shortcut.Modifiers)), $"按键重复：{shortcut}");
    }

    [Fact]
    public void XftpDefaults_HaveNoDuplicateKeys()
    {
        var seen = new HashSet<(PhysicalKey, KeyModifiers)>();
        foreach (var shortcut in ShellCommands.XftpDefaults)
            Assert.True(seen.Add((shortcut.Key, shortcut.Modifiers)), $"按键重复：{shortcut}");
    }

    [Theory]
    [InlineData("Alt+Digit1")] [InlineData("Alt+Digit9")]
    [InlineData("Alt+KeyA")] [InlineData("Alt+KeyC")] [InlineData("Alt+KeyD")] [InlineData("Alt+Enter")]
    [InlineData("Alt+KeyI")] [InlineData("Alt+Insert")] [InlineData("Alt+KeyJ")] [InlineData("Alt+KeyL")]
    [InlineData("Alt+ArrowLeft")] [InlineData("Alt+KeyM")] [InlineData("Alt+KeyN")] [InlineData("Alt+KeyO")]
    [InlineData("Alt+KeyP")] [InlineData("Alt+KeyR")] [InlineData("Alt+ArrowRight")] [InlineData("Alt+KeyS")]
    [InlineData("Ctrl+Alt+BracketRight")] [InlineData("Ctrl+Alt+KeyF")] [InlineData("Ctrl+Alt+KeyN")] [InlineData("Ctrl+Alt+KeyT")]
    [InlineData("Ctrl+F1")] [InlineData("Ctrl+F12")]
    [InlineData("Ctrl+Insert")] [InlineData("Ctrl+Pause")] [InlineData("Ctrl+Shift+KeyA")]
    [InlineData("Ctrl+Shift+Alt+BracketLeft")] [InlineData("Ctrl+Shift+Alt+BracketRight")] [InlineData("Ctrl+Shift+KeyB")]
    [InlineData("Ctrl+Shift+F4")] [InlineData("Ctrl+Shift+KeyL")] [InlineData("Ctrl+Shift+KeyR")] [InlineData("Ctrl+Shift+KeyT")]
    [InlineData("Ctrl+Shift+Tab")] [InlineData("Ctrl+Tab")] [InlineData("Pause")]
    [InlineData("Shift+Alt+Enter")] [InlineData("Shift+Alt+KeyL")] [InlineData("Shift+Alt+KeyN")] [InlineData("Shift+Alt+KeyT")]
    [InlineData("Shift+ArrowDown")] [InlineData("Shift+End")] [InlineData("Shift+Home")] [InlineData("Shift+Insert")]
    [InlineData("Shift+PageDown")] [InlineData("Shift+PageUp")] [InlineData("Shift+Tab")] [InlineData("Shift+ArrowUp")]
    public void XshellDefaults_ContainsEveryShortcutFromTheManual(string combo)
    {
        // Xshell 手册 17.7 节的 47 项预定义快捷键（范围项取两端）
        var (key, modifiers) = Parse(combo);
        Assert.Contains(ShellCommands.XshellDefaults, s => s.Key == key && s.Modifiers == modifiers);
    }

    [Fact]
    public void XshellDefaults_ContainEveryAcceleratorReadFromTheProgramResources()
    {
        // 从 Xshell.exe 资源里读出的快捷键表：每一条都应在默认表里
        using var baseline = Load("xshell.json");
        var missing = new List<string>();
        foreach (var row in baseline.RootElement.GetProperty("accelerators").EnumerateArray())
        {
            string text = row.GetProperty("key").GetString()!;
            var (key, modifiers) = Parse(text);
            if (!ShellCommands.XshellDefaults.Any(s => s.Key == key && s.Modifiers == modifiers))
                missing.Add(text);
        }
        Assert.True(missing.Count == 0, "程序资源里有、默认表里没有的快捷键：" + string.Join("、", missing));
    }

    [Fact]
    public void XftpDefaults_MatchTheAcceleratorsReadFromTheProgramResources()
    {
        using var baseline = Load("xftp.json");
        var expected = new HashSet<(PhysicalKey, KeyModifiers)>();
        foreach (var row in baseline.RootElement.GetProperty("accelerators").EnumerateArray())
        {
            var (key, modifiers) = Parse(row.GetProperty("key").GetString()!);
            expected.Add((key, modifiers));
        }
        var actual = ShellCommands.XftpDefaults.Select(s => (s.Key, s.Modifiers)).ToHashSet();
        Assert.Equal(expected.OrderBy(x => (int)x.Item1).ThenBy(x => x.Item2), actual.OrderBy(x => (int)x.Item1).ThenBy(x => x.Item2));
    }

    [Fact]
    public void Find_PrefersTheLogicalLetter()
    {
        // 德语等布局上换过位置的键：逻辑键是字母时按逻辑键找（物理键是 M，逻辑键是 n，仍是「替换键 + N」）
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        Assert.Equal(ShellCommands.NewSession, map!.Find(PhysicalKey.KeyM, "n", KeyModifiers.Alt)!.Value.Id);
        Assert.Equal(ShellCommands.FocusSessionManager, map!.Find(PhysicalKey.KeyM, "m", KeyModifiers.Alt)!.Value.Id);
        // 逻辑键不是 ASCII 字母（俄语布局）时退回物理键
        Assert.Equal(ShellCommands.NewSession, map!.Find(PhysicalKey.KeyN, "т", KeyModifiers.Alt)!.Value.Id);
    }

    [Fact]
    public void Find_TreatsAltGraphAsCtrlAlt()
    {
        // Windows 把替换键报成「控制键 + 替换键」
        var map = new ShortcutMap(ShellCommands.XshellDefaults);
        Assert.Equal(ShellCommands.NewTerminal, map!.Find(PhysicalKey.KeyT, "t", KeyModifiers.AltGraph)!.Value.Id);
        Assert.Null(map.Find(PhysicalKey.KeyQ, "q", KeyModifiers.AltGraph));
    }

    /// <summary>把「Ctrl+Shift+T」「Alt+Page Down」「Ctrl+Alt+]」这样的按键文字拆成物理键与修饰键。</summary>
    static (PhysicalKey Key, KeyModifiers Modifiers) Parse(string text)
    {
        var modifiers = KeyModifiers.None;
        PhysicalKey key = PhysicalKey.Unknown;
        foreach (var part in text.Split('+'))
        {
            string p = part.Trim();
            switch (p.ToLowerInvariant())
            {
                case "ctrl": modifiers |= KeyModifiers.Control; continue;
                case "alt": modifiers |= KeyModifiers.Alt; continue;
                case "shift": modifiers |= KeyModifiers.Shift; continue;
            }
            string lower = p.ToLowerInvariant().Replace(" ", "");
            if (lower.StartsWith("key") && lower.Length == 4 && lower[3] is >= 'a' and <= 'z')
                lower = lower[3..];
            else if (lower.StartsWith("digit") && lower.Length == 6 && char.IsDigit(lower[5]))
                lower = lower[5..];
            else if (lower.StartsWith("arrow") && lower.Length > 5)
                lower = lower[5..];
            else if (lower is "bracketleft" or "bracketright")
                lower = lower == "bracketleft" ? "[" : "]";
            if (lower.StartsWith('f') && int.TryParse(lower[1..], out int n) && n is >= 1 and <= 24)
                key = (PhysicalKey)((int)PhysicalKey.F1 + n - 1);
            else if (lower.Length == 1 && lower[0] is >= 'a' and <= 'z')
                key = (PhysicalKey)((int)PhysicalKey.KeyA + (lower[0] - 'a'));
            else if (lower.Length == 1 && char.IsDigit(lower[0]))
                key = (PhysicalKey)((int)PhysicalKey.Digit0 + (lower[0] - '0'));
            else if (lower.Length == 1)
                key = lower[0] switch
                {
                    '[' => PhysicalKey.BracketLeft, ']' => PhysicalKey.BracketRight, '-' => PhysicalKey.Minus, '=' => PhysicalKey.Equal,
                    _ => throw new FormatException("不认识的按键：" + text),
                };
            else
                key = lower switch
                {
                    "enter" or "return" => PhysicalKey.Enter,
                    "tab" => PhysicalKey.Tab,
                    "insert" => PhysicalKey.Insert,
                    "delete" => PhysicalKey.Delete,
                    "home" => PhysicalKey.Home,
                    "end" => PhysicalKey.End,
                    "pageup" or "pgup" => PhysicalKey.PageUp,
                    "pagedown" or "pgdn" => PhysicalKey.PageDown,
                    "up" => PhysicalKey.ArrowUp,
                    "down" => PhysicalKey.ArrowDown,
                    "left" => PhysicalKey.ArrowLeft,
                    "right" => PhysicalKey.ArrowRight,
                    "pause" or "break" => PhysicalKey.Pause,
                    "space" => PhysicalKey.Space,
                    _ => throw new FormatException("不认识的按键：" + text),
                };
        }
        return (key, modifiers);
    }
}
