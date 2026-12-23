using System.Globalization;
using System.Text.RegularExpressions;
using MyShell.Core.Sessions;

namespace MyShell.Core.Config;

/// <summary>日志文件路径模板的展开与默认位置。</summary>
public static class LogPaths
{
    static readonly Regex Variable = new(@"\{(name|host|user|date|time)(?::([^}]*))?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 把模板里的变量换成实际的值：<c>{name}</c> 会话名、<c>{host}</c> 主机、<c>{user}</c> 用户名、
    /// <c>{date:格式}</c> 与 <c>{time:格式}</c> 当前的日期时间按 .NET 的格式写（例如 <c>{date:yyyy-MM-dd}</c>）。
    /// 会话名、主机、用户名里不能当文件名的字符换成下划线。
    /// </summary>
    public static string Expand(string? template, SessionEntry entry, DateTime now)
    {
        if (string.IsNullOrEmpty(template)) return "";
        return Variable.Replace(template, match =>
        {
            string name = match.Groups[1].Value.ToLowerInvariant();
            string? format = match.Groups[2].Success ? match.Groups[2].Value : null;
            return name switch
            {
                "name" => Safe(entry.Name),
                "host" => Safe(entry.Host),
                "user" => Safe(entry.UserName),
                "date" => now.ToString(format is { Length: > 0 } ? format : "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "time" => now.ToString(format is { Length: > 0 } ? format : "HHmmss", CultureInfo.InvariantCulture),
                _ => match.Value,
            };
        });
    }

    /// <summary>
    /// 自动开始记录时写哪个文件：模板为空时用「文档\MyShell\Logs\会话名_日期.log」；
    /// 展开后是相对路径的，也放在日志文件夹里。
    /// </summary>
    public static string Resolve(string? template, SessionEntry entry, AppPaths paths, DateTime now)
    {
        string expanded = Expand(template, entry, now);
        if (expanded.Length == 0) expanded = $"{Safe(entry.Name)}_{now:yyyy-MM-dd}.log";
        if (!Path.IsPathRooted(expanded)) expanded = Path.Combine(paths.Logs, expanded);
        return Path.GetFullPath(expanded);
    }

    static string Safe(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        foreach (char c in text) result.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        return result.ToString();
    }
}