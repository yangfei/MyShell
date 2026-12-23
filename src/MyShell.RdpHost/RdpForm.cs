using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using MyShell.Core.Sessions;

namespace MyShell.RdpHost;

/// <summary>
/// 承载远程桌面的窗口：放着 Windows 自带的远程桌面 ActiveX 控件（MsTscAx），按命令行参数设置服务器、端口、用户名、密码、
/// 分辨率和颜色深度并调用 Connect()。
/// <para>两种显示方式。嵌入模式（<see cref="RdpHostOptions.EmbedParent"/>）：窗口没有边框，挂到主程序的主窗口下面当子窗口，位置和大小由主程序
/// 随 RDP 标签的内容区调整，什么时候显示也由主程序决定；窗口大小变过之后调用控件的 UpdateSessionDisplaySettings 让远程桌面的分辨率跟着变。
/// 独立窗口模式：普通的窗口，用户可以拖动改变大小，远程分辨率同样跟随。</para>
/// <para>连接失败（找不到控件、创建控件失败、设置属性或 Connect() 抛错、等待连接超时）时退出码设为 1 并关闭窗口：给了状态文件就把原因写进去，
/// 否则弹提示框。连上以后连接断了，原因写进状态文件后正常关闭（退出码 0）。</para>
/// </summary>
internal sealed class RdpForm : Form
{
    /// <summary>等待建立连接的上限（秒）：超时还没连上就按连接失败处理（也给人留时间确认证书提示）。</summary>
    const int ConnectTimeoutSeconds = 30;
    const int ConnectingPollInterval = 150;
    /// <summary>连上以后多久看一次连接状态：发现断了就更新标签。</summary>
    const int ConnectedPollInterval = 1000;
    /// <summary>窗口大小变了以后过多久去改远程分辩率。拖动的过程中每隔这段时间改一次，画面始终跟手。</summary>
    const int ResizeSettleMilliseconds = 200;
    /// <summary>连上以后过多久第一次去对远程分辩率：登录要一点时间，登录完成以前控件不接受改分辩率。</summary>
    const int FirstResizeDelayMilliseconds = 1500;
    /// <summary>改分辩率没成时多久再试一次，最多试几次；都不行就改成整体缩放显示。</summary>
    const int RetryResizeMilliseconds = 1500, MaxResizeAttempts = 10;
    /// <summary>远程桌面最小边长（像素）：再小就不改分辩率，改成整体缩放显示。</summary>
    const int MinRemoteSize = 200;

    const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    const long WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
    const long WS_POPUP = unchecked((long)0x80000000), WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000,
        WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
    const long WS_EX_APPWINDOW = 0x00040000, WS_EX_WINDOWEDGE = 0x00000100, WS_EX_CLIENTEDGE = 0x00000200,
        WS_EX_DLGMODALFRAME = 0x00000001, WS_EX_STATICEDGE = 0x00020000;
    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
    const int SW_HIDE = 0;
    /// <summary>WM_SIZE 的参数：SIZE_MINIMIZED（1）的时候客户区大小是 0，不能拿去改分辩率。</summary>
    const int WM_SIZE = 0x0005;

    readonly RdpHostOptions _options;
    readonly System.Windows.Forms.Timer _poll = new() { Interval = ConnectingPollInterval };
    /// <summary>窗口大小变化后的防抖：停下来一会儿再改远程分辩率。</summary>
    readonly System.Windows.Forms.Timer _settle = new() { Interval = ResizeSettleMilliseconds };
    RdpActiveXHost? _host;
    dynamic? _ocx;
    long _startedAt;
    bool _sawConnecting, _failedShown, _closing, _connected;
    /// <summary>远程桌面现在的像素尺寸（控件那边知道的）。</summary>
    Size _remoteSize;
    /// <summary>控件或服务器支不支持不重连就改分辨率；试了几次都不行就改成整体缩放显示。</summary>
    bool _dynamicResolution = true;
    int _resizeAttempts;
    int _lastLoggedState = -1;
    long _lastLoggedTick;
    string? _debugLog;

