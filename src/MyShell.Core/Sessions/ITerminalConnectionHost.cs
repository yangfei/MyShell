using MyShell.Core.Ssh;
using MyShell.TermCore;

namespace MyShell.Core.Sessions;

/// <summary>
/// 一个标签里跑着的终端连接。安全外壳协议（SSH）连接、本地终端等都实现它，
/// 界面层（标签、状态栏、终端画布）只认这个接口，不关心背后连到哪里。
/// 状态变化在后台线程上通知，界面层要投递回界面线程。
/// </summary>
public interface ITerminalConnectionHost : IDisposable
{
    /// <summary>这个连接对应的会话条目。</summary>
    SessionEntry Entry { get; }

    /// <summary>终端：输出进来、按键出去。界面层画的就是它。</summary>
    TerminalSession Session { get; }

    /// <summary>连接现在处于什么阶段。</summary>
    ConnectionState State { get; }

    /// <summary>最近一次状态说明（失败原因、退出码等），给状态栏和横幅用。</summary>
    string? Message { get; }

    /// <summary>底层的安全外壳协议连接；连着的时候可以拿它开文件传输通道、端口转发。本地终端等没有时为空。</summary>
    SshConnection? Connection { get; }

    /// <summary>状态变了（可能在后台线程上）。</summary>
    event Action<ITerminalConnectionHost>? Changed;

    /// <summary>
    /// 开始连接（本地终端是启动命令行程序），等到第一次连上（或确定连不上）为止，返回当时的状态。
    /// 已经在连着就不重复连；断开或失败之后再调用就是重新连接，屏幕内容保留。
    /// </summary>
    Task<ConnectionState> ConnectAsync(int columns, int rows, int widthPixels = 0, int heightPixels = 0);

    /// <summary>断开或失败之后按原来的窗口大小重新连接。</summary>
    void Reconnect();

    /// <summary>窗口大小变了：终端跟着变，连着的话通知对端。</summary>
    void Resize(int columns, int rows, int widthPixels = 0, int heightPixels = 0);

    /// <summary>用户主动断开。</summary>
    void Disconnect();
}