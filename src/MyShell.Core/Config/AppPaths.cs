namespace MyShell.Core.Config;

/// <summary>
/// 程序的数据放在哪。
/// 用户看得到、要备份的（会话、配色、日志、设置）放「文档\MyShell」；
/// 丢了也无所谓的（窗口位置、面板宽度之类的缓存）放本地应用数据目录。
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? documentsDirectory = null, string? localDataDirectory = null)
    {
        Documents = documentsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MyShell");
        LocalData = localDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyShell");
    }

    public static AppPaths Default { get; } = new();

    /// <summary>「文档\MyShell」。</summary>
    public string Documents { get; }

    /// <summary>「%LOCALAPPDATA%\MyShell」。</summary>
    public string LocalData { get; }

    /// <summary>会话库：子目录就是分组。</summary>
    public string Sessions => Path.Combine(Documents, "Sessions");

    /// <summary>受信任的主机密钥名单（与 OpenSSH 的 known_hosts 同一个格式）。</summary>
    public string KnownHosts => Path.Combine(Documents, "known_hosts");

    /// <summary>配色方案（.scs 或 .json）。</summary>
    public string ColorSchemes => Path.Combine(Documents, "ColorSchemes");

    /// <summary>终端日志。</summary>
    public string Logs => Path.Combine(Documents, "Logs");

    public string Settings => Path.Combine(Documents, "settings.json");

    /// <summary>窗口位置、大小、面板宽度。</summary>
    public string WindowLayout => Path.Combine(LocalData, "window.json");

    public void EnsureDirectories()
    {
        foreach (string directory in new[] { Documents, Sessions, ColorSchemes, Logs, LocalData })
            Directory.CreateDirectory(directory);
    }
}
