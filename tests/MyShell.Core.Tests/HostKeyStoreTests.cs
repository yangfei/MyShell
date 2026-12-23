using System.Security.Cryptography;
using MyShell.Core.Ssh;

namespace MyShell.Core.Tests;

/// <summary>主机密钥名单：首次询问、记住、变更检测、与 OpenSSH 的 known_hosts 同一个格式。</summary>
public class HostKeyStoreTests
{
    static readonly byte[] KeyAData = Enumerable.Range(0, 51).Select(i => (byte)i).ToArray();
    static readonly byte[] KeyBData = Enumerable.Range(0, 51).Select(i => (byte)(255 - i)).ToArray();
    static readonly HostKeyInfo KeyA = new("10.0.0.1", 22, "ssh-ed25519", HostKeyStore.FingerprintSha256(KeyAData), KeyAData);
    static readonly HostKeyInfo KeyB = new("10.0.0.1", 22, "ssh-ed25519", HostKeyStore.FingerprintSha256(KeyBData), KeyBData);

    [Fact]
    public async Task 第一次问到就记下_第二次不再问_换了密钥就拒绝并报告()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        var store = new HostKeyStore(file);
        int asked = 0;
        store.UnknownKeyHandler = (_, _) => { asked++; return Task.FromResult(true); };
        HostKeyInfo? changed = null;
        store.KeyChanged += key => changed = key;

