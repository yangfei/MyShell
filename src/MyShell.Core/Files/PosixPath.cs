namespace MyShell.Core.Files;

/// <summary>远端的斜杠路径：规整（去掉 <c>.</c> 和多余斜杠、处理 <c>..</c> 与 <c>~</c>）、上级目录、拼接。</summary>
public static class PosixPath
{
    /// <summary>
    /// 把远端路径规整成从根开始的写法：反斜杠换成斜杠，去掉 <c>.</c> 和多余的斜杠，处理 <c>..</c>，
    /// 开头的 <c>~</c> 换成工作目录；空路径是 <c>/</c>。
    /// </summary>
    public static string Normalize(string? path, string? workingDirectory = null)
    {
        string text = (path ?? "").Trim();
        if (text.Length == 0) return "/";
        text = text.Replace('\\', '/');
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal))
        {
            string home = string.IsNullOrWhiteSpace(workingDirectory) ? "/" : Normalize(workingDirectory);
            text = text.Length == 1 ? home : home.TrimEnd('/') + "/" + text[2..];
        }
        var parts = new List<string>();
        foreach (string segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(segment);
        }
        return "/" + string.Join('/', parts);
    }

    /// <summary>上级目录；已经在根目录时返回空。</summary>
    public static string? Parent(string? path, string? workingDirectory = null)
    {
        string normalized = Normalize(path, workingDirectory);
        if (normalized == "/") return null;
        int slash = normalized.LastIndexOf('/');
        return slash <= 0 ? "/" : normalized[..slash];
    }

    /// <summary>把目录和里面的名称拼成完整路径。</summary>
    public static string Combine(string? directory, string name, string? workingDirectory = null)
    {
        string normalized = Normalize(directory, workingDirectory);
        return normalized == "/" ? "/" + name : normalized.TrimEnd('/') + "/" + name;
    }

    /// <summary>路径的最后一段名称；根目录返回空。</summary>
    public static string NameOf(string? path)
    {
        string normalized = Normalize(path);
        if (normalized == "/") return "";
        int slash = normalized.LastIndexOf('/');
        return normalized[(slash + 1)..];
    }

    /// <summary>把路径里的一段文件名换成合法的本地文件名（非法字符换成下划线）。</summary>
    public static string SafeLocalName(string? name, string fallback = "文件")
    {
        string text = (name ?? "").Trim();
        var cleaned = new System.Text.StringBuilder(text.Length);
        foreach (char c in text) cleaned.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        string result = cleaned.ToString().TrimEnd(' ', '.');
        return result.Length > 0 ? result : fallback;
    }
}