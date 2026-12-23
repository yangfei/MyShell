namespace MyShell.Core.Scripting;

/// <summary>脚本目录里的一个脚本文件。</summary>
public sealed record ScriptFileInfo(string Name, string Path, string Language, DateTime Modified)
{
    /// <summary>扩展名是 .js 还是 .py（不认识的语言为空字符串）。</summary>
    public static string LanguageOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".js" => "JavaScript",
        ".py" => "Python",
        _ => "",
    };
}

/// <summary>脚本目录（文档\MyShell\Scripts）的辅助：列脚本、判断类型。Python 桥接模块 xsh.py 不算脚本，不列出来。</summary>
public static class ScriptLibrary
{
    /// <summary>Python 桥接模块的文件名（写在脚本目录里；脚本管理器不列出它，也不把它当脚本运行）。</summary>
    public const string BridgeModuleName = "xsh.py";

    /// <summary>是不是能运行的脚本文件（.js 或 .py，不区分大小写；xsh.py 除外）。</summary>
    public static bool IsScriptFile(string path)
    {
        if (!ScriptFileInfo.LanguageOf(path).Any()) return false;
        return !System.IO.Path.GetFileName(path).Equals(BridgeModuleName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>列出目录里的 .js / .py 脚本，按文件名排序（不区分大小写）。目录不存在或者列不出来时返回空列表。</summary>
    public static IReadOnlyList<ScriptFileInfo> List(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return [];
        try
        {
            var files = new List<ScriptFileInfo>();
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                if (!IsScriptFile(path)) continue;
                string name = Path.GetFileName(path);
                DateTime modified;
                try { modified = File.GetLastWriteTime(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { modified = DateTime.MinValue; }
                files.Add(new ScriptFileInfo(name, path, ScriptFileInfo.LanguageOf(path), modified));
            }
            files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            return files;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return [];
        }
    }
}
