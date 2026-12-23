using MyShell.TermCore;

namespace MyShell.Core.Protocols;

/// <summary>
/// 协议无关的终端传输层：安全外壳协议（SSH）、Telnet、Rlogin 都实现它。
/// 负责把远端输出送进终端、把按键写回远端、窗口大小变化时通知远端，断开时给出原因。
/// </summary>
public interface ITerminalTransport : ITerminalSender, IDisposable
{
    /// <summary>已经断开。参数是原因（正常关闭时为空）。</summary>
    event Action<string?>? Closed;

    /// <summary>断开时（无论什么原因）完成，用来等这次会话结束。</summary>
    Task Completion { get; }
}