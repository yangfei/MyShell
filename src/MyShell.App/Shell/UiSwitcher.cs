using System.Runtime.CompilerServices;
using AwAUI.Threading;

namespace MyShell.App.Shell;

/// <summary>
/// 回到界面线程：写在 await 后面（<c>await workspace.ToUi();</c>）。
/// 已经在界面线程上时原地继续；否则把后面的代码投递到界面线程去执行。
/// <para>框架不设置同步上下文，所以对话框、剪贴板这些等待结束之后可能落在别的线程上；
/// 等待之后还要读界面、改会话库或标签的，先回到界面线程。</para>
/// <para>不用「投递一个信号再等它」的写法：界面线程手快的话，信号在开始等之前就已经置位，
/// 等待会原地通过，后面的代码还留在原来的线程上。</para>
/// </summary>
public readonly struct UiSwitcher(IDispatcher? dispatcher) : INotifyCompletion
{
    /// <summary>还没有调度器（主窗口没挂载）时当作不用切换。</summary>
    public bool IsCompleted => dispatcher is null || dispatcher.CheckAccess();

    /// <summary>不在界面线程上：后面的代码由界面线程的消息循环来执行。</summary>
    public void OnCompleted(Action continuation) => dispatcher!.Post(continuation);

    /// <summary>等待不产生结果，也不会失败。</summary>
    public void GetResult() { }

    public UiSwitcher GetAwaiter() => this;
}
