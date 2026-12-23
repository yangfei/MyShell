using MyShell.TermCore;

namespace MyShell.Core.Scripting;

/// <summary>
/// 脚本里的 <c>xsh</c> 对象（Xshell 的 xsh 对象模型）：下面挂着 <see cref="Session"/>、<see cref="Screen"/>、<see cref="Dialog"/>。
/// 每次调用都找宿主当前的<b>活动</b>终端会话（不是脚本启动时记下的那一个）。
/// JavaScript（Jint）与 Python 桥接都把方法调用转到这里，保证两种脚本的语义一样。
/// </summary>
public sealed class XshObject
{
    public XshObject(IScriptHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Host = host;
        Session = new XshSession(host);
        Screen = new XshScreen(host);
        Dialog = new XshDialog(host);
    }

    /// <summary>宿主（单元测试与桥接用来核对调用）。</summary>
    public IScriptHost Host { get; }

    /// <summary><c>xsh.Session</c>：会话操作（发送文字、等字符串、暂停、断开）。</summary>
    public XshSession Session { get; }

    /// <summary><c>xsh.Screen</c>：屏幕操作（读屏幕文字、发送、等字符串）。</summary>
    public XshScreen Screen { get; }

    /// <summary><c>xsh.Dialog</c>：对话框（消息框、输入框）。</summary>
    public XshDialog Dialog { get; }
}

/// <summary>等待字符串的公共实现：轮询当前屏幕（不含回滚区），直到出现指定文字或超时。</summary>
public static class ScriptWait
{
    /// <summary>没有给超时参数时默认最多等 30 秒。</summary>
    public const int DefaultTimeoutMs = 30000;

    /// <summary>轮询屏幕的间隔（毫秒）。</summary>
    public const int PollIntervalMs = 50;

    /// <summary>
    /// 等屏幕出现 <paramref name="text"/>：出现返回 true；到 <paramref name="timeoutMs"/> 还没出现返回 false（不抛异常）。
    /// <paramref name="timeoutMs"/> 为负数时用默认的 30 秒，为 0 表示只看一眼当前屏幕。
    /// 空字符串一直算「已经在屏幕上」，立刻返回 true。读取屏幕走 <see cref="TerminalSession.ScreenText"/>（内部加锁）。
    /// </summary>
    public static bool WaitForString(TerminalSession session, string text, int timeoutMs)
    {
        text ??= "";
        if (text.Length == 0) return true;
        if (timeoutMs < 0) timeoutMs = DefaultTimeoutMs;
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (session.ScreenText.Contains(text, StringComparison.Ordinal)) return true;
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) return false;
            Thread.Sleep((int)Math.Min(PollIntervalMs, remaining));
        }
    }
}

/// <summary>
/// <c>xsh.Session</c>：当前活动会话。
/// <c>WaitForString(text[, timeoutMs])</c> 出现返回 true、超时返回 false；
/// 没有活动会话时发送、读屏幕、等待都抛 InvalidOperationException，脚本运行器把它报成失败。
/// </summary>
public sealed class XshSession
{
    readonly IScriptHost _host;

    internal XshSession(IScriptHost host) => _host = host;

    /// <summary>把文字原样发给当前会话（要提交命令请自己带上回车 <c>\r</c>）。</summary>
    public void Send(string? text)
    {
        TerminalSession session = RequireSession();
        session.Send(text ?? "");
    }

    /// <summary>把文字发给当前会话，并在后面补一个回车。</summary>
    public void SendLine(string? text)
    {
        TerminalSession session = RequireSession();
        session.Send((text ?? "") + "\r");
    }

    /// <summary>等当前屏幕出现指定文字（最多等默认的 30 秒）；出现返回 true，超时返回 false。</summary>
    public bool WaitForString(string? text) => WaitForString(text, ScriptWait.DefaultTimeoutMs);

