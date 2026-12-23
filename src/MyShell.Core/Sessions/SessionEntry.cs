using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyShell.Core.Security;

namespace MyShell.Core.Sessions;

/// <summary>会话用的协议。</summary>
public enum SessionProtocol
{
    /// <summary>安全外壳协议：终端与文件传输都用它。</summary>
    Ssh,
    LocalShell,
    Serial,
    Telnet,
    Rlogin,
    Ftp,
    Ftps,
    Rdp,
}

/// <summary>登录方式。</summary>
public enum AuthMethod
{
    Password,
    PublicKey,
    /// <summary>只回答服务器的提问（很多开了双因素的服务器是这样）。</summary>
    KeyboardInteractive,
}

/// <summary>打开会话时先显示终端还是文件列表。</summary>
public enum PreferredView
{
    Terminal,
    Files,
}

/// <summary>光标的样子。</summary>
public enum CursorShape
{
    Block,
    Underline,
    Bar,
}

/// <summary>
/// 一个会话：连到哪里、怎么登录、终端长什么样。与界面无关，可以原样写成文件。
/// 为空的外观设置表示跟随全局默认。
/// </summary>
public sealed class SessionEntry
{
    public string Id { get; set; } = NewId();

    /// <summary>显示名称，也是文件名。</summary>
    public string Name { get; set; } = "";

    /// <summary>所在分组：相对会话根目录的路径，各层用斜线分隔；空表示在根下。</summary>
    public string Folder { get; set; } = "";

    public SessionProtocol Protocol { get; set; } = SessionProtocol.Ssh;

    public PreferredView OpenAs { get; set; } = PreferredView.Terminal;

    // ------------------------------------------------------------ 连接

    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string UserName { get; set; } = "";
    public AuthMethod AuthMethod { get; set; } = AuthMethod.Password;

    /// <summary>密码（密文）。没有保存时为空，连接时向用户要。</summary>
    public Secret Password { get; set; } = Secret.Empty;

    /// <summary>私钥文件。</summary>
    public string? PrivateKeyPath { get; set; }

    /// <summary>私钥的口令（密文）。</summary>
    public Secret KeyPassphrase { get; set; } = Secret.Empty;

    /// <summary>依次经过的跳板机会话（按 <see cref="Id"/> 引用别的会话）。</summary>
    public List<string> JumpSessionIds { get; set; } = [];

    /// <summary>登录后代替交互外壳执行的命令。</summary>
    public string? RemoteCommand { get; set; }

    /// <summary>文件标签一开始显示的远端目录。</summary>
    public string? RemoteDirectory { get; set; }

    /// <summary>文件标签一开始显示的本地目录。</summary>
    public string? LocalDirectory { get; set; }

    /// <summary>本地终端（协议为 <see cref="SessionProtocol.LocalShell"/>）启动的命令行，例如 powershell.exe、wsl.exe；空表示 cmd.exe。</summary>
    public string? LocalCommand { get; set; }

    /// <summary>本地终端启动时的工作目录；空表示用户的主目录。</summary>
    public string? LocalWorkingDirectory { get; set; }

    /// <summary>串口终端（协议为 <see cref="SessionProtocol.Serial"/>）的设置。</summary>
    public SerialSettings Serial { get; set; } = new();

    /// <summary>会话连上后自动启动的端口转发规则。</summary>
    public List<TunnelRule> Tunnels { get; set; } = [];

    /// <summary>备注。</summary>
    public string? Note { get; set; }

    // ------------------------------------------------------------ 连接行为

    /// <summary>建立连接与登录的时间上限（秒）。</summary>
    public int ConnectTimeoutSeconds { get; set; } = 20;

    /// <summary>每隔多少秒发一个保活消息；0 表示不发。</summary>
    public int KeepAliveSeconds { get; set; } = 0;

