using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI;
using AwAUI.UI;
using MyShell.Core.Sessions;

namespace MyShell.App.Shell;

/// <summary>RDP 标签内容区里留给远程桌面的那块位置（由标签内容组件交给 <see cref="RdpTabState"/>）。</summary>
public sealed class RdpView
{
    /// <summary>这块位置在窗口客户区里的矩形（逻辑像素）；还没排出版面时为空。</summary>
    public required Func<Rect?> Bounds { get; init; }

    /// <summary>一个逻辑像素对应多少个屏幕像素。</summary>
    public required Func<double> Scale { get; init; }

    /// <summary>窗口里现在有没有盖在内容上面的东西（对话框、菜单、弹出层）：有的话远程桌面要先让开。</summary>
    public required Func<bool> Covered { get; init; }
}

/// <summary>
/// RDP 标签的运行状态：管理远程桌面宿主进程（MyShell.RdpHost.exe）和它在主窗口里的子窗口。
/// <para>拿到主窗口句柄时是嵌入模式：宿主窗口是挂在主窗口下面的无边框子窗口，位置和大小每 100 毫秒按标签内容区同步一次，
/// 标签内容不是当前标签、或者窗口里有对话框和菜单盖着的时候把它藏起来；宿主把连接过程写进状态文件，这里读出来更新标签状态。
/// 连上之前先显示标签自己的「正在连接」卡片，连上了才把远程桌面的子窗口显示出来。</para>
/// <para>拿不到主窗口句柄时退回独立窗口：宿主自己开一个窗口，这里只跟踪它的退出。</para>
/// </summary>
public sealed class RdpTabState : IDisposable
{
    /// <summary>多久同步一次子窗口的位置（毫秒）。</summary>
    const int SyncInterval = 100;
    /// <summary>宿主进程启动以后这么久还没有任何状态：当作卡死了，结束它并按失败处理。</summary>
    const int HostStartupTimeoutMilliseconds = 45000;

    readonly WorkspaceStore _workspace;
    readonly SessionEntry _entry;
    readonly Decoder _statusDecoder = Encoding.UTF8.GetDecoder();
    Process? _process;
    int _launch;
    bool _disposed;
    string? _statusFile;
    long _statusOffset;
    string _statusTail = "";
    string? _failure, _disconnectNote;
    bool _hostConnected;
    long _startedAt;
    bool _sawStatus;
    RdpView? _view;
    readonly List<string> _statusLog = new();
    IntPtr _child;
    bool _childShown;
    NativeRect _childRect;
    System.Threading.Timer? _sync;

    public RdpTabState(WorkspaceStore workspace, SessionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(entry);
        _workspace = workspace;
        _entry = entry;
    }

    /// <summary>这个状态所属的标签（由 <see cref="WorkspaceTab.Rdp"/> 接上）。</summary>
    public WorkspaceTab? Tab { get; internal set; }

    /// <summary>状态变过一次就加一：RDP 标签据此重建按钮与提示。</summary>
    public State<int> Revision { get; } = new(0);

    /// <summary>宿主进程现在的进程号；没在运行时为空。</summary>
    public int? ProcessId { get; private set; }

    /// <summary>这次连接是不是嵌在主窗口里（主窗口句柄拿不到时是独立窗口）。</summary>
    public bool IsEmbedded => _process is not null && _statusFile is not null;

    /// <summary>嵌入的远程桌面子窗口的句柄；不是嵌入模式或者子窗口还没挂上来时为 0。</summary>
    public IntPtr ChildWindow => _child;

    /// <summary>这一轮连接里宿主写来的状态行（最近 40 行，排错和自检用；里面没有密码）。</summary>
    public IReadOnlyList<string> StatusLog => _statusLog;

