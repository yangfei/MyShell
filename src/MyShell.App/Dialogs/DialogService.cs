using AwAUI.UI;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.App.Dialogs;

/// <summary>
/// 一个等着用户回答的对话框。连接在后台线程上发起它，界面层按 <see cref="DialogService.Current"/> 显示，
/// 用户回答后调用 <see cref="Submit"/>，等待的一方拿到结果继续连接。
/// </summary>
public abstract class DialogRequest
{
    /// <summary>标题栏文字。</summary>
    public string Title { get; init; } = "";

    /// <summary>标题下面的一段说明。</summary>
    public string? Description { get; init; }

    /// <summary>已经回答过，或者已被取消。</summary>
    public abstract bool IsCompleted { get; }

    /// <summary>有了结果时完成。</summary>
    public abstract Task Completion { get; }

    /// <summary>用户关掉了对话框，或者发起对话框的连接已经中止。</summary>
    public abstract void Cancel();
}

/// <summary>带结果的对话框。</summary>
public abstract class DialogRequest<TResult> : DialogRequest
{
    readonly TaskCompletionSource<TResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>取消时的结果。</summary>
    protected abstract TResult CancelledResult { get; }

    /// <summary>用户给出的结果；被取消时是 <see cref="CancelledResult"/>。</summary>
    public Task<TResult> Result => _completion.Task;

    public override Task Completion => _completion.Task;

    public override bool IsCompleted => _completion.Task.IsCompleted;

    /// <summary>用户提交了回答。</summary>
    public void Submit(TResult result) => _completion.TrySetResult(result);

    public override void Cancel() => _completion.TrySetResult(CancelledResult);
}

/// <summary>用户给的密码，以及要不要把它保存到会话里。</summary>
public sealed record PasswordAnswer(string Password, bool Remember);

/// <summary>向用户要密码。</summary>
public sealed class PasswordDialog : DialogRequest<PasswordAnswer?>
{
    public required string Host { get; init; }
    public required string UserName { get; init; }

    /// <summary>为什么要问，例如「密码被服务器拒绝了」。</summary>
    public string? Reason { get; init; }

    protected override PasswordAnswer? CancelledResult => null;
}

/// <summary>键盘交互式认证：服务器给出一段说明和若干问题。</summary>
public sealed class InteractiveDialog : DialogRequest<IReadOnlyList<string>?>
{
    public required string Instruction { get; init; }
    public required IReadOnlyList<AuthenticationQuestion> Questions { get; init; }

    protected override IReadOnlyList<string>? CancelledResult => null;
}

public enum HostKeyChoice
{
    /// <summary>不信任，断开。</summary>
    Reject,
    /// <summary>只这一次。</summary>
    AcceptOnce,
    /// <summary>记进名单，以后不再问。</summary>
    AcceptAndSave,
}

/// <summary>要不要信任服务器出示的主机密钥。</summary>
public sealed class HostKeyDialog : DialogRequest<HostKeyChoice>
{
    public required HostKeyInfo Key { get; init; }

    /// <summary>这台主机以前记录过别的密钥。</summary>
    public required bool Changed { get; init; }

    public string Host => HostKeyStore.Name(Key.Host, Key.Port);
    public string Sha256 => Key.FingerprintSha256;

    /// <summary>MD5 指纹；没有密钥数据时为空。</summary>
    public string? Md5 => Key.Key is { Length: > 0 } key ? HostKeyStore.FingerprintMd5(key) : null;

    protected override HostKeyChoice CancelledResult => HostKeyChoice.Reject;
}

/// <summary>问一个是或否的问题。</summary>
public sealed class ConfirmDialog : DialogRequest<bool>
{
    /// <summary>「是」按钮上的文字，例如「删除」。</summary>
    public string YesText { get; init; } = "确定";

    /// <summary>这件事不可挽回（删除会话之类）：「是」按钮画成红色。</summary>
    public bool IsDestructive { get; init; }

    protected override bool CancelledResult => false;
}

/// <summary>只显示一段文字的消息框（脚本的 xsh.Dialog.MsgBox）：点「确定」关掉。</summary>
public sealed class MessageDialog : DialogRequest<bool>
{
    /// <summary>「确定」按钮上的文字。</summary>
    public string YesText { get; init; } = "确定";

    protected override bool CancelledResult => false;
}

/// <summary>会话选择对话框的结果：已有会话、本地终端，或者新建会话。</summary>
public sealed record SessionChoice(SessionEntry? Entry, bool LocalTerminal, bool NewSession)
{
    public static SessionChoice For(SessionEntry entry) => new(entry, false, false);
    public static readonly SessionChoice Local = new(null, true, false);
    public static readonly SessionChoice New = new(null, false, true);
}

/// <summary>选择一个会话来打开，也可以选本地终端或新建会话。</summary>
public sealed class SessionChooserDialog : DialogRequest<SessionChoice?>
{
    public required IReadOnlyList<SessionEntry> Sessions { get; init; }

    protected override SessionChoice? CancelledResult => null;
}

/// <summary>向用户要一段文字（例如快速连接时缺的用户名）。</summary>
public sealed class InputDialog : DialogRequest<string?>
{
    /// <summary>输入框前面的文字。</summary>
    public required string Label { get; init; }

    /// <summary>输入框里预先填好的文字。</summary>
    public string Value { get; init; } = "";

    public string? Watermark { get; init; }

    /// <summary>交上来的文字不能是空的。</summary>
    public bool Required { get; init; }

    protected override string? CancelledResult => null;
}

/// <summary>
/// 把连接过程中的提问变成对话框。连接在后台线程上调用这里的方法；
/// 对话框按先后顺序一个一个显示（同时只显示一个），用户回答后等待的线程继续。
/// </summary>
public sealed class DialogService : IAuthenticationPrompter
{
    readonly SemaphoreSlim _queue = new(1, 1);

    /// <summary>当前显示着的对话框；没有时为空。从后台线程写入会自动投递到界面线程。</summary>
    public State<DialogRequest?> Current { get; } = new((DialogRequest?)null);

    /// <summary>开始显示一个对话框（在界面线程上触发）。</summary>
    public event Action<DialogRequest>? Shown;

    /// <summary>用户关掉了当前对话框（Esc 键、关闭按钮）。</summary>
    public void Dismiss() => Current.Peek()?.Cancel();

    public async Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken)
    {
        var request = new PasswordDialog { Title = "SSH 密码", Host = host, UserName = userName, Reason = reason };
        return (await ShowAsync(request, cancellationToken).ConfigureAwait(false))?.Password;
    }

    public async Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken)
    {
        var request = new InteractiveDialog { Title = "SSH 用户身份验证", Instruction = instruction, Questions = questions };
        return await ShowAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>显示对话框，等到用户回答、取消，或者 <paramref name="cancellationToken"/> 被取消；返回结果。</summary>
    public async Task<TResult> ShowAsync<TResult>(DialogRequest<TResult> request, CancellationToken cancellationToken)
    {
        try
        {
            await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            request.Cancel();
            return await request.Result.ConfigureAwait(false);
        }
        CancellationTokenRegistration registration = default;
        try
        {
            // 连接被中止时关掉对话框：等待的一方拿到「取消」的结果
            registration = cancellationToken.Register(static state => ((DialogRequest)state!).Cancel(), request);
            Current.Value = request;
            Shown?.Invoke(request);
            return await request.Result.ConfigureAwait(false);
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
            // 只清掉自己：取消时可能已经轮到下一个对话框
            Current.Update(current => ReferenceEquals(current, request) ? null : current);
            _queue.Release();
        }
    }
}
