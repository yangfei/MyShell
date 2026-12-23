namespace MyShell.Core.Scripting;

/// <summary>
/// 按扩展名运行脚本：.js 用 Jint 在本进程里跑（<see cref="JavaScriptRunner"/>），
/// .py 用外部 Python 解释器加本机回环桥接跑（<see cref="PythonRunner"/>）。
/// 两种方式都会阻塞调用线程（脚本里的等待、对话框都是阻塞等待），所以调用方应放在后台线程上（Task.Run）。
/// </summary>
public sealed class ScriptRunner
{
    readonly IScriptHost _host;

    public ScriptRunner(IScriptHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <summary>运行一个脚本文件（.js 或 .py）。不抛异常：读不出文件、不认识扩展名或脚本出错都变成失败结果。</summary>
    /// <param name="path">脚本文件路径。</param>
    /// <param name="scriptsDirectory">脚本目录（Python 桥接模块 xsh.py 放在这里，并加进 PYTHONPATH）。</param>
    public ScriptRunResult RunFile(string path, string scriptsDirectory)
    {
        ArgumentNullException.ThrowIfNull(path);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".js":
            {
                string source;
                try { source = File.ReadAllText(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return ScriptRunResult.Fail("脚本文件读不出来：" + error.Message);
                }
                return JavaScriptRunner.Run(source, _host, Path.GetFileName(path));
            }
            case ".py":
                return PythonRunner.RunFile(path, _host, scriptsDirectory);
            default:
                return ScriptRunResult.Fail("不认识的脚本类型：" + Path.GetExtension(path) + "（只支持 .js 和 .py）");
        }
    }

    /// <summary>直接运行一段 JavaScript 源码（单元测试与将来的内联脚本用）。</summary>
    public ScriptRunResult RunJavaScript(string source, string? fileName = null) => JavaScriptRunner.Run(source, _host, fileName);
}