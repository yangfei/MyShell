using System.Security.Cryptography;
using System.Text;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Sessions.Import;

namespace MyShell.Core.Tests;

/// <summary>每个测试用自己的临时目录；DPAPI 与密码解密用的都是「当前登录的 Windows 用户」。</summary>
sealed class Scratch : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "myshell-tests-" + Guid.NewGuid().ToString("N"));

    public Scratch() => System.IO.Directory.CreateDirectory(Directory);

    public string File(string name) => Path.Combine(Directory, name);

    public void Dispose()
    {
        try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
    }
}

public class SecretProtectorTests
{
    [Fact]
    public void 保护之后再解开得到原文()
    {
        var protector = new DpapiSecretProtector();
        foreach (string plain in new[] { "s3cret", "中文密码·符号!@#", "", new string('x', 4000) })
        {
            Secret secret = protector.Protect(plain);
            Assert.Equal(DpapiSecretProtector.SchemeName, secret.Scheme);
            Assert.Equal(plain, protector.Unprotect(secret));
        }
    }

    [Fact]
    public void 密文里看不到明文()
    {
        var protector = new DpapiSecretProtector();
        Secret secret = protector.Protect("hunter2");
        Assert.DoesNotContain("hunter2", secret.Data, StringComparison.Ordinal);
        Assert.False(Encoding.UTF8.GetString(Convert.FromBase64String(secret.Data)).Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public void 密文被改过或方案不对时解不开但不抛异常()
    {
        var protector = new DpapiSecretProtector();
        Secret secret = protector.Protect("hunter2");
        string tampered = secret.Data[..^8] + (secret.Data[^8..] == "AAAAAAAA" ? "BBBBBBBB" : "AAAAAAAA");
        Assert.Null(protector.Unprotect(secret with { Data = tampered }));
        Assert.Null(protector.Unprotect(secret with { Data = "不是密文" }));
        Assert.Null(protector.Unprotect(secret with { Scheme = "mp" }));
        Assert.Null(protector.Unprotect(Secret.Empty));
        Assert.True(protector.CanUnprotect("dpapi"));
        Assert.False(protector.CanUnprotect("mp"));
    }
}

public class NetsarangPasswordTests
{
    static readonly string Sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
    const string WindowsUser = "someone";

    [Fact]
    public void 两代算法都能解开()
    {
        string modern = NetsarangPasswordCodec.EncodeModern("p@ss中文", Sid, WindowsUser);
        string legacy = NetsarangPasswordCodec.EncodeLegacy("p@ss中文", Sid, WindowsUser);
        Assert.Equal(new NetsarangPassword("p@ss中文", NetsarangPassword.Modern), NetsarangPasswordCodec.Decode(modern, Sid, WindowsUser).GetValueOrDefault());
        Assert.Equal(new NetsarangPassword("p@ss中文", NetsarangPassword.Legacy), NetsarangPasswordCodec.Decode(legacy, Sid, WindowsUser).GetValueOrDefault());
    }

    [Fact]
    public void Xftp旧格式的算法能解开_空占位算空()
    {
        string old = NetsarangPasswordCodec.EncodeXftpOld("ftp-pass", Sid);
        Assert.Equal(new NetsarangPassword("ftp-pass", NetsarangPassword.XftpOld), NetsarangPasswordCodec.Decode(old, Sid, WindowsUser).GetValueOrDefault());
        // 只有校验值、没有内容的占位：解出来是空的
        Assert.Equal("", NetsarangPasswordCodec.Decode(NetsarangPasswordCodec.EncodeXftpOld("", Sid), Sid, WindowsUser)!.Value.Plain);
        // 换台机器（安全标识不同）就解不开
        Assert.Null(NetsarangPasswordCodec.Decode(old, "S-1-5-21-9-9-9-9", WindowsUser));
    }

    [Fact]
    public void 换了用户或文件坏了就解不开()
    {
        string stored = NetsarangPasswordCodec.EncodeModern("hunter2", Sid, WindowsUser);
        Assert.Null(NetsarangPasswordCodec.Decode(stored, Sid, "another"));
        Assert.Null(NetsarangPasswordCodec.Decode(stored, "S-1-5-21-1-2-3-4", WindowsUser));
        Assert.Null(NetsarangPasswordCodec.Decode(stored[..^6] + "AAAAAA", Sid, WindowsUser));
        Assert.Null(NetsarangPasswordCodec.Decode("", Sid, WindowsUser));
        Assert.Null(NetsarangPasswordCodec.Decode("!!不是密文!!", Sid, WindowsUser));
    }
}

public class SessionFileTests
{
    [Fact]
    public void 写出再读回全部字段一致()
    {
        using var scratch = new Scratch();
        var protector = new DpapiSecretProtector();
        var session = new SessionEntry
        {
            Name = "生产机/一号线: \"A\"?",
            Folder = "生产/阿里云",
            Protocol = SessionProtocol.Ssh,
            OpenAs = PreferredView.Files,
            Host = "10.0.0.1",
            Port = 2222,
            UserName = "alice",
            AuthMethod = AuthMethod.PublicKey,
            Password = protector.Protect("pw"),
            PrivateKeyPath = @"C:\keys\id_ed25519",
            KeyPassphrase = protector.Protect("pp"),
            JumpSessionIds = ["a", "b"],
            RemoteCommand = "top -b",
            RemoteDirectory = "/var/log",
            LocalDirectory = @"D:\日志",
            Note = "备注",
            ConnectTimeoutSeconds = 7,
            KeepAliveSeconds = 15,
            AutoReconnect = false,
            ReconnectLimit = 0,
            ReconnectIntervalSeconds = 3,
            SourceFormat = "xshell-8",
            SourcePath = "Xshell/Sessions/a.xsh",
            Terminal = new TerminalSettings
            {
                FontFamily = "Consolas", WideFontFamily = "新宋体", FontSize = 14, Bold = true, ColorScheme = "Solarized Dark",
                HighlightSet = "默认", KeyMap = "vim", TerminalType = "xterm-256color", Encoding = "gbk", ScrollbackLines = 2000,
                Columns = 120, Rows = 40, Cursor = CursorShape.Bar, CursorBlink = false, AltAsMeta = true,
                BackspaceKey = "del", DeleteKey = "del", NewLineOutgoing = "lf", NewLineIncoming = "crlf",
            },
            Logging = new LogSettings { AutoStart = true, FilePath = @"D:\logs\{name}.log", Overwrite = true, WithTimestamps = true },
        };
        string path = scratch.File(SessionFile.FileNameFor(session.Name));
        SessionFile.Write(path, session);

        SessionEntry loaded = SessionFile.Read(path);
        Assert.Equal(session.Id, loaded.Id);
        Assert.Equal(session.Folder, loaded.Folder);
        Assert.Equal(session.Protocol, loaded.Protocol);
        Assert.Equal(session.OpenAs, loaded.OpenAs);
        Assert.Equal(session.AuthMethod, loaded.AuthMethod);
        Assert.Equal("pw", protector.Unprotect(loaded.Password));
        Assert.Equal("pp", protector.Unprotect(loaded.KeyPassphrase));
        Assert.Equal(session.JumpSessionIds, loaded.JumpSessionIds);
        Assert.Equal(session.RemoteCommand, loaded.RemoteCommand);
        Assert.Equal(session.ConnectTimeoutSeconds, loaded.ConnectTimeoutSeconds);
        Assert.Equal(session.SourcePath, loaded.SourcePath);
        Assert.Equal(session.Terminal.WideFontFamily, loaded.Terminal.WideFontFamily);
        Assert.Equal(session.Terminal.Cursor, loaded.Terminal.Cursor);
        Assert.Equal(session.Terminal.NewLineIncoming, loaded.Terminal.NewLineIncoming);
        Assert.Equal(session.Logging.FilePath, loaded.Logging.FilePath);
        Assert.True(loaded.Logging.WithTimestamps);
    }

    [Fact]
    public void 文件是人能读的格式()
    {
        using var scratch = new Scratch();
        string path = scratch.File("a.msh.json");
        SessionFile.Write(path, new SessionEntry { Name = "测试", Protocol = SessionProtocol.Telnet, Password = new Secret("dpapi", "AAAA") });
        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "不应带字节序标记");
        string text = File.ReadAllText(path);
        Assert.Contains("\"format\": 1", text, StringComparison.Ordinal);
        Assert.Contains("\"protocol\": \"telnet\"", text, StringComparison.Ordinal);
        Assert.Contains("\"password\"", text, StringComparison.Ordinal);
        Assert.Contains("\"scheme\": \"dpapi\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 不是会话文件的读不出来()
    {
        using var scratch = new Scratch();
        File.WriteAllText(scratch.File("empty.json"), "{}");
        File.WriteAllText(scratch.File("junk.json"), "随便写的");
        File.WriteAllText(scratch.File("old.json"), "{\"format\":0}");
        foreach (string name in new[] { "empty.json", "junk.json", "old.json" })
            Assert.Throws<InvalidDataException>(() => SessionFile.Read(scratch.File(name)));
    }

    [Theory]
    [InlineData("web-01", "web-01.msh.json")]
    [InlineData(" a/b:c*d?e\"f<g>h|i ", "a_b_c_d_e_f_g_h_i.msh.json")]
    [InlineData("...", "未命名.msh.json")]
    [InlineData("名字.", "名字.msh.json")]
    [InlineData("组\t名", "组_名.msh.json")]
    public void 文件名去掉了不能做文件名的字符(string name, string expected)
    {
        Assert.Equal(expected, SessionFile.FileNameFor(name));
    }
}
