using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AwAUI;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Shell;
using MyShell.Core.Sessions;

namespace MyShell.App.Testing;

/// <summary>
/// 远程桌面（RDP）真机自检：带 <c>--rdpcheck 服务器</c> 启动时，主窗口打开后连一台真实的远程桌面服务器，核对
/// 画面是不是嵌在标签里、位置和大小跟不跟着窗口走、切标签和打开菜单 / 对话框时让不让开、断开与重新连接是否正常。
/// <para>结果写进输出目录的 rdpcheck.json。画面是从屏幕上截下来的位图：远程桌面是另一个进程的窗口，程序内部的截图截不到它。
/// 密码从环境变量 MYSHELL_PROBE_PASSWORD 读，不写进结果。</para>
/// </summary>
public sealed class RdpCheck
{
    const string PasswordVariable = "MYSHELL_PROBE_PASSWORD";

    readonly MainWindow _window;
    readonly WorkspaceStore _workspace;
    readonly string _output;
    readonly string _server, _user;
    readonly int _port;
    readonly UIRoot _root;
    readonly List<(string Name, bool Passed, string Detail)> _results = new();
    readonly StringBuilder _log = new();

    RdpCheck(MainWindow window, WorkspaceStore workspace, string output, string server, string user, int port)
    {
        _window = window;
        _root = window.Root!;
        _workspace = workspace;
        _output = output;
        _server = server;
        _user = user;
        _port = port;
    }

    /// <summary>在主窗口挂载之后（界面线程上）调用。</summary>
    public static void Start(MainWindow window, WorkspaceStore workspace, string output, string server, string? user, int port)
    {
        Directory.CreateDirectory(output);
        workspace.RdpAutoConnect = true;
        new RdpCheck(window, workspace, output, server, user ?? "", port).Run();
    }

    async void Run()
    {
        try
        {
            await RunAsync();
        }
        catch (Exception error)
        {
            Add("自检跑完", false, "自检自己出错了：" + error);
        }
        Finish();
    }

    // ------------------------------------------------------------ 步骤

