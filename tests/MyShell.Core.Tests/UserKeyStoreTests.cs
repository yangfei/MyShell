using System.Buffers.Binary;
using System.Text;
using MyShell.Core.Ssh;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace MyShell.Core.Tests;

/// <summary>用户密钥目录：生成 OpenSSH 私钥（能被 SSH.NET 读回）、列出、读取/推导公钥、导入、删除。</summary>
public sealed class UserKeyStoreTests
{
    [Fact]
    public void 生成的OpenSSH私钥能被SSHNET读回且指纹一致()
    {
        using var scratch = new Scratch();
        var store = new UserKeyStore(scratch.File("Keys"));
        UserKeyInfo info = store.Generate();

        Assert.Equal("id_rsa", info.FileName);
        Assert.True(File.Exists(info.FullPath));
        Assert.True(File.Exists(info.FullPath + ".pub"));
        string pem = File.ReadAllText(info.FullPath);
        Assert.StartsWith("-----BEGIN OPENSSH PRIVATE KEY-----", pem, StringComparison.Ordinal);
        Assert.Contains("-----END OPENSSH PRIVATE KEY-----", pem, StringComparison.Ordinal);
        Assert.Equal("ssh-rsa", info.Algorithm);
        Assert.False(info.HasPassphrase);
        Assert.True(info.HasPublicKeyFile);
        Assert.True(info.IsValid);
        Assert.StartsWith("SHA256:", info.FingerprintSha256, StringComparison.Ordinal);

        // 公钥文字是标准的一行「算法 公钥数据 注释」，指纹按公钥数据算
        string publicText = store.GetPublicKeyText(info.FileName)!;
        string[] fields = publicText.Split(' ', 3);
        Assert.Equal("ssh-rsa", fields[0]);
        Assert.Equal(info.FingerprintSha256, HostKeyStore.FingerprintSha256(Convert.FromBase64String(fields[1])));
        Assert.Equal(info.Comment, fields[2]);

        // SSH.NET 能读回这把私钥，它算出的公钥指纹与列表里的一致
        using var keyFile = new PrivateKeyFile(info.FullPath);
        Assert.IsType<RsaKey>(keyFile.Key);
        Assert.Equal(2048, keyFile.Key.KeyLength);
        // SSH.NET 为同一把 RSA 公钥提供 ssh-rsa、rsa-sha2-256、rsa-sha2-512 三种算法，公钥数据相同
        Assert.NotEmpty(keyFile.HostKeyAlgorithms);
        Assert.All(keyFile.HostKeyAlgorithms, algorithm => Assert.Equal(info.FingerprintSha256, HostKeyStore.FingerprintSha256(algorithm.Data)));

        UserKeyInfo listed = Assert.Single(store.List());
        Assert.Equal(info.FingerprintSha256, listed.FingerprintSha256);
        Assert.Equal("ssh-rsa", listed.Algorithm);
        Assert.Equal(info.Comment, listed.Comment);
    }

    [Fact]
    public void 公钥可以从pub文件读取_删掉pub后从私钥推导_导入时一起复制_删除时一起删掉()
    {
        using var scratch = new Scratch();
        var source = new UserKeyStore(scratch.File("source"));
        UserKeyInfo original = source.Generate("id_test");
        string expected = source.GetPublicKeyText(original.FileName)!;
        Assert.StartsWith("ssh-rsa ", expected, StringComparison.Ordinal);
        Assert.NotNull(original.Comment);
        Assert.EndsWith(" " + original.Comment, expected, StringComparison.Ordinal);

        // 导入到另一个目录：私钥和 .pub 都复制过去
        var target = new UserKeyStore(scratch.File("target"));
        UserKeyInfo imported = target.Import(original.FullPath);
        Assert.Equal("id_test", imported.FileName);
        Assert.True(imported.IsValid);
        Assert.True(imported.HasPublicKeyFile);
        Assert.Equal(original.FingerprintSha256, imported.FingerprintSha256);
        Assert.True(File.Exists(Path.Combine(target.Directory, "id_test.pub")));
        Assert.Equal(expected, target.GetPublicKeyText("id_test"));
        Assert.NotNull(source.Find("id_test"));   // 原文件还在

        // 再导入一次（同名）：自动改名，不覆盖
        UserKeyInfo second = target.Import(original.FullPath);
        Assert.Equal("id_test (2)", second.FileName);
        Assert.Equal(2, target.List().Count);

        // 删除：私钥和 .pub 一起删掉，别的密钥不受影响
        target.Delete(second.FileName);
        Assert.Null(target.Find(second.FileName));
        Assert.False(File.Exists(Path.Combine(target.Directory, second.FileName + ".pub")));
        Assert.NotNull(target.Find("id_test"));

        // 删掉 .pub 以后，公钥照样能从没有口令的私钥推导出来
        File.Delete(original.FullPath + ".pub");
        UserKeyInfo withoutPublicFile = source.Find(original.FileName)!;
        Assert.False(withoutPublicFile.HasPublicKeyFile);
        Assert.Equal(original.FingerprintSha256, withoutPublicFile.FingerprintSha256);
        Assert.Equal(expected, source.GetPublicKeyText(original.FileName));

        // 导入没有 .pub 的私钥：只复制私钥，公钥仍然推得出来
        var target2 = new UserKeyStore(scratch.File("target2"));
        UserKeyInfo bare = target2.Import(original.FullPath);
        Assert.False(bare.HasPublicKeyFile);
        Assert.Equal(expected, target2.GetPublicKeyText(bare.FileName));
    }