        Assert.False(store.IsKnown("10.0.0.1", 22));
        Assert.True(await store.VerifyAsync(KeyA, CancellationToken.None));
        Assert.True(await new HostKeyStore(file).VerifyAsync(KeyA, CancellationToken.None));
        var reloaded = new HostKeyStore(file);
        reloaded.KeyChanged += key => changed = key;
        Assert.False(await reloaded.VerifyAsync(KeyB, CancellationToken.None));
        Assert.Equal(1, asked);
        Assert.Equal(KeyB, changed);
        Assert.Equal($"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}", File.ReadAllText(file).Trim());
        store.Forget("10.0.0.1", 22);
        Assert.False(new HostKeyStore(file).IsKnown("10.0.0.1", 22));
    }

    [Fact]
    public async Task 只有指纹没有密钥数据时按指纹认()
    {
        var store = new HostKeyStore();
        store.UnknownKeyHandler = (_, _) => Task.FromResult(true);
        var onlyFingerprint = KeyB with { Key = [] };

        Assert.True(await store.VerifyAsync(onlyFingerprint, CancellationToken.None));
        // 之后拿完整数据来核对：指纹一致就通过
        Assert.True(await store.VerifyAsync(KeyB, CancellationToken.None));
        Assert.False(await store.VerifyAsync(KeyA, CancellationToken.None));
    }

    [Fact]
    public async Task 没有处理器的默认不信任()
    {
        var store = new HostKeyStore();
        Assert.False(await store.VerifyAsync(KeyA, CancellationToken.None));
        Assert.False(store.IsKnown("10.0.0.1", 22));
    }

    [Fact]
    public async Task 读得懂_OpenSSH的_文件()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        string keyText = Convert.ToBase64String(KeyAData);
        string fingerprint = HostKeyStore.FingerprintSha256(KeyBData);
        File.WriteAllText(file, "# 注释\r\n|1|ywoe2n1jz3hpc0m9g2vzawrjbgf0zw1hcmtyb3m= mtk 哈希过的主机名\r\n"
            + "@cert-authority *.example.com ssh-rsa AAAA\r\n"
            + $"10.0.0.1,[10.0.0.9]:2222 ssh-ed25519 {keyText}\r\n"
            + $"[files.example]:2222 ecdsa-sha2-nistp256 {fingerprint}\r\n"
            + "坏行\r\n");

        var store = new HostKeyStore(file);

        Assert.True(await store.VerifyAsync(KeyA, CancellationToken.None));
        Assert.True(await store.VerifyAsync(KeyA with { Host = "10.0.0.9", Port = 2222 }, CancellationToken.None));
        Assert.True(await store.VerifyAsync(KeyB with { Host = "files.example", Port = 2222, Algorithm = "ecdsa-sha2-nistp256" }, CancellationToken.None));
        Assert.False(store.IsKnown("*.example.com", 22));
    }

    [Fact]
    public async Task 只记了指纹的行保存时照旧写成指纹()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        File.WriteAllText(file, $"[files.example]:2222 ecdsa-sha2-nistp256 {HostKeyStore.FingerprintSha256(KeyBData)}\n");
        var store = new HostKeyStore(file);
        store.UnknownKeyHandler = (_, _) => Task.FromResult(true);

        // 新增加一台主机再保存：原来那行只记了指纹，照旧按指纹写回去；新的是完整的密钥数据
        await store.VerifyAsync(KeyA, CancellationToken.None);

        string[] lines = File.ReadAllLines(file);
        Assert.Contains($"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}", lines);
        Assert.Contains($"[files.example]:2222 ecdsa-sha2-nistp256 {HostKeyStore.FingerprintSha256(KeyBData)}", lines);
    }

    [Fact]
    public async Task 换了密钥时问用户_同意就换掉记录_不同意就拒绝()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        File.WriteAllText(file, $"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}\n");
        var asked = new List<HostKeyInfo>();

        // 用户不同意：拒绝，记录不动
        var refuse = new HostKeyStore(file);
        refuse.ChangedKeyHandler = (key, _) => { asked.Add(key); return Task.FromResult(false); };
        Assert.False(await refuse.VerifyAsync(KeyB, CancellationToken.None));
        Assert.Equal($"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}", File.ReadAllText(file).Trim());

        // 用户同意：旧记录换成新的，这次连接继续
        var accept = new HostKeyStore(file);
        accept.ChangedKeyHandler = (key, _) => { asked.Add(key); return Task.FromResult(true); };
        Assert.True(await accept.VerifyAsync(KeyB, CancellationToken.None));
        Assert.Equal($"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyBData)}", File.ReadAllText(file).Trim());

        // 之后的判断按新记录来：新密钥直接通过，旧密钥反倒是「换了密钥」
        var reloaded = new HostKeyStore(file);
        reloaded.ChangedKeyHandler = (key, _) => { asked.Add(key); return Task.FromResult(false); };
        Assert.True(await reloaded.VerifyAsync(KeyB, CancellationToken.None));
        Assert.False(await reloaded.VerifyAsync(KeyA, CancellationToken.None));
        Assert.Equal([KeyB, KeyB, KeyA], asked);
    }

    [Fact]
    public async Task 换了密钥而没有设置处理器时直接拒绝()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        File.WriteAllText(file, $"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}\n");

        Assert.False(await new HostKeyStore(file).VerifyAsync(KeyB, CancellationToken.None));
        Assert.Equal($"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}", File.ReadAllText(file).Trim());
    }

    [Fact]
    public void 枚举已记录主机_删除选中与清空全部都会写回名单文件()
    {
        using var scratch = new Scratch();
        string file = scratch.File("known_hosts");
        File.WriteAllText(file,
            $"10.0.0.1 ssh-ed25519 {Convert.ToBase64String(KeyAData)}\n"
            + $"[files.example]:2222 ecdsa-sha2-nistp256 {Convert.ToBase64String(KeyBData)}\n"
            + $"[only.fingerprint]:2200 ssh-rsa {HostKeyStore.FingerprintSha256(KeyBData)}\n");
        var store = new HostKeyStore(file);

        var entries = store.List();
        Assert.Equal(3, entries.Count);
        var plain = entries.Single(e => e.Host == "10.0.0.1");
        Assert.Equal(22, plain.Port);
        Assert.Equal("10.0.0.1", plain.Name);
        Assert.Equal("ssh-ed25519", plain.Algorithm);
        Assert.Equal(HostKeyStore.FingerprintSha256(KeyAData), plain.FingerprintSha256);
        Assert.True(plain.HasKey);
        var custom = entries.Single(e => e.Host == "files.example");
        Assert.Equal(2222, custom.Port);
        Assert.Equal("[files.example]:2222", custom.Name);
        Assert.Equal("ecdsa-sha2-nistp256", custom.Algorithm);
        Assert.Equal(HostKeyStore.FingerprintSha256(KeyBData), custom.FingerprintSha256);
        Assert.True(custom.HasKey);
        var fingerprintOnly = entries.Single(e => e.Host == "only.fingerprint");
        Assert.Equal(2200, fingerprintOnly.Port);
        Assert.False(fingerprintOnly.HasKey);
        Assert.Equal(HostKeyStore.FingerprintSha256(KeyBData), fingerprintOnly.FingerprintSha256);

        // 删除选中：内存和文件里都只剩另外两台
        store.Forget(plain.Host, plain.Port);
        Assert.DoesNotContain(store.List(), e => e.Host == "10.0.0.1");
        Assert.Contains(store.List(), e => e.Host == "files.example");
        var reloaded = new HostKeyStore(file);
        Assert.False(reloaded.IsKnown("10.0.0.1", 22));
        Assert.True(reloaded.IsKnown("files.example", 2222));
        Assert.Equal(2, reloaded.List().Count);
        Assert.DoesNotContain("10.0.0.1", File.ReadAllText(file), StringComparison.Ordinal);

        // 清空全部：名单变成空的，文件也写空
        store.Clear();
        Assert.Empty(store.List());
        Assert.Empty(new HostKeyStore(file).List());
        Assert.Equal("", File.ReadAllText(file).Trim());
        Assert.False(store.IsKnown("files.example", 2222));
    }

    [Fact]
    public void 指纹算法与_ssh_keygen一致()
    {
        // ssh-keygen -lf 对这把 ed25519 公钥的真实输出：256 SHA256:kmYcvdi2GkPeWxB6XLjrZB8JHsy2Hm8luHMFp9GMvqk test@host (ED25519)
        byte[] publicKey = Convert.FromBase64String("AAAAC3NzaC1lZDI1NTE5AAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
        Assert.Equal("SHA256:kmYcvdi2GkPeWxB6XLjrZB8JHsy2Hm8luHMFp9GMvqk", HostKeyStore.FingerprintSha256(publicKey));
        Assert.Equal("example.com", HostKeyStore.Name("example.com", 22));
        Assert.Equal("[example.com]:2222", HostKeyStore.Name("example.com", 2222));
    }
}
