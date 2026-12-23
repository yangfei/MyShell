using MyShell.TermCore;

namespace MyShell.Core.Scripting;

/// <summary>
/// 脚本运行时的宿主：脚本通过 xsh 对象读写的「当前活动终端会话」、对话框与断开操作都从这里来。
/// 界面层（工作区）实现它；脚本在线程池线程上运行，所以这些成员必须能在后台线程上调用，
/// 需要界面线程的工作（弹对话框、断开连接）由宿主自己投递到界面线程。
/// </summary>
public interface IScriptHost
{
    /// <summary>当前活动的终端会话；没有打开终端标签、当前标签是文件标签或者还没有会话时为空。</summary>
    TerminalSession? CurrentSession { get; }

    /// <summary>当前活动会话的名字，用在错误提示里；拿不到时为空字符串。</summary>
    string CurrentSessionName { get; }

    /// <summary>弹一个消息框，等用户点「确定」后完成。脚本线程会阻塞等待它。</summary>
    Task ShowMessageAsync(string text, string title);

    /// <summary>弹一个输入框，返回用户输入的文字；用户取消时返回空。脚本线程会阻塞等待它。</summary>
    Task<string?> PromptAsync(string text, string title);

    /// <summary>断开当前活动的终端会话。</summary>
    void Disconnect();
}
