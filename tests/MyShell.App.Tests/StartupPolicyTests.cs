using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>启动模式与单实例：正常启动走单实例；探针 / 自测 / 按键回放 / 基准和「新建窗口」不受单实例限制。</summary>
public sealed class StartupPolicyTests
{
    [Fact]
    public void 正常启动走单实例_自动运行模式不走单实例()
    {
        Assert.True(StartupPolicy.UsesSingleInstance([], null));
        Assert.True(StartupPolicy.UsesSingleInstance(["--port", "1234"], null));

        string[][] automation =
        [
            ["--uiprobe", "out"],
            ["--uiprobe", "out", "--port", "1234", "--password", "secret"],
            ["--keytest", "keys.txt"],
            ["--bench"],
            ["--bench", "--other"],
            ["--sshtest", "2222", "work"],
        ];
        foreach (string[] args in automation)
        {
            Assert.True(StartupPolicy.IsAutomationMode(args), string.Join(' ', args));
            Assert.False(StartupPolicy.UsesSingleInstance(args, null), string.Join(' ', args));
        }
        // --sshtest 参数不够不算自测（与 Main 的判断一致）
        Assert.False(StartupPolicy.IsAutomationMode(["--sshtest", "2222"]));
        Assert.True(StartupPolicy.UsesSingleInstance(["--sshtest", "2222"], null));
    }

    [Fact]
    public void 新建窗口显式允许第二个实例_环境变量为1时绕过单实例()
    {
        Assert.False(StartupPolicy.UsesSingleInstance([], "1"));
        Assert.True(StartupPolicy.UsesSingleInstance([], "0"));
        Assert.True(StartupPolicy.UsesSingleInstance([], null));

        var start = WorkspaceStore.BuildNewWindowStartInfo(@"C:\Program Files\dotnet\dotnet.exe", @"D:\project\MyShell\MyShell.dll");
        Assert.Equal("1", start.Environment[StartupPolicy.MultiInstanceEnvironmentVariable]);
        var direct = WorkspaceStore.BuildNewWindowStartInfo(@"D:\project\MyShell\MyShell.exe", @"D:\project\MyShell\MyShell.dll");
        Assert.Equal("1", direct.Environment[StartupPolicy.MultiInstanceEnvironmentVariable]);
    }
}