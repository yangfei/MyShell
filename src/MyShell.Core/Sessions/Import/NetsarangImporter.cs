using System.Security.Principal;
using System.Text;
using MyShell.Core.Security;

namespace MyShell.Core.Sessions.Import;

/// <summary>导入时的提示。警告不影响会话使用，但要告诉用户。</summary>
public sealed record ImportIssue(string File, ImportSeverity Severity, string Message);

public enum ImportSeverity
{
    Info,
    Warning,
}

/// <summary>一次导入的结果。</summary>
public sealed record ImportReport(IReadOnlyList<SessionEntry> Entries, IReadOnlyList<ImportIssue> Issues, int PasswordsMigrated, int PasswordsUnresolved);

/// <summary>导入 Xshell / Xftp 会话需要的设置。</summary>
public sealed record NetsarangImportOptions
{
    /// <summary>当前 Windows 用户的安全标识：解开保存的密码要用。</summary>
    public required string Sid { get; init; }

    /// <summary>当前 Windows 的登录用户名（不是会话里的登录名）。</summary>
    public required string WindowsUserName { get; init; }

    /// <summary>解开之后的密码用什么方案重新加密保存。</summary>
    public required ISecretProtector Protector { get; init; }

    /// <summary>Xshell「用户密钥」所在的目录；会话里只记了密钥名。不知道时为空，密钥路径留空并提示。</summary>
    public string? UserKeysDirectory { get; init; }

    /// <summary>按当前登录的 Windows 用户取。</summary>
    public static NetsarangImportOptions ForCurrentUser(ISecretProtector protector, string? userKeysDirectory = null) => new()
    {
        Sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("取不到当前用户的安全标识"),
        WindowsUserName = Environment.UserName,
        Protector = protector,
        UserKeysDirectory = userKeysDirectory,
    };
}

/// <summary>
/// 把 Xshell 的会话文件（.xsh）与 Xftp 的会话文件（.xfp）转成 MyShell 的会话。
/// 保存过的密码能解开的就迁移过来（重新加密保存）；解不开的留空，第一次连接时再输。
/// </summary>
public sealed class NetsarangImporter(NetsarangImportOptions options)
{
    public NetsarangImportOptions Options => options;

    /// <summary>
    /// 导入一个目录下的全部会话文件（含子目录）；子目录对应分组，接在 <paramref name="targetFolder"/> 下面。
    /// <paramref name="sourcePrefix"/> 加在来源路径前面（例如「Xshell/Sessions」），用来记住这些会话原来在哪。
    /// </summary>
    public ImportReport ImportDirectory(string directory, string targetFolder = "", string sourcePrefix = "")
    {
        var entries = new List<SessionEntry>();
        var issues = new List<ImportIssue>();
        int migrated = 0, unresolved = 0;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("找不到目录：" + directory);
        string root = Path.GetFullPath(directory);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".xsh" or ".xfp")) continue;
            string relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            string folder = Join(targetFolder, Path.GetDirectoryName(relative)!.Replace(Path.DirectorySeparatorChar, '/'));
            var outcome = ImportFile(file, folder, Join(sourcePrefix, relative));
            if (outcome is null) continue;
            entries.Add(outcome.Entry);
            issues.AddRange(outcome.Issues);
            migrated += outcome.PasswordsMigrated;
            unresolved += outcome.PasswordsUnresolved;
        }
        return new ImportReport(entries, issues, migrated, unresolved);
    }

    public sealed record Outcome(SessionEntry Entry, IReadOnlyList<ImportIssue> Issues, int PasswordsMigrated, int PasswordsUnresolved);

    /// <summary>导入一个会话文件。不支持的会话（例如串口、远程桌面）返回空。</summary>
    public Outcome? ImportFile(string path, string folder, string sourcePath)
    {
        var ini = IniFile.Load(path);
        string name = Path.GetFileNameWithoutExtension(sourcePath);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".xsh":
            {
                if (ImportXshell(ini, name, folder, sourcePath) is not { } entry) return null;
                return Finish(entry, ini, "CONNECTION:AUTHENTICATION", sourcePath);
            }
            case ".xfp":
            {
                if (ImportXftp(ini, name, folder, sourcePath) is not { } entry) return null;
                return Finish(entry, ini, "Connection", sourcePath);
            }
            default:
                return null;
        }
    }

    /// <summary>迁移密码；只有会话确实配了私钥时才迁移私钥口令（没有私钥时那个字段是没有意义的残留）。</summary>
    Outcome Finish(SessionEntry entry, IniFile ini, string authSection, string file)
    {
        var issues = new List<ImportIssue>();
        int migrated = 0, unresolved = 0;
        entry.Password = Migrate(ini.Get(authSection, "Password"), file, "密码", issues, ref migrated, ref unresolved);
        bool hasKey = ini.GetString(authSection, "UserKey") is not null;
        entry.KeyPassphrase = hasKey
            ? Migrate(ini.Get(authSection, "Passphrase") ?? ini.Get(authSection, "UserKeyPassPhrase"), file, "私钥口令", issues, ref migrated, ref unresolved)
            : Secret.Empty;
        return new Outcome(entry, issues, migrated, unresolved);
    }

    Secret Migrate(string? stored, string file, string what, List<ImportIssue> issues, ref int migrated, ref int unresolved)
    {
        if (string.IsNullOrEmpty(stored)) return Secret.Empty;
        if (NetsarangPasswordCodec.Decode(stored, options.Sid, options.WindowsUserName) is not { } plain)
        {
            unresolved++;
            issues.Add(new ImportIssue(file, ImportSeverity.Warning, $"保存的{what}解不开（不是在现在这个 Windows 用户下保存的，或文件已损坏）：第一次连接时需要重新输入"));
            return Secret.Empty;
        }
        // 只有校验值、没有内容的占位：等于没有保存
        if (plain.Plain.Length == 0) return Secret.Empty;
        migrated++;
        return options.Protector.Protect(plain.Plain);
    }

    /// <summary>版本号写在文件里：Xshell 在 [SessionInfo] 的 Version（如 8.1），Xftp 在 [Information] 的 MajorVersion。</summary>
    static string XshellFormat(IniFile ini)
    {
        string version = ini.GetString("SessionInfo", "Version") ?? "?";
        return "xshell-" + version.Split('.')[0];
    }

    static string XftpFormat(IniFile ini)
    {
        // 新版本把版本写在 [Information]；Xftp 5 的旧格式写在 [SessionInfo] 的 Version（如 5.1）
        int major = ini.GetInt("Information", "MajorVersion", 0);
        if (major == 0 && int.TryParse(ini.GetString("SessionInfo", "Version")?.Split('.')[0], out int old)) major = old;
        return "xftp-" + (major > 0 ? major : "?");
    }

    // ------------------------------------------------------------ Xshell

    SessionEntry? ImportXshell(IniFile ini, string name, string folder, string sourcePath)
    {
        const string Connection = "CONNECTION", Auth = "CONNECTION:AUTHENTICATION";
        string protocolText = (ini.GetString(Connection, "Protocol") ?? "SSH").Trim();
        SessionProtocol protocol;
        switch (protocolText.ToUpperInvariant())
        {
            case "SSH": protocol = SessionProtocol.Ssh; break;
            case "TELNET": protocol = SessionProtocol.Telnet; break;
            case "RLOGIN": protocol = SessionProtocol.Rlogin; break;
            case "LOCAL":
            case "LOCALSHELL":
            case "LOCAL SHELL": protocol = SessionProtocol.LocalShell; break;
            default:
                // 串口、远程桌面等：现在的模型里没有对应的连接参数，等实现那些协议时再导入
                return null;
        }

        var entry = new SessionEntry
        {
            Name = name,
            Folder = folder,
            SourceFormat = XshellFormat(ini),
            SourcePath = sourcePath,
            Protocol = protocol,
            Host = ini.GetString(Connection, "Host") ?? "",
            Port = ini.GetInt(Connection, "Port", protocol == SessionProtocol.Ssh ? 22 : 23),
            UserName = ini.GetString(Auth, "UserName") ?? "",
            Note = ini.GetString(Connection, "Description"),
        };

        if (protocol != SessionProtocol.LocalShell)
        {
            string? key = ini.GetString(Auth, "UserKey");
            int method = ini.GetInt(Auth, "Method", 0);
            entry.AuthMethod = method switch
            {
                1 => AuthMethod.PublicKey,
                2 => AuthMethod.KeyboardInteractive,
                _ => key is null ? AuthMethod.Password : AuthMethod.PublicKey,
            };
            if (key is not null)
            {
                if (options.UserKeysDirectory is { } keys && File.Exists(Path.Combine(keys, key))) entry.PrivateKeyPath = Path.Combine(keys, key);
                // 密钥文件找不到：口令与认证方式照搬，路径留空，由用户在会话属性里重新选
            }
        }

        entry.ConnectTimeoutSeconds = ini.GetInt(Connection, "TimeOut", 20) is { } timeout && timeout > 0 ? timeout : 20;
        // 保活：新版本在 [CONNECTION:KEEPALIVE] 里，老版本直接在 [CONNECTION] 里
        bool keepAlive = ini.GetBool("CONNECTION:KEEPALIVE", "SendKeepAlive", ini.GetBool(Connection, "SendKeepAlive", false));
        entry.KeepAliveSeconds = keepAlive ? ini.GetInt("CONNECTION:KEEPALIVE", "SendKeepAliveInterval", ini.GetInt(Connection, "SendKeepAliveInterval", 0)) : 0;
        entry.AutoReconnect = ini.GetBool(Connection, "AutoReconnect", true);
        entry.ReconnectLimit = ini.GetInt(Connection, "AutoReconnectLimit", 5);
        entry.ReconnectIntervalSeconds = ini.GetInt(Connection, "AutoReconnectInterval", 2);

        if (protocol == SessionProtocol.Ssh)
        {
            const string Ssh = "CONNECTION:SSH";
            entry.RemoteCommand = ini.GetString(Ssh, "RemoteCommand");
            entry.RemoteDirectory = ini.GetString(Ssh, "InitRemoteDirectory");
            entry.LocalDirectory = ini.GetString(Ssh, "InitLocalDirectory");
        }

        const string Terminal = "TERMINAL", Window = "TERMINAL:WINDOW";
        var terminal = entry.Terminal;
        terminal.TerminalType = MapTerminalType(ini.GetString(Terminal, "Type"));
        terminal.Encoding = MapCodePage(ini.GetString(Terminal, "CodePage") ?? ini.GetString(Connection, "CodePage"));
        terminal.FontFamily = ini.GetString(Window, "FontFace");
        terminal.WideFontFamily = ini.GetString(Window, "AsianFont");
        terminal.FontSize = ini.GetInt(Window, "FontSize", 0) is { } size && size > 0 ? size : null;
        terminal.Bold = (ini.GetInt(Window, "FontStyle", 0) & 1) != 0 ? true : null;
        terminal.ColorScheme = ini.GetString(Window, "ColorScheme");
        terminal.HighlightSet = ini.GetString("HIGHLIGHT", "HighlightSet");
        terminal.KeyMap = ini.GetString(Terminal, "KeyMap");
        terminal.ScrollbackLines = ini.GetInt(Terminal, "ScrollbackSize", -1) is { } scrollback && scrollback >= 0 ? scrollback : null;
        if (ini.GetBool(Terminal, "UseInitSize", false))
        {
            terminal.Columns = ini.GetInt(Terminal, "Cols", 0) is { } cols && cols > 0 ? cols : null;
            terminal.Rows = ini.GetInt(Terminal, "Rows", 0) is { } rows && rows > 0 ? rows : null;
        }
        terminal.Cursor = ini.GetInt(Window, "CursorAppearance", 0) switch { 1 => CursorShape.Underline, 2 => CursorShape.Bar, _ => CursorShape.Block };
        terminal.CursorBlink = ini.GetBool(Window, "CursorBlink", true);
        terminal.AltAsMeta = ini.GetBool(Terminal, "UseAltAsMeta", false) ? true : null;
        // Xshell：0 = 退格发 Ctrl-H、删除发 Esc [ 3 ~；1 = 退格发 Del(0x7F)、删除发…
        terminal.BackspaceKey = ini.GetInt(Terminal, "BackspaceSends", 0) == 1 ? "del" : "ctrl-h";
        terminal.NewLineOutgoing = ini.GetInt(Terminal, "NewLineSend", 0) switch { 1 => "lf", 2 => "crlf", _ => "cr" };

        const string Logging = "LOGGING";
        entry.Logging.AutoStart = ini.GetBool(Logging, "AutoStart", false);
        entry.Logging.FilePath = ini.GetString(Logging, "FilePath");
        entry.Logging.Overwrite = ini.GetBool(Logging, "Overwrite", false);
        return entry;
    }

    // ------------------------------------------------------------ Xftp

    SessionEntry? ImportXftp(IniFile ini, string name, string folder, string sourcePath)
    {
        const string Connection = "Connection";
        // Xftp 的协议是个编号：0 = 文件传输协议（FTP），1 = 安全文件传输（SFTP，走 SSH）
        int protocolNumber = ini.GetInt(Connection, "Protocol", 1);
        if (protocolNumber is not (0 or 1)) return null;
        SessionProtocol protocol = protocolNumber == 0 ? SessionProtocol.Ftp : SessionProtocol.Ssh;

        var entry = new SessionEntry
        {
            Name = name,
            Folder = folder,
            SourceFormat = XftpFormat(ini),
            SourcePath = sourcePath,
            Protocol = protocol,
            OpenAs = PreferredView.Files,
            Host = ini.GetString(Connection, "Host") ?? ini.GetString("Host", "Host") ?? "",
            Port = ini.GetInt(Connection, "Port", protocol == SessionProtocol.Ssh ? 22 : 21),
            UserName = ini.GetString(Connection, "UserName") ?? "",
            Note = ini.GetString(Connection, "Description"),
            ConnectTimeoutSeconds = ini.GetInt(Connection, "TimeOut", 20) is { } timeout && timeout > 0 ? timeout : 20,
            KeepAliveSeconds = ini.GetBool(Connection, "KeepAlive", false) ? ini.GetInt(Connection, "KeepAliveInterval", 30) : 0,
            // Xftp 的 RetryCount 是「断线后重试的次数」：0 就是不重连
            ReconnectLimit = ini.GetInt(Connection, "RetryCount", 5),
            AutoReconnect = ini.GetInt(Connection, "RetryCount", 5) > 0,
            ReconnectIntervalSeconds = ini.GetInt(Connection, "RetryTimer", 2),
        };

        // Xftp：0 = 密码，1 = 公钥
        string? key = ini.GetString(Connection, "UserKey");
        entry.AuthMethod = ini.GetInt(Connection, "AuthMethod", 0) == 1 || key is not null ? AuthMethod.PublicKey : AuthMethod.Password;
        if (key is not null && options.UserKeysDirectory is { } keys && File.Exists(Path.Combine(keys, key))) entry.PrivateKeyPath = Path.Combine(keys, key);

        // 初始目录：带 Wide 前缀的是 Unicode 版本，优先
        entry.LocalDirectory = ini.GetString("WideInitialFolder", "WideLocal") ?? ini.GetString("InitialFolder", "Local") ?? ini.GetString("CONNECTION:FTP", "InitLocalDirectory") ?? ini.GetString("CONNECTION:SSH", "InitLocalDirectory");
        entry.RemoteDirectory = ini.GetString("WideInitialFolder", "WideRemote") ?? ini.GetString("InitialFolder", "Remote") ?? ini.GetString("CONNECTION:FTP", "InitRemoteDirectory") ?? ini.GetString("CONNECTION:SSH", "InitRemoteDirectory");
        return entry;
    }

    // ------------------------------------------------------------ 换算

    /// <summary>Xshell 的终端类型名基本可以直接用；老名字换成对应的 256 色版本。</summary>
    static string? MapTerminalType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "xterm" or "xterm-new" or "xterm-256color" => "xterm-256color",
        "vt100" => "vt100",
        "vt220" => "vt220",
        "ansi" => "ansi",
        "linux" => "linux",
        "screen" or "screen-256color" => "screen-256color",
        var other => other,
    };

    /// <summary>Windows 代码页号 → 编码名。</summary>
    static string? MapCodePage(string? codePage)
    {
        if (!int.TryParse(codePage, out int cp)) return null;
        return cp switch
        {
            0 or 65001 => "utf-8",
            936 => "gbk",
            949 => "euc-kr",
            932 => "shift_jis",
            950 => "big5",
            var other => "cp" + other,
        };
    }

    static string Join(string head, string tail) => string.Join('/', new[] { head, tail }.Where(part => !string.IsNullOrEmpty(part)));
}