    async Task RunAsync()
    {
        string password = Environment.GetEnvironmentVariable(PasswordVariable) ?? "";
        if (password.Length == 0)
        {
            Add("拿到远程桌面的密码", false, "环境变量 " + PasswordVariable + " 没有设置");
            return;
        }
        IntPtr main = _workspace.MainWindowHandle;
        Add("拿到主窗口的系统句柄", main != IntPtr.Zero, main == IntPtr.Zero ? "句柄是 0" : "有");

        var entry = new SessionEntry { Name = "真机-远程桌面", Protocol = SessionProtocol.Rdp, Host = _server, Port = _port, UserName = _user };
        entry.Password = _workspace.Protector.Protect(password);

        // 1. 打开 RDP 标签就自动连接
        WorkspaceTab? tab = _workspace.OpenEntry(entry);
        if (tab is null) { Add("打开 RDP 标签", false, "没打开"); return; }
        var rdp = tab.RdpState!;
        bool connecting = await Until(() => tab.State.Value != ConnectionState.Idle, 5000, "等自动开始连接");
        Add("打开 RDP 标签就自动开始连接（不用点按钮）", connecting && tab.State.Value == ConnectionState.Connecting && rdp.ProcessId is not null,
            $"状态 {tab.State.Value}，宿主进程 {(rdp.ProcessId is { } pid ? pid.ToString() : "没有")}");

        // 2. 连上
        bool done = await Until(() => tab.State.Value is ConnectionState.Connected or ConnectionState.Failed or ConnectionState.Disconnected, 60000, "等远程桌面连上");
        Add("远程桌面连上了", done && tab.State.Value == ConnectionState.Connected,
            $"状态 {tab.State.Value}：{tab.Message.Value ?? ""} 宿主状态行 [{string.Join(" | ", rdp.StatusLog)}]");

        // 3. 子窗口挂上来、位置对得上
        bool attached = await Until(() => rdp.ChildWindow != IntPtr.Zero && IsWindowVisible(rdp.ChildWindow), 8000, "等远程桌面子窗口显示出来");
        await Task.Delay(1200);
        await _workspace.ToUi();
        IntPtr child = rdp.ChildWindow;
        Add("远程桌面的子窗口挂到主窗口下面并显示出来", attached && child != IntPtr.Zero && BelongsTo(child, rdp.ProcessId),
            child == IntPtr.Zero ? "子窗口还没挂上来" : $"子窗口 {child}，属于进程 {ProcessOf(child)}（宿主 {rdp.ProcessId}）");
        Add("子窗口的位置和大小等于标签内容区", Match(child, out string where), where);
        await Task.Delay(2500);
        await _workspace.ToUi();
        Grab("rdp-1-connected");

        // 4. 主窗口变大变小，子窗口和远程分辩率跟着走
        if (!GetWindowRect(main, out NativeRect before)) { Add("读主窗口位置", false, "读不到"); return; }
        if (Resize(main, new NativeRect(before.X, before.Y, before.Width + 320, before.Height + 200)))
        {
            bool followed = await Until(() => Match(child, out _), 5000, "等子窗口跟着变大");
            Add("主窗口变大后子窗口跟着变大", followed, Describe(child));
            bool resized = await Until(() => LastResize(rdp, child, out bool scaled) && !scaled, 8000, "等远程分辩率跟着改");
            Add("主窗口变大后远程桌面的分辩率跟着改成子窗口的大小（没有重连）", resized && rdp.IsEmbedded && tab.State.Value == ConnectionState.Connected,
                "宿主最后的状态行：" + (rdp.StatusLog.Count > 0 ? rdp.StatusLog[^1] : "无"));
            await Task.Delay(2000);
            await _workspace.ToUi();
            Grab("rdp-2-enlarged");
        }
        if (Resize(main, new NativeRect(before.X, before.Y, before.Width - 160, before.Height - 100)))
        {
            bool followed = await Until(() => Match(child, out _), 5000, "等子窗口跟着变小");
            bool resized = await Until(() => LastResize(rdp, child, out bool scaled) && !scaled, 8000, "等远程分辩率跟着改");
            Add("主窗口变小后子窗口和远程分辩率跟着变小", followed && resized, Describe(child) + " 状态行：" + (rdp.StatusLog.Count > 0 ? rdp.StatusLog[^1] : "无"));
            await Task.Delay(2000);
            await _workspace.ToUi();
            Grab("rdp-3-shrunk");
        }
        if (Resize(main, before)) { await Task.Delay(600); await _workspace.ToUi(); }

        // 5. 切到别的标签：子窗口藏起来；切回来：再显示
        WorkspaceTab other = _workspace.OpenLocalTerminal();
        bool hidden = await Until(() => _workspace.ActiveTab == other && child != IntPtr.Zero && !IsWindowVisible(child), 5000, "等切到别的标签");
        Add("切到别的标签时远程桌面的子窗口藏起来（连接不断）", hidden && rdp.IsWindowOpen, $"可见={IsWindowVisible(child)} 宿主开着={rdp.IsWindowOpen}");
        _workspace.Activate(tab.Id);
        bool shown = await Until(() => _workspace.ActiveTab == tab && IsWindowVisible(child), 5000, "等切回远程桌面标签");
        Add("切回标签时远程桌面重新显示", shown, $"可见={IsWindowVisible(child)}");
        await Task.Delay(1500);
        await _workspace.ToUi();
        Grab("rdp-3b-back");
        _workspace.CloseTab(other.Id);
        await Task.Delay(300);
        await _workspace.ToUi();

        // 6. 右键菜单盖在上面时让开，关了再回来
        _workspace.ShowContextMenu(before.X + 260, before.Y + 260, [new ContextMenuItem("自检菜单项")]);
        bool yield = await Until(() => !IsWindowVisible(child), 3000, "等右键菜单打开");
        Add("右键菜单打开时远程桌面先让开（菜单是主窗口自己画的，盖不住另一个进程的窗口）", yield, $"可见={IsWindowVisible(child)}");
        _workspace.HideContextMenu();
        bool back = await Until(() => IsWindowVisible(child), 3000, "等右键菜单关掉");
        Add("右键菜单关掉后远程桌面回来", back, $"可见={IsWindowVisible(child)}");

        // 7. 菜单栏的下拉同理
        _root.RunFrame();
        Element? fileMenu = Find(e => e.TextContent.Trim() == "文件(F)");
        if (fileMenu is null) Add("找到菜单栏的「文件」", false, "没找到");
        else
        {
            _root.Input.DispatchClick(fileMenu);
            bool menuYield = await Until(() => _root.Overlay.Layers.Count > 0 && !IsWindowVisible(child), 3000, "等「文件」菜单展开");
            Add("菜单栏下拉展开时远程桌面让开", menuYield, $"覆盖层 {_root.Overlay.Layers.Count} 层，子窗口可见={IsWindowVisible(child)}");
            Grab("rdp-4-menu");
            _root.RunFrame();
            _root.Input.DispatchClick(fileMenu);
            bool menuBack = await Until(() => _root.Overlay.Layers.Count == 0 && IsWindowVisible(child), 3000, "等「文件」菜单收起");
            Add("菜单栏下拉收起后远程桌面回来", menuBack, $"覆盖层 {_root.Overlay.Layers.Count} 层，子窗口可见={IsWindowVisible(child)}");
        }

        // 8. 对话框同理
        var dialog = new MessageDialog { Title = "远程桌面自检", Description = "对话框打开的时候，远程桌面应该让开。" };
        Task<bool> answer = _workspace.Dialogs.ShowAsync(dialog, CancellationToken.None);
        bool dialogYield = await Until(() => _workspace.Dialogs.Current.Peek() == dialog && !IsWindowVisible(child), 3000, "等对话框打开");
        Add("对话框打开时远程桌面让开", dialogYield, $"可见={IsWindowVisible(child)}");
        Grab("rdp-5-dialog");
        dialog.Submit(true);
        await answer;
        await _workspace.ToUi();
        bool dialogBack = await Until(() => _workspace.Dialogs.Current.Peek() is null && IsWindowVisible(child), 3000, "等对话框关掉");
        Add("对话框关掉后远程桌面回来", dialogBack, $"可见={IsWindowVisible(child)}");

        // 9. 断开：宿主进程结束，子窗口没有了
        int? oldProcess = rdp.ProcessId;
        _workspace.Disconnect(tab);
        bool disconnected = await Until(() => tab.State.Value == ConnectionState.Disconnected && rdp.ProcessId is null, 8000, "等断开");
        await Task.Delay(400);
        await _workspace.ToUi();
        Add("断开后宿主进程结束、子窗口销毁", disconnected && child != IntPtr.Zero && !IsWindow(child), $"状态 {tab.State.Value}：{tab.Message.Value}");
        Grab("rdp-6-disconnected");

        // 10. 重新连接
        _workspace.OpenRdpWindow(tab);
        bool reconnected = await Until(() => tab.State.Value == ConnectionState.Connected && rdp.ChildWindow != IntPtr.Zero && IsWindowVisible(rdp.ChildWindow), 60000, "等重新连上");
        Add("点「重新连接」再次连上并显示", reconnected, $"状态 {tab.State.Value} 宿主状态行 [{string.Join(" | ", rdp.StatusLog)}]");

        // 11. 关标签：宿主进程结束
        _workspace.CloseTab(tab.Id);
        bool closed = await Until(() => !_workspace.Tabs.Value.Contains(tab), 5000, "等标签关掉");
        await Task.Delay(800);
        await _workspace.ToUi();
        Add("关掉标签后宿主进程结束", closed && (rdp.ProcessId is null) && (oldProcess is null || !IsProcessAlive(rdp.ProcessId)), $"宿主进程号 {rdp.ProcessId?.ToString() ?? "无"}");
    }