    /// <summary>
    /// 等当前屏幕出现指定文字；出现返回 true，超时返回 false。
    /// <paramref name="timeoutMs"/> 为负数时用默认的 30 秒，为 0 表示只看一眼当前屏幕。
    /// </summary>
    public bool WaitForString(string? text, int timeoutMs) => ScriptWait.WaitForString(RequireSession(), text ?? "", timeoutMs);

    /// <summary>暂停若干毫秒（阻塞脚本所在的线程，不占界面线程）。</summary>
    public void Sleep(int milliseconds)
    {
        if (milliseconds > 0) Thread.Sleep(milliseconds);
    }

    /// <summary>断开当前活动的会话。</summary>
    public void Disconnect() => _host.Disconnect();

    TerminalSession RequireSession() =>
        _host.CurrentSession ?? throw new InvalidOperationException("当前没有打开的终端会话。");
}

/// <summary>
/// <c>xsh.Screen</c>：当前活动会话的屏幕（视口，不含回滚区）。
/// <c>WaitForString</c> 的返回值语义与 <see cref="XshSession.WaitForString(string, int)"/> 相同。
/// </summary>
public sealed class XshScreen
{
    readonly IScriptHost _host;

    internal XshScreen(IScriptHost host) => _host = host;

    /// <summary>把文字原样发给当前会话（与 <c>xsh.Session.Send</c> 相同）。</summary>
    public void Send(string? text) => RequireSession().Send(text ?? "");

    /// <summary>当前屏幕上的文字，按行用换行（<c>\n</c>）分开（终端导出的回车换行统一成换行）。</summary>
    public string Get() => Normalize(RequireSession().ScreenText);

    /// <summary>当前屏幕的每一行文字（行尾不带回车）。</summary>
    public string[] GetLines() => Get().Split('\n');

    /// <summary>终端的屏幕文字按回车换行分行，这里统一成 \n，脚本里按行切分不会留下 \r。</summary>
    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>等当前屏幕出现指定文字（最多等默认的 30 秒）；出现返回 true，超时返回 false。</summary>
    public bool WaitForString(string? text) => WaitForString(text, ScriptWait.DefaultTimeoutMs);

    /// <summary>等当前屏幕出现指定文字；出现返回 true，超时返回 false（负数用默认 30 秒，0 只看一眼）。</summary>
    public bool WaitForString(string? text, int timeoutMs) => ScriptWait.WaitForString(RequireSession(), text ?? "", timeoutMs);

    TerminalSession RequireSession() =>
        _host.CurrentSession ?? throw new InvalidOperationException("当前没有打开的终端会话。");
}

/// <summary>
/// <c>xsh.Dialog</c>：对话框。脚本线程阻塞到用户回答；对话框由宿主投递到界面线程显示。
/// </summary>
public sealed class XshDialog
{
    readonly IScriptHost _host;

    internal XshDialog(IScriptHost host) => _host = host;

    /// <summary>弹一个消息框，等用户点「确定」。</summary>
    public void MsgBox(string? text) => MsgBox(text, "MyShell 脚本");

    /// <summary>弹一个消息框，指定标题；等用户点「确定」。</summary>
    public void MsgBox(string? text, string? title)
    {
        _host.ShowMessageAsync(text ?? "", string.IsNullOrWhiteSpace(title) ? "MyShell 脚本" : title).GetAwaiter().GetResult();
    }

    /// <summary>弹一个输入框，返回用户输入的文字；用户取消时返回空（JavaScript 里是 null）。</summary>
    public string? Prompt(string? text) => Prompt(text, "MyShell 脚本");

    /// <summary>弹一个输入框，指定标题；返回用户输入的文字，用户取消时返回空。</summary>
    public string? Prompt(string? text, string? title) =>
        _host.PromptAsync(text ?? "", string.IsNullOrWhiteSpace(title) ? "MyShell 脚本" : title).GetAwaiter().GetResult();
}