    /// <summary>宿主进程是不是还开着。</summary>
    public bool IsWindowOpen
    {
        get
        {
            Process? process = _process;
            if (process is null) return false;
            try { return !process.HasExited; }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return false; }
        }
    }

    /// <summary>
    /// 连接远程桌面：没有在运行时启动宿主进程；已经开着时嵌入模式把这个标签切到前台，独立窗口模式提示一句。
    /// 启动不了（参数不合法、找不到宿主程序、系统拒绝启动）时标签进入失败状态并返回 false。
    /// </summary>
    public bool Open()
    {
        if (_disposed) return false;
        if (IsWindowOpen)
        {
            if (IsEmbedded)
            {
                if (Tab is { } open && _workspace.ActiveTab != open) _workspace.Activate(open.Id);
            }
            else _workspace.ShowNotice("远程桌面窗口已经打开。");
            return true;
        }
        return StartProcess();
    }

    /// <summary>「重新连接」：先停掉原来的宿主进程，再启动一次新的连接。</summary>
    public bool Reconnect()
    {
        if (_disposed) return false;
        CloseProcess();
        ResetRun();
        return StartProcess();
    }

    /// <summary>断开远程桌面：结束宿主进程（没有在运行时提示一句并返回 false）。</summary>
    public bool Disconnect()
    {
        if (!IsWindowOpen)
        {
            _workspace.ShowNotice("没有打开的远程桌面。");
            return false;
        }
        if (Tab is { } tab) tab.DisconnectedByUser = true;
        CloseProcess();
        return true;
    }

    /// <summary>标签内容区显示出来了：记下这块位置，还没连过就自动开始连接（和终端标签一样）。</summary>
    public void AttachView(RdpView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
        if (_disposed || !_workspace.RdpAutoConnect || IsWindowOpen) return;
        if (Tab is { } tab && tab.State.Peek() == ConnectionState.Idle) Open();
    }

    /// <summary>标签内容区被收掉了（切到别的标签）：远程桌面子窗口跟着藏起来，连接不断。</summary>
    public void DetachView(RdpView view)
    {
        if (!ReferenceEquals(_view, view)) return;
        _view = null;
        HideChild();
    }

    bool StartProcess()
    {
        SessionEntry entry = _entry;
        string? password = _workspace.Protector.Unprotect(entry.Password);
        IntPtr parent = _workspace.MainWindowHandle;
        bool embed = parent != IntPtr.Zero;
        var size = embed ? InitialSize() : (RdpHostOptions.DefaultWidth, RdpHostOptions.DefaultHeight);
        string? statusFile = embed ? NewStatusFile() : null;
        RdpHostOptions options = RdpSessionOptions.FromEntry(entry, password, size.Item1, size.Item2, embed ? parent.ToInt64() : 0, statusFile ?? "");
        if (options.Validate() is { } problem)
        {
            DiscardStatusFile(statusFile);
            Fail("不能打开远程桌面：" + problem);
            return false;
        }
        string? executable = RdpHostLocator.FindFromApp();
        if (executable is null)
        {
            DiscardStatusFile(statusFile);
            Fail("找不到远程桌面宿主程序（MyShell.RdpHost.exe）：请先构建整个解决方案，"
                + "或者设置环境变量 " + RdpHostLocator.EnvironmentVariable + " 指向 MyShell.RdpHost.exe。");
            return false;
        }
        try
        {
            ProcessStartInfo start = RdpHostArguments.CreateStartInfo(options, executable);
            // 主程序自己是用 dotnet.exe 启动的时候（例如本地 SDK 里的 dotnet.exe），
            // 宿主程序的 apphost 找不到同一个 .NET 运行时：把当前 dotnet 的根目录告诉它（DOTNET_ROOT）
            if (FindCurrentDotnetRoot() is { } dotnetRoot) start.Environment["DOTNET_ROOT"] = dotnetRoot;
            Process? process = Process.Start(start);
            if (process is null)
            {
                DiscardStatusFile(statusFile);
                Fail("启动远程桌面宿主程序失败：系统没有返回进程。");
                return false;
            }
            ResetRun();
            int launch = Interlocked.Increment(ref _launch);
            _process = process;
            ProcessId = process.Id;
            _statusFile = statusFile;
            _startedAt = Environment.TickCount64;
            if (Tab is { } tab)
            {
                tab.DisconnectedByUser = false;
                tab.State.Value = ConnectionState.Connecting;
                tab.Message.Value = embed ? "正在连接远程桌面…" : "正在打开远程桌面窗口…";
            }
            Revision.Value = Revision.Peek() + 1;
            if (embed)
            {
                _sync?.Dispose();
                _sync = new System.Threading.Timer(_ => Pump(), null, SyncInterval, SyncInterval);
            }
            _ = WatchProcessAsync(process, launch);
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            DiscardStatusFile(statusFile);
            Fail("启动远程桌面宿主程序失败：" + error.Message);
            return false;
        }
    }

    /// <summary>这一轮连接开始前清掉上一轮留下的东西（失败原因、状态文件的读取位置、子窗口句柄）。</summary>
    void ResetRun()
    {
        _failure = null;
        _disconnectNote = null;
        _hostConnected = false;
        _sawStatus = false;
        _statusOffset = 0;
        _statusTail = "";
        _statusDecoder.Reset();
        _child = IntPtr.Zero;
        _childShown = false;
        _childRect = default;
        _statusLog.Clear();
    }

    /// <summary>远程桌面最初的像素尺寸：标签内容区现在的大小，太小或太大时夹到控件支持的范围内（随后子窗口会被摆到实际位置）。</summary>
    (int, int) InitialSize()
    {
        double scale = 1;
        Rect? bounds = null;
        try
        {
            scale = _view?.Scale() ?? 1;
            bounds = _view?.Bounds();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { scale = 1; bounds = null; }
        if (bounds is not { Width: > 0, Height: > 0 } b) return (RdpHostOptions.DefaultWidth, RdpHostOptions.DefaultHeight);
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        int width = (int)Math.Clamp(Math.Round(b.Width * scale), RdpHostOptions.MinWidth, RdpHostOptions.MaxWidth);
        int height = (int)Math.Clamp(Math.Round(b.Height * scale), RdpHostOptions.MinHeight, RdpHostOptions.MaxHeight);
        return (width, height);
    }

    static string NewStatusFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MyShell");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "rdp-" + Guid.NewGuid().ToString("N") + ".status");
    }

    static void DiscardStatusFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>当前程序是用 dotnet.exe 启动的、而且那个目录下有运行时（shared\Microsoft.NETCore.App）时返回它的根目录。</summary>
    static string? FindCurrentDotnetRoot()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath)) return null;
        if (!Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return null;
        string? directory = Path.GetDirectoryName(processPath);
        if (string.IsNullOrEmpty(directory)) return null;
        return Directory.Exists(Path.Combine(directory, "shared", "Microsoft.NETCore.App")) ? directory : null;
    }

    /// <summary>请马上对一次远程桌面子窗口的位置：在界面线程上就直接做，否则投递过去。标签内容每排完一次版调用一次，拖动窗口时跟手。</summary>
    public void SyncNow()
    {
        if (_disposed || _process is null || _sync is null) return;
        Pump();
    }

    void Pump()
    {
        try
        {
            if (_workspace.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Sync);
            else Sync();
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>
    /// 在界面线程上做一轮同步：读宿主写的新状态、看宿主是不是卡住了、找挂上来的子窗口，
    /// 再按标签内容区的位置决定子窗口显示不显示、摆在哪儿。
    /// </summary>
    void Sync()
    {
        if (_disposed || _process is null) return;
        ReadStatus();
        if (!_hostConnected && !_sawStatus && Environment.TickCount64 - _startedAt >= HostStartupTimeoutMilliseconds)
        {
            _failure = "远程桌面宿主程序没有响应，已结束它。";
            CloseProcess();
            return;
        }
        if (_child == IntPtr.Zero) FindChild();
        if (_child == IntPtr.Zero) return;

        bool show = _hostConnected && _view is not null && !_view.Covered();
        var target = default(NativeRect);
        if (show)
        {
            Rect? bounds = _view!.Bounds();
            if (bounds is not { } b)
            {
                show = false;
            }
            else
            {
                double scale = _view.Scale();
                if (!(scale > 0) || double.IsNaN(scale)) scale = 1;
                int x = (int)Math.Round(b.X * scale), y = (int)Math.Round(b.Y * scale);
                int width = (int)Math.Round(b.Width * scale), height = (int)Math.Round(b.Height * scale);
                // 位置取整以后右边和下边可能差一个像素：按右下角对齐到像素网格
                width = Math.Max(0, (int)Math.Round((b.X + b.Width) * scale) - x);
                height = Math.Max(0, (int)Math.Round((b.Y + b.Height) * scale) - y);
                if (width <= 0 || height <= 0) show = false;
                else target = new NativeRect(x, y, width, height);
            }
        }
        if (!show)
        {
            if (_childShown) HideChild();
            return;
        }
        if (_childShown && target.Equals(_childRect)) return;
        if (Native.SetWindowPos(_child, IntPtr.Zero, target.X, target.Y, target.Width, target.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW))
        {
            _childShown = true;
            _childRect = target;
        }
    }

    void HideChild()
    {
        _childShown = false;
        if (_child != IntPtr.Zero) Native.ShowWindow(_child, Native.SW_HIDE);
    }

    /// <summary>在主窗口下面找属于宿主进程的那个最外层子窗口（宿主把自己挂上来要一会儿，找不到下一轮再找）。</summary>
    void FindChild()
    {
        IntPtr parent = _workspace.MainWindowHandle;
        Process? process = _process;
        if (parent == IntPtr.Zero || process is null) return;
        IntPtr found = IntPtr.Zero;
        Native.EnumChildWindows(parent, (hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != (uint)process.Id) return true;
            // 往上走到直接挂在主窗口下面的那一个
            IntPtr top = hwnd, node = hwnd;
            while (Native.GetParent(node) is { } up && up != parent && up != IntPtr.Zero)
            {
                top = up;
                node = up;
            }
            found = top;
            return false;
        }, IntPtr.Zero);
        if (found != IntPtr.Zero) _child = found;
    }

    /// <summary>读状态文件里新追加的行并逐行处理。</summary>
    void ReadStatus()
    {
        string? path = _statusFile;
        if (path is null) return;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= _statusOffset) return;
            stream.Seek(_statusOffset, SeekOrigin.Begin);
            var bytes = new byte[Math.Min(4096, stream.Length - _statusOffset)];
            int read = 0;
            while (read < bytes.Length)
            {
                int piece = stream.Read(bytes, read, bytes.Length - read);
                if (piece <= 0) break;
                read += piece;
            }
            _statusOffset += read;
            if (read == 0) return;
            var chars = new char[Encoding.UTF8.GetMaxCharCount(read)];
            int count = _statusDecoder.GetChars(bytes.AsSpan(0, read), chars, false);
            string text = _statusTail + new string(chars, 0, count);
            int start = 0;
            while (true)
            {
                int end = text.IndexOf('\n', start);
                if (end < 0) break;
                ApplyStatus(text.Substring(start, end - start).TrimEnd('\r'));
                start = end + 1;
            }
            _statusTail = start < text.Length ? text.Substring(start) : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 宿主写的一行状态：种类加可选的说明（中间隔一个制表符）。
    /// connecting = 开始连接，connected = 连上了，failed = 失败（后面是原因），disconnected = 连上以后断了（后面是原因），
    /// closed = 连着的时候窗口被关了，resized / scaled = 远程画面跟着窗口大小调整了。
    /// </summary>
    public void ApplyStatus(string line)
    {
        if (line.Length == 0) return;
        _sawStatus = true;
        _statusLog.Add(line);
        if (_statusLog.Count > 40) _statusLog.RemoveAt(0);
        int tab = line.IndexOf('\t');
        string kind = tab < 0 ? line : line[..tab];
        string detail = tab < 0 ? "" : line[(tab + 1)..];
        switch (kind)
        {
            case "connected":
                _hostConnected = true;
                if (Tab is { } connected)
                {
                    connected.State.Value = ConnectionState.Connected;
                    connected.Message.Value = null;
                }
                Revision.Value = Revision.Peek() + 1;
                break;
            case "failed":
                _hostConnected = false;
                _failure = detail.Length > 0 ? detail : "连接远程桌面失败。";
                break;
            case "disconnected":
                _hostConnected = false;
                _disconnectNote = detail.Length > 0 ? detail : "连接已断开。";
                break;
            case "closed":
                _hostConnected = false;
                break;
            case "connecting":
                break;
        }
    }

    async Task WatchProcessAsync(Process process, int launch)
    {
        int exitCode = 0;
        bool exited = false;
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            exitCode = process.ExitCode;
            exited = true;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // 进程对象拿不到退出码：当作异常退出
        }

        void Update()
        {
            if (_disposed || launch != Volatile.Read(ref _launch) || !ReferenceEquals(_process, process))
            {
                try { process.Dispose(); } catch (Exception) { }
                return;
            }
            // 宿主退出前写下的最后几行状态还没读：补读一次
            ReadStatus();
            bool userClosed = Tab?.DisconnectedByUser == true;
            _process = null;
            ProcessId = null;
            StopSync();
            DiscardStatusFile(_statusFile);
            _statusFile = null;
            _child = IntPtr.Zero;
            _childShown = false;
            string? failure = _failure;
            string? note = _disconnectNote;
            if (Tab is { } tab)
            {
                if (userClosed)
                {
                    tab.State.Value = ConnectionState.Disconnected;
                    tab.Message.Value = "远程桌面已断开。";
                }
                else if (failure is not null)
                {
                    tab.State.Value = ConnectionState.Failed;
                    tab.Message.Value = failure;
                }
                else if (note is not null)
                {
                    tab.State.Value = ConnectionState.Disconnected;
                    tab.Message.Value = note;
                }
                else if (exited && exitCode == 0)
                {
                    tab.State.Value = ConnectionState.Disconnected;
                    tab.Message.Value = "远程桌面窗口已关闭。";
                }
                else
                {
                    tab.State.Value = ConnectionState.Failed;
                    tab.Message.Value = failure ?? (exited
                        ? $"远程桌面连接失败或异常退出（退出码 {exitCode}）。"
                        : "远程桌面宿主程序异常退出。");
                }
            }
            bool failed = Tab is { State.Value: ConnectionState.Failed };
            if (userClosed) _workspace.ShowNotice("远程桌面已断开。");
            else if (failed) _workspace.ShowNotice(failure ?? "远程桌面连接失败。", isError: true);
            else if (note is not null) _workspace.ShowNotice(note);
            else _workspace.ShowNotice("远程桌面窗口已关闭。");
            Revision.Value = Revision.Peek() + 1;
            try { process.Dispose(); } catch (Exception) { }
        }

        if (_workspace.Dispatcher is { } dispatcher && !dispatcher.CheckAccess()) dispatcher.Post(Update);
        else Update();
    }

    void StopSync()
    {
        _sync?.Dispose();
        _sync = null;
    }

    void Fail(string message)
    {
        if (Tab is { } tab)
        {
            tab.State.Value = ConnectionState.Failed;
            tab.Message.Value = message;
        }
        _workspace.ShowNotice(message, isError: true);
        Revision.Value = Revision.Peek() + 1;
    }

    /// <summary>
    /// 结束宿主进程：嵌入的子窗口发关闭消息，独立窗口请它正常关闭，都不行就直接强制结束；
    /// 请它关闭以后两秒还没退出，再强制结束。进程对象由退出后的收尾释放。
    /// </summary>
    void CloseProcess()
    {
        StopSync();
        Process? process = _process;
        if (process is null) return;
        bool asked;
        try
        {
            if (process.HasExited) return;
            asked = _child != IntPtr.Zero && Native.IsWindow(_child) && Native.PostMessageW(_child, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            if (!asked) asked = process.CloseMainWindow();
            if (!asked) process.Kill(entireProcessTree: false);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            asked = false;
            try { if (!process.HasExited) process.Kill(entireProcessTree: false); }
            catch (Exception killError) when (killError is InvalidOperationException or Win32Exception or NotSupportedException) { }
        }
        if (asked) _ = KillIfStillRunningAsync(process);
    }

    static async Task KillIfStillRunningAsync(Process process)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (!process.HasExited) process.Kill(entireProcessTree: false);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    /// <summary>关标签时调用：结束宿主进程，以后不再更新标签状态。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        // 先结束进程再拦住回调：进程退出的收尾看到已释放就不再动标签
        CloseProcess();
        _disposed = true;
        Interlocked.Increment(ref _launch);
        DiscardStatusFile(_statusFile);
        _statusFile = null;
        _process = null;
        ProcessId = null;
        _child = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int X, Y, Width, Height;
        public NativeRect(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
    }

    delegate bool EnumChildProc(IntPtr hwnd, IntPtr parameter);

    static class Native
    {
        public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        public const int SW_HIDE = 0;
        public const uint WM_CLOSE = 0x0010;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    }
}
