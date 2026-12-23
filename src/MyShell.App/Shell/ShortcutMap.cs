using System.Numerics;
using AwAUI.Platform;
using AwAUI.UI;

namespace MyShell.App.Shell;

/// <summary>一条快捷键：按住某些修饰键再按某个键，触发一个操作。</summary>
/// <param name="Id">操作标识，稳定不变，按键映射文件里存的是它。</param>
/// <param name="Title">操作名称（界面显示用）。</param>
/// <param name="Key">主键。</param>
/// <param name="Modifiers">必须按住的修饰键，不多不少。</param>
/// <param name="Argument">操作的参数，例如「切换到第几个标签」的序号。</param>
public readonly record struct Shortcut(string Id, string Title, PhysicalKey Key, KeyModifiers Modifiers, int Argument = 0)
{
    /// <summary>按键部分，写成「Ctrl+Shift+T」这样的文字（菜单右侧显示用）。修饰键的顺序与 Xshell 手册一致。</summary>
    public string Keys
    {
        get
        {
            var text = new System.Text.StringBuilder();
            if ((Modifiers & KeyModifiers.Control) != 0) text.Append("Ctrl+");
            if ((Modifiers & KeyModifiers.Shift) != 0) text.Append("Shift+");
            if ((Modifiers & KeyModifiers.Alt) != 0) text.Append("Alt+");
            if ((Modifiers & KeyModifiers.Meta) != 0) text.Append("Meta+");
            return text.Append(KeyName(Key)).ToString();
        }
    }

    /// <summary>主键的文字：字母与数字直接写，标点写符号本身，其余写名字（F1、Tab、PageUp…）。</summary>
    public static string KeyName(PhysicalKey key)
    {
        int letter = key - PhysicalKey.KeyA;
        if ((uint)letter < 26) return ((char)('A' + letter)).ToString();
        int digit = key - PhysicalKey.Digit0;
        if ((uint)digit < 10) return ((char)('0' + digit)).ToString();
        return key switch
        {
            PhysicalKey.BracketLeft => "[",
            PhysicalKey.BracketRight => "]",
            PhysicalKey.Minus => "-",
            PhysicalKey.Equal => "=",
            PhysicalKey.Backslash => "\\",
            PhysicalKey.Semicolon => ";",
            PhysicalKey.Quote => "'",
            PhysicalKey.Backquote => "`",
            PhysicalKey.Comma => ",",
            PhysicalKey.Period => ".",
            PhysicalKey.Slash => "/",
            PhysicalKey.ArrowLeft => "Left",
            PhysicalKey.ArrowRight => "Right",
            PhysicalKey.ArrowUp => "Up",
            PhysicalKey.ArrowDown => "Down",
            _ => key.ToString(),
        };
    }

    public override string ToString() => Keys + " → " + Title;
}

/// <summary>
/// 快捷键表与匹配。默认内容是 Xshell 手册 17.7 节列出的 47 项预定义快捷键（范围项展开成单个按键）。
/// 主窗口在按键的捕获阶段先查这张表：命中就执行操作并拦下按键，终端和其它控件收不到。
/// </summary>
public sealed class ShortcutMap
{
    readonly Dictionary<(PhysicalKey, KeyModifiers), Shortcut> _map = new();
    readonly List<Shortcut> _order = [];   // 按给出的先后顺序

    public ShortcutMap(IEnumerable<Shortcut> shortcuts)
    {
        foreach (var shortcut in shortcuts)
        {
            _map[(shortcut.Key, shortcut.Modifiers)] = shortcut;
            _order.Add(shortcut);
        }
    }

    public event Action<Shortcut>? Triggered;

    /// <summary>全部快捷键。</summary>
    public IReadOnlyCollection<Shortcut> All => _map.Values;

    /// <summary>
    /// 某个操作默认的按键文字（菜单右侧显示用）；没有快捷键时为空。
    /// 一个操作配了几个键时，写修饰键最少的那个（Xshell 的菜单里「复制」写 Ctrl+Insert 而不是 Ctrl+Shift+C）；
    /// 一样多的按参数从小到大（「Alt+1」而不是「Alt+2」），再一样就取表里靠前的。
    /// </summary>
    public string? GestureFor(string id) => _order
        .Where(s => s.Id == id)
        .OrderBy(s => BitOperations.PopCount((ulong)s.Modifiers))
        .ThenBy(s => s.Argument)
        .Select(s => s.Keys)
        .FirstOrDefault();

    /// <summary>
    /// 查找按键事件对应的快捷键；找到就触发并返回 true。
    /// 主键按当前布局的逻辑键匹配字母（与浏览器和主流桌面程序一致），修饰键必须完全相同。
    /// </summary>
    public bool Handle(KeyEvent e)
    {
        var shortcut = Find(e.PhysicalKey, e.Key, e.Modifiers);
        if (shortcut is null) return false;
        Triggered?.Invoke(shortcut.Value);
        return true;
    }

    public Shortcut? Find(KeyEvent e) => Find(e.PhysicalKey, e.Key, e.Modifiers);

    /// <summary>
    /// 按物理键、逻辑键与修饰键查找。<paramref name="logicalKey"/> 是单个 ASCII 字母时按它找字母键
    /// （德语键盘上控制键 + Z 仍是物理 Y 键），否则按物理键。
    /// </summary>
    public Shortcut? Find(PhysicalKey physicalKey, string? logicalKey, KeyModifiers modifiers) =>
        _map.TryGetValue((Shortcuts.ShortcutKey(physicalKey, logicalKey), NormalizeModifiers(modifiers)), out var shortcut) ? shortcut : null;

    /// <summary>
    /// 用于查表的修饰键。Windows 把替换键（AltGr，欧洲布局的第三层字符）模拟成「左控制键 + 右替换键」，
    /// 用户也可以用控制键加替换键代替它，所以带替换键标记的按键要按「控制键 + 替换键」再查一次，
    /// 否则「控制键 + 替换键 + T」这类组合永远匹配不上。
    /// </summary>
    static KeyModifiers NormalizeModifiers(KeyModifiers modifiers) =>
        (modifiers & KeyModifiers.AltGraph) != 0 ? (modifiers & ~KeyModifiers.AltGraph) | KeyModifiers.Control | KeyModifiers.Alt : modifiers;
}
