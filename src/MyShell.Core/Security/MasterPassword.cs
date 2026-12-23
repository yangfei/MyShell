using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyShell.Core.Config;

namespace MyShell.Core.Security;

/// <summary>
/// 主密码的验证信息（存在「文档\MyShell\master.json」）：随机盐、PBKDF2-HMAC-SHA256 迭代次数、
/// 以及由派生密钥算出的验证哈希。文件里不存主密码明文，也不能只凭文件还原主密码。
/// </summary>
public sealed class MasterPasswordFile
{
    public const int CurrentFormat = 1;

    /// <summary>默认的 PBKDF2-HMAC-SHA256 迭代次数。</summary>
    public const int DefaultIterations = 210_000;

    const int SaltLength = 16;
    const int KeyLength = 32;

    // 验证哈希用的固定标签：与加密密钥分开，验证时不需要把密钥当密文存下来
    static readonly byte[] VerifierLabel = "MyShell master password verifier v1"u8.ToArray();

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    public int Format { get; set; } = CurrentFormat;

    /// <summary>随机盐（Base64）。</summary>
    public string Salt { get; set; } = "";

    /// <summary>PBKDF2-HMAC-SHA256 的迭代次数。</summary>
    public int Iterations { get; set; } = DefaultIterations;

    /// <summary>验证哈希（Base64，HMAC-SHA256(派生密钥, 固定标签)）。</summary>
    public string Verifier { get; set; } = "";

