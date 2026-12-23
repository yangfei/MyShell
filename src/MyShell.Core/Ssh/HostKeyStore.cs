using System.Security.Cryptography;
using System.Text;

namespace MyShell.Core.Ssh;

/// <summary>服务器出示的主机密钥。</summary>
public sealed record HostKeyInfo(string Host, int Port, string Algorithm, string FingerprintSha256, byte[] Key);

/// <summary>名单里已经记录的一台主机及其密钥。</summary>
public sealed record KnownHostEntry(string Host, int Port, string Algorithm, string FingerprintSha256, bool HasKey)
{
    /// <summary>名单里的名字（22 端口只写主机名，其它端口写成「[主机]:端口」）。</summary>
    public string Name => HostKeyStore.Name(Host, Port);
}

/// <summary>
/// 核对主机密钥：确认连上的确实是想连的那台机器，而不是中间人。
/// </summary>
public interface IHostKeyVerifier
{
    /// <summary>信任这台主机的这把密钥吗？第一次见到时由实现方决定（例如询问用户）。</summary>
    Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken);
}

/// <summary>
/// 受信任主机密钥的名单，每行「主机 密钥类型 密钥数据」，与 OpenSSH 的 known_hosts 文件同一个格式，
/// 可以直接拷一份 known_hosts 进来用。没有密钥数据、只有指纹的行写成「主机 密钥类型 SHA256:指纹」。
/// 第一次见到某台主机时交给 <see cref="UnknownKeyHandler"/> 决定；见过的主机换了密钥则报告 <see cref="KeyChanged"/>，
/// 再交给 <see cref="ChangedKeyHandler"/>（没有设置就拒绝）。
/// </summary>
public sealed class HostKeyStore : IHostKeyVerifier
{
    readonly object _gate = new();
    readonly Dictionary<string, Dictionary<string, Entry>> _trusted = new(StringComparer.OrdinalIgnoreCase);   // 主机 → 指纹 → 条目
    readonly string? _path;

    sealed record Entry(string Host, int Port, string Algorithm, string Fingerprint, byte[]? Key);

    public HostKeyStore(string? path = null)
    {
        _path = path;
        if (path is not null && File.Exists(path)) Load(File.ReadAllLines(path, Encoding.UTF8));
    }

    /// <summary>一台已经记录过的主机出示了别的密钥（可能是服务器重装，也可能是被劫持）。</summary>
    public event Action<HostKeyInfo>? KeyChanged;

    /// <summary>第一次见到这台主机时怎么办。默认不信任；界面层换成询问用户。</summary>
    public Func<HostKeyInfo, CancellationToken, Task<bool>>? UnknownKeyHandler { get; set; }

    /// <summary>
    /// 一台已经记录过的主机出示了别的密钥时怎么办。默认拒绝；界面层换成向用户显示严重警告，
    /// 用户确认服务器确实换了密钥后返回 true，旧的记录被换成新的，这次连接继续。
    /// </summary>
    public Func<HostKeyInfo, CancellationToken, Task<bool>>? ChangedKeyHandler { get; set; }

    public bool IsKnown(string host, int port)
    {
        lock (_gate) return _trusted.TryGetValue(Name(host, port), out var keys) && keys.Count > 0;
    }

    /// <summary>列出名单里记录的全部主机与密钥（按主机名、端口、指纹排序）。</summary>
    public IReadOnlyList<KnownHostEntry> List()
    {
        lock (_gate)
            return _trusted.Values.SelectMany(keys => keys.Values)
                .Select(entry => new KnownHostEntry(entry.Host, entry.Port, entry.Algorithm, entry.Fingerprint, entry.Key is { Length: > 0 }))
                .OrderBy(entry => entry.Host, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Port)
                .ThenBy(entry => entry.FingerprintSha256, StringComparer.Ordinal)
                .ToList();
    }

