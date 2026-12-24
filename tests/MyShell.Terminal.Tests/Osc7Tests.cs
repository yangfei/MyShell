using System.Text;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Terminal.Tests;

/// <summary>OSC 7：终端里壳报告的当前目录（供「打开文件传输定位到终端当前目录」使用）。</summary>
public sealed class Osc7Tests
{
    static TerminalSession New() => new(new TerminalOptions { Cols = 80, Rows = 24, Scrollback = 100 });

    [Fact]
    public void OSC7报告当前目录_并通知界面()
    {
        var session = New();
        int changed = 0;
        session.Changed += _ => changed++;
        session.Feed(Encoding.UTF8.GetBytes("\x1b]7;file://localhost/srv/app\x07"));
        Assert.Equal("/srv/app", session.CurrentDirectory);
        Assert.True(changed > 0);

        // 路径里的空格和非 ASCII 字符按百分号编码
        session.Feed(Encoding.UTF8.GetBytes("\x1b]7;file://host/var/my%20docs/%E4%B8%AD%E6%96%87\x1b\\"));
        Assert.Equal("/var/my docs/中文", session.CurrentDirectory);

        // 太短的或者不以斜杠开头的忽略，保留上一次的目录
        session.Feed(Encoding.UTF8.GetBytes("\x1b]7;file://host\r\x07"));
        Assert.Equal("/var/my docs/中文", session.CurrentDirectory);
    }

    [Fact]
    public void 其它OSC不改变当前目录()
    {
        var session = New();
        session.Feed(Encoding.UTF8.GetBytes("\x1b]7;file://localhost/tmp\x07"));
        session.Feed(Encoding.UTF8.GetBytes("\x1b]2;title\x07"));
        Assert.Equal("/tmp", session.CurrentDirectory);
        Assert.Equal("title", session.Title);
    }
}
