using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

/// <summary>远程桌面宿主程序（MyShell.RdpHost）的命令行参数解析、校验、启动参数构造与宿主程序定位。</summary>
public sealed class RdpHostArgumentsTests
{
    [Fact]
    public void 解析默认值与完整参数_支持等号写法()
    {
        Assert.True(RdpHostArguments.TryParse(["--server", "rdp.example.com"], out RdpHostOptions defaults, out string error));
        Assert.Equal("", error);
        Assert.Equal("rdp.example.com", defaults.Server);
        Assert.Equal(3389, defaults.Port);
        Assert.Equal("", defaults.UserName);
        Assert.Equal("", defaults.Password);
        Assert.Equal(1280, defaults.Width);
        Assert.Equal(800, defaults.Height);
        Assert.Equal(32, defaults.ColorDepth);
        Assert.Equal("远程桌面 - rdp.example.com", defaults.ResolvedTitle);
        Assert.Null(defaults.Validate());

        Assert.True(RdpHostArguments.TryParse(
        [
            "--server=10.0.0.5", "--port", "3390", "--user=alice", "--title", "生产桌面",
            "--width=1600", "--height", "900", "--password", "pw123",
        ], out RdpHostOptions options, out error));
        Assert.Equal("", error);
        Assert.Equal("10.0.0.5", options.Server);
        Assert.Equal(3390, options.Port);
        Assert.Equal("alice", options.UserName);
        Assert.Equal("生产桌面", options.Title);
        Assert.Equal("生产桌面", options.ResolvedTitle);
        Assert.Equal(1600, options.Width);
        Assert.Equal(900, options.Height);
        Assert.Equal("pw123", options.Password);
    }

    [Fact]
    public void 嵌入模式带上父窗口句柄与状态文件_默认是独立窗口()
    {
        Assert.Equal(0L, new RdpHostOptions { Server = "h" }.EmbedParent);
        Assert.False(new RdpHostOptions { Server = "h" }.IsEmbedded);
        Assert.Equal("", new RdpHostOptions { Server = "h" }.StatusFile);

        Assert.True(RdpHostArguments.TryParse(
            ["--server", "rdp.example.com", "--embed", "123456", "--status", @"C:\Temp\rdp.status", "--width=1400", "--height=875"],
            out RdpHostOptions options, out string error));
        Assert.Equal("", error);
        Assert.Equal(123456L, options.EmbedParent);
        Assert.True(options.IsEmbedded);
        Assert.Equal(@"C:\Temp\rdp.status", options.StatusFile);
        Assert.Equal(1400, options.Width);
        Assert.Null(options.Validate());

        // 句柄也接受 0x 开头的十六进制写法
        Assert.True(RdpHostArguments.TryParse(["--server", "h", "--embed=0x1E240"], out RdpHostOptions hex, out error));
        Assert.Equal(123456L, hex.EmbedParent);

        // 拼出来的启动参数带上这两项；不嵌入时不带
        IReadOnlyList<string> arguments = RdpHostArguments.BuildArguments(options);
        Assert.Contains(RdpHostArguments.EmbedOption, arguments);
        Assert.Equal("123456", arguments[Array.IndexOf(arguments.ToArray(), RdpHostArguments.EmbedOption) + 1]);
        Assert.Contains(RdpHostArguments.StatusOption, arguments);
        IReadOnlyList<string> standalone = RdpHostArguments.BuildArguments(new RdpHostOptions { Server = "h" });
        Assert.DoesNotContain(RdpHostArguments.EmbedOption, standalone);
        Assert.DoesNotContain(RdpHostArguments.StatusOption, standalone);

        // 句柄不是整数、是负数，或者状态文件路径里有控制字符：中文说明
        Assert.False(RdpHostArguments.TryParse(["--server", "h", "--embed", "abc"], out _, out string notNumber));
        Assert.Contains("父窗口句柄不是整数", notNumber);
        Assert.False(RdpHostArguments.TryParse(["--server", "h", "--embed", "-1"], out _, out string negative));
        Assert.Contains("父窗口句柄不能是负数", negative);
        var badStatus = new RdpHostOptions { Server = "h", StatusFile = "a\nb" };
        Assert.Contains("状态文件的路径", badStatus.Validate());
        Assert.Throws<ArgumentException>(() => RdpHostArguments.BuildArguments(badStatus));
    }

    [Fact]
    public void 密码优先取命令行_没有时取环境变量()
    {
        Assert.True(RdpHostArguments.TryParse(["--server", "h"], out RdpHostOptions fromEnv, out _, "环境变量里的密码"));
        Assert.Equal("环境变量里的密码", fromEnv.Password);

        Assert.True(RdpHostArguments.TryParse(["--server", "h", "--password", "命令行里的密码"], out RdpHostOptions fromArg, out _, "环境变量里的密码"));
        Assert.Equal("命令行里的密码", fromArg.Password);

        Assert.True(RdpHostArguments.TryParse(["--server", "h"], out RdpHostOptions none, out _, null));
        Assert.Equal("", none.Password);
    }

