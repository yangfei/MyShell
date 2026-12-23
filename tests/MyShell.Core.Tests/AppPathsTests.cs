using MyShell.Core.Config;

namespace MyShell.Core.Tests;

/// <summary>程序数据目录：ZMODEM 下载目录在「文档\MyShell\Downloads」，并随其它目录一起自动创建。</summary>
public sealed class AppPathsTests
{
    [Fact]
    public void 下载目录默认在文档下的Downloads且自动创建()
    {
        string root = Path.Combine(Path.GetTempPath(), "myshell-paths-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(Path.Combine(root, "Documents"), Path.Combine(root, "LocalData"));
            Assert.Equal(Path.Combine(paths.Documents, "Downloads"), paths.Downloads);
            Assert.Equal(Path.Combine(paths.Documents, "Keys"), paths.Keys);
            paths.EnsureDirectories();
            Assert.True(Directory.Exists(paths.Downloads));
            Assert.True(Directory.Exists(paths.Logs));
            Assert.True(Directory.Exists(paths.Sessions));
            Assert.True(Directory.Exists(paths.Keys));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}