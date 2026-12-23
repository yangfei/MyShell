using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MyShell.Core.Ssh;

/// <summary>用户密钥目录里的一把私钥：文件名、算法、指纹、有没有口令、旁边有没有 .pub 公钥文件。</summary>
public sealed record UserKeyInfo(
    string FileName,
    string FullPath,
    string Algorithm,
    string FingerprintSha256,
    bool HasPassphrase,
    bool HasPublicKeyFile,
    string? Comment,
    bool IsValid);

/// <summary>
/// 用户密钥目录（默认「文档\MyShell\Keys」）：查看、导入、生成（RSA-2048，OpenSSH 私钥格式）、
/// 导出公钥、删除。公钥优先读同名的 .pub 文件，没有或者读不出来时从私钥推导
/// （有口令的私钥推不出公钥，只能靠 .pub）。
/// </summary>
public sealed class UserKeyStore
{
    const string OpenSshBegin = "-----BEGIN OPENSSH PRIVATE KEY-----";
    const string OpenSshEnd = "-----END OPENSSH PRIVATE KEY-----";
    static readonly byte[] OpenSshMagic = "openssh-key-v1\0"u8.ToArray();

    public UserKeyStore(string directory) => Directory = directory;

    /// <summary>密钥目录。</summary>
    public string Directory { get; }

