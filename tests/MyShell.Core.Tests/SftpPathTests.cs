using MyShell.Core.Files;

namespace MyShell.Core.Tests;

/// <summary>远端（文件传输协议）路径规整：当前目录「.」、多余斜杠、相对级「..」、用户目录「~」、上级目录与拼接。</summary>
public sealed class SftpPathTests
{
    [Theory]
    [InlineData("", "/")]
    [InlineData("   ", "/")]
    [InlineData(".", "/")]
    [InlineData("/.", "/")]
    [InlineData("/", "/")]
    [InlineData("///", "/")]
    [InlineData("/a/./b/../c/", "/a/c")]
    [InlineData("a/b", "/a/b")]
    [InlineData("\\a\\b\\", "/a/b")]
    [InlineData("/../../x", "/x")]
    [InlineData("..", "/")]
    public void 规整成从根开始的路径(string input, string expected)
    {
        Assert.Equal(expected, SftpFileSystem.NormalizePath(input));
    }

    [Fact]
    public void 用户目录按工作目录展开()
    {
        Assert.Equal("/home/tester", SftpFileSystem.NormalizePath("~", "/home/tester"));
        Assert.Equal("/home/tester/docs", SftpFileSystem.NormalizePath("~/docs", "/home/tester"));
        // 工作目录本身带一个「.」也先规整
        Assert.Equal("/home/tester/docs", SftpFileSystem.NormalizePath("~/docs", "/home/tester/."));
        // 不知道工作目录时退回根目录
        Assert.Equal("/docs", SftpFileSystem.NormalizePath("~/docs"));
    }

    [Fact]
    public void 上级目录与拼接()
    {
        Assert.Null(SftpFileSystem.ParentPath("/"));
        Assert.Null(SftpFileSystem.ParentPath("/."));
        Assert.Equal("/", SftpFileSystem.ParentPath("/etc"));
        Assert.Equal("/etc", SftpFileSystem.ParentPath("/etc/conf.d/"));
        Assert.Equal("/home/tester", SftpFileSystem.ParentPath("~/docs", "/home/tester"));

        Assert.Equal("/file0.txt", SftpFileSystem.CombinePath("/", "file0.txt"));
        Assert.Equal("/etc/hosts", SftpFileSystem.CombinePath("/etc", "hosts"));
        Assert.Equal("/etc/hosts", SftpFileSystem.CombinePath("/etc/", "hosts"));
        Assert.Equal("/home/tester/notes.txt", SftpFileSystem.CombinePath("~", "notes.txt", "/home/tester"));
    }
}