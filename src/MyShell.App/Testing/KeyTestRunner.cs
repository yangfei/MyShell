using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.TerminalUi;

namespace MyShell.App.Testing;

/// <summary>
/// 按键脚本回放：程序自己把按键事件派发给界面，不经过操作系统的输入队列。
/// 屏幕锁定或窗口不在前台时系统的输入注入会被拒绝，这条路仍然能跑；回归测试快捷键表也用它。
/// <para>脚本每行一个动作，<c>#</c> 后面是注释：</para>
/// <list type="bullet">
/// <item><c>key ctrl+shift+t</c>：按一下组合键（可打印字符不产生文字，和真实的按键事件一样）。</item>
/// <item><c>type 你好</c>：逐个字符模拟「按键 + 字符消息」，等同键盘打字。</item>
/// <item><c>ime ni hao</c>：模拟输入法的预编辑文本；<c>imecommit 你好</c>：模拟上屏。</item>
/// <item><c>preedit 文本</c> / <c>commit 文本</c>：不经过系统输入法，直接调用焦点元素的输入法客户端（核对预编辑文本的显示）。</item>
/// <item><c>sleep 500</c>：等待毫秒。<c>shot 路径</c>：把窗口画面存成图片。<c>caret</c>：把输入法候选窗的定位矩形写进日志。</item>
/// <item><c>quit</c>：退出程序。</item>
/// </list>
/// 每个动作都写一行 <c>[脚本]</c> 日志，按键派发的结果（有没有被界面处理）写 <c>[按键]</c> 日志。
/// </summary>
public sealed class KeyTestRunner
{
    readonly UIRoot _root;
    readonly Action _quit;
    readonly string[] _lines;
    int _next;

    KeyTestRunner(UIRoot root, Action quit, string[] lines)
    {
        _root = root;
        _quit = quit;
        _lines = lines;
    }