    /// <summary>列出目录里的私钥（跳过 .pub 公钥文件）。</summary>
    public IReadOnlyList<UserKeyInfo> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var keys = new List<UserKeyInfo>();
        foreach (string path in System.IO.Directory.EnumerateFiles(Directory))
        {
            string fileName = Path.GetFileName(path);
            if (fileName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase)) continue;
            keys.Add(Describe(path, fileName));
        }
        keys.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName));
        return keys;
    }

    /// <summary>按文件名找一把密钥；不在目录里时返回空。</summary>
    public UserKeyInfo? Find(string fileName)
    {
        string path;
        try { path = ResolvePrivatePath(fileName); }
        catch (ArgumentException) { return null; }
        if (!File.Exists(path)) return null;
        return Describe(path, fileName);
    }

    /// <summary>把一把私钥文件复制进密钥目录（旁边有 .pub 公钥文件的话一起复制）。重名时自动改名。</summary>
    public UserKeyInfo Import(string sourcePath)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("要导入的密钥文件不存在。", sourcePath);
        string sourceName = Path.GetFileName(sourcePath);
        if (sourceName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("这是公钥文件（.pub），不是私钥文件。", nameof(sourcePath));
        System.IO.Directory.CreateDirectory(Directory);
        string targetName = UniqueName(sourceName);
        string targetPath = Path.Combine(Directory, targetName);
        File.Copy(sourcePath, targetPath, overwrite: false);
        string sourcePublic = sourcePath + ".pub";
        if (File.Exists(sourcePublic))
        {
            try { File.Copy(sourcePublic, targetPath + ".pub", overwrite: false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 公钥复制不过去不影响私钥本身，之后还能从私钥推导
            }
        }
        return Describe(targetPath, targetName);
    }

    /// <summary>生成一把新的 RSA 私钥（OpenSSH 格式，没有口令），同时写出 .pub 公钥文件。</summary>
    public UserKeyInfo Generate(string? preferredName = null, int bits = 2048)
    {
        if (bits is < 2048 or > 8192 || bits % 8 != 0) throw new ArgumentOutOfRangeException(nameof(bits), "RSA 密钥长度至少 2048 位。");
        System.IO.Directory.CreateDirectory(Directory);
        string name = string.IsNullOrWhiteSpace(preferredName) ? "id_rsa" : preferredName.Trim();
        _ = ResolvePrivatePath(name);   // 名字不合法直接报错
        name = UniqueName(name);
        string comment = $"{Environment.UserName}@{Environment.MachineName}";

        using RSA rsa = RSA.Create(bits);
        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: true);
        byte[] publicBlob = BuildRsaPublicBlob(parameters);
        byte[] privateSection = BuildOpenSshPrivateSection(parameters, comment);
        byte[] container = BuildOpenSshContainer(publicBlob, privateSection);

        string pem = OpenSshBegin + "\n" + WrapBase64(Convert.ToBase64String(container), 70) + "\n" + OpenSshEnd + "\n";
        string path = Path.Combine(Directory, name);
        string publicLine = "ssh-rsa " + Convert.ToBase64String(publicBlob) + " " + comment;
        File.WriteAllText(path, pem, new UTF8Encoding(false));
        File.WriteAllText(path + ".pub", publicLine + "\n", new UTF8Encoding(false));
        return Describe(path, name);
    }

    /// <summary>
    /// 公钥文字「算法 公钥数据 注释」：优先读旁边的 .pub 文件；没有的话从没有口令的私钥推导。
    /// 推不出来（有口令又没有 .pub、或者文件认不出来）时返回空。
    /// </summary>
    public string? GetPublicKeyText(string fileName)
    {
        string path;
        try { path = ResolvePrivatePath(fileName); }
        catch (ArgumentException) { return null; }
        if (!File.Exists(path)) return null;
        string pubPath = path + ".pub";
        if (File.Exists(pubPath) && TryReadPublicFile(pubPath, out string algorithm, out byte[] blob, out string? comment))
            return PublicKeyLine(algorithm, blob, comment);
        KeyMaterial material = ParseFile(path);
        if (!material.IsValid || material.PublicBlob.Length == 0 || material.HasPassphrase) return null;
        return PublicKeyLine(material.Algorithm, material.PublicBlob, material.Comment);
    }

    /// <summary>删除一把私钥以及旁边的 .pub 公钥文件。</summary>
    public void Delete(string fileName)
    {
        string path = ResolvePrivatePath(fileName);
        File.Delete(path);
        File.Delete(path + ".pub");
    }

    // ------------------------------------------------------------ 文件与名字

    string ResolvePrivatePath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".."
            || Path.GetFileName(fileName) != fileName
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || fileName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("密钥文件名不合法。", nameof(fileName));
        return Path.Combine(Directory, fileName);
    }

    string UniqueName(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        string candidate = name;
        for (int i = 2; File.Exists(Path.Combine(Directory, candidate)) || File.Exists(Path.Combine(Directory, candidate + ".pub")); i++)
            candidate = $"{stem} ({i}){extension}";
        return candidate;
    }

    static string PublicKeyLine(string algorithm, byte[] blob, string? comment) =>
        string.IsNullOrWhiteSpace(comment)
            ? $"{algorithm} {Convert.ToBase64String(blob)}"
            : $"{algorithm} {Convert.ToBase64String(blob)} {comment}";

    // ------------------------------------------------------------ 识别私钥

    sealed record KeyMaterial(string Algorithm, byte[] PublicBlob, string? Comment, bool HasPassphrase, bool IsValid)
    {
        public static readonly KeyMaterial Invalid = new("", [], null, false, false);
    }

    static UserKeyInfo Describe(string path, string fileName)
    {
        bool hasPublicFile = File.Exists(path + ".pub");
        KeyMaterial material = ParseFile(path);
        string algorithm = material.Algorithm;
        byte[] publicBlob = material.PublicBlob;
        string? comment = material.Comment;
        bool valid = material.IsValid;
        if ((publicBlob.Length == 0 || comment is null) && hasPublicFile
            && TryReadPublicFile(path + ".pub", out string pubAlgorithm, out byte[] pubBlob, out string? pubComment))
        {
            if (publicBlob.Length == 0)
            {
                algorithm = pubAlgorithm;
                publicBlob = pubBlob;
            }
            comment ??= pubComment;
        }
        if (algorithm.Length == 0)
            algorithm = material.HasPassphrase && valid ? "（加密的 PEM 私钥）" : "（无法识别的文件）";
        string fingerprint = publicBlob.Length > 0 ? HostKeyStore.FingerprintSha256(publicBlob) : "";
        return new UserKeyInfo(fileName, path, algorithm, fingerprint, material.HasPassphrase, hasPublicFile, comment, valid);
    }

    static KeyMaterial ParseFile(string path)
    {
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return KeyMaterial.Invalid; }
        if (text.Contains(OpenSshBegin, StringComparison.Ordinal)) return ParseOpenSsh(text);
        if (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) return ParsePem(text);
        return KeyMaterial.Invalid;
    }

    /// <summary>解析 OpenSSH 私钥（openssh-key-v1）。公钥段永远不加密，所以有口令的私钥也能算出算法和指纹。</summary>
    static KeyMaterial ParseOpenSsh(string text)
    {
        int begin = text.IndexOf(OpenSshBegin, StringComparison.Ordinal);
        int end = text.IndexOf(OpenSshEnd, begin + OpenSshBegin.Length, StringComparison.Ordinal);
        if (end < 0) return KeyMaterial.Invalid;
        string body = text[(begin + OpenSshBegin.Length)..end];
        var base64 = new StringBuilder(body.Length);
        foreach (char c in body)
            if (!char.IsWhiteSpace(c)) base64.Append(c);
        byte[] data;
        try { data = Convert.FromBase64String(base64.ToString()); }
        catch (FormatException) { return KeyMaterial.Invalid; }
        if (data.Length < OpenSshMagic.Length || !data.AsSpan(0, OpenSshMagic.Length).SequenceEqual(OpenSshMagic)) return KeyMaterial.Invalid;
        try
        {
            var reader = new WireReader(data[OpenSshMagic.Length..]);
            string cipher = reader.ReadText();
            _ = reader.ReadText();          // kdfname
            _ = reader.ReadString();        // kdfoptions
            uint count = reader.ReadUInt32();
            if (count is 0 or > 1024) return KeyMaterial.Invalid;
            byte[] publicBlob = reader.ReadString();
            for (int i = 1; i < count; i++) _ = reader.ReadString();
            byte[] privateSection = reader.Remaining >= 4 ? reader.ReadString() : [];
            if (publicBlob.Length == 0) return KeyMaterial.Invalid;
            string algorithm = new WireReader(publicBlob).ReadText();
            if (algorithm.Length == 0) return KeyMaterial.Invalid;
            bool encrypted = !cipher.Equals("none", StringComparison.Ordinal);
            string? comment = encrypted ? null : ReadOpenSshComment(privateSection);
            return new KeyMaterial(algorithm, publicBlob, comment, encrypted, true);
        }
        catch (FormatException)
        {
            return KeyMaterial.Invalid;
        }
    }

    /// <summary>从 OpenSSH 私钥的私钥段里找注释（只有没加密时才读得到）。</summary>
    static string? ReadOpenSshComment(byte[] privateSection)
    {
        if (privateSection.Length == 0) return null;
        try
        {
            var reader = new WireReader(privateSection);
            uint check1 = reader.ReadUInt32();
            uint check2 = reader.ReadUInt32();
            if (check1 != check2) return null;
            string keyType = reader.ReadText();
            switch (keyType)
            {
                case "ssh-rsa":
                    for (int i = 0; i < 6; i++) reader.ReadString();      // n, e, d, iqmp, p, q
                    break;
                case "ssh-dss":
                    for (int i = 0; i < 5; i++) reader.ReadString();      // p, q, g, y, x
                    break;
                case "ssh-ed25519":
                    reader.ReadString();                                  // 32 字节公钥
                    reader.ReadString();                                  // 64 字节私钥（种子 + 公钥）
                    break;
                case "ecdsa-sha2-nistp256":
                case "ecdsa-sha2-nistp384":
                case "ecdsa-sha2-nistp521":
                    reader.ReadString();                                  // 曲线名
                    reader.ReadString();                                  // 公钥点
                    reader.ReadString();                                  // 私钥标量
                    break;
                default:
                    return null;
            }
            return reader.Remaining >= 4 ? reader.ReadText() : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>解析 PEM 私钥（PKCS#1/PKCS#8 的 RSA 或 EC）。加密的 PEM 只能标出有口令。</summary>
    static KeyMaterial ParsePem(string text)
    {
        if (text.Contains("ENCRYPTED PRIVATE KEY", StringComparison.Ordinal) || text.Contains("Proc-Type: 4,ENCRYPTED", StringComparison.Ordinal))
            return new KeyMaterial("", [], null, true, true);
        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(text);
            RSAParameters parameters = rsa.ExportParameters(false);
            if (parameters.Modulus is null || parameters.Exponent is null) return KeyMaterial.Invalid;
            return new KeyMaterial("ssh-rsa", BuildRsaPublicBlob(parameters), null, false, true);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or PlatformNotSupportedException) { }
        try
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(text);
            ECParameters parameters = ecdsa.ExportParameters(false);
            byte[]? blob = BuildEcdsaPublicBlob(parameters, ecdsa.KeySize);
            if (blob is null) return KeyMaterial.Invalid;
            string curve = ecdsa.KeySize switch { 256 => "nistp256", 384 => "nistp384", 521 => "nistp521", _ => "" };
            return new KeyMaterial("ecdsa-sha2-" + curve, blob, null, false, true);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or PlatformNotSupportedException) { }
        return KeyMaterial.Invalid;
    }

    static bool TryReadPublicFile(string path, out string algorithm, out byte[] blob, out string? comment)
    {
        algorithm = "";
        blob = [];
        comment = null;
        try
        {
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                string[] parts = line.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return false;
                try { blob = Convert.FromBase64String(parts[1]); }
                catch (FormatException) { return false; }
                if (blob.Length == 0) return false;
                algorithm = parts[0];
                if (parts.Length >= 3) comment = parts[2].Trim();
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return false;
    }

    // ------------------------------------------------------------ 写 OpenSSH 私钥

    static byte[] BuildRsaPublicBlob(RSAParameters parameters)
    {
        using var stream = new MemoryStream();
        WriteString(stream, "ssh-rsa"u8);
        WriteMpint(stream, parameters.Exponent!);
        WriteMpint(stream, parameters.Modulus!);
        return stream.ToArray();
    }

    static byte[]? BuildEcdsaPublicBlob(ECParameters parameters, int keySize)
    {
        string? curve = keySize switch { 256 => "nistp256", 384 => "nistp384", 521 => "nistp521", _ => null };
        if (curve is null || parameters.Q.X is null || parameters.Q.Y is null) return null;
        int size = (keySize + 7) / 8;
        if (parameters.Q.X.Length != size || parameters.Q.Y.Length != size) return null;
        byte[] point = new byte[1 + size * 2];
        point[0] = 0x04;
        parameters.Q.X.CopyTo(point, 1);
        parameters.Q.Y.CopyTo(point, 1 + size);
        using var stream = new MemoryStream();
        WriteString(stream, Encoding.ASCII.GetBytes("ecdsa-sha2-" + curve));
        WriteString(stream, Encoding.ASCII.GetBytes(curve));
        WriteString(stream, point);
        return stream.ToArray();
    }

    static byte[] BuildOpenSshPrivateSection(RSAParameters parameters, string comment)
    {
        using var stream = new MemoryStream();
        byte[] checkBytes = RandomNumberGenerator.GetBytes(4);
        uint check = BinaryPrimitives.ReadUInt32BigEndian(checkBytes);
        WriteUInt32(stream, check);
        WriteUInt32(stream, check);
        WriteString(stream, "ssh-rsa"u8);
        WriteMpint(stream, parameters.Modulus!);     // n
        WriteMpint(stream, parameters.Exponent!);    // e
        WriteMpint(stream, parameters.D!);           // d
        WriteMpint(stream, parameters.InverseQ!);    // iqmp = q⁻¹ mod p
        WriteMpint(stream, parameters.P!);           // p
        WriteMpint(stream, parameters.Q!);           // q
        WriteString(stream, Encoding.UTF8.GetBytes(comment));
        // cipher 是 none 时按 OpenSSH 的规矩补到 8 字节的整数倍：1, 2, 3, …
        for (byte pad = 1; stream.Length % 8 != 0; pad++) stream.WriteByte(pad);
        return stream.ToArray();
    }

    static byte[] BuildOpenSshContainer(byte[] publicBlob, byte[] privateSection)
    {
        using var stream = new MemoryStream();
        stream.Write(OpenSshMagic);
        WriteString(stream, "none"u8);               // ciphername
        WriteString(stream, "none"u8);               // kdfname
        WriteString(stream, ReadOnlySpan<byte>.Empty); // kdfoptions
        WriteUInt32(stream, 1);                      // 密钥数量
        WriteString(stream, publicBlob);
        WriteString(stream, privateSection);
        return stream.ToArray();
    }

    static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    static void WriteString(Stream stream, ReadOnlySpan<byte> value)
    {
        WriteUInt32(stream, (uint)value.Length);
        stream.Write(value);
    }

    /// <summary>SSH 的 mpint（大端有符号整数）：去掉前导零；最高位是 1 时补一个 0 字节，表示正数。</summary>
    static void WriteMpint(Stream stream, ReadOnlySpan<byte> value)
    {
        int start = 0;
        while (start < value.Length && value[start] == 0) start++;
        ReadOnlySpan<byte> trimmed = value[start..];
        if (trimmed.Length == 0)
        {
            WriteUInt32(stream, 0);
            return;
        }
        bool negative = (trimmed[0] & 0x80) != 0;
        WriteUInt32(stream, (uint)(trimmed.Length + (negative ? 1 : 0)));
        if (negative) stream.WriteByte(0);
        stream.Write(trimmed);
    }

    static string WrapBase64(string base64, int width)
    {
        var builder = new StringBuilder(base64.Length + base64.Length / width * 2);
        for (int i = 0; i < base64.Length; i += width)
        {
            if (i > 0) builder.Append('\n');
            builder.Append(base64, i, Math.Min(width, base64.Length - i));
        }
        return builder.ToString();
    }

    sealed class WireReader(byte[] data)
    {
        int _offset;

        public int Remaining => data.Length - _offset;

        public uint ReadUInt32()
        {
            if (Remaining < 4) throw new FormatException("数据不完整。");
            uint value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_offset, 4));
            _offset += 4;
            return value;
        }

        public byte[] ReadString()
        {
            uint length = ReadUInt32();
            if (length > (uint)Remaining) throw new FormatException("数据不完整。");
            byte[] value = data.AsSpan(_offset, (int)length).ToArray();
            _offset += (int)length;
            return value;
        }

        public string ReadText() => Encoding.UTF8.GetString(ReadString());
    }
}