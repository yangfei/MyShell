using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>地址栏的文字解析：各种写法都认得出，认不出的不能说认得。</summary>
public sealed class AddressTargetTests
{
    [Theory]
    [InlineData("example.com", "example.com", 22, null)]
    [InlineData("  192.168.1.10:2222  ", "192.168.1.10", 2222, null)]
    [InlineData("root@10.0.0.1:2200", "10.0.0.1", 2200, "root")]
    [InlineData("ssh://deploy@example.com", "example.com", 22, "deploy")]
    [InlineData("SFTP://user@host.example:2022/some/path", "host.example", 2022, "user")]
    [InlineData("[2001:db8::1]:22", "2001:db8::1", 22, null)]
    [InlineData("root@[2001:db8::1]", "2001:db8::1", 22, "root")]
    [InlineData("my_host-01", "my_host-01", 22, null)]
    public void 各种写法都认得出(string text, string host, int port, string? user)
    {
        Assert.True(AddressTarget.TryParse(text, out var target));
        Assert.Equal(new AddressTarget(host, port, user), target);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("host:0")]
    [InlineData("host:70000")]
    [InlineData("host:-22")]
    [InlineData("host:abc")]
    [InlineData(":22")]
    [InlineData("host name")]
    [InlineData("2001:db8::1:22")]     // 不带方括号的 IPv6 分不清哪个是端口
    [InlineData("[2001:db8::1")]       // 方括号没闭合
    [InlineData("[not-an-address]:22")]
    public void 认不出的就说认不出(string? text)
    {
        Assert.False(AddressTarget.TryParse(text, out _));
    }

    [Fact]
    public void 写成地址栏里的样子之后还能原样解析回来()
    {
        foreach (var target in new[]
        {
            new AddressTarget("example.com", 22, null),
            new AddressTarget("10.0.0.1", 2222, "root"),
            new AddressTarget("2001:db8::1", 22, null),
        })
        {
            Assert.True(AddressTarget.TryParse(target.ToString(), out var again));
            Assert.Equal(target, again);
        }
    }
}
