using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Sessions.Import;

namespace MyShell.Core.Tests;

/// <summary>
/// Xshell / Xftp 会话导入。夹具是照着真实会话文件的节与键手工编的：主机、用户名都是编的，
/// 密码用「当前 Windows 用户」的安全标识与登录用户名现场加密，导入后再解回来核对。
/// </summary>
public class NetsarangImporterTests
{
    const string WindowsUser = "windows-login";
    static readonly string Sid = WindowsIdentity.GetCurrent().User!.Value;
    static readonly string Password = "s3cret-密码";

    static NetsarangImportOptions Options(string? keys = null) => new()
    {
        Sid = Sid,
        WindowsUserName = WindowsUser,
        Protector = new DpapiSecretProtector(),
        UserKeysDirectory = keys,
    };

    /// <summary>一份 Xshell 8 的会话文件内容（UTF-16，带字节序标记）。</summary>
    static byte[] Xshell(string host, string user, string? password, string? userKey = null, string? passphrase = null, string protocol = "SSH", string extra = "")
    {
        var text = new StringBuilder();
        text.AppendLine("[CONNECTION]");
        text.AppendLine($"Host={host}");
        text.AppendLine("Port=22");
        text.AppendLine($"Protocol={protocol}");
        text.AppendLine("Description=跳板机");
        text.AppendLine("AutoReconnect=1");
        text.AppendLine("AutoReconnectLimit=8");
        text.AppendLine("AutoReconnectInterval=3");
        text.AppendLine("TimeOut=25");
        text.AppendLine("[CONNECTION:AUTHENTICATION]");
        text.AppendLine($"UserName={user}");
        text.AppendLine($"Password={(password is null ? "" : NetsarangPasswordCodec.EncodeModern(password, Sid, WindowsUser))}");
        text.AppendLine($"UserKey={userKey ?? ""}");
        text.AppendLine($"Passphrase={(passphrase is null ? "" : NetsarangPasswordCodec.EncodeModern(passphrase, Sid, WindowsUser))}");
        text.AppendLine($"Method={(userKey is null ? 0 : 1)}");
        text.AppendLine("[CONNECTION:KEEPALIVE]");
        text.AppendLine("SendKeepAlive=1");
        text.AppendLine("SendKeepAliveInterval=60");
        text.AppendLine("[CONNECTION:SSH]");
        text.AppendLine("RemoteCommand=top -b");
        text.AppendLine("InitRemoteDirectory=/var/log");
        text.AppendLine("[TERMINAL]");
        text.AppendLine("Type=Xterm");
        text.AppendLine("CodePage=65001");
        text.AppendLine("ScrollbackSize=2048");
        text.AppendLine("UseAltAsMeta=1");
        text.AppendLine("BackspaceSends=1");
        text.AppendLine("[TERMINAL:WINDOW]");
        text.AppendLine("FontFace=Consolas");
        text.AppendLine("FontSize=11");
        text.AppendLine("FontStyle=1");
        text.AppendLine("AsianFont=新宋体");
        text.AppendLine("ColorScheme=Solarized Dark");
        text.AppendLine("CursorAppearance=2");
        text.AppendLine("CursorBlink=0");
        text.AppendLine("[LOGGING]");
        text.AppendLine("AutoStart=1");
        text.AppendLine(@"FilePath=D:\logs\netsarang.log");
        text.AppendLine("Overwrite=0");
        text.AppendLine("[SessionInfo]");
        text.AppendLine("Version=8.1");
        text.Append(extra);
        return Encoding.Unicode.GetBytes(text.ToString());
    }

