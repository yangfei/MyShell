using MyShell.Core.Config;
using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

/// <summary>日志文件路径模板的展开与默认位置。</summary>
public sealed class LogPathsTests
{
    [Fact]
    public void 模板里的变量按会话与时间展开()
    {
        var entry = new SessionEntry { Name = "生产/数据库", Host = "10.0.0.1", UserName = "root" };
        var now = new DateTime(2026, 12, 23, 9, 5, 7);

        Assert.Equal("logs/生产_数据库/10.0.0.1_root_2026-12-23_090507.log",
            LogPaths.Expand("logs/{name}/{host}_{user}_{date:yyyy-MM-dd}_{time:HHmmss}.log", entry, now).Replace('\\', '/'));
        Assert.Equal("", LogPaths.Expand("", entry, now));
        Assert.Equal("没有变量的路径", LogPaths.Expand("没有变量的路径", entry, now));
        Assert.Equal("名字{", LogPaths.Expand("名字{", entry, now));   // 不完整的花括号原样留着
    }

    [Fact]
    public void 模板为空时用会话名和日期_相对路径放在日志文件夹里()
    {
        var paths = new AppPaths(@"C:\Users\me\Documents\MyShell", @"C:\Users\me\AppData\Local\MyShell");
        var entry = new SessionEntry { Name = "web 1" };
        var now = new DateTime(2026, 12, 23);

        Assert.Equal(@"C:\Users\me\Documents\MyShell\Logs\web 1_2026-12-23.log", LogPaths.Resolve("", entry, paths, now));
        Assert.Equal(@"C:\Users\me\Documents\MyShell\Logs\daily\web 1.log", LogPaths.Resolve(@"daily\{name}.log", entry, paths, now));
        Assert.Equal(@"D:\logs\x.log", LogPaths.Resolve(@"D:\logs\x.log", entry, paths, now));
    }
}