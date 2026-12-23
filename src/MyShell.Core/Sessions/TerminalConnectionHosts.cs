using MyShell.Core.Local;
using MyShell.Core.Security;
using MyShell.Core.Serial;
using MyShell.Core.Ssh;

namespace MyShell.Core.Sessions;

/// <summary>
/// 按会话的协议创建对应的终端连接宿主：本地终端、串口各有自己的实现，
/// 其余协议走 <see cref="TerminalConnection"/>（其中安全外壳协议、Telnet、Rlogin 能连，没实现的协议会明确报错）。
/// </summary>
public static class TerminalConnectionHosts
{
    public static ITerminalConnectionHost Create(SessionEntry entry, Func<string, SessionEntry?> resolveSession,
        ISecretProtector protector, IHostKeyVerifier verifier, IAuthenticationPrompter prompter) => entry.Protocol switch
    {
        SessionProtocol.LocalShell => new LocalShellConnection(entry),
        SessionProtocol.Serial => new SerialConnection(entry),
        _ => new TerminalConnection(entry, resolveSession, protector, verifier, prompter),
    };
}