    // ------------------------------------------------------------ 判断

    bool Match(IntPtr child, out string detail)
    {
        _root.RunFrame();
        detail = "";
        if (child == IntPtr.Zero || !IsWindow(child)) { detail = "子窗口不存在"; return false; }
        Element? surface = Find(e => e.HasClass("sh-rdp-surface"));
        if (surface is null) { detail = "没找到标签里的占位元素（当前标签可能不是远程桌面）"; return false; }
        if (!GetWindowRect(child, out NativeRect actual)) { detail = "读不到子窗口位置"; return false; }
        IntPtr main = _workspace.MainWindowHandle;
        double scale = _root.Host?.EffectiveRenderScale ?? 1;
        AwAUI.Rect logical = surface.BoundingRect;
        var origin = new NativePoint { X = (int)Math.Round(logical.X * scale), Y = (int)Math.Round(logical.Y * scale) };
        ClientToScreen(main, ref origin);
        int width = (int)Math.Round((logical.X + logical.Width) * scale) - (int)Math.Round(logical.X * scale);
        int height = (int)Math.Round((logical.Y + logical.Height) * scale) - (int)Math.Round(logical.Y * scale);
        var expected = new NativeRect(origin.X, origin.Y, width, height);
        bool same = Math.Abs(expected.X - actual.X) <= 1 && Math.Abs(expected.Y - actual.Y) <= 1
            && Math.Abs(expected.Width - actual.Width) <= 1 && Math.Abs(expected.Height - actual.Height) <= 1;
        detail = same ? $"都在 {actual}" : $"子窗口 {actual}，标签内容区 {expected}（缩放 {scale:0.###}）";
        return same;
    }