    public async Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken)
    {
        string name = Name(key.Host, key.Port);
        string fingerprint = FingerprintOf(key);
        bool known;
        lock (_gate) known = _trusted.TryGetValue(name, out var keys) && keys.Count > 0;
        if (known)
        {
            if (IsTrusted(name, fingerprint)) return true;
            KeyChanged?.Invoke(key);
            if (ChangedKeyHandler is { } changed && await changed(key, cancellationToken).ConfigureAwait(false))
            {
                lock (_gate)
                {
                    if (_trusted.TryGetValue(name, out var current)) current.Clear();
                }
                Trust(key);
                return true;
            }
            return false;
        }
        bool trust = UnknownKeyHandler is { } handler && await handler(key, cancellationToken).ConfigureAwait(false);
        if (trust) Trust(key);
        return trust;
    }

    bool IsTrusted(string name, string fingerprint)
    {
        lock (_gate) return _trusted.TryGetValue(name, out var keys) && keys.ContainsKey(fingerprint);
    }

    /// <summary>把这台主机的这把密钥记为受信任。</summary>
    public void Trust(HostKeyInfo key)
    {
        string fingerprint = FingerprintOf(key);
        lock (_gate)
        {
            if (!_trusted.TryGetValue(Name(key.Host, key.Port), out var keys)) _trusted[Name(key.Host, key.Port)] = keys = new(StringComparer.Ordinal);
            keys[fingerprint] = new Entry(key.Host, key.Port, key.Algorithm, fingerprint, key.Key is { Length: > 0 } ? key.Key : null);
        }
        Save();
    }

    /// <summary>忘掉一台主机的全部密钥（用户确认服务器重装之后）。</summary>
    public void Forget(string host, int port)
    {
        lock (_gate) _trusted.Remove(Name(host, port));
        Save();
    }

    /// <summary>清空整份名单并保存文件。</summary>
    public void Clear()
    {
        lock (_gate) _trusted.Clear();
        Save();
    }

    /// <summary>把名单里的名字拆回主机和端口：「[主机]:端口」或只有主机名（端口 22）。</summary>
    static (string Host, int Port) SplitName(string name)
    {
        if (name.Length > 3 && name[0] == '[')
        {
            int close = name.IndexOf(']');
            if (close > 1 && close + 2 < name.Length && name[close + 1] == ':'
                && int.TryParse(name[(close + 2)..], out int port) && port is > 0 and <= 65535)
                return (name[1..close], port);
        }
        return (name, 22);
    }

    void Load(IEnumerable<string> lines)
    {
        lock (_gate)
        {
            foreach (var line in lines)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                // 带标记的行（证书颁发机构、已吊销）与主机名经过哈希的行不支持，原样留在文件里
                if (parts[0][0] == '@' || parts[0][0] == '|') continue;
                string algorithm = parts[1], third = parts[2];
                byte[]? keyData = null;
                string fingerprint;
                if (third.StartsWith("SHA256:", StringComparison.Ordinal))
                {
                    fingerprint = Normalize(third);
                }
                else
                {
                    try { keyData = Convert.FromBase64String(third); }
                    catch (FormatException) { continue; }
                    fingerprint = FingerprintSha256(keyData);
                }
                // 一行可以写多台主机，逗号分隔
                foreach (string rawHost in parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var (host, port) = SplitName(rawHost);
                    string name = Name(host, port);
                    if (!_trusted.TryGetValue(name, out var keys)) _trusted[name] = keys = new(StringComparer.Ordinal);
                    keys[fingerprint] = new Entry(host, port, algorithm, fingerprint, keyData);
                }
            }
        }
    }

    void Save()
    {
        if (_path is null) return;
        List<string> lines;
        lock (_gate)
            lines = _trusted.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .SelectMany(p => p.Value.Values.OrderBy(e => e.Fingerprint, StringComparer.Ordinal)
                    .Select(e => p.Key + " " + e.Algorithm + " " + (e.Key is { } key ? Convert.ToBase64String(key) : e.Fingerprint)))
                .ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.WriteAllLines(_path, lines, new UTF8Encoding(false));
    }

    /// <summary>主机在名单里的名字：22 端口只写主机名，其它端口写成「[主机]:端口」，与 OpenSSH 的 known_hosts 相同。</summary>
    public static string Name(string host, int port) => port == 22 ? host : $"[{host}]:{port}";

    /// <summary>指纹统一写成带「SHA256:」前缀、不带填充等号的样子。</summary>
    static string Normalize(string fingerprint)
    {
        if (!fingerprint.StartsWith("SHA256:", StringComparison.Ordinal)) fingerprint = "SHA256:" + fingerprint;
        return fingerprint.TrimEnd('=');
    }

    /// <summary>这把密钥的指纹：有密钥数据就现算（最可靠），只有指纹时才用给的。</summary>
    static string FingerprintOf(HostKeyInfo key) =>
        key.Key is { Length: > 0 } ? FingerprintSha256(key.Key) : Normalize(key.FingerprintSha256);

    /// <summary>SSH 主机密钥的 SHA256 指纹，与 ssh-keygen -lf 的输出相同（不带填充的等号）。</summary>
    public static string FingerprintSha256(byte[] keyData) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(keyData)).TrimEnd('=');

    /// <summary>SSH 主机密钥的 MD5 指纹（旧的 OpenSSH 格式「MD5:xx:xx:…」）。安全性不如 SHA256，只用来和管理员给的资料对照。</summary>
    public static string FingerprintMd5(byte[] keyData) =>
        "MD5:" + string.Join(":", MD5.HashData(keyData).Select(b => b.ToString("x2")));
}
