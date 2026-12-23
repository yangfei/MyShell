using Jint;
using Jint.Runtime;

namespace MyShell.Core.Scripting;

/// <summary>
/// 用 Jint 在本进程里执行 JavaScript（.js）脚本，并把 <c>xsh</c> 对象注入成全局变量。
/// Jint 是同步执行的：调用方应当把它放在后台线程（Task.Run）上跑，脚本里的等待与 Sleep 都是阻塞后台线程，
/// 不会卡住界面线程；对话框从后台线程发起，界面线程照常显示。
/// </summary>
public static class JavaScriptRunner
{
    /// <summary>执行一段 JavaScript 源码。不抛异常：语法错误、脚本抛出的错误、xsh 调用失败都变成失败结果。</summary>
    public static ScriptRunResult Run(string source, IScriptHost host, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(host);
        try
        {
            var engine = new Engine(options =>
            {
                // 只开放注入的 xsh 对象：允许调用它的公开方法，但不让脚本拿到 CLR 类型或反射
                options.Interop.Enabled = true;
                options.Interop.AllowGetType = false;
                options.Interop.AllowSystemReflection = false;
                options.Interop.AllowWrite = false;
            });
            engine.SetValue("xsh", new XshObject(host));
            var value = engine.Evaluate(source, fileName ?? "脚本");
            string output = value.IsNull() || value.IsUndefined() ? "" : value.ToString();
            return ScriptRunResult.Ok(output);
        }
        catch (JavaScriptException error)
        {
            return ScriptRunResult.Fail(FormatError(error));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return ScriptRunResult.Fail(FormatError(error));
        }
    }

    static string FormatError(Exception error)
    {
        string message = error.Message;
        return message.Length > 0 ? "脚本出错：" + message : "脚本出错：" + error.GetType().Name;
    }
}
