using MyShell.Core.Files;

namespace MyShell.Core.Tests;

/// <summary>POSIX 权限位与八进制文字、CHMOD 数字之间的换算。</summary>
public sealed class UnixModeTests
{
    static int Octal(string text) => Convert.ToInt32(text, 8);

    [Fact]
    public void 权限位显示成四位为主的八进制文字()
    {
        Assert.Equal("0000", UnixMode.Format(0));
        Assert.Equal("0644", UnixMode.Format(Octal("644")));
        Assert.Equal("0755", UnixMode.Format(Octal("755")));
        Assert.Equal("1777", UnixMode.Format(Octal("1777")));
        Assert.Equal("2755", UnixMode.Format(Octal("2755")));
    }

    [Fact]
    public void 解析八进制文字_接受前导零和0o_拒绝非法输入()
    {
        Assert.True(UnixMode.TryParse("0755", out int first));
        Assert.Equal(Octal("755"), first);
        Assert.True(UnixMode.TryParse("755", out int second));
        Assert.Equal(Octal("755"), second);
        Assert.True(UnixMode.TryParse("0o644", out int third));
        Assert.Equal(Octal("644"), third);
        Assert.True(UnixMode.TryParse(" 1777 ", out int fourth));
        Assert.Equal(Octal("1777"), fourth);

        Assert.False(UnixMode.TryParse("", out _));
        Assert.False(UnixMode.TryParse("888", out _));
        Assert.False(UnixMode.TryParse("77777", out _));
        Assert.False(UnixMode.TryParse("abc", out _));
        Assert.False(UnixMode.TryParse("-1", out _));
    }

    [Fact]
    public void CHMOD数字与权限位互转()
    {
        Assert.Equal(755, UnixMode.ToChmodDigits(Octal("755")));
        Assert.Equal(644, UnixMode.ToChmodDigits(Octal("644")));
        Assert.Equal(4755, UnixMode.ToChmodDigits(Octal("4755")));
        Assert.Equal(Octal("755"), UnixMode.FromChmodDigits(755));
        Assert.Equal(Octal("4755"), UnixMode.FromChmodDigits(4755));
        Assert.Equal(0, UnixMode.FromChmodDigits(0));
    }
}