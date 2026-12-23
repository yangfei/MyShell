using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyShell.TermCore;

namespace MyShell.Core.Config;

/// <summary>
/// 配色方案库：内置的几套，加上「文档\MyShell\ColorSchemes」目录里的（Xshell 的 .scs 文件原样放进去就能用，也可以存成 .json）。
/// 同名的以目录里的为准。
/// </summary>
public sealed class PaletteStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public PaletteStore(string directory)
    {
        Directory = directory;
    }

    public string Directory { get; }

    /// <summary>内置的几套。</summary>
    public static IReadOnlyList<TerminalPalette> BuiltIn { get; } = [TerminalPalette.Xterm, TerminalPalette.Light];

    public IReadOnlyList<TerminalPalette> LoadAll()
    {
        var palettes = new Dictionary<string, TerminalPalette>(StringComparer.OrdinalIgnoreCase);
        foreach (var builtIn in BuiltIn) palettes[builtIn.Name] = builtIn;
        if (System.IO.Directory.Exists(Directory))
        {
            foreach (string file in System.IO.Directory.EnumerateFiles(Directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (Path.GetExtension(file).Equals(".scs", StringComparison.OrdinalIgnoreCase))
                {
                    var palette = TerminalPalette.FromScs(File.ReadAllText(file, Encoding.UTF8), name);
                    palettes[palette.Name] = palette;
                }
                else if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<TerminalPalette>(File.ReadAllText(file, Encoding.UTF8), Json) is { } palette)
                        {
                            palette.Name = name;
                            palettes[palette.Name] = palette;
                        }
                    }
                    catch (JsonException) { /* 坏文件跳过 */ }
                }
            }
        }
        return palettes.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>存成文件（覆盖同名的）。</summary>
    public void Save(TerminalPalette palette)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string path = Path.Combine(Directory, SafeFileName(palette.Name) + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(palette, Json), new UTF8Encoding(false));
    }

    /// <summary>
    /// 把一个 Xshell 的配色文件复制进配色目录；返回它的名字。
    /// 目录里已经有同名的（上次导入的，或者用户自己改过的）就原样留着，返回空。
    /// </summary>
    public string? ImportScs(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        System.IO.Directory.CreateDirectory(Directory);
        string target = Path.Combine(Directory, SafeFileName(name) + ".scs");
        if (File.Exists(target)) return null;
        File.Copy(path, target, overwrite: false);
        return name;
    }

    public void Delete(string name)
    {
        if (BuiltIn.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
        foreach (string file in System.IO.Directory.EnumerateFiles(Directory))
            if (Path.GetFileNameWithoutExtension(file).Equals(name, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
    }

    static string SafeFileName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (char c in name.Trim()) text.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        return text.Length > 0 ? text.ToString() : "未命名";
    }
}