    /// <summary>开始回放脚本。在主窗口挂载之后调用。</summary>
    public static void Start(UIRoot root, string scriptPath, Action quit)
    {
        var lines = File.Exists(scriptPath)
            ? File.ReadAllLines(scriptPath, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')).ToArray()
            : [];
        var runner = new KeyTestRunner(root, quit, lines);
        runner.Log($"脚本 {scriptPath}，共 {lines.Length} 个动作");
        runner.PostNext();
    }

    void Log(string text) => Console.Error.WriteLine("[脚本] " + text);

    void PostNext()
    {
        _root.Host?.Dispatcher?.Post(Step);
    }

    /// <summary>等一帧（或若干毫秒）再继续，让重画有机会执行。</summary>
    void Continue() => System.Threading.Tasks.Task.Delay(60).ContinueWith(_ => PostNext());

    void Step()
    {
        if (_next >= _lines.Length)
        {
            Log("脚本结束");
            _quit();
            return;
        }
        string line = _lines[_next++].Trim();
        string kind = line.Split(' ', 2)[0].ToLowerInvariant();
        string argument = line.Contains(' ') ? line[(line.IndexOf(' ') + 1)..] : "";
        switch (kind)
        {
            case "key":
                Press(argument);
                break;
            case "type":
                foreach (var ch in argument.EnumerateRunes()) Type(ch);
                break;
            case "ime":
                SetImeComposition(argument.Replace(" ", ""));
                break;
            case "imecommit":
                CommitIme(argument.Replace(" ", ""));
                break;
            case "sleep":
                int ms = int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
                System.Threading.Tasks.Task.Delay(Math.Max(0, ms)).ContinueWith(_ => PostNext());
                return;
            case "shot":
                SaveSnapshot(argument);
                break;
            case "preedit":
                // 不经过系统输入法，直接调用焦点元素的输入法客户端：用来核对预编辑文本的显示与定位
                if (_root.FocusManager.FocusedElement?.CustomTextInputClient is { } preedit)
                    preedit.SetComposition(argument, new TextInputRange(argument.Length, argument.Length));
                Log($"预编辑「{argument}」");
                break;
            case "commit":
                if (_root.FocusManager.FocusedElement?.CustomTextInputClient is { } commit)
                    commit.Commit(argument);
                Log($"提交「{argument}」");
                break;
            case "caret":
                ReportCaret();
                break;
            case "focus":
                var focused = _root.FocusManager.FocusedElement;
                Log($"焦点元素：{(focused is null ? "（没有焦点）" : focused.Tag + "，可用 Tab 键序号 " + focused.TabIndex + "，" + (focused.IsFocused ? "已聚焦" : "未聚焦"))}");
                break;
            case "quit":
                Log("退出");
                _quit();
                return;
            default:
                Log("不认识的动作：" + line);
                break;
        }
        PostNext();
    }

    // ------------------------------------------------------------ 按键

    /// <summary>解析「ctrl+shift+t」这样的组合。</summary>
    public static bool TryParseCombo(string text, out PhysicalKey key, out KeyModifiers modifiers)
    {
        key = PhysicalKey.Unknown;
        modifiers = KeyModifiers.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= KeyModifiers.Control; continue;
                case "shift": modifiers |= KeyModifiers.Shift; continue;
                case "alt": modifiers |= KeyModifiers.Alt; continue;
                case "altgr": modifiers |= KeyModifiers.AltGraph; continue;
                case "win": case "meta": modifiers |= KeyModifiers.Meta; continue;
            }
            if (!TryParseKey(raw, out key)) return false;
        }
        return key != PhysicalKey.Unknown;
    }

    static bool TryParseKey(string text, out PhysicalKey key)
    {
        key = PhysicalKey.Unknown;
        string lower = text.ToLowerInvariant();
        if (lower.Length == 1)
        {
            char c = lower[0];
            if (c is >= 'a' and <= 'z') { key = (PhysicalKey)((int)PhysicalKey.KeyA + (c - 'a')); return true; }
            if (c is >= '0' and <= '9') { key = (PhysicalKey)((int)PhysicalKey.Digit0 + (c - '0')); return true; }
            key = c switch
            {
                ' ' => PhysicalKey.Space,
                '-' => PhysicalKey.Minus,
                '=' => PhysicalKey.Equal,
                '[' => PhysicalKey.BracketLeft,
                ']' => PhysicalKey.BracketRight,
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
        if (lower.StartsWith('f') && int.TryParse(lower[1..], out int n) && n is >= 1 and <= 24)
        {
            key = (PhysicalKey)((int)PhysicalKey.F1 + (n - 1));
            return true;
        }
        key = lower switch
        {
            "enter" or "return" => PhysicalKey.Enter,
            "tab" => PhysicalKey.Tab,
            "esc" or "escape" => PhysicalKey.Escape,
            "backspace" => PhysicalKey.Backspace,
            "space" => PhysicalKey.Space,
            "insert" or "ins" => PhysicalKey.Insert,
            "delete" or "del" => PhysicalKey.Delete,
            "home" => PhysicalKey.Home,
            "end" => PhysicalKey.End,
            "pageup" or "pgup" => PhysicalKey.PageUp,
            "pagedown" or "pgdn" => PhysicalKey.PageDown,
            "up" => PhysicalKey.ArrowUp,
            "down" => PhysicalKey.ArrowDown,
            "left" => PhysicalKey.ArrowLeft,
            "right" => PhysicalKey.ArrowRight,
            "pause" or "break" => PhysicalKey.Pause,
            "printscreen" => PhysicalKey.PrintScreen,
            _ => PhysicalKey.Unknown,
        };
        return key != PhysicalKey.Unknown;
    }

    /// <summary>
    /// 按一下键：派发按下与抬起。逻辑键按当前布局的习惯给出（可打印键是字符，去掉控制键与替换键的影响；其余是键名）。
    /// 修饰键本身不单独派发按下，直接写进事件的修饰键里——界面只看这个字段。
    /// </summary>
    void Press(string combo)
    {
        if (!TryParseCombo(combo, out var key, out var modifiers))
        {
            Log("不认识的组合键：" + combo);
            return;
        }
        string logical = KeyValues.FromPhysicalKey(key, modifiers & KeyModifiers.Shift);
        // 控制键与替换键的字符效果不体现在逻辑键里（与 Windows 后端一致）；替换键组合的逻辑键就是它产生的字符
        if (key is >= PhysicalKey.KeyA and <= PhysicalKey.KeyZ && (modifiers & KeyModifiers.AltGraph) != 0)
            logical = ((char)('a' + (key - PhysicalKey.KeyA))).ToString();
        Log($"按键 {combo,-22} 逻辑键 {Show(logical),-10} 修饰键 {(int)modifiers,2}");
        foreach (var type in new[] { RawKeyEventType.Down, RawKeyEventType.Up })
            _root.Input.DispatchKey(new RawKeyEvent(type, key, modifiers, isRepeat: false, 0, TimeSpan.Zero, logical));
    }

    /// <summary>模拟打一个字符：按键事件随后是字符消息（提交文本）。</summary>
    void Type(System.Text.Rune rune)
    {
        string text = rune.ToString();
        // 能对上物理键的字符按真实的按键事件派发（终端靠它判断这是可打印字符）；其余（中文等）只给字符
        var physical = text.Length == 1 && TryParseKey(text.ToLowerInvariant(), out var parsed) ? parsed : PhysicalKey.Unknown;
        Log($"打字 {Show(text)}");
        foreach (var type in new[] { RawKeyEventType.Down, RawKeyEventType.Up })
            _root.Input.DispatchKey(new RawKeyEvent(type, physical, KeyModifiers.None, false, 0, TimeSpan.Zero, text));
        _root.Input.DispatchTextInput(text);
    }

    static string Show(string text) => text == " " ? "空格" : text;

    // ------------------------------------------------------------ 输入法

    [DllImport("imm32.dll")] static extern IntPtr ImmGetContext(IntPtr hwnd);
    [DllImport("imm32.dll")] static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr himc);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    static extern bool ImmSetCompositionStringW(IntPtr himc, int index, string composition, int length, IntPtr read, int readLength);
    [DllImport("imm32.dll")] static extern bool ImmNotifyIME(IntPtr himc, int action, int index, int value);

    const int SCS_SETSTR = 0x0001, NI_COMPOSITIONSTR = 0x0015, CPS_COMMIT = 0x0001;

    IntPtr InputContext()
    {
        if (_root.Host?.TopLevel?.TryGetPlatformHandle() is not { IsValid: true } handle) return IntPtr.Zero;
        return ImmGetContext(handle.Handle);
    }

    IntPtr WindowHandle() => _root.Host?.TopLevel?.TryGetPlatformHandle() is { IsValid: true } handle ? handle.Handle : IntPtr.Zero;

    /// <summary>
    /// 模拟输入法的预编辑：往窗口自己的输入上下文里写组合串，系统会像真的输入法一样投递组合消息。
    /// </summary>
    void SetImeComposition(string text)
    {
        IntPtr himc = InputContext();
        if (himc == IntPtr.Zero)
        {
            Log("输入法：窗口没有输入上下文（终端获得焦点后才有）");
            return;
        }
        bool ok = ImmSetCompositionStringW(himc, SCS_SETSTR, text, text.Length * 2, IntPtr.Zero, 0);
        ImmReleaseContext(WindowHandle(), himc);
        Log($"输入法预编辑「{text}」{(ok ? "已设置" : "设置失败，错误码 " + Marshal.GetLastWin32Error())}");
    }

    void CommitIme(string text)
    {
        IntPtr himc = InputContext();
        if (himc == IntPtr.Zero) return;
        ImmSetCompositionStringW(himc, SCS_SETSTR, text, text.Length * 2, IntPtr.Zero, 0);
        bool ok = ImmNotifyIME(himc, NI_COMPOSITIONSTR, CPS_COMMIT, 0);
        ImmReleaseContext(WindowHandle(), himc);
        Log($"输入法上屏「{text}」{(ok ? "已提交" : "提交失败，错误码 " + Marshal.GetLastWin32Error())}");
    }

    void ReportCaret()
    {
        var focused = _root.FocusManager.FocusedElement;
        var client = focused?.CustomTextInputClient;
        if (client is null)
        {
            Log("候选窗定位：焦点元素没有输入法客户端");
            return;
        }
        var rect = client.GetCaretRect();
        Log($"候选窗定位矩形 x={rect.X.ToString("F1", CultureInfo.InvariantCulture)} y={rect.Y.ToString("F1", CultureInfo.InvariantCulture)} " +
            $"宽={rect.Width.ToString("F1", CultureInfo.InvariantCulture)} 高={rect.Height.ToString("F1", CultureInfo.InvariantCulture)}（窗口客户区逻辑坐标）");
    }

    // ------------------------------------------------------------ 截图与退出

    void SaveSnapshot(string path)
    {
        try
        {
            // 先把挂起的重画做掉：自绘表面的新画面要经过一帧才会写进显示列表
            _root.RunFrame();
            using var bitmap = _root.CaptureSnapshot();
            if (bitmap is null)
            {
                Log("截图失败：根还没准备好");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            PngCodec.Save(bitmap, path);
            Log($"截图 → {path}（{bitmap.Width}×{bitmap.Height}）");
        }
        catch (Exception ex)
        {
            Log("截图失败：" + ex.Message);
        }
    }
}