    static string Describe(IntPtr child) => child != IntPtr.Zero && GetWindowRect(child, out NativeRect rect) ? $"子窗口 {rect}" : "子窗口不存在";

    /// <summary>宿主最近一条调整画面的状态行是不是对应当前子窗口的大小（窗口刚变过大小，所以必须有新的一行）。<paramref name="scaled"/> 为真时表示宿主报告的是整体缩放而不是改分辩率。</summary>
    static bool LastResize(RdpTabState rdp, IntPtr child, out bool scaled)
    {
        scaled = false;
        if (child == IntPtr.Zero || !GetClientRect(child, out NativeRect client)) return false;
        for (int i = rdp.StatusLog.Count - 1; i >= 0; i--)
        {
            string line = rdp.StatusLog[i];
            if (line.StartsWith("resized", StringComparison.Ordinal)) scaled = false;
            else if (line.StartsWith("scaled", StringComparison.Ordinal)) scaled = true;
            else continue;
            string[] parts = line.Split('\t');
            return parts.Length == 2 && parts[1] == client.Width + "x" + client.Height;
        }
        return false;
    }

    static bool BelongsTo(IntPtr hwnd, int? processId)
    {
        if (processId is null) return false;
        return ProcessOf(hwnd) == processId.Value;
    }

    static int ProcessOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint process);
        return (int)process;
    }

    static bool IsProcessAlive(int? processId)
    {
        if (processId is null) return false;
        IntPtr handle = OpenProcess(0x1000, false, processId.Value);
        if (handle == IntPtr.Zero) return false;
        try
        {
            _ = GetExitCodeProcess(handle, out uint code);
            return code == 259;
        }
        finally { CloseHandle(handle); }
    }

    Element? Find(Func<Element, bool> match) => Find(_root.RootElement, match);

    static Element? Find(Element root, Func<Element, bool> match)
    {
        if (match(root)) return root;
        foreach (Element child in root.Children)
            if (Find(child, match) is { } found) return found;
        return null;
    }

    // ------------------------------------------------------------ 工具

    void Add(string name, bool passed, string detail)
    {
        _results.Add((name, passed, detail));
        Log($"{(passed ? "通过" : "失败")}  {name}：{detail}");
    }

    async Task<bool> Until(Func<bool> condition, int milliseconds, string what)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                await _workspace.ToUi();
                Add(what, false, "超时");
                return false;
            }
            await Task.Delay(50);
            await _workspace.ToUi();
        }
        await _workspace.ToUi();
        return true;
    }

    void Log(string line)
    {
        _log.AppendLine(line);
        Console.Error.WriteLine("[远程桌面自检] " + line);
    }

    /// <summary>把主窗口自己的画面截下来存成位图（连标题栏一起）。只渲染这个窗口本身：窗口被别的窗口挡着也截得到，也不会截到屏幕上别的东西。</summary>
    void Grab(string name)
    {
        try
        {
            IntPtr main = _workspace.MainWindowHandle;
            if (main == IntPtr.Zero || !GetWindowRect(main, out NativeRect rect) || rect.Width <= 0 || rect.Height <= 0) return;
            _root.RunFrame();
            string path = Path.Combine(_output, name + ".bmp");
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            ScreenCapture.SaveWindow(main, rect.Width, rect.Height, stream);
            Log($"截屏 {name}.bmp {rect.Width}×{rect.Height}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException)
        {
            Log($"截屏 {name} 失败：{error.Message}");
        }
    }

    void Finish()
    {
        int failed = _results.Count(r => !r.Passed);
        var report = new
        {
            passed = _results.Count - failed,
            failed,
            results = _results.Select(r => new { name = r.Name, passed = r.Passed, detail = r.Detail }),
            log = _log.ToString(),
        };
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try { File.WriteAllText(Path.Combine(_output, "rdpcheck.json"), JsonSerializer.Serialize(report, options), new UTF8Encoding(false)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("[远程桌面自检] 结果没有写上：" + error.Message); }
        Console.Error.WriteLine($"[远程桌面自检] 共 {_results.Count} 项，失败 {failed} 项");
        foreach (var tab in _workspace.Tabs.Value) tab.Connection?.Dispose();
        int code = failed == 0 && _results.Count > 0 ? 0 : 1;
        _workspace.Settings.ConfirmOnExit = false;
        _window.Window?.Close();
        _ = Task.Delay(2000).ContinueWith(_ => Environment.Exit(code));
    }

    // ------------------------------------------------------------ Win32

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int X, Y, Width, Height;
        public NativeRect(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
        public override string ToString() => $"{X},{Y} {Width}×{Height}";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RawRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }

    static bool GetWindowRect(IntPtr hwnd, out NativeRect rect)
    {
        RawRect raw;
        bool ok = GetWindowRectRaw(hwnd, out raw);
        rect = new NativeRect(raw.Left, raw.Top, raw.Right - raw.Left, raw.Bottom - raw.Top);
        return ok;
    }

    static bool GetClientRect(IntPtr hwnd, out NativeRect rect)
    {
        RawRect raw;
        bool ok = GetClientRectRaw(hwnd, out raw);
        rect = new NativeRect(0, 0, raw.Right, raw.Bottom);
        return ok;
    }

    static bool Resize(IntPtr hwnd, NativeRect size)
    {
        int screenW = GetSystemMetrics(0), screenH = GetSystemMetrics(1);
        // 别把窗口拉出屏幕：放不下就只拉到屏幕边上
        int width = Math.Min(size.Width, Math.Max(640, screenW - size.X - 8));
        int height = Math.Min(size.Height, Math.Max(400, screenH - size.Y - 40));
        return SetWindowPos(hwnd, IntPtr.Zero, size.X, size.Y, width, height, 0x0004 | 0x0010);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] static extern bool GetWindowRectRaw(IntPtr hwnd, out RawRect rect);
    [DllImport("user32.dll", EntryPoint = "GetClientRect")] static extern bool GetClientRectRaw(IntPtr hwnd, out RawRect rect);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
}

/// <summary>把一个窗口自己的画面按位图（BMP）写进流：测试自检截画面用，不依赖图形库。</summary>
static class ScreenCapture
{
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    public static void SaveWindow(IntPtr hwnd, int width, int height, Stream stream)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new InvalidOperationException("拿不到屏幕的绘图句柄。");
        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height,
                    Planes = 1, BitCount = 32, Compression = 0,
                },
            };
            bitmap = CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("建不了位图。");
            old = SelectObject(memory, bitmap);
            // PW_RENDERFULLCONTENT：让系统把这个窗口（含显卡直接画的内容和子窗口）整块渲染过来
            if (!PrintWindow(hwnd, memory, 2)) throw new InvalidOperationException("截取窗口画面失败。");
            SelectObject(memory, old);
            old = IntPtr.Zero;
            int stride = width * 4;
            var pixels = new byte[stride * height];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((ushort)0x4D42);
            writer.Write(54 + pixels.Length);
            writer.Write(0u);
            writer.Write(54u);
            writer.Write(Marshal.SizeOf<BitmapInfoHeader>());
            writer.Write(width);
            writer.Write(-height);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0u);
            writer.Write(pixels.Length);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(pixels);
            writer.Flush();
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memory, old);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
