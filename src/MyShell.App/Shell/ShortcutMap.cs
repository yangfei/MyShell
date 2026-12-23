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
/// 设置里的按键映射（<c>AppSettings.Shortcuts</c>：操作标识 → 按键文字）可以覆盖默认按键（覆盖时替换该操作的全部默认按键，
/// 保留参数化操作的主要参数），也可以给没有默认按键的操作追加一条。
/// 主窗口在按键的捕获阶段先查这张表：命中就执行操作并拦下按键，终端和其它控件收不到。
/// </summary>
public sealed class ShortcutMap
{
    readonly List<Shortcut> _defaults;
    readonly Dictionary<(PhysicalKey, KeyModifiers), Shortcut> _map = new();
    readonly List<Shortcut> _order = [];   // 按给出的先后顺序

    public ShortcutMap(IEnumerable<Shortcut> shortcuts, IReadOnlyDictionary<string, string>? overrides = null)
    {
        _defaults = shortcuts.ToList();
        ApplyOverrides(overrides);
    }

    public event Action<Shortcut>? Triggered;

    /// <summary>全部快捷键（已经按设置里的映射覆盖/追加过的）。</summary>
    public IReadOnlyCollection<Shortcut> All => _map.Values;

    /// <summary>
    /// 按设置里的映射重建快捷键表：重新铺一遍默认表，再把覆盖项应用上去。
    /// <paramref name="overrides"/> 为空或者某项的按键文字认不出时，那一项按默认表处理。
    /// 本对象保持不变（主窗口等订阅的 <see cref="Triggered"/> 事件仍然有效），只换表里的内容。
    /// </summary>
    public void ApplyOverrides(IReadOnlyDictionary<string, string>? overrides)
    {
        _map.Clear();
        _order.Clear();

        // 先把覆盖表里认得出来的项解析出来；认不出的项（旧版本留下的文字之类）忽略，默认按键照常生效
        var parsed = new Dictionary<string, (PhysicalKey Key, KeyModifiers Modifiers)>(StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (id, text) in overrides)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (!TryParseKeys(text, out var key, out var modifiers)) continue;
                if (key == PhysicalKey.Unknown || PhysicalKeys.IsModifier(key)) continue;
                parsed[id] = (key, modifiers);
            }
        }

        // 默认表里被覆盖的操作整组换成覆盖后的那一个按键；没被覆盖的照旧
        foreach (var shortcut in _defaults)
        {
            if (parsed.ContainsKey(shortcut.Id)) continue;
            Add(shortcut);
        }

        // 覆盖/追加：一个操作在设置里只有一条按键；参数化操作（切换标签、快速命令）沿用它的主要参数
        foreach (var (id, (key, modifiers)) in parsed)
        {
            var defaults = _defaults.Where(s => s.Id == id).ToList();
            string title = defaults.Count > 0 ? defaults[0].Title : id;
            int argument = defaults.Count > 0
                ? defaults.OrderBy(s => BitOperations.PopCount((ulong)s.Modifiers)).ThenBy(s => s.Argument).First().Argument
                : 0;
            Add(new Shortcut(id, title, key, modifiers, argument));
        }
    }

    void Add(Shortcut shortcut)
    {
        var key = (shortcut.Key, shortcut.Modifiers);
        // 同一个按键只能对应一个操作：后来的（覆盖项）顶掉前面的
        if (_map.TryGetValue(key, out var existing))
        {
            _map.Remove(key);
            _order.Remove(existing);
        }
        _map[key] = shortcut;
        _order.Add(shortcut);
    }

    /// <summary>
    /// 某个操作默认的按键文字（菜单右侧显示用）；没有快捷键时为空。
    /// 一个操作配了几个键时，写修饰键最少的那个（Xshell 的菜单里「复制」写 Ctrl+Insert 而不是 Ctrl+Shift+C）；
    /// 一样多的按参数从小到大（「Alt+1」而不是「Alt+2」），再一样就取表里靠前的。
    /// 带参数的操作（例如「移动到第 2 个标签」「2 号快速命令」）传入 <paramref name="argument"/> 时，
    /// 优先取参数相同的那条快捷键。
    /// </summary>
    public string? GestureFor(string id, int argument = 0) => _order
        .Where(s => s.Id == id)
        .OrderBy(s => argument > 0 && s.Argument == argument ? 0 : 1)
        .ThenBy(s => BitOperations.PopCount((ulong)s.Modifiers))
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
    public static KeyModifiers NormalizeModifiers(KeyModifiers modifiers) =>
        (modifiers & KeyModifiers.AltGraph) != 0 ? (modifiers & ~KeyModifiers.AltGraph) | KeyModifiers.Control | KeyModifiers.Alt : modifiers;

    /// <summary>
    /// 把「Ctrl+Shift+T」「Alt+1」「Pause」「F1」「Ctrl+Alt+]」这样的按键文字解析成物理键与修饰键。
    /// 认不出（空、只有修饰键、未知键名）时返回 false。
    /// </summary>
    public static bool TryParseKeys(string? text, out PhysicalKey key, out KeyModifiers modifiers)
    {
        key = PhysicalKey.Unknown;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (string raw in text.Split('+'))
        {
            string part = raw.Trim();
            if (part.Length == 0) return false;
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= KeyModifiers.Control;
                    continue;
                case "shift":
                    modifiers |= KeyModifiers.Shift;
                    continue;
                case "alt":
                case "option":
                    modifiers |= KeyModifiers.Alt;
                    continue;
                case "meta":
                case "cmd":
                case "command":
                case "win":
                case "super":
                    modifiers |= KeyModifiers.Meta;
                    continue;
            }
            if (key != PhysicalKey.Unknown) return false;   // 两个主键：写法不对
            if (!TryParseKeyName(part, out key)) return false;
        }
        return key != PhysicalKey.Unknown && !PhysicalKeys.IsModifier(key);
    }

    /// <summary>按键文字的解析结果；认不出时抛 <see cref="FormatException"/>。</summary>
    public static (PhysicalKey Key, KeyModifiers Modifiers) ParseKeys(string text) =>
        TryParseKeys(text, out var key, out var modifiers) ? (key, modifiers) : throw new FormatException("不认识的按键：" + text);

    static bool TryParseKeyName(string part, out PhysicalKey key)
    {
        key = PhysicalKey.Unknown;
        string lower = part.ToLowerInvariant().Replace(" ", "");
        if (lower.Length == 0) return false;

        // 枚举名（KeyA、Digit1、ArrowLeft、BracketLeft）与几个简写
        if (lower.StartsWith("key") && lower.Length == 4 && lower[3] is >= 'a' and <= 'z')
            lower = lower[3..];
        else if (lower.StartsWith("digit") && lower.Length == 6 && char.IsAsciiDigit(lower[5]))
            lower = lower[5..];
        else if (lower.StartsWith("arrow") && lower.Length > 5)
            lower = lower[5..];
        else if (lower is "bracketleft" or "bracketright")
            lower = lower == "bracketleft" ? "[" : "]";

        if (lower.Length == 1)
        {
            char c = lower[0];
            if (c is >= 'a' and <= 'z') { key = (PhysicalKey)((int)PhysicalKey.KeyA + (c - 'a')); return true; }
            if (c is >= '0' and <= '9') { key = (PhysicalKey)((int)PhysicalKey.Digit0 + (c - '0')); return true; }
            key = c switch
            {
                '[' => PhysicalKey.BracketLeft,
                ']' => PhysicalKey.BracketRight,
                '-' => PhysicalKey.Minus,
                '=' => PhysicalKey.Equal,
                '\\' => PhysicalKey.Backslash,
                ';' => PhysicalKey.Semicolon,
                '\'' => PhysicalKey.Quote,
                '`' => PhysicalKey.Backquote,
                ',' => PhysicalKey.Comma,
                '.' => PhysicalKey.Period,
                '/' => PhysicalKey.Slash,
                _ => PhysicalKey.Unknown,
            };
            return key != PhysicalKey.Unknown;
        }

        if (lower[0] == 'f' && int.TryParse(lower[1..], out int function) && function is >= 1 and <= 24)
        {
            key = (PhysicalKey)((int)PhysicalKey.F1 + function - 1);
            return true;
        }

        switch (lower)
        {
            case "enter" or "return": key = PhysicalKey.Enter; return true;
            case "esc" or "escape": key = PhysicalKey.Escape; return true;
            case "tab": key = PhysicalKey.Tab; return true;
            case "space": key = PhysicalKey.Space; return true;
            case "insert" or "ins": key = PhysicalKey.Insert; return true;
            case "delete" or "del": key = PhysicalKey.Delete; return true;
            case "home": key = PhysicalKey.Home; return true;
            case "end": key = PhysicalKey.End; return true;
            case "pageup" or "pgup": key = PhysicalKey.PageUp; return true;
            case "pagedown" or "pgdn": key = PhysicalKey.PageDown; return true;
            case "left": key = PhysicalKey.ArrowLeft; return true;
            case "right": key = PhysicalKey.ArrowRight; return true;
            case "up": key = PhysicalKey.ArrowUp; return true;
            case "down": key = PhysicalKey.ArrowDown; return true;
            case "pause" or "break": key = PhysicalKey.Pause; return true;
        }

        // 其余枚举名（Backspace、PrintScreen、Numpad0…）；拒绝纯数字，免得把「123」当成枚举的数值
        if (char.IsAsciiDigit(lower[0])) return false;
        if (Enum.TryParse(lower, ignoreCase: true, out key) && key > PhysicalKey.Unknown && key <= PhysicalKeys.Last) return true;
        key = PhysicalKey.Unknown;
        return false;
    }
}