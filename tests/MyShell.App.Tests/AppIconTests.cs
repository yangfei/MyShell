using AwAUI.Graphics;
using AwAUI.Svg;
using MyShell.App.Shell;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>程序图标（嵌在程序里的图标文件）与会话类型的彩色图标：各协议都有图标、图标文件各尺寸齐全、挑尺寸的规则。</summary>
public sealed class AppIconTests
{
    [Fact]
    public void 程序图标文件嵌在程序里_各尺寸都能解码()
    {
        byte[]? data = AppIcons.Data;
        Assert.NotNull(data);
        Assert.Equal([16, 20, 24, 32, 40, 48, 64, 128, 256], AppIcons.Sizes(data!));
        foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 })
        {
            Bitmap? bitmap = AppIcons.Decode(size);
            Assert.NotNull(bitmap);
            Assert.Equal(size, bitmap!.Width);
            Assert.Equal(size, bitmap.Height);
        }
    }

    [Fact]
    public void 挑图标尺寸_优先正好的_其次不小于它的最小一项_都没有取最大()
    {
        byte[] data = AppIcons.Data!;
        Assert.Equal(40, AppIcons.PickSize(data, 40));      // 正好有这一项
        Assert.Equal(20, AppIcons.PickSize(data, 18));      // 18 没有：取不小于它的最小一项
        Assert.Equal(24, AppIcons.PickSize(data, 22));
        Assert.Equal(128, AppIcons.PickSize(data, 100));
        Assert.Equal(256, AppIcons.PickSize(data, 300));    // 都比它小：取最大的
        // 挑出来的那一项是图标文件里的一项：尺寸对得上
        Assert.InRange(AppIcons.PickIconBits(data, 32)!.Length, 16 + 32 * 32 * 4, int.MaxValue);
        // 不是图标文件（也不是光标文件）就挑不出来
        Assert.Equal(-1, AppIcons.PickSize([1, 2, 3], 16));
        Assert.Null(AppIcons.PickIconBits([1, 2, 3], 16));
        Assert.Empty(AppIcons.Sizes([0, 0, 2, 0, 1, 0]));
    }

    [Fact]
    public void 每种协议都有自己的彩色图标_每次取到的是同一份()
    {
        var seen = new Dictionary<SessionProtocol, SvgDocument>();
        foreach (SessionProtocol protocol in Enum.GetValues<SessionProtocol>())
        {
            SvgDocument icon = ProtocolIcons.For(protocol);
            Assert.NotNull(icon);
            Assert.Same(icon, ProtocolIcons.For(protocol));
            seen[protocol] = icon;
            // 会话条目走的是同一份
            Assert.Same(icon, ShellIcons.ForSession(new SessionEntry { Protocol = protocol }));
        }
        // 终端类的几种协议各有各的颜色，文件传输的几种也是，所以不是同一份
        Assert.NotSame(seen[SessionProtocol.Ssh], seen[SessionProtocol.Telnet]);
        Assert.NotSame(seen[SessionProtocol.Ssh], seen[SessionProtocol.Rlogin]);
        Assert.NotSame(seen[SessionProtocol.Ssh], seen[SessionProtocol.LocalShell]);
        Assert.NotSame(seen[SessionProtocol.Ftp], seen[SessionProtocol.Ftps]);
        Assert.NotSame(seen[SessionProtocol.Ftp], seen[SessionProtocol.Rdp]);
        // 文件传输标签用的是另一份（SFTP 的颜色），和 FTP、FTPS 都不同
        Assert.NotSame(ProtocolIcons.FileTransfer, seen[SessionProtocol.Ftp]);
        Assert.NotSame(ProtocolIcons.FileTransfer, seen[SessionProtocol.Ftps]);
        Assert.Same(ProtocolIcons.FileTransfer, ProtocolIcons.FileTransfer);
    }

    [Fact]
    public void 图标尺寸_按窗口的显示缩放换算()
    {
        // 没有窗口句柄时按 100% 算：标题栏小图标 16、任务栏大图标 32
        Assert.Equal(16, AppIcons.IconSize(IntPtr.Zero, small: true));
        Assert.Equal(32, AppIcons.IconSize(IntPtr.Zero, small: false));
    }
}