    /// <summary>断线后是否自动重连。</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>最多重连几次；0 表示一直重试。</summary>
    public int ReconnectLimit { get; set; } = 5;

    /// <summary>第一次重连前等待的秒数，之后逐次加倍。</summary>
    public int ReconnectIntervalSeconds { get; set; } = 2;

    // ------------------------------------------------------------ 外观与日志

    public TerminalSettings Terminal { get; set; } = new();

    public LogSettings Logging { get; set; } = new();

    // ------------------------------------------------------------ 来源

    /// <summary>从别的软件导入时的格式（例如「xshell-8」）；自己新建的为空。</summary>
    public string? SourceFormat { get; set; }

    /// <summary>导入时的来源路径（相对那个软件的数据目录）。</summary>
    public string? SourcePath { get; set; }

    /// <summary>复制出一个独立的新会话（编号是新的，内容相同）。</summary>
    public SessionEntry Clone()
    {
        var copy = (SessionEntry)MemberwiseClone();
        copy.Id = NewId();
        copy.JumpSessionIds = [.. JumpSessionIds];
        copy.Terminal = Terminal.Clone();
        copy.Logging = Logging.Clone();
        copy.Serial = Serial.Clone();
        copy.Tunnels = [.. Tunnels.Select(rule => rule.Clone())];
        return copy;
    }

    /// <summary>短小的随机编号，文件名与引用都用它。</summary>
    public static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
}

/// <summary>终端外观。空值表示跟随全局默认。</summary>
public sealed class TerminalSettings
{
    public string? FontFamily { get; set; }

    /// <summary>中日韩文字用的字体（与英文数字分开指定时）。</summary>
    public string? WideFontFamily { get; set; }

    public double? FontSize { get; set; }
    public bool? Bold { get; set; }

    /// <summary>配色方案名。</summary>
    public string? ColorScheme { get; set; }

    /// <summary>高亮集名。</summary>
    public string? HighlightSet { get; set; }

    /// <summary>按键映射名。</summary>
    public string? KeyMap { get; set; }

    /// <summary>报给远端的终端类型，例如 xterm-256color。</summary>
    public string? TerminalType { get; set; }

    /// <summary>字符编码，例如 utf-8、gbk。</summary>
    public string? Encoding { get; set; }

    public int? ScrollbackLines { get; set; }

    public int? Columns { get; set; }
    public int? Rows { get; set; }

    public CursorShape? Cursor { get; set; }
    public bool? CursorBlink { get; set; }

    /// <summary>把 Alt 键当作 Meta 键发给远端。</summary>
    public bool? AltAsMeta { get; set; }

    /// <summary>退格键发什么：ctrl-h 或 del。</summary>
    public string? BackspaceKey { get; set; }

    /// <summary>删除键发什么。</summary>
    public string? DeleteKey { get; set; }

    /// <summary>发出去的换行：cr、lf 或 crlf。</summary>
    public string? NewLineOutgoing { get; set; }

    /// <summary>收到的换行怎么处理：auto、lf 或 crlf。</summary>
    public string? NewLineIncoming { get; set; }

    /// <summary>全局默认值：程序第一次启动时用它，会话里没单独设的项都按它来。</summary>
    public static TerminalSettings Defaults { get; } = new()
    {
        FontFamily = "Consolas",
        WideFontFamily = "Microsoft YaHei",
        FontSize = 14,
        ColorScheme = "Xterm",
        TerminalType = "xterm-256color",
        Encoding = "utf-8",
        ScrollbackLines = 1024,
        Columns = 80,
        Rows = 24,
        Cursor = CursorShape.Block,
        CursorBlink = true,
        AltAsMeta = false,
        BackspaceKey = "ctrl-h",
        DeleteKey = "del",
        NewLineOutgoing = "cr",
        NewLineIncoming = "auto",
    };

