using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyShell.Core.Sessions;

namespace MyShell.Core.Config;

/// <summary>
/// 全局设置：新建会话时的默认外观、以及各处的行为开关。会话里单独设了的以会话为准。
/// </summary>
public sealed class AppSettings
{
    /// <summary>新建会话时终端外观的默认值。</summary>
    public TerminalSettings Terminal { get; set; } = TerminalSettings.Defaults.Clone();

    /// <summary>默认配色方案名。</summary>
    public string ColorScheme { get; set; } = "Xterm";

    /// <summary>启动时显示左侧的会话面板。</summary>
    public bool ShowSessionPanel { get; set; } = false;

    /// <summary>选中文字就自动复制（Xshell 的默认行为）。</summary>
    public bool CopyOnSelect { get; set; } = true;

    /// <summary>在终端里按右键就粘贴（Xshell 的默认是右键弹出菜单，所以这里默认关着）。</summary>
    public bool RightClickPastes { get; set; }

    /// <summary>在终端里按鼠标中键就粘贴。</summary>
    public bool MiddleClickPastes { get; set; } = true;

    /// <summary>关闭标签前确认。</summary>
    public bool ConfirmCloseTab { get; set; } = false;

    /// <summary>还有会话连着的时候关闭窗口先确认。</summary>
    public bool ConfirmOnExit { get; set; } = true;

    /// <summary>最小化主窗口时隐藏到系统托盘（默认关闭）。</summary>
    public bool MinimizeToTray { get; set; }

    /// <summary>关闭主窗口时隐藏到系统托盘，不退出程序（默认关闭）。</summary>
    public bool CloseToTray { get; set; }

    /// <summary>日志里把终端控制序列也写进去（Xshell 的「包括终端代码」）。</summary>
    public bool LogIncludeTerminalCode { get; set; }

    /// <summary>操作标识 → 按键描述，覆盖默认快捷键。</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>首次启动时的导入向导已经问过了。</summary>
    public bool ImportPrompted { get; set; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8), Json) ?? new AppSettings(); }
        catch (Exception error) when (error is JsonException or IOException)
        {
            // 设置文件坏了：换一份默认的，坏文件留着让用户能找回来
            try { File.Copy(path, path + ".broken", overwrite: true); } catch (IOException) { }
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
        File.Move(temporary, full, overwrite: true);
    }
}

/// <summary>窗口上次关闭时的样子（放本地应用数据目录，不算用户数据）。</summary>
public sealed record WindowLayout
{
    public int Width { get; init; } = 1120;
    public int Height { get; init; } = 740;
    public bool Maximized { get; init; }

    /// <summary>窗口左上角在屏幕上的位置；没有记录时为空（居中打开）。</summary>
    public int? Left { get; init; }
    public int? Top { get; init; }

    public bool SessionPanelOpen { get; init; } = false;
    public double SessionPanelWidth { get; init; } = 260;
    public bool MenuBarVisible { get; init; } = true;

    public static WindowLayout Load(string path)
    {
        if (!File.Exists(path)) return new WindowLayout();
        try { return JsonSerializer.Deserialize<WindowLayout>(File.ReadAllText(path, Encoding.UTF8), new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip }) ?? new WindowLayout(); }
        catch (Exception error) when (error is JsonException or IOException) { return new WindowLayout(); }
    }

    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }
}
