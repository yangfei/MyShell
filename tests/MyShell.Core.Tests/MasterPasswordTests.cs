using System.Security.Cryptography;
using System.Text;
using MyShell.Core.Security;
using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

/// <summary>主密码：验证信息文件、AES-GCM 加密解密、与 DPAPI 兼容、会话库更换保护方式。</summary>
public sealed class MasterPasswordTests
{
    const int TestIterations = 1000;

    [Fact]
    public void 主密码文件不含明文_能校验正确密码并拒绝错误密码()
    {
        using var scratch = new Scratch();
        string path = scratch.File("master.json");
        string password = "Master#密码123";
        MasterPasswordFile file = MasterPasswordFile.Create(password, TestIterations);
        file.Save(path);
        string text = File.ReadAllText(path);
        Assert.DoesNotContain(password, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Master#", text, StringComparison.Ordinal);
        Assert.Contains("\"format\": 1", text, StringComparison.Ordinal);
        Assert.Contains("\"salt\":", text, StringComparison.Ordinal);
        Assert.Contains("\"iterations\": 1000", text, StringComparison.Ordinal);
        Assert.Contains("\"verifier\":", text, StringComparison.Ordinal);

        MasterPasswordFile? loaded = MasterPasswordFile.TryLoad(path);
        Assert.NotNull(loaded);
        Assert.True(loaded!.VerifyPassword(password));
        Assert.False(loaded.VerifyPassword("错误密码"));
        Assert.False(loaded.VerifyPassword(""));
        Assert.True(MasterPasswordFile.DefaultIterations >= 100_000);

        // 验证哈希被改过就不通过
        var tampered = new MasterPasswordFile
        {
            Format = loaded.Format,
            Salt = loaded.Salt,
            Iterations = loaded.Iterations,
            Verifier = Convert.ToBase64String(new byte[32]),
        };
        Assert.False(tampered.VerifyPassword(password));

        // 文件不存在、内容不合法时返回空
        Assert.Null(MasterPasswordFile.TryLoad(scratch.File("none.json")));
        File.WriteAllText(scratch.File("bad.json"), "不是 JSON");
        Assert.Null(MasterPasswordFile.TryLoad(scratch.File("bad.json")));
    }

    [Fact]
    public void 主密码保护器_加密解密往返_错误密码和锁定时解不开()
    {
        using var scratch = new Scratch();
        string path = scratch.File("master.json");
        MasterPasswordFile.Create("master-pass", TestIterations).Save(path);
        var protector = new MasterPasswordProtector(path);
        Assert.True(protector.HasMasterPassword);
        Assert.True(protector.IsLocked);
        Assert.False(protector.IsUnlocked);
        Assert.False(protector.CanUnprotect(MasterPasswordProtector.SchemeName));
        Assert.Null(protector.Unprotect(new Secret(MasterPasswordProtector.SchemeName, "mp1:AAAA")));
        Assert.Throws<MasterPasswordLockedException>(() => protector.Protect("x"));
        Assert.False(protector.Unlock("wrong"));
        Assert.True(protector.IsLocked);
        Assert.True(protector.Unlock("master-pass"));
        Assert.True(protector.IsUnlocked);
        Assert.True(protector.CanUnprotect(MasterPasswordProtector.SchemeName));

        Secret encrypted = protector.Protect("会话密码·中文!");
        Assert.Equal(MasterPasswordProtector.SchemeName, encrypted.Scheme);
        Assert.StartsWith(MasterPasswordProtector.CiphertextPrefix, encrypted.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("会话密码", encrypted.Data, StringComparison.Ordinal);
        Assert.Equal("会话密码·中文!", protector.Unprotect(encrypted));
        // 同一个密码再加密一次，随机数不同，密文也不同
        Secret again = protector.Protect("会话密码·中文!");
        Assert.NotEqual(encrypted.Data, again.Data);
        Assert.Equal("会话密码·中文!", protector.Unprotect(again));

        // 另一个实例密码不对解不开；密码对了能解开
        var other = new MasterPasswordProtector(path);
        Assert.False(other.Unlock("bad"));
        Assert.Null(other.Unprotect(encrypted));
        var same = new MasterPasswordProtector(path);
        Assert.True(same.Unlock("master-pass"));
        Assert.Equal("会话密码·中文!", same.Unprotect(encrypted));

        // 密文被改过、格式坏了解不开
        string data = encrypted.Data;
        string tampered = data[..^4] + (data[^4..] == "AAAA" ? "BBBB" : "AAAA");
        Assert.Null(same.Unprotect(encrypted with { Data = tampered }));
        Assert.Null(same.Unprotect(new Secret(MasterPasswordProtector.SchemeName, "mp1:短")));

        // 锁上以后解不开，CanUnprotect 也跟着变
        same.Lock();
        Assert.True(same.IsLocked);
        Assert.Null(same.Unprotect(encrypted));
        Assert.False(same.CanUnprotect(MasterPasswordProtector.SchemeName));
        Assert.True(same.CanUnprotect(DpapiSecretProtector.SchemeName));

        // 用指定密码直接建一个解锁的保护器（更换主密码时临时加密用）
        MasterPasswordFile stagedFile = MasterPasswordFile.Create("other", TestIterations);
        var staged = MasterPasswordProtector.CreateUnlocked(stagedFile, "other");
        Secret stagedSecret = staged.Protect("临时");
        Assert.Equal("临时", staged.Unprotect(stagedSecret));
        Assert.Throws<ArgumentException>(() => MasterPasswordProtector.CreateUnlocked(stagedFile, "wrong"));
    }

    [Fact]
    public void 主密码保护器与DPAPI互相兼容()
    {
        using var scratch = new Scratch();
        string path = scratch.File("master.json");
        var dpapi = new DpapiSecretProtector();
        Secret legacy = dpapi.Protect("旧密码");

        // 没设主密码时等同于 DPAPI
        var plain = new MasterPasswordProtector(path);
        Assert.False(plain.HasMasterPassword);
        Secret migrated = plain.Protect("通过包装器");
        Assert.Equal(DpapiSecretProtector.SchemeName, migrated.Scheme);
        Assert.Equal("通过包装器", dpapi.Unprotect(migrated));
        Assert.Equal("旧密码", plain.Unprotect(legacy));
        Assert.True(plain.CanUnprotect(DpapiSecretProtector.SchemeName));
        Assert.False(plain.CanUnprotect(MasterPasswordProtector.SchemeName));

        // 设置主密码解锁后：新密文用主密码，旧 DPAPI 密文仍能解
        MasterPasswordFile.Create("master", TestIterations).Save(path);
        var master = new MasterPasswordProtector(path);
        Assert.True(master.Unlock("master"));
        Secret modern = master.Protect("新密码");
        Assert.Equal(MasterPasswordProtector.SchemeName, modern.Scheme);
        Assert.Equal("新密码", master.Unprotect(modern));
        Assert.Equal("旧密码", master.Unprotect(legacy));
        Assert.True(master.CanUnprotect(DpapiSecretProtector.SchemeName));
        Assert.True(master.CanUnprotect(MasterPasswordProtector.SchemeName));

        // 没有主密码文件时收到主密码密文解不开
        var noMaster = new MasterPasswordProtector(scratch.File("none.json"));
        Assert.False(noMaster.HasMasterPassword);
        Assert.Null(noMaster.Unprotect(modern));

        // 只有 mp1 前缀、方案字段为空的密文字符串也能认
        Assert.Equal("新密码", master.Unprotect(new Secret("", modern.Data)));
    }

    [Fact]
    public void 会话库换保护方式_全部解开再重写_解不开就一个文件都不改()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.File("Sessions"));
        var dpapi = new DpapiSecretProtector();
        var first = new SessionEntry
        {
            Name = "甲", Host = "h1", UserName = "u",
            Password = dpapi.Protect("pw1"), KeyPassphrase = dpapi.Protect("pp1"),
        };
        store.Save(first);
        MasterPasswordFile file = MasterPasswordFile.Create("master", TestIterations);
        var master = MasterPasswordProtector.CreateUnlocked(file, "master");
        int count = store.ReencryptSecrets(dpapi, master);
        Assert.Equal(1, count);
        SessionEntry loaded = store.Load().Sessions.Single();
        Assert.Equal(MasterPasswordProtector.SchemeName, loaded.Password.Scheme);
        Assert.StartsWith(MasterPasswordProtector.CiphertextPrefix, loaded.Password.Data, StringComparison.Ordinal);
        Assert.Equal("pw1", master.Unprotect(loaded.Password));
        Assert.Equal("pp1", master.Unprotect(loaded.KeyPassphrase));

        // 再换回 DPAPI
        int back = store.ReencryptSecrets(master, dpapi);
        Assert.Equal(1, back);
        SessionEntry restored = store.Load().Sessions.Single();
        Assert.Equal(DpapiSecretProtector.SchemeName, restored.Password.Scheme);
        Assert.Equal("pw1", dpapi.Unprotect(restored.Password));
        Assert.Equal("pp1", dpapi.Unprotect(restored.KeyPassphrase));

        // 有解不开的会话时：先全部验证，失败就一个文件都不改
        store.Save(new SessionEntry { Name = "乙", Host = "h2", UserName = "u", Password = dpapi.Protect("pw2") });
        store.Save(new SessionEntry { Name = "坏", Host = "h3", UserName = "u", Password = new Secret("dpapi", "AAAA") });
        var snapshots = store.Load().Sessions.Select(s => (s.Name, s.Password, s.KeyPassphrase)).ToList();
        Assert.Throws<InvalidDataException>(() => store.ReencryptSecrets(dpapi, master));
        var afterFailure = store.Load().Sessions;
        foreach (var snapshot in snapshots)
        {
            SessionEntry now = afterFailure.Single(s => s.Name == snapshot.Name);
            Assert.Equal(snapshot.Password, now.Password);
            Assert.Equal(snapshot.KeyPassphrase, now.KeyPassphrase);
        }
        Assert.Equal("pw2", dpapi.Unprotect(afterFailure.Single(s => s.Name == "乙").Password));
    }
}