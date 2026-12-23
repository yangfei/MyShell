using System.Text;
using System.Text.Json;
using MyShell.TermCore;

namespace MyShell.Core.Config;

/// <summary>高亮集库：文档\MyShell\HighlightSets 下面每个高亮集一个 JSON 文件。</summary>
public sealed class HighlightSetStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public HighlightSetStore(string directory) => Directory = directory;

    public string Directory { get; }

    /// <summary>读出全部高亮集（坏文件跳过），按名称排。</summary>
    public IReadOnlyList<HighlightSet> LoadAll()
    {
        var sets = new List<HighlightSet>();
        if (!System.IO.Directory.Exists(Directory)) return sets;
        foreach (string file in System.IO.Directory.EnumerateFiles(Directory, "*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (JsonSerializer.Deserialize<HighlightSet>(File.ReadAllText(file, Encoding.UTF8), Json) is { } set)
                {
                    set.Name = Path.GetFileNameWithoutExtension(file);
                    set.Rules ??= [];
                    sets.Add(set);
                }
            }
            catch (Exception error) when (error is JsonException or IOException) { /* 坏文件跳过 */ }
        }
        return sets.OrderBy(set => set.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>存成文件（覆盖同名的）。</summary>
    public void Save(HighlightSet set)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string path = Path.Combine(Directory, SafeFileName(set.Name) + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(set, Json), new UTF8Encoding(false));
    }

    public void Delete(string name)
    {
        string path = Path.Combine(Directory, SafeFileName(name) + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    static string SafeFileName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (char c in name.Trim()) text.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        return text.Length > 0 ? text.ToString() : "未命名";
    }
}