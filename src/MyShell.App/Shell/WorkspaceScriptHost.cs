using MyShell.App.Dialogs;
using MyShell.Core.Scripting;
using MyShell.TermCore;

namespace MyShell.App.Shell;

/// <summary>
/// 把脚本的 xsh 对象接到当前工作区：每次调用都取当前活动标签的终端会话（不是脚本启动时那一个），
/// 对话框走工作区的 DialogService（可在脚本后台线程上调用），断开走工作区的断开命令。
/// </summary>
public sealed class WorkspaceScriptHost : IScriptHost
{
    readonly WorkspaceStore _workspace;

    public WorkspaceScriptHost(WorkspaceStore workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
    }

    public TerminalSession? CurrentSession => _workspace.ActiveTab?.Connection?.Session;

    public string CurrentSessionName
    {
        get
        {
            var tab = _workspace.ActiveTab;
            return tab is null ? "" : tab.Entry.Name;
        }
    }

    public async Task ShowMessageAsync(string text, string title)
    {
        await _workspace.Dialogs.ShowAsync(new MessageDialog
        {
            Title = title,
            Description = text,
        }, CancellationToken.None).ConfigureAwait(false);
        await _workspace.ToUi();
    }

    public async Task<string?> PromptAsync(string text, string title)
    {
        string? answer = await _workspace.Dialogs.ShowAsync(new InputDialog
        {
            Title = title,
            Label = text,
        }, CancellationToken.None).ConfigureAwait(false);
        await _workspace.ToUi();
        return answer;
    }

    public void Disconnect()
    {
        var tab = _workspace.ActiveTab;
        if (tab is null) return;
        // 断开要改标签上的状态：投递到界面线程，等它做完（脚本在后台线程上等，界面线程照常处理）
        if (_workspace.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            using var done = new ManualResetEventSlim(false);
            dispatcher.Post(() =>
            {
                try { _workspace.Disconnect(tab); }
                finally { done.Set(); }
            });
            done.Wait(TimeSpan.FromSeconds(5));
        }
        else
        {
            _workspace.Disconnect(tab);
        }
    }
}
