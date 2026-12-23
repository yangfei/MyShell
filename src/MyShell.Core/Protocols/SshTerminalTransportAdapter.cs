using MyShell.Core.Ssh;
using MyShell.TermCore;

namespace MyShell.Core.Protocols;

/// <summary>把安全外壳协议的终端传输接到协议无关的传输层接口上。</summary>
sealed class SshTerminalTransportAdapter : ITerminalTransport
{
    readonly SshTerminalTransport _inner;
    int _disposed;

    public SshTerminalTransportAdapter(SshTerminalTransport inner)
    {
        _inner = inner;
        _inner.Closed += OnClosed;
    }

    public event Action<string?>? Closed;

    public Task Completion => _inner.Completion;

    public void Send(ReadOnlySpan<byte> data) => _inner.Send(data);

    public void Resize(int columns, int rows, int widthPixels, int heightPixels) =>
        _inner.Resize(columns, rows, widthPixels, heightPixels);

    void OnClosed(SshTerminalTransport transport, string? reason) => Closed?.Invoke(reason);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _inner.Closed -= OnClosed;
        _inner.Dispose();
    }
}