    [Fact]
    public void 密码登录的会话连密码一起迁过来()
    {
        using var scratch = new Scratch();
        string path = scratch.File("生产机.xsh");
        File.WriteAllBytes(path, Xshell("10.0.0.1", "alice", Password));
        var protector = new DpapiSecretProtector();
        var importer = new NetsarangImporter(new NetsarangImportOptions
        {
            Sid = Sid, WindowsUserName = WindowsUser, Protector = protector,
        });

        var outcome = importer.ImportFile(path, "导入", "Xshell/Sessions/生产机.xsh");

        Assert.NotNull(outcome);
        SessionEntry entry = outcome!.Entry;
        Assert.Equal("生产机", entry.Name);
        Assert.Equal("导入", entry.Folder);
        Assert.Equal("xshell-8", entry.SourceFormat);
        Assert.Equal("Xshell/Sessions/生产机.xsh", entry.SourcePath);
        Assert.Equal(SessionProtocol.Ssh, entry.Protocol);
        Assert.Equal(("10.0.0.1", 22, "alice"), (entry.Host, entry.Port, entry.UserName));
        Assert.Equal(AuthMethod.Password, entry.AuthMethod);
        Assert.Equal(Password, protector.Unprotect(entry.Password));
        Assert.Equal("跳板机", entry.Note);
        Assert.Equal((25, 60, true, 8, 3), (entry.ConnectTimeoutSeconds, entry.KeepAliveSeconds, entry.AutoReconnect, entry.ReconnectLimit, entry.ReconnectIntervalSeconds));
        Assert.Equal(("top -b", "/var/log"), (entry.RemoteCommand, entry.RemoteDirectory));
        Assert.Equal(("Consolas", "新宋体", 11.0, true), (entry.Terminal.FontFamily, entry.Terminal.WideFontFamily, entry.Terminal.FontSize, entry.Terminal.Bold));
        Assert.Equal(("Solarized Dark", "xterm-256color", "utf-8", 2048), (entry.Terminal.ColorScheme, entry.Terminal.TerminalType, entry.Terminal.Encoding, entry.Terminal.ScrollbackLines));
        Assert.Equal((true, "del", CursorShape.Bar, false), (entry.Terminal.AltAsMeta, entry.Terminal.BackspaceKey, entry.Terminal.Cursor, entry.Terminal.CursorBlink));
        Assert.Equal((true, @"D:\logs\netsarang.log", false), (entry.Logging.AutoStart, entry.Logging.FilePath, entry.Logging.Overwrite));
        Assert.Equal((1, 0), (outcome.PasswordsMigrated, outcome.PasswordsUnresolved));
        Assert.Empty(outcome.Issues);
    }

