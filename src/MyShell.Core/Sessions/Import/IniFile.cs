using System.Text;
using System.Text.RegularExpressions;

namespace MyShell.Core.Sessions.Import;

/// <summary>
/// Xshell / Xftp 会话文件的读取：INI 风格的文本（「[节]」下面一行一个「键=值」）。
/// 节名与键名都不区分大小写（Xshell 写的是 <c>[CONNECTION:AUTHENTICATION]</c>，Xftp 写的是 <c>[Connection]</c>）。
/// 文件一般是 UTF-16（带或不带 BOM），老版本可能是 UTF-8 或系统代码页。
/// </summary>
public sealed partial class IniFile
{
    static readonly Encoding Utf16LittleEndian = new UnicodeEncoding(bigEndian: false, byteOrderMark: false);
    static readonly Encoding Utf16BigEndian = new UnicodeEncoding(bigEndian: true, byteOrderMark: false);
    static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    static IniFile()
    {
        // 老版本可能按系统代码页（中文系统是 GBK）保存：系统自带的运行时只认 UTF-8，要把代码页编码注册进来
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*\[(.+?)\]\s*$", RegexOptions.Compiled)]
    private static partial Regex SectionPattern();

    public static IniFile Parse(string text)
    {
        var file = new IniFile();
        Dictionary<string, string>? section = null;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            var match = SectionPattern().Match(line);
            if (match.Success)
            {
                string name = match.Groups[1].Value.Trim();
                if (!file._sections.TryGetValue(name, out section)) file._sections[name] = section = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int at = line.IndexOf('=');
            if (at <= 0 || section is null) continue;
            string key = line[..at].Trim();
            string value = line[(at + 1)..].Trim();
            // 同一个键出现多次时保留最后一个非空的
            if (value.Length > 0 || !section.ContainsKey(key)) section[key] = value;
        }
        return file;
    }

    /// <summary>读文件并自动识别编码。</summary>
    public static IniFile Load(string path) => Parse(Decode(File.ReadAllBytes(path)));

    /// <summary>按字节头判断编码：UTF-16 的字节序标记；没有标记时看「每隔一个字节就是 0」的特征；再不然是 UTF-8；都不像就按系统代码页。</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        // UTF-8 的字节序标记要摘掉，不然第一行的「[节]」前面多了个看不见的字符
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) bytes = bytes.AsSpan(3).ToArray();
        if (LooksLikeUtf16(bytes, zeroAt: 1)) return Utf16LittleEndian.GetString(bytes);
        if (LooksLikeUtf16(bytes, zeroAt: 0)) return Utf16BigEndian.GetString(bytes);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(0).GetString(bytes); }
    }

    /// <summary>ASCII 与中文在 UTF-16 里都是「一个字节有内容、下一个字节是 0」；<paramref name="zeroAt"/> 是 0 出现的位置（1 = 小端，0 = 大端）。</summary>
    static bool LooksLikeUtf16(byte[] bytes, int zeroAt)
    {
        int length = Math.Min(bytes.Length - zeroAt, 512) & ~1;
        if (length < 16) return false;
        int zeros = 0, pairs = 0;
        for (int i = zeroAt; i < zeroAt + length; i += 2, pairs++)
            if (bytes[i] == 0) zeros++;
        return zeros * 10 >= pairs * 9;
    }

    /// <summary>取一个值；没有这个键时返回空。</summary>
    public string? Get(string section, string key) =>
        _sections.TryGetValue(section, out var values) && values.TryGetValue(key, out string? value) ? value : null;

    public string? GetString(string section, string key) => Get(section, key) is { } value && value.Length > 0 ? value : null;

    /// <summary>按整数取；不是数字时返回 <paramref name="fallback"/>。</summary>
    public int GetInt(string section, string key, int fallback) =>
        int.TryParse(Get(section, key), out int value) ? value : fallback;

    /// <summary>Xshell 里「开/关」一般是 1/0。</summary>
    public bool GetBool(string section, string key, bool fallback) => Get(section, key) switch
    {
        null => fallback,
        "1" => true,
        "0" => false,
        var other => other.Equals("true", StringComparison.OrdinalIgnoreCase) || other.Equals("yes", StringComparison.OrdinalIgnoreCase),
    };

    public IEnumerable<string> Sections => _sections.Keys;

    public IReadOnlyDictionary<string, string>? Section(string name) =>
        _sections.TryGetValue(name, out var values) ? values : null;
}
