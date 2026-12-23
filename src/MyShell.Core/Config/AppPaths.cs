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

    /// <summary>用户密钥（私钥和同名的 .pub 公钥文件）。</summary>
    public string Keys => Path.Combine(Documents, "Keys");

    /// <summary>配色方案（.scs 或 .json）。</summary>
    public string ColorSchemes => Path.Combine(Documents, "ColorSchemes");

    /// <summary>高亮集（每个高亮集一个 .json）。</summary>
    public string HighlightSets => Path.Combine(Documents, "HighlightSets");

    /// <summary>终端日志。</summary>
    public string Logs => Path.Combine(Documents, "Logs");

    /// <summary>快速命令（12 个位置，一个 JSON 文件）。</summary>
    public string QuickCommands => Path.Combine(Documents, "quick_commands.json");

    /// <summary>文件标签的本地 / 远端目录书签。</summary>
    public string Bookmarks => Path.Combine(Documents, "bookmarks.json");

    /// <summary>ZMODEM 接收文件的默认保存目录：「文档\MyShell\Downloads」。</summary>
    public string Downloads => Path.Combine(Documents, "Downloads");

    /// <summary>脚本目录：「文档\MyShell\Scripts」，放 .js / .py 脚本与 Python 桥接模块 xsh.py。</summary>
    public string Scripts => Path.Combine(Documents, "Scripts");

    public string Settings => Path.Combine(Documents, "settings.json");

    /// <summary>主密码的验证信息（盐、PBKDF2 迭代次数、验证哈希；不含主密码明文）。</summary>
    public string MasterPassword => Path.Combine(Documents, "master.json");

    /// <summary>窗口位置、大小、面板宽度。</summary>
    public string WindowLayout => Path.Combine(LocalData, "window.json");

    public void EnsureDirectories()
    {
        foreach (string directory in new[] { Documents, Sessions, Keys, ColorSchemes, HighlightSets, Logs, Downloads, Scripts, LocalData })
            Directory.CreateDirectory(directory);
    }
}