    [Fact]
    public void 带口令的OpenSSH私钥能标出口令并从公钥段算指纹_没有pub时推不出公钥()
    {
        using var scratch = new Scratch();
        string directory = scratch.File("Keys");
        Directory.CreateDirectory(directory);
        byte[] publicBlob = Ed25519PublicBlob();
        string pem = BuildEncryptedOpenSshFixture(publicBlob);
        File.WriteAllText(Path.Combine(directory, "locked_key"), pem, new UTF8Encoding(false));

        var store = new UserKeyStore(directory);
        UserKeyInfo locked = Assert.Single(store.List());
        Assert.True(locked.IsValid);
        Assert.True(locked.HasPassphrase);
        Assert.False(locked.HasPublicKeyFile);
        Assert.Equal("ssh-ed25519", locked.Algorithm);
        Assert.Equal(HostKeyStore.FingerprintSha256(publicBlob), locked.FingerprintSha256);
        Assert.Null(locked.Comment);
        Assert.Null(store.GetPublicKeyText("locked_key"));

        // 有 .pub 时，带口令的私钥也能列出公钥和注释
        string publicLine = "ssh-ed25519 " + Convert.ToBase64String(publicBlob) + " test@host";
        File.WriteAllText(Path.Combine(directory, "locked_key.pub"), publicLine + "\n", new UTF8Encoding(false));
        UserKeyInfo withPublic = store.Find("locked_key")!;
        Assert.True(withPublic.HasPublicKeyFile);
        Assert.Equal("test@host", withPublic.Comment);
        Assert.Equal(publicLine, store.GetPublicKeyText("locked_key"));
    }

    [Fact]
    public void 文件名校验_拒绝路径穿越和公钥文件_无法识别的文件也列出来()
    {
        using var scratch = new Scratch();
        var store = new UserKeyStore(scratch.File("Keys"));
        Directory.CreateDirectory(store.Directory);
        File.WriteAllText(Path.Combine(store.Directory, "notes.txt"), "这不是密钥");
        UserKeyInfo invalid = Assert.Single(store.List());
        Assert.False(invalid.IsValid);
        Assert.Equal("（无法识别的文件）", invalid.Algorithm);
        Assert.Equal("", invalid.FingerprintSha256);
        Assert.Null(store.GetPublicKeyText("notes.txt"));
        Assert.Throws<ArgumentException>(() => store.Delete("../外面"));
        Assert.Throws<ArgumentException>(() => store.Delete("a.pub"));
        Assert.Throws<ArgumentException>(() => store.Generate("../坏名字"));
        Assert.Throws<FileNotFoundException>(() => store.Import(scratch.File("不存在")));
    }

    static byte[] Ed25519PublicBlob()
    {
        byte[] blob = new byte[4 + 11 + 4 + 32];
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(0, 4), 11);
        Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(blob, 4);
        BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(15, 4), 32);
        for (int i = 0; i < 32; i++) blob[19 + i] = (byte)(i + 1);
        return blob;
    }

    /// <summary>手工拼一个最小的、加密的 openssh-key-v1 容器：公钥段明文，私钥段是空的。</summary>
    static string BuildEncryptedOpenSshFixture(byte[] publicBlob)
    {
        using var stream = new MemoryStream();
        stream.Write("openssh-key-v1\0"u8);
        WriteString(stream, "aes256-ctr"u8);
        WriteString(stream, "bcrypt"u8);
        WriteString(stream, "salt-and-rounds"u8);
        Span<byte> one = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(one, 1);
        stream.Write(one);
        WriteString(stream, publicBlob);
        WriteString(stream, ReadOnlySpan<byte>.Empty);
        string base64 = Convert.ToBase64String(stream.ToArray());
        var body = new StringBuilder();
        for (int i = 0; i < base64.Length; i += 70)
        {
            if (i > 0) body.Append('\n');
            body.Append(base64, i, Math.Min(70, base64.Length - i));
        }
        return "-----BEGIN OPENSSH PRIVATE KEY-----\n" + body + "\n-----END OPENSSH PRIVATE KEY-----\n";
    }

    static void WriteString(Stream stream, ReadOnlySpan<byte> value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)value.Length);
        stream.Write(length);
        stream.Write(value);
    }
}