    /// <summary>进程退出码：0 正常关闭（含连上以后断开），1 控件或连接失败，2 参数不对（入口里设置）。</summary>
    public int ExitCode { get; private set; }

    /// <summary>窗口是不是已经作为子窗口挂到主窗口下面了。</summary>
    public bool IsEmbedded { get; private set; }

    public RdpForm(RdpHostOptions options)
    {
        _options = options;
        _debugLog = Environment.GetEnvironmentVariable("MYSHELL_RDP_DEBUG");
        Text = options.ResolvedTitle;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        try
        {
            // 窗口图标与主程序一致（图标文件编译时嵌在程序里）
            using var stream = typeof(RdpForm).Assembly.GetManifestResourceStream("MyShell.Icon.ico");
            if (stream is not null) Icon = new Icon(stream, 32, 32);
        }
        catch (Exception error) when (error is ArgumentException or OutOfMemoryException or ExternalException) { }
        if (options.IsEmbedded)
        {
            // 子窗口不要边框、不进任务栏、不限定最小尺寸；先放到屏幕外，挂到主窗口下面之前不会露出来
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
        }
        else
        {
            MinimumSize = new Size(320, 240);
            StartPosition = FormStartPosition.CenterScreen;
        }
        ClientSize = new Size(options.Width, options.Height);
        _remoteSize = ClientSize;
        Shown += (_, _) =>
        {
            if (_options.IsEmbedded) EmbedInto(new IntPtr(_options.EmbedParent));
            StartHosting();
        };
        FormClosing += OnFormClosing;
        _poll.Tick += OnPollTick;
        _settle.Tick += (_, _) => { _settle.Stop(); UpdateRemoteSize(); };
    }