    [Fact]
    public void 参数不合法时返回中文错误_不抛异常()
    {
        (string[] Args, string Expect)[] cases =
        [
            ([], "缺少服务器地址"),
            (["--server", "  "], "缺少服务器地址"),
            (["--server", "a b"], "空白"),
            (["--server", "h", "--port", "0"], "端口"),
            (["--server", "h", "--port", "65536"], "端口"),
            (["--server", "h", "--port", "abc"], "不是整数"),
            (["--server", "h", "--width", "100"], "宽度"),
            (["--server", "h", "--height", "99999"], "高度"),
            (["--server", "h", "--unknown", "1"], "不认识的参数"),
            (["--server"], "缺少值"),
            (["--server", "h", "--width"], "缺少值"),
        ];
        foreach (var (args, expect) in cases)
        {
            Assert.False(RdpHostArguments.TryParse(args, out _, out string error), string.Join(' ', args));
            Assert.Contains(expect, error);
        }
        // Parse 出错时抛 ArgumentException
        var thrown = Assert.Throws<ArgumentException>(() => RdpHostArguments.Parse(["--server"]));
        Assert.Contains("缺少值", thrown.Message);
    }

    [Fact]
    public void 构造启动参数不放密码_密码放在环境变量里()
    {
        var options = new RdpHostOptions
        {
            Server = "rdp.example.com",
            Port = 13389,
            UserName = "alice",
            Password = "s3cret",
            Title = "会话 一",
            Width = 1920,
            Height = 1080,
        };

        IReadOnlyList<string> arguments = RdpHostArguments.BuildArguments(options);
        Assert.Equal(
            ["--server", "rdp.example.com", "--port", "13389", "--user", "alice", "--title", "会话 一", "--width", "1920", "--height", "1080"],
            arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains("s3cret", StringComparison.Ordinal));

        var start = RdpHostArguments.CreateStartInfo(options, @"C:\tools\MyShell.RdpHost.exe");
        Assert.Equal(@"C:\tools\MyShell.RdpHost.exe", start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal(arguments, start.ArgumentList);
        Assert.Equal("s3cret", start.Environment[RdpHostOptions.PasswordEnvironmentVariable]);

        // 没有密码时不带这个环境变量（即使父进程环境里有也要清掉）
        var noPassword = RdpHostArguments.CreateStartInfo(options with { Password = "" }, "host.exe");
        Assert.False(noPassword.Environment.ContainsKey(RdpHostOptions.PasswordEnvironmentVariable));

        // 参数不合法或者程序路径为空时抛异常
        Assert.Throws<ArgumentException>(() => RdpHostArguments.BuildArguments(new RdpHostOptions { Server = "" }));
        Assert.Throws<ArgumentException>(() => RdpHostArguments.CreateStartInfo(options, ""));
    }

    [Fact]
    public void 从会话条目生成参数_标题用会话名_端口不合法时用3389()
    {
        var entry = new SessionEntry
        {
            Name = "办公桌面",
            Protocol = SessionProtocol.Rdp,
            Host = " 10.1.1.1 ",
            Port = 3390,
            UserName = " bob ",
        };
        RdpHostOptions options = RdpSessionOptions.FromEntry(entry, "pw");
        Assert.Equal("10.1.1.1", options.Server);
        Assert.Equal(3390, options.Port);
        Assert.Equal("bob", options.UserName);
        Assert.Equal("办公桌面", options.Title);
        Assert.Equal("pw", options.Password);
        Assert.Null(options.Validate());

        entry.Port = 0;
        Assert.Equal(3389, RdpSessionOptions.FromEntry(entry).Port);

        var unnamed = new SessionEntry { Protocol = SessionProtocol.Rdp, Host = "10.2.2.2", Port = 3389 };
        var unnamedOptions = RdpSessionOptions.FromEntry(unnamed);
        Assert.Equal("10.2.2.2", unnamedOptions.Title);
        Assert.Equal("", unnamedOptions.Password);
    }

    [Fact]
    public void 查找宿主程序_同目录_子目录_开发布局与指定路径()
    {
        string root = Path.Combine(Path.GetTempPath(), "myshell-rdp-locate-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 同目录
            string same = Path.Combine(root, "same");
            Directory.CreateDirectory(same);
            string sameExe = Path.Combine(same, RdpHostLocator.ExecutableName);
            File.WriteAllText(sameExe, "");
            Assert.Equal(sameExe, RdpHostLocator.Find(same));

            // RdpHost 子目录
            string child = Path.Combine(root, "child");
            Directory.CreateDirectory(Path.Combine(child, "RdpHost"));
            string childExe = Path.Combine(child, "RdpHost", RdpHostLocator.ExecutableName);
            File.WriteAllText(childExe, "");
            Assert.Equal(childExe, RdpHostLocator.Find(child));

            // 指定路径优先
            string overrideExe = Path.Combine(root, "custom.exe");
            File.WriteAllText(overrideExe, "");
            Assert.Equal(Path.GetFullPath(overrideExe), RdpHostLocator.Find(same, overrideExe));

            // 开发构建布局：src\MyShell.App\bin\Debug\net11.0 → src\MyShell.RdpHost\bin\Debug\net11.0-windows
            string src = Path.Combine(root, "src");
            string appDir = Path.Combine(src, "MyShell.App", "bin", "Debug", "net11.0");
            Directory.CreateDirectory(appDir);
            string rdpDir = Path.Combine(src, "MyShell.RdpHost", "bin", "Debug", "net11.0-windows");
            Directory.CreateDirectory(rdpDir);
            string devExe = Path.Combine(rdpDir, RdpHostLocator.ExecutableName);
            File.WriteAllText(devExe, "");
            Assert.Equal(devExe, RdpHostLocator.Find(appDir));

            // 找不到就是空
            string empty = Path.Combine(root, "empty");
            Directory.CreateDirectory(empty);
            Assert.Null(RdpHostLocator.Find(empty));
            Assert.Null(RdpHostLocator.Find(Path.Combine(root, "does-not-exist")));
            Assert.Null(RdpHostLocator.Find(""));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}