    /// <summary>拿全局默认值补上这里没设的项，得到一份每一项都有值的设置。</summary>
    public TerminalSettings ResolvedWith(TerminalSettings defaults) => new()
    {
        FontFamily = FontFamily ?? defaults.FontFamily,
        WideFontFamily = WideFontFamily ?? defaults.WideFontFamily,
        FontSize = FontSize ?? defaults.FontSize,
        Bold = Bold ?? defaults.Bold,
        ColorScheme = ColorScheme ?? defaults.ColorScheme,
        HighlightSet = HighlightSet ?? defaults.HighlightSet,
        KeyMap = KeyMap ?? defaults.KeyMap,
        TerminalType = TerminalType ?? defaults.TerminalType,
        Encoding = Encoding ?? defaults.Encoding,
        ScrollbackLines = ScrollbackLines ?? defaults.ScrollbackLines,
        Columns = Columns ?? defaults.Columns,
        Rows = Rows ?? defaults.Rows,
        Cursor = Cursor ?? defaults.Cursor,
        CursorBlink = CursorBlink ?? defaults.CursorBlink,
        AltAsMeta = AltAsMeta ?? defaults.AltAsMeta,
        BackspaceKey = BackspaceKey ?? defaults.BackspaceKey,
        DeleteKey = DeleteKey ?? defaults.DeleteKey,
        NewLineOutgoing = NewLineOutgoing ?? defaults.NewLineOutgoing,
        NewLineIncoming = NewLineIncoming ?? defaults.NewLineIncoming,
    };

    public TerminalSettings Clone() => (TerminalSettings)MemberwiseClone();
}

/// <summary>终端日志（把屏幕上出现过的文字写进文件）。</summary>
public sealed class LogSettings
{
    /// <summary>一连上就开始记。</summary>
    public bool AutoStart { get; set; }

    /// <summary>日志文件路径，可以用变量：<c>{name}</c> 会话名、<c>{date:yyyy-MM-dd}</c>、<c>{time:HHmmss}</c>。</summary>
    public string? FilePath { get; set; }

    /// <summary>为真时覆盖已有文件，否则追加。</summary>
    public bool Overwrite { get; set; }

    /// <summary>每行前面写上时间。</summary>
    public bool WithTimestamps { get; set; }

    public LogSettings Clone() => (LogSettings)MemberwiseClone();
}

/// <summary>会话文件的读写。每个会话一个 JSON 文件。</summary>
public static class SessionFile
{
    public const string Extension = ".msh.json";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    sealed record Document(int Format, SessionEntry Session);

    /// <summary>读一个会话文件。格式不对时抛 <see cref="InvalidDataException"/>。</summary>
    public static SessionEntry Read(string path)
    {
        Document? document;
        try { document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path, Encoding.UTF8), Json); }
        catch (JsonException error) { throw new InvalidDataException("不是合法的会话文件：" + error.Message, error); }
        if (document is not { Format: >= 1, Session: { } session }) throw new InvalidDataException("不是合法的会话文件");
        if (string.IsNullOrEmpty(session.Id)) session.Id = SessionEntry.NewId();
        return session;
    }

    public static void Write(string path, SessionEntry session)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        // 先写临时文件再替换：写到一半断电也不会留下半个文件
        string temporary = full + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new Document(1, session), Json), new UTF8Encoding(false));
        File.Move(temporary, full, overwrite: true);
    }

    /// <summary>会话对应的文件名：名称里不能做文件名的字符换成下划线。</summary>
    public static string FileNameFor(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
            text.Append(Array.IndexOf(InvalidCharacters, c) >= 0 || char.IsControl(c) ? '_' : c);
        // Windows 不接受以点结尾或只有点的文件名
        string cleaned = text.ToString().TrimEnd(' ', '.');
        if (cleaned.Length == 0) cleaned = "未命名";
        if (cleaned.Length > 120) cleaned = cleaned[..120];
        return cleaned + Extension;
    }

    static readonly char[] InvalidCharacters = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
}
