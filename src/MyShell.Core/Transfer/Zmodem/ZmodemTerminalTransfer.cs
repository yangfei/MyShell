using MyShell.TermCore;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>把终端会话与 ZMODEM 收发引擎接起来：挂上/摘掉流过滤器，结束时把剩下的字节还给终端。</summary>
public static class ZmodemTerminalTransfer
{
    /// <summary>在终端会话上接收 ZMODEM 文件（远端运行 sz 时本机收），保存到 <paramref name="directory"/>。</summary>
    public static async Task<ZmodemSessionResult> ReceiveAsync(TerminalSession session, string directory, ZmodemReceiveOptions options,
        Action<ZmodemProgress>? progress, CancellationToken cancellationToken)
    {
        var channel = new ZmodemTerminalChannel(session, captureImmediately: false);
        channel.Attach();
        try
        {
            var result = await new ZmodemReceiver(channel, options, progress).ReceiveAsync(directory, cancellationToken).ConfigureAwait(false);
            channel.Detach();
            if (result.Success) channel.DrainToTerminal();
            return result;
        }
        finally
        {
            channel.Detach();
            if (ReferenceEquals(session.StreamFilter, channel)) session.StreamFilter = null;
        }
    }

    /// <summary>在终端会话上发送 ZMODEM 文件（远端运行 rz 接收）。</summary>
    public static async Task<ZmodemSessionResult> SendAsync(TerminalSession session, IReadOnlyList<string> files, ZmodemSendOptions options,
        Action<ZmodemProgress>? progress, CancellationToken cancellationToken)
    {
        var channel = new ZmodemTerminalChannel(session, captureImmediately: true);
        channel.Attach();
        try
        {
            var result = await new ZmodemSender(channel, options, progress).SendAsync(files, cancellationToken).ConfigureAwait(false);
            channel.Detach();
            if (result.Success) channel.DrainToTerminal();
            return result;
        }
        finally
        {
            channel.Detach();
            if (ReferenceEquals(session.StreamFilter, channel)) session.StreamFilter = null;
        }
    }
}