using System.Threading.Channels;
using MyShell.TermCore;
using static MyShell.Core.Transfer.Zmodem.ZmodemConstants;

namespace MyShell.Core.Transfer.Zmodem;

/// <summary>
/// 把终端的远端输出与输入接到 ZMODEM 引擎上：作为一个流过滤器装在终端会话上。
/// 接收时先等待触发序列 "**\x18"（两个 ZPAD 加 ZDLE），看到之后才接管后面的字节流，之前的输出照常上屏；
/// 发送时从一开始就接管。接管期间这些字节不进终端引擎，用户按键也被拦住。
/// </summary>
public sealed class ZmodemTerminalChannel : IZmodemChannel, ITerminalStreamFilter, IDisposable
{
    readonly TerminalSession _session;
    readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    readonly object _gate = new();
    readonly List<byte> _pending = [];   // 可能是触发序列开头的字节（最多 2 个 ZPAD）
    bool _capturing;
    bool _detached;

    public ZmodemTerminalChannel(TerminalSession session, bool captureImmediately = false)
    {
        _session = session;
        _capturing = captureImmediately;
    }

    /// <summary>把过滤器挂到终端会话上，开始检查远端输出。</summary>
    public void Attach() => _session.StreamFilter = this;

    /// <summary>是否已经在接管字节流（接收时看到触发序列之后才算接管）。</summary>
    public bool IsCapturing
    {
        get { lock (_gate) return _capturing; }
    }

    /// <summary>接管期间拦住用户的按键输入；接收时还没看到触发序列前不拦（用户还要在远端敲 sz 命令）。</summary>
    public bool BlockInput
    {
        get { lock (_gate) return _capturing; }
    }

    public byte[] Filter(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return [];
        lock (_gate)
        {
            if (_capturing)
            {
                Enqueue(data);
                return [];
            }
            var passthrough = new List<byte>(data.Length);
            int index = 0;
            while (index < data.Length)
            {
                byte value = data[index];
                if (_pending.Count == 0)
                {
                    if (value == ZPAD)
                    {
                        _pending.Add(value);
                        index++;
                    }
                    else
                    {
                        passthrough.Add(value);
                        index++;
                    }
                    continue;
                }
                if (_pending.Count == 1)
                {
                    if (value == ZPAD)
                    {
                        _pending.Add(value);
                        index++;
                    }
                    else
                    {
                        passthrough.Add(_pending[0]);
                        _pending.Clear();   // 当前字节下一轮重新处理
                    }
                    continue;
                }
                // _pending 里是两个 ZPAD
                if (value == ZDLE)
                {
                    _pending.Add(value);
                    _capturing = true;
                    Enqueue(_pending.ToArray());
                    _pending.Clear();
                    index++;
                    if (index < data.Length) Enqueue(data[index..]);
                    return passthrough.ToArray();
                }
                passthrough.Add(_pending[0]);
                _pending.RemoveAt(0);   // 还剩一个 ZPAD，当前字节下一轮重新处理
            }
            return passthrough.ToArray();
        }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.IsEmpty) return ValueTask.CompletedTask;
        ITerminalSender? sender = _session.Sender;
        if (sender is null) throw new IOException("终端连接已经断开");
        sender.Send(data.Span);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<byte[]> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_incoming.Reader.TryRead(out byte[]? chunk)) return chunk;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout <= TimeSpan.Zero) timeoutCts.Cancel();
        else timeoutCts.CancelAfter(timeout);
        try
        {
            if (!await _incoming.Reader.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false))
                throw new IOException("终端连接已经断开");
            return _incoming.Reader.TryRead(out chunk) ? chunk : [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    void Enqueue(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        // 远端缓冲会被复用，这里要复制一份
        _incoming.Writer.TryWrite(data.ToArray());
    }

    /// <summary>从终端上摘掉过滤器并结束输入队列；返回还没凑成触发序列的残余字节。</summary>
    public byte[] Detach()
    {
        if (!_detached)
        {
            _detached = true;
            if (ReferenceEquals(_session.StreamFilter, this)) _session.StreamFilter = null;
            _incoming.Writer.TryComplete();
        }
        lock (_gate)
        {
            byte[] rest = _pending.ToArray();
            _pending.Clear();
            return rest;
        }
    }

    /// <summary>传输结束后把队列里剩下的字节和没凑成触发序列的字节交回终端（先摘掉过滤器）。</summary>
    public void DrainToTerminal()
    {
        if (ReferenceEquals(_session.StreamFilter, this)) _session.StreamFilter = null;
        while (_incoming.Reader.TryRead(out byte[]? chunk))
            if (chunk.Length > 0) _session.Feed(chunk, chunk.Length);
        byte[] pending;
        lock (_gate)
        {
            pending = _pending.ToArray();
            _pending.Clear();
        }
        if (pending.Length > 0) _session.Feed(pending, pending.Length);
    }

    public void Dispose() => Detach();
}