    [Fact]
    public void 解不开的密码留空并提示()
    {
        using var scratch = new Scratch();
        string path = scratch.File("a.xsh");
        File.WriteAllBytes(path, Xshell("10.0.0.1", "alice", Password));
        var importer = new NetsarangImporter(Options() with { WindowsUserName = "别的用户" });

        var outcome = importer.ImportFile(path, "", "a.xsh");

        Assert.NotNull(outcome);
        Assert.True(outcome!.Entry.Password.IsEmpty);
        Assert.Equal((0, 1), (outcome.PasswordsMigrated, outcome.PasswordsUnresolved));
        ImportIssue issue = Assert.Single(outcome.Issues);
        Assert.Equal(ImportSeverity.Warning, issue.Severity);
        Assert.Contains("重新输入", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 老版本的算法也能迁_文件是十六进制()
    {
        using var scratch = new Scratch();
        byte[] legacy = Encoding.Unicode.GetBytes("[CONNECTION]\r\nHost=10.0.0.2\r\nProtocol=SSH\r\n[CONNECTION:AUTHENTICATION]\r\nUserName=bob\r\nMethod=0\r\nPassword="
            + NetsarangPasswordCodec.EncodeLegacy("old-pass", Sid, WindowsUser) + "\r\n");
        string path = scratch.File("old.xsh");
        File.WriteAllBytes(path, legacy);
        var protector = new DpapiSecretProtector();

        var outcome = new NetsarangImporter(Options() with { Protector = protector }).ImportFile(path, "", "old.xsh");

        Assert.Equal("old-pass", protector.Unprotect(outcome!.Entry.Password));
    }

    [Fact]
    public void Xftp旧格式的密码能迁_只有校验值的空占位当作没保存()
    {
        using var scratch = new Scratch();
        string path = scratch.File("旧文件服务器.xfp");
        File.WriteAllText(path, "[SessionInfo]\r\nVersion=5.1\r\n[Connection]\r\nHost=old.example\r\nPort=22\r\nProtocol=1\r\nUserName=erin\r\nAuthMethod=0\r\nPassword="
            + NetsarangPasswordCodec.EncodeXftpOld(Password, Sid) + "\r\nUserKeyPassPhrase=" + NetsarangPasswordCodec.EncodeXftpOld("", Sid) + "\r\n", Encoding.Unicode);
        var protector = new DpapiSecretProtector();

        var outcome = new NetsarangImporter(Options() with { Protector = protector }).ImportFile(path, "", "旧文件服务器.xfp");

        Assert.NotNull(outcome);
        Assert.Equal(Password, protector.Unprotect(outcome!.Entry.Password));
        Assert.True(outcome.Entry.KeyPassphrase.IsEmpty);
        Assert.Equal("xftp-5", outcome.Entry.SourceFormat);
        Assert.Equal((1, 0), (outcome.PasswordsMigrated, outcome.PasswordsUnresolved));
        Assert.Empty(outcome.Issues);
    }

    [Fact]
    public void 公钥登录的会话带上私钥路径和口令()
    {
        using var scratch = new Scratch();
        string keys = Path.Combine(scratch.Directory, "UserKeys");
        Directory.CreateDirectory(keys);
        File.WriteAllText(Path.Combine(keys, "deploy"), "-----BEGIN OPENSSH PRIVATE KEY-----");
        string path = scratch.File("部署机.xsh");
        File.WriteAllBytes(path, Xshell("10.0.0.3", "deploy", null, userKey: "deploy", passphrase: "key-口令"));

        var outcome = new NetsarangImporter(Options(keys)).ImportFile(path, "", "部署机.xsh");

        Assert.NotNull(outcome);
        SessionEntry entry = outcome!.Entry;
        Assert.Equal(AuthMethod.PublicKey, entry.AuthMethod);
        Assert.Equal(Path.Combine(keys, "deploy"), entry.PrivateKeyPath);
        Assert.Equal("key-口令", new DpapiSecretProtector().Unprotect(entry.KeyPassphrase));
        Assert.True(entry.Password.IsEmpty);

        // 不知道密钥目录时：口令照搬，路径留空
        SessionEntry without = new NetsarangImporter(Options()).ImportFile(path, "", "部署机.xsh")!.Entry;
        Assert.Null(without.PrivateKeyPath);
        Assert.Equal(AuthMethod.PublicKey, without.AuthMethod);
    }

    [Theory]
    [InlineData("LOCAL")]
    [InlineData("TELNET")]
    public void 其它协议的会话也导入_只是连接时要到后面的版本才能用(string protocol)
    {
        using var scratch = new Scratch();
        string path = scratch.File("x.xsh");
        File.WriteAllBytes(path, Xshell("10.0.0.4", "carol", null, protocol: protocol));

        SessionEntry entry = new NetsarangImporter(Options()).ImportFile(path, "", "x.xsh")!.Entry;

        Assert.Equal(protocol == "LOCAL" ? SessionProtocol.LocalShell : SessionProtocol.Telnet, entry.Protocol);
    }

    [Fact]
    public void 串口会话现在不导入()
    {
        using var scratch = new Scratch();
        string path = scratch.File("console.xsh");
        File.WriteAllBytes(path, Xshell("", "", null, protocol: "SERIAL"));

        Assert.Null(new NetsarangImporter(Options()).ImportFile(path, "", "console.xsh"));
    }

    [Fact]
    public void 没有_字节序标记的_UTF16_和_UTF8_读得出来()
    {
        using var scratch = new Scratch();
        var importer = new NetsarangImporter(Options());
        const string Body = "[CONNECTION]\r\nHost=10.0.0.5\r\nProtocol=SSH\r\nDescription=描述·机器\r\n[CONNECTION:AUTHENTICATION]\r\nUserName=dave\r\nMethod=0\r\n";
        string expected = "描述·机器";

        string utf16 = scratch.File("a.xsh");
        File.WriteAllBytes(utf16, new UnicodeEncoding(false, false).GetBytes(Body));
        string utf8 = scratch.File("b.xsh");
        File.WriteAllText(utf8, Body, new UTF8Encoding(false));

        Assert.Equal(expected, importer.ImportFile(utf16, "", "a.xsh")!.Entry.Note);
        Assert.Equal(expected, importer.ImportFile(utf8, "", "b.xsh")!.Entry.Note);
    }

    [Fact]
    public void 没有_字节序标记的系统代码页会话文件读得出来()
    {
        // 解码兜底用的是系统代码页（中文 Windows 是 GBK 936），英文系统的 CI 上无法复现这个编码，跳过。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.SkipWhen(Encoding.GetEncoding(0).CodePage != 936, "当前系统的代码页不是 GBK（936），无法验证系统代码页兜底");

        using var scratch = new Scratch();
        string gbk = scratch.File("c.xsh");
        File.WriteAllBytes(gbk, Encoding.GetEncoding(936).GetBytes("[CONNECTION]\r\nHost=10.0.0.5\r\nProtocol=SSH\r\nDescription=描述-机器\r\n[CONNECTION:AUTHENTICATION]\r\nUserName=dave\r\nMethod=0\r\n"));

        Assert.Equal("描述-机器", new NetsarangImporter(Options()).ImportFile(gbk, "", "c.xsh")!.Entry.Note);
    }

    [Fact]
    public void 导入整个目录时子目录变分组()
    {
        using var scratch = new Scratch();
        string root = Path.Combine(scratch.Directory, "Sessions");
        Directory.CreateDirectory(Path.Combine(root, "客户", "甲公司"));
        File.WriteAllBytes(Path.Combine(root, "根上.xsh"), Xshell("10.0.1.1", "a", Password));
        File.WriteAllBytes(Path.Combine(root, "客户", "乙.xsh"), Xshell("10.0.1.2", "b", null));
        File.WriteAllBytes(Path.Combine(root, "客户", "甲公司", "丙.xsh"), Xshell("10.0.1.3", "c", null));
        File.WriteAllText(Path.Combine(root, "说明.txt"), "不是会话");

        ImportReport report = new NetsarangImporter(Options()).ImportDirectory(root, "导入", "Xshell/Sessions");

        Assert.Equal(3, report.Entries.Count);
        Assert.Equal(new[] { "导入", "导入/客户", "导入/客户/甲公司" }, report.Entries.Select(e => e.Folder).OrderBy(f => f, StringComparer.Ordinal));
        Assert.Equal("Xshell/Sessions/客户/甲公司/丙.xsh", report.Entries.Single(e => e.Name == "丙").SourcePath);
        Assert.Equal("Xshell/Sessions/根上.xsh", report.Entries.Single(e => e.Name == "根上").SourcePath);
        Assert.Equal((1, 0), (report.PasswordsMigrated, report.PasswordsUnresolved));
        Assert.Empty(report.Issues);
        Assert.Throws<DirectoryNotFoundException>(() => new NetsarangImporter(Options()).ImportDirectory(Path.Combine(root, "不存在")));
    }

    [Fact]
    public void Xftp的会话导入成文件会话()
    {
        using var scratch = new Scratch();
        string sftp = scratch.File("文件服务器.xfp");
        File.WriteAllText(sftp, "[Information]\r\nFormat=0\r\nMajorVersion=8\r\nMinorVersion=0\r\n[Connection]\r\nHost=files.example\r\nPort=22\r\nProtocol=1\r\nUserName=frank\r\nAuthMethod=0\r\nPassword="
            + NetsarangPasswordCodec.EncodeModern(Password, Sid, WindowsUser)
            + "\r\n[CONNECTION:FTP]\r\nInitRemoteDirectory=/srv\r\nInitLocalDirectory=C:\\down\r\n[WideInitialFolder]\r\nWideRemote=/共享 目录\r\nWideLocal=D:\\下载\r\n", Encoding.Unicode);
        string ftp = scratch.File("老站点.xfp");
        File.WriteAllText(ftp, "[Connection]\r\nHost=ftp.example\r\nPort=2121\r\nProtocol=0\r\nAnonymous=0\r\nUserName=anonymous\r\nAuthMethod=0\r\n", new UTF8Encoding(true));

        var importer = new NetsarangImporter(Options());
        SessionEntry s = importer.ImportFile(sftp, "", "Xftp/Sessions/文件服务器.xfp")!.Entry;
        SessionEntry f = importer.ImportFile(ftp, "", "Xftp/Sessions/老站点.xfp")!.Entry;

        Assert.Equal((SessionProtocol.Ssh, PreferredView.Files, "files.example", 22, "frank", "xftp-8"), (s.Protocol, s.OpenAs, s.Host, s.Port, s.UserName, s.SourceFormat));
        Assert.Equal(Password, new DpapiSecretProtector().Unprotect(s.Password));
        Assert.Equal(("/共享 目录", "D:\\下载"), (s.RemoteDirectory, s.LocalDirectory));
        Assert.Equal((SessionProtocol.Ftp, "ftp.example", 2121, "xftp-?"), (f.Protocol, f.Host, f.Port, f.SourceFormat));
    }

    [Fact]
    public void 按当前用户取设置()
    {
        var options = NetsarangImportOptions.ForCurrentUser(new DpapiSecretProtector());
        Assert.Equal(Sid, options.Sid);
        Assert.Equal(Environment.UserName, options.WindowsUserName);
        Assert.True(options.Protector.CanUnprotect(DpapiSecretProtector.SchemeName));
    }
}