    /// <summary>用主密码生成一份新的验证信息（随机盐；调用方自己决定什么时候写盘）。</summary>
    public static MasterPasswordFile Create(string password, int iterations = DefaultIterations)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("主密码不能是空的", nameof(password));
        if (iterations < 1) throw new ArgumentOutOfRangeException(nameof(iterations), "迭代次数要大于 0");
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] key = DeriveKey(password, salt, iterations);
        try
        {
            byte[] verifier = ComputeVerifier(key);
            try
            {
                return new MasterPasswordFile
                {
                    Format = CurrentFormat,
                    Salt = Convert.ToBase64String(salt),
                    Iterations = iterations,
                    Verifier = Convert.ToBase64String(verifier),
                };
            }
            finally { CryptographicOperations.ZeroMemory(verifier); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>验证密码对不对；对了返回派生出的 32 字节加密密钥（调用方用完要清零），不对返回空。</summary>
    public byte[]? DeriveKeyIfValid(string password)
    {
        try
        {
            if (Format != CurrentFormat || Iterations < 1) return null;
            byte[] salt = Convert.FromBase64String(Salt);
            if (salt.Length != SaltLength) return null;
            byte[] expected = Convert.FromBase64String(Verifier);
            if (expected.Length != KeyLength) return null;
            byte[] key = DeriveKey(password, salt, Iterations);
            byte[] actual = ComputeVerifier(key);
            bool same = CryptographicOperations.FixedTimeEquals(actual, expected);
            if (!same)
            {
                CryptographicOperations.ZeroMemory(key);
                return null;
            }
            return key;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>密码对不对（只验证，不保留密钥）。</summary>
    public bool VerifyPassword(string password)
    {
        byte[]? key = DeriveKeyIfValid(password);
        if (key is null) return false;
        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyLength);

    static byte[] ComputeVerifier(byte[] key) => HMACSHA256.HashData(key, VerifierLabel);

    /// <summary>写到文件（先写临时文件再替换，避免写一半坏掉）。</summary>
    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
        File.Move(temporary, full, overwrite: true);
    }

    /// <summary>读主密码文件；文件不存在或者内容不合法时返回空。</summary>
    public static MasterPasswordFile? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var file = JsonSerializer.Deserialize<MasterPasswordFile>(File.ReadAllText(path, Encoding.UTF8), Json);
            if (file is null || file.Format != CurrentFormat || file.Iterations < 1) return null;
            if (string.IsNullOrEmpty(file.Salt) || string.IsNullOrEmpty(file.Verifier)) return null;
            if (Convert.FromBase64String(file.Salt).Length != SaltLength) return null;
            if (Convert.FromBase64String(file.Verifier).Length != KeyLength) return null;
            return file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>设置了主密码但还没有解锁时尝试加密密码。</summary>
public sealed class MasterPasswordLockedException : Exception
{
    public MasterPasswordLockedException() : base("主密码还没有解锁") { }
}

/// <summary>
/// 可切换的凭据保护器：没有设置主密码时等同 DPAPI；设置主密码并解锁后用主密码派生的密钥以 AES-GCM 加密；
/// 密文带 "mp1:" 前缀并用 mp1 方案标记。旧的 DPAPI 密文（dpapi 方案）始终还能解开。
/// 解锁后的密钥只留在内存里，释放或锁定时清零。
/// </summary>
public sealed class MasterPasswordProtector : ISecretProtector, IDisposable
{
    /// <summary>主密码方案的名称。</summary>
    public const string SchemeName = "mp1";

    /// <summary>主密码密文字符串的前缀。</summary>
    public const string CiphertextPrefix = "mp1:";

    const int NonceLength = 12;
    const int TagLength = 16;
    static readonly byte[] Aad = "MyShell session secret v1"u8.ToArray();

    readonly ISecretProtector _fallback;
    readonly string? _masterFilePath;
    MasterPasswordFile? _file;
    byte[]? _key;
    int _disposed;

    /// <param name="masterFilePath">主密码文件路径；为空时用 <see cref="AppPaths.Default"/> 的 master.json。</param>
    /// <param name="fallback">旧密文用的保护器，默认是 DPAPI。</param>
    public MasterPasswordProtector(string? masterFilePath = null, ISecretProtector? fallback = null)
    {
        _masterFilePath = masterFilePath ?? AppPaths.Default.MasterPassword;
        _fallback = fallback ?? new DpapiSecretProtector();
        _file = MasterPasswordFile.TryLoad(_masterFilePath);
    }

    MasterPasswordProtector(MasterPasswordFile file, byte[] key, string? masterFilePath, ISecretProtector fallback)
    {
        _file = file;
        _key = key;
        _masterFilePath = masterFilePath;
        _fallback = fallback;
    }

    /// <summary>用已经解锁的主密码建一个保护器（不读盘也不写盘；用于更换主密码时临时加密新密文）。</summary>
    public static MasterPasswordProtector CreateUnlocked(MasterPasswordFile file, string password, ISecretProtector? fallback = null)
    {
        byte[]? key = file.DeriveKeyIfValid(password) ?? throw new ArgumentException("主密码验证失败", nameof(password));
        return new MasterPasswordProtector(file, key, null, fallback ?? new DpapiSecretProtector());
    }

    /// <summary>是否设置了主密码。</summary>
    public bool HasMasterPassword => _file is not null;

    /// <summary>主密码的密钥是否已经在内存里。</summary>
    public bool IsUnlocked => _key is not null;

    /// <summary>设置了主密码但还没有解锁。</summary>
    public bool IsLocked => _file is not null && _key is null;

    /// <summary>当前的主密码验证信息（没有设置时为空）。</summary>
    public MasterPasswordFile? MasterFile => _file;

    /// <summary>密码对不对（不改变解锁状态）。</summary>
    public bool VerifyPassword(string password) => _file is not null && _file.VerifyPassword(password);

    /// <summary>用主密码解锁：对了把密钥留在内存里并返回真，错了返回假。</summary>
    public bool Unlock(string password)
    {
        if (_file is null) return false;
        byte[]? key = _file.DeriveKeyIfValid(password);
        if (key is null) return false;
        SetKey(key);
        return true;
    }

    /// <summary>锁上：清掉内存里的密钥。</summary>
    public void Lock() => ClearKey();

    /// <summary>换成新的主密码文件并立刻写盘：验证密码、派生密钥、替换内存状态。</summary>
    public void Adopt(MasterPasswordFile file, string password)
    {
        byte[]? key = file.DeriveKeyIfValid(password) ?? throw new ArgumentException("主密码验证失败", nameof(password));
        string path = _masterFilePath ?? throw new InvalidOperationException("没有指定主密码文件路径");
        try
        {
            file.Save(path);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        _file = file;
        SetKey(key);
    }

    /// <summary>移除主密码：删掉主密码文件并清掉内存里的密钥。调用前应先把会话密文改回 DPAPI。</summary>
    public void ClearMasterPassword()
    {
        if (_masterFilePath is { } path && File.Exists(path)) File.Delete(path);
        _file = null;
        ClearKey();
    }

    public Secret Protect(string plain)
    {
        byte[]? key = _key;
        if (key is null)
        {
            if (_file is not null) throw new MasterPasswordLockedException();
            return _fallback.Protect(plain);
        }
        byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceLength);
        byte[] cipher = new byte[plainBytes.Length];
        byte[] tag = new byte[TagLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plainBytes, cipher, tag, Aad);
            byte[] combined = new byte[NonceLength + cipher.Length + TagLength];
            nonce.CopyTo(combined, 0);
            cipher.CopyTo(combined, NonceLength);
            tag.CopyTo(combined, NonceLength + cipher.Length);
            return new Secret(SchemeName, CiphertextPrefix + Convert.ToBase64String(combined));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public string? Unprotect(Secret secret)
    {
        if (secret.IsEmpty) return null;
        if (secret.Scheme == DpapiSecretProtector.SchemeName) return _fallback.Unprotect(secret);
        bool modern = secret.Scheme == SchemeName || secret.Data.StartsWith(CiphertextPrefix, StringComparison.Ordinal);
        if (!modern) return null;
        byte[]? key = _key;
        if (key is null) return null;
        string data = secret.Data.StartsWith(CiphertextPrefix, StringComparison.Ordinal)
            ? secret.Data[CiphertextPrefix.Length..]
            : secret.Data;
        byte[] combined;
        try { combined = Convert.FromBase64String(data); }
        catch (FormatException) { return null; }
        if (combined.Length < NonceLength + TagLength) return null;
        int cipherLength = combined.Length - NonceLength - TagLength;
        byte[] plain = new byte[cipherLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(combined.AsSpan(0, NonceLength), combined.AsSpan(NonceLength, cipherLength),
                combined.AsSpan(NonceLength + cipherLength, TagLength), plain, Aad);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public bool CanUnprotect(string scheme) =>
        scheme == DpapiSecretProtector.SchemeName || (scheme == SchemeName && _file is not null && _key is not null);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ClearKey();
    }

    void SetKey(byte[] key)
    {
        byte[]? old = _key;
        _key = key;
        if (old is not null) CryptographicOperations.ZeroMemory(old);
    }

    void ClearKey()
    {
        byte[]? old = _key;
        _key = null;
        if (old is not null) CryptographicOperations.ZeroMemory(old);
    }
}