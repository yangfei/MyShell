namespace MyShell.Core.Scripting;

/// <summary>一次脚本运行的结果：成功与否、失败说明，以及脚本输出的文字（标准输出或 JavaScript 最后一个表达式的值）。</summary>
public sealed record ScriptRunResult(bool Success, string Error = "", string Output = "")
{
    public static ScriptRunResult Ok(string output = "") => new(true, "", output);

    public static ScriptRunResult Fail(string error) => new(false, error, "");
}