    /// <summary>
    /// 把这个窗口改成无边框的子窗口并挂到主窗口下面。挂好以后先藏着，等主程序读过连接状态再决定什么时候显示。
    /// 样式要在 SetParent 之后改：系统按调用时的窗口样式决定它是不是子窗口。
    /// </summary>
    void EmbedInto(IntPtr parent)
    {
        IntPtr hwnd = Handle;
        SetParent(hwnd, parent);
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style |= WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN;
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        long extended = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        extended &= ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME | WS_EX_STATICEDGE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(extended));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, ClientSize.Width, ClientSize.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        ShowWindow(hwnd, SW_HIDE);
        IsEmbedded = true;
        Dbg($"已作为子窗口挂到主窗口 {parent} 下面");
    }

    /// <summary>窗口显示出来以后创建 ActiveX 控件并开始配置连接。</summary>
    void StartHosting()
    {
        var control = RdpActiveX.Find();
        if (control is null)
        {
            Fail("找不到 Windows 自带的远程桌面控件（MsTscAx）。请确认这台机器装了远程桌面客户端（mstscax.dll）。");
            return;
        }
        Dbg($"找到控件 {control.Value.ProgId} {control.Value.Clsid}");
        try
        {
            _host = new RdpActiveXHost(control.Value.Clsid);
            ((ISupportInitialize)_host).BeginInit();
            _host.Dock = DockStyle.Fill;
            _host.BackColor = Color.Black;
            Controls.Add(_host);
            ((ISupportInitialize)_host).EndInit();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Fail("创建远程桌面控件失败：" + Describe(error));
            return;
        }
        // 先让窗口画出来，再配置控件并发起连接：连接过程中界面线程还能处理消息
        BeginInvoke(new Action(ConfigureAndConnect));
    }

    /// <summary>给远程桌面控件设属性并调用 Connect()。控件属性经 COM 晚绑定访问（dynamic / IDispatch）。</summary>
    void ConfigureAndConnect()
    {
        if (_failedShown || IsDisposed || _host is null) return;
        try
        {
            object? raw = _host.GetOcx();
            if (raw is null)
            {
                Fail("远程桌面控件没有创建出来（拿不到 ActiveX 对象）。");
                return;
            }
            dynamic ocx = raw;
            ocx.Server = _options.Server;
            if (_options.UserName.Length > 0) ocx.UserName = _options.UserName;
            ocx.DesktopWidth = _remoteSize.Width;
            ocx.DesktopHeight = _remoteSize.Height;
            ocx.ColorDepth = _options.ColorDepth;

            // 端口与密码在 AdvancedSettings 里；ClearTextPassword 设不上时再试控件本身的同名属性
            dynamic advanced = ocx.AdvancedSettings;
            if (advanced is null) throw new InvalidOperationException("远程桌面控件没有 AdvancedSettings 属性。");
            advanced.RDPPort = _options.Port;
            // 服务器开了网络级别身份验证（NLA）时必须开 CredSSP，否则连接建立到一半就悄悄退回未连接
            try { advanced.EnableCredSspSupport = true; }
            catch (Exception error) when (error is not OutOfMemoryException) { Dbg("开启 CredSSP 失败：" + Describe(error)); }
            // 窗口大小和远程分辩率对不上的那段时间整体缩放显示，不出滚动条
            try { advanced.SmartSizing = true; }
            catch (Exception error) when (error is not OutOfMemoryException) { Dbg("开启 SmartSizing 失败：" + Describe(error)); }
            if (_options.Password.Length > 0)
            {
                bool passwordSet = false;
                Exception? passwordError = null;
                try
                {
                    advanced.ClearTextPassword = _options.Password;
                    passwordSet = true;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    passwordError = error;
                }
                if (!passwordSet)
                {
                    try
                    {
                        ocx.ClearTextPassword = _options.Password;
                        passwordSet = true;
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        passwordError ??= error;
                    }
                }
                if (!passwordSet) throw new InvalidOperationException("设置登录密码失败：" + Describe(passwordError));
            }

            _ocx = ocx;
            Dbg($"属性设好，开始 Connect：端口 {_options.Port} 尺寸 {_remoteSize.Width}x{_remoteSize.Height} 嵌入={IsEmbedded}");
            Status("connecting");
            ocx.Connect();
            _startedAt = Environment.TickCount64;
            _poll.Start();
            Dbg("Connect 已调用，开始轮询状态");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Dbg("ConfigureAndConnect 异常：" + error);
            Fail("连接远程桌面失败：" + Describe(error) + TargetLine());
        }
    }

    /// <summary>
    /// 轮询控件的连接状态：IMsTscAx.Connected 的取值 0 = 未连接、1 = 已连接、2 = 正在建立连接。
    /// 连上（1）以后改成低频轮询，状态掉回 0 就说明连接断了；连接过程中先看到「正在建立」又变回「未连接」、或者超时没连上，按连接失败处理。
    /// </summary>
    void OnPollTick(object? sender, EventArgs e)
    {
        if (_failedShown || _ocx is null) return;
        try
        {
            int state = Convert.ToInt32(_ocx.Connected, CultureInfo.InvariantCulture);
            long now = Environment.TickCount64;
            if (state != _lastLoggedState || now - _lastLoggedTick >= 5000)
            {
                _lastLoggedState = state;
                _lastLoggedTick = now;
                Dbg($"状态={state} 已过 {now - _startedAt} 毫秒 连上过={_connected}");
            }
            if (state == 1)
            {
                if (!_connected) OnConnected();
                return;
            }
            if (_connected)
            {
                // 连上以后掉回去：连接断了
                _poll.Stop();
                _connected = false;
                string reason = DisconnectReason();
                Dbg("连上以后断开：" + reason);
                Status("disconnected\t" + reason);
                Close();
                return;
            }
            if (state == 2)
            {
                _sawConnecting = true;
                if (Environment.TickCount64 - _startedAt >= ConnectTimeoutSeconds * 1000L)
                {
                    _poll.Stop();
                    try { _ocx.Disconnect(); } catch (Exception error) when (error is not OutOfMemoryException) { }
                    Fail($"连接远程桌面失败：等待连接超时（{ConnectTimeoutSeconds} 秒）。" + TargetLine());
                }
                return;
            }
            if (state == 0 && _sawConnecting)
            {
                _poll.Stop();
                Fail("连接远程桌面失败：连接没有建立起来（服务器不可达、端口不对或身份验证未通过）。" + TargetLine());
                return;
            }
            if (Environment.TickCount64 - _startedAt >= ConnectTimeoutSeconds * 1000L)
            {
                _poll.Stop();
                try { _ocx.Disconnect(); } catch (Exception error) when (error is not OutOfMemoryException) { }
                Fail($"连接远程桌面失败：等待连接超时（{ConnectTimeoutSeconds} 秒）。" + TargetLine());
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _poll.Stop();
            Fail("连接远程桌面失败：" + Describe(error) + TargetLine());
        }
    }

    /// <summary>连上了：告诉主程序，然后看窗口的实际大小和最初给控件的分辩率是不是一样，不一样就把远程分辩率改成窗口的大小。</summary>
    void OnConnected()
    {
        _connected = true;
        _poll.Interval = ConnectedPollInterval;
        Status("connected");
        Dbg("已连接");
        BeginInvoke(new Action(() =>
        {
            if (!_connected || IsDisposed) return;
            _settle.Stop();
            _settle.Interval = FirstResizeDelayMilliseconds;
            _settle.Start();
        }));
    }

    /// <summary>窗口大小变了（在窗口过程里直接接 WM_SIZE：挂成子窗口以后窗口框架自己的大小事件不一定发得出来）：连上了就过一会儿去对远程分辩率。</summary>
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // 参数是窗口状态：0 = 正常、1 = 最小化、2 = 最大化。最小化时客户区大小是 0，跳过
        if (m.Msg == WM_SIZE && m.WParam != (IntPtr)1 && _connected && !_failedShown && !_settle.Enabled)
        {
            // 拖动的过程中连续来很多次，只认第一次：过一会儿按那时的大小改，改完再有变化就再来
            _settle.Interval = ResizeSettleMilliseconds;
            _settle.Start();
        }
    }

    /// <summary>窗口客户区现在的像素尺寸（直接问系统，不依赖窗口框架缓存的值）。</summary>
    Size ClientPixels()
    {
        GetClientRect(Handle, out NativeRect rect);
        return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>
    /// 让远程桌面的分辩率等于窗口现在的像素尺寸（1 个像素对 1 个像素，不用缩放）。
    /// 用控件的 UpdateSessionDisplaySettings（Windows 8.1 起的控件有，不用重连）；登录完成以前调用会被拒绝，所以没成就过一会儿再试，
    /// 试了几次都不行（控件或服务器不支持）就改成整体缩放显示。
    /// </summary>
    void UpdateRemoteSize()
    {
        if (!_connected || _failedShown || _ocx is null || IsDisposed) return;
        Size size = ClientPixels();
        if (size.Width < MinRemoteSize || size.Height < MinRemoteSize) return;
        if (size == _remoteSize) return;
        if (!_dynamicResolution)
        {
            Status($"scaled\t{size.Width}x{size.Height}");
            return;
        }
        _resizeAttempts++;
        string? failure;
        try
        {
            // 七个参数：桌面宽、桌面高、显示器物理宽（毫米，不知道就给 0）、物理高、方向（0 = 横向）、桌面缩放百分比、设备缩放百分比
            int result = Convert.ToInt32(_ocx.UpdateSessionDisplaySettings(size.Width, size.Height, 0, 0, 0, 100, 100), CultureInfo.InvariantCulture);
            failure = result < 0 ? $"返回 0x{result:X8}" : null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            failure = DescribeChain(error);
        }
        if (failure is null)
        {
            _remoteSize = size;
            _resizeAttempts = 0;
            Dbg($"远程分辩率改为 {size.Width}x{size.Height}");
            Status($"resized\t{size.Width}x{size.Height}");
            return;
        }
        if (_resizeAttempts < MaxResizeAttempts)
        {
            Dbg($"UpdateSessionDisplaySettings 第 {_resizeAttempts} 次没成：{failure}，过一会儿再试");
            _settle.Stop();
            _settle.Interval = RetryResizeMilliseconds;
            _settle.Start();
            return;
        }
        _dynamicResolution = false;
        Dbg($"UpdateSessionDisplaySettings 一直不成：{failure}，改为整体缩放显示");
        Status($"scaled\t{size.Width}x{size.Height}");
    }

    /// <summary>连接断开的说明：控件给了扩展原因就按原因说，没给就笼统地说。</summary>
    string DisconnectReason()
    {
        int code;
        try { code = Convert.ToInt32(_ocx!.ExtendedDisconnectReason, CultureInfo.InvariantCulture); }
        catch (Exception error) when (error is not OutOfMemoryException) { code = 0; }
        return code switch
        {
            1 => "远程会话被断开了。",
            2 => "远程会话被注销了。",
            3 => "服务器因为空闲时间太长结束了会话。",
            4 => "登录等待时间太长，服务器结束了连接。",
            5 => "同一个用户在别处登录，这个会话被接管了。",
            7 or 8 or 9 => "服务器拒绝了连接（不允许这个用户远程登录）。",
            10 => "服务器要求重新验证身份，请重新连接。",
            _ => "连接已断开（可能网络中断，或者服务器关闭了会话）。",
        };
    }

    string TargetLine() => $"\n目标：{_options.Server}:{_options.Port}（用户 {(_options.UserName.Length > 0 ? _options.UserName : "未指定")}）";

    /// <summary>往状态文件追加一行（主程序读出来显示在标签上）。一行里只放一种状态，原因放在制表符后面。</summary>
    void Status(string line)
    {
        if (_options.StatusFile.Length == 0) return;
        try { File.AppendAllText(_options.StatusFile, line.Replace('\r', ' ').Replace('\n', ' ') + "\r\n"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>显示错误，设退出码为 1 并关闭窗口（只做一次）。写了状态文件就不另外弹提示框，主程序会把原因显示在标签上。</summary>
    void Fail(string message)
    {
        if (_failedShown) return;
        Dbg("Fail：" + message.Replace("\n", " / "));
        _failedShown = true;
        ExitCode = 1;
        _poll.Stop();
        _settle.Stop();
        Status("failed\t" + message);
        if (_options.StatusFile.Length == 0) Program.ShowError(message);
        Close();
    }

    void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        _poll.Stop();
        _settle.Stop();
        if (_connected && !_failedShown) Status("closed");
        if (_ocx is not null)
        {
            try { _ocx.Disconnect(); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }
    }

    /// <summary>诊断日志：环境变量 MYSHELL_RDP_DEBUG 指向一个文件时把连接过程写进去（排错用，平时不写）。</summary>
    void Dbg(string message)
    {
        if (string.IsNullOrEmpty(_debugLog)) return;
        try { File.AppendAllText(_debugLog, $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>异常及其内层异常的类型与错误码（晚绑定的调用失败时，真正的原因藏在内层异常里）。</summary>
    static string DescribeChain(Exception error)
    {
        var text = new StringBuilder();
        for (Exception? e = error; e is not null && text.Length < 600; e = e.InnerException)
        {
            if (text.Length > 0) text.Append(" ← ");
            text.Append(e.GetType().Name).Append("（0x").Append(e.HResult.ToString("X8")).Append("）：").Append(Describe(e));
        }
        return text.ToString();
    }

    static string Describe(Exception? error)
    {
        if (error is null) return "未知错误";
        string message = (error.Message ?? "").Trim();
        return message.Length > 0 ? message : error.GetType().Name;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _poll.Dispose();
            _settle.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    static extern IntPtr SetParent(IntPtr child, IntPtr parent);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newLong);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }
}
