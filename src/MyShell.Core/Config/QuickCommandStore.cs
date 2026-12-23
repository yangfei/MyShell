using System.Text;
using System.Text.Json;

namespace MyShell.Core.Config;

/// <summary>快速命令的一项：名称、发送给会话的文字、发送后是否补一个回车。</summary>
public sealed class QuickCommand
{
    /// <summary>按钮上显示的名称（可以为空，空位只显示编号）。</summary>
    public string Name { get; set; } = "";

    /// <summary>点击按钮或按下对应快捷键时发送给会话的文字。</summary>
    public string Text { get; set; } = "";

    /// <summary>发送完文字后是否再发一个回车。</summary>
    public bool SendEnter { get; set; } = true;

    /// <summary>是否启用这一项（停用的项显示成灰色，点击不发送）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>没有名称也没有文字的空位。</summary>
    public bool IsEmpty => Name.Length == 0 && Text.Length == 0;

    public QuickCommand Clone() => new() { Name = Name, Text = Text, SendEnter = SendEnter, Enabled = Enabled };
}

/// <summary>
/// 快速命令的存储：文档\MyShell\quick_commands.json 一个 JSON 文件，固定 12 个位置（Ctrl+F1..F12 对应 1..12 号）。
/// 文件不存在或者坏了时给 12 个空位。
/// </summary>
public sealed class QuickCommandStore
{
    /// <summary>固定 12 个位置。</summary>
    public const int SlotCount = 12;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public QuickCommandStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    /// <summary>读出 12 项；文件不存在、读不出或者内容坏了时返回 12 个空位。</summary>
    public List<QuickCommand> Load()
    {
        if (!File.Exists(FilePath)) return EmptySlots();
        try
        {
            var loaded = JsonSerializer.Deserialize<List<QuickCommand>>(File.ReadAllText(FilePath, Encoding.UTF8), Json);
            return Normalize(loaded);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // 坏文件跳过，用空位；不把用户的文件删掉，方便他们找回来
            return EmptySlots();
        }
    }

    /// <summary>存成文件（覆盖已有的），总是写满 12 项。</summary>
    public void Save(IReadOnlyList<QuickCommand>? commands)
    {
        var normalized = Normalize(commands);
        string full = Path.GetFullPath(FilePath);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temporary = full + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, Json), new UTF8Encoding(false));
        File.Move(temporary, full, overwrite: true);
    }

    /// <summary>整理成正好 12 项：不够的补空位，多出来的截掉；空项不会为 null。</summary>
    public static List<QuickCommand> Normalize(IReadOnlyList<QuickCommand>? commands)
    {
        var slots = EmptySlots();
        if (commands is null) return slots;
        for (int i = 0; i < SlotCount && i < commands.Count; i++)
        {
            if (commands[i] is { } command) slots[i] = command.Clone();
        }
        return slots;
    }

    /// <summary>12 个空位。</summary>
    public static List<QuickCommand> EmptySlots()
    {
        var slots = new List<QuickCommand>(SlotCount);
        for (int i = 0; i < SlotCount; i++) slots.Add(new QuickCommand());
        return slots;
    }
}