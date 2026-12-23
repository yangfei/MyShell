using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Transfer;

namespace MyShell.App.Files;

/// <summary>
/// 一个文件标签的传输队列状态：包着 <see cref="TransferEngine"/>，把任务快照放进 <see cref="Tasks"/>（界面读它，变了就重建），
/// 并在任务结束（完成 / 失败 / 取消 / 跳过）时用提示条告诉用户。
/// </summary>
public sealed class TransferQueueState : IDisposable
{
    readonly WorkspaceStore _workspace;
    readonly TransferEngine _engine;
    int _disposed;

    public TransferQueueState(WorkspaceStore workspace, TransferEngine? engine = null)
    {
        _workspace = workspace;
        _engine = engine ?? new TransferEngine(2);
        Tasks = new State<IReadOnlyList<TransferTask>>(_engine.Tasks);
        _engine.Changed += OnChanged;
        _engine.TaskFinished += OnFinished;
    }

    public TransferEngine Engine => _engine;

    /// <summary>所有任务的一份快照；队列在后台线程里变化时写入它，界面组件读它就会在变化时重建。</summary>
    public State<IReadOnlyList<TransferTask>> Tasks { get; }

    /// <summary>队列面板展开着（为假时只显示标题栏）。</summary>
    public State<bool> Expanded { get; } = new(true);

    /// <summary>一个任务到了最终状态（完成 / 失败 / 取消 / 跳过）并在界面线程上提示之后触发。</summary>
    public event Action<TransferTask>? Finished;

    public string EnqueueUpload(ITransferChannel channel, string localPath, string remotePath, TransferOptions? options = null) =>
        _engine.EnqueueUpload(channel, localPath, remotePath, options ?? new TransferOptions());

    public string EnqueueDownload(ITransferChannel channel, string localPath, string remotePath, TransferOptions? options = null) =>
        _engine.EnqueueDownload(channel, localPath, remotePath, options ?? new TransferOptions());

    public bool Cancel(string id) => _engine.Cancel(id);

    public bool Retry(string id) => _engine.Retry(id);

    public int ClearFinished() => _engine.ClearFinished();

    void OnChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // 这可能在后台线程上被调用：State 创建在界面线程上，框架会把写入投递回界面线程
        Tasks.Value = _engine.Tasks;
    }

    void OnFinished(TransferTask task) => _ = AnnounceAsync(task);

    async Task AnnounceAsync(TransferTask task)
    {
        await _workspace.ToUi();
        if (Volatile.Read(ref _disposed) != 0) return;
        // 回到界面线程后把最终状态同步进 Tasks（进度事件的投递可能还在路上）
        Tasks.Value = _engine.Tasks;
        string text = task.Status switch
        {
            TransferStatus.Done when task.Skipped => $"传输已跳过：{task.FileName}（目标已存在）",
            TransferStatus.Done => $"传输完成：{task.FileName}",
            TransferStatus.Failed => $"传输失败：{task.FileName}" + (string.IsNullOrEmpty(task.Error) ? "" : "：" + task.Error),
            TransferStatus.Cancelled => $"已取消传输：{task.FileName}",
            _ => $"传输结束：{task.FileName}",
        };
        _workspace.ShowNotice(text, isError: task.Status == TransferStatus.Failed);
        Finished?.Invoke(task);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _engine.Changed -= OnChanged;
        _engine.TaskFinished -= OnFinished;
        _engine.Dispose();
    }
}