using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyShell.Core.Files;

namespace MyShell.Core.Config;

/// <summary>书签属于哪一栏：本地目录还是远端目录。</summary>
public enum BookmarkSide
{
    /// <summary>本地目录（左栏）。</summary>
    Local,
    /// <summary>远端目录（右栏）。</summary>
    Remote,
}

/// <summary>一个目录书签：名字、属于本地还是远端、目录路径。</summary>
public sealed class Bookmark
{
    public string Name { get; set; } = "";

    public BookmarkSide Side { get; set; } = BookmarkSide.Local;

    public string Path { get; set; } = "";

    public Bookmark Clone() => new() { Name = Name, Side = Side, Path = Path };
}

/// <summary>目录书签的存储：文档\MyShell\bookmarks.json 一个 JSON 文件；文件不存在或坏了时给空列表。</summary>
public sealed class BookmarkStore
{
    sealed record Document(int Format, List<Bookmark> Bookmarks);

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

    public BookmarkStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    /// <summary>读出全部书签；文件不存在、读不出或者内容坏了时返回空列表。</summary>
    public List<Bookmark> Load()
    {
        if (!File.Exists(FilePath)) return [];
        try
        {
            Document? document = JsonSerializer.Deserialize<Document>(File.ReadAllText(FilePath, Encoding.UTF8), Json);
            if (document?.Bookmarks is not { } bookmarks) return [];
            var result = new List<Bookmark>();
            foreach (Bookmark? bookmark in bookmarks)
            {
                if (bookmark is null) continue;
                string path = (bookmark.Path ?? "").Trim();
                if (path.Length == 0) continue;
                string name = string.IsNullOrWhiteSpace(bookmark.Name) ? SuggestName(bookmark.Side, path) : bookmark.Name.Trim();
                result.Add(new Bookmark { Name = name, Side = bookmark.Side, Path = path });
            }
            return result;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // 坏文件跳过，让用户还能继续用；不把文件删掉
            return [];
        }
    }

    /// <summary>把书签存成文件（先写临时文件再替换，写到一半断电也不会留下半个文件）。</summary>
    public void Save(IReadOnlyList<Bookmark> bookmarks)
    {
        string full = Path.GetFullPath(FilePath);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var document = new Document(1, bookmarks.Select(bookmark => bookmark.Clone()).ToList());
        string temporary = full + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, Json), new UTF8Encoding(false));
        File.Move(temporary, full, overwrite: true);
    }

    /// <summary>没给书签名字时按路径取一个：本地用最后一段目录名（盘符根就用路径），远端根目录叫「根目录」。</summary>
    public static string SuggestName(BookmarkSide side, string path)
    {
        if (side == BookmarkSide.Local)
        {
            string trimmed = path.TrimEnd('\\', '/');
            if (trimmed.Length == 0) return path;
            string name = System.IO.Path.GetFileName(trimmed);
            return name.Length > 0 ? name : path;
        }
        string normalized = PosixPath.Normalize(path);
        if (normalized == "/") return "根目录";
        string remoteName = PosixPath.NameOf(normalized);
        return remoteName.Length > 0 ? remoteName : normalized;
    }
}