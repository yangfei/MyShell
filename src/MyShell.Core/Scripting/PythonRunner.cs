using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MyShell.Core.Scripting;

/// <summary>找本机的 Python 解释器：先用环境变量 MYSHELL_PYTHON，再找常见安装位置，最后搜 PATH。</summary>
public static class PythonInterpreter
{
    /// <summary>可以指定 Python 解释器路径的环境变量。</summary>
    public const string EnvironmentVariable = "MYSHELL_PYTHON";

    /// <summary>常见安装位置（本机的探针用的 Conda 也在这里）。</summary>
    public static IReadOnlyList<string> CommonLocations { get; } =
    [
        @"D:\miniconda3\python.exe",
        @"C:\miniconda3\python.exe",
        @"C:\Python313\python.exe",
        @"C:\Python312\python.exe",
        @"C:\Python311\python.exe",
        @"C:\Python310\python.exe",
    ];

    /// <summary>返回找到的 Python 解释器完整路径；找不到返回空。</summary>
    public static string? Find()
    {
        string? configured = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (string candidate in CommonLocations)
        {
            if (File.Exists(candidate)) return candidate;
        }
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string directory = raw.Trim('"');
                if (directory.Length == 0) continue;
                // Windows 应用商店的占位程序（WindowsApps\python.exe）会打开商店而不是运行脚本，跳过
                if (directory.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string name in new[] { "python.exe", "python3.exe" })
                {
                    string full;
                    try { full = Path.Combine(directory, name); }
                    catch (ArgumentException) { continue; }
                    if (File.Exists(full)) return full;
                }
            }
        }
        // 最后试 py 启动器（和 python.exe 一样接受 -B -u 脚本路径）
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0)
        {
            string launcher = Path.Combine(windows, "py.exe");
            if (File.Exists(launcher)) return launcher;
        }
        return null;
    }
}

/// <summary>
/// 用外部 Python 解释器运行 .py 脚本：启动本机回环的 <see cref="PythonBridge"/>，把桥接模块 xsh.py 写到脚本目录并加进
/// PYTHONPATH，再启动解释器。脚本的 xsh 调用经桥接回到主程序的当前活动会话与对话框。
/// 同步阻塞到解释器退出——调用方应放在后台线程上。
/// </summary>
public static class PythonRunner
{
    /// <summary>运行一个 .py 脚本文件。不抛异常：找不到解释器、桥接起不来、脚本非零退出都变成失败结果。</summary>
    public static ScriptRunResult RunFile(string scriptPath, IScriptHost host, string bridgeDirectory)
    {
        ArgumentNullException.ThrowIfNull(scriptPath);
        ArgumentNullException.ThrowIfNull(host);
        string fullPath;
        try { fullPath = Path.GetFullPath(scriptPath); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ScriptRunResult.Fail("脚本路径不对：" + error.Message);
        }
        if (!File.Exists(fullPath)) return ScriptRunResult.Fail("找不到脚本文件：" + fullPath);
        string? python = PythonInterpreter.Find();
        if (python is null)
            return ScriptRunResult.Fail($"找不到 Python 解释器：请把 python 加进 PATH，或者设置环境变量 {PythonInterpreter.EnvironmentVariable} 指向 python.exe。");
        try
        {
            PythonBridge.WriteClientModule(bridgeDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ScriptRunResult.Fail("桥接模块 xsh.py 写不出来：" + error.Message);
        }

        using var bridge = new PythonBridge(host);
        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? bridgeDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // -B 不写 __pycache__（脚本目录保持干净），-u 不缓冲标准输出
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add(fullPath);
        string? existingPath = start.Environment.TryGetValue("PYTHONPATH", out string? current) ? current : null;
        start.Environment["PYTHONPATH"] = string.IsNullOrEmpty(existingPath) ? bridgeDirectory : bridgeDirectory + Path.PathSeparator + existingPath;
        start.Environment["MYSHELL_SCRIPT_HOST"] = "127.0.0.1";
        start.Environment["MYSHELL_SCRIPT_PORT"] = bridge.Port.ToString(CultureInfo.InvariantCulture);
        start.Environment["MYSHELL_SCRIPT_TOKEN"] = bridge.Token;
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["PYTHONIOENCODING"] = "utf-8";

        try
        {
            using Process? process = Process.Start(start);
            if (process is null) return ScriptRunResult.Fail("Python 解释器启动失败。");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            string output = stdout.GetAwaiter().GetResult().Trim();
            string errorText = stderr.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                string detail = errorText.Length > 0 ? errorText : output;
                return ScriptRunResult.Fail($"Python 脚本运行失败（退出码 {process.ExitCode}）：{detail}");
            }
            return ScriptRunResult.Ok(output);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ScriptRunResult.Fail("Python 脚本运行失败：" + error.Message);
        }
    }
}