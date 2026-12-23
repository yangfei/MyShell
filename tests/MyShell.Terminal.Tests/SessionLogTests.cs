using System.Text;
using MyShell.TermCore;

namespace MyShell.Terminal.Tests;

/// <summary>会话日志：去掉控制序列、换行统一、跨块拼接、追加与覆盖、时间戳。</summary>
public sealed class SessionLogTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "myshell-log-" + Guid.NewGuid().ToString("N") + ".log");

    [Fact]
    public void 去掉终端控制序列_换行统一成回车换行()
    {
        string path = TempFile();
        try
        {
            using (var log = new SessionLog(path, append: false, includeTerminalCode: false, withTimestamps: false))
            {
                log.Write(Encoding.UTF8.GetBytes("\x1b[1;32mhello\x1b[0m\r\nworld\r\x1b]0;title\x07!"));
                log.Write(Encoding.UTF8.GetBytes("\nnext"));
            }
            // 单独的「回车」也算换行；OSC 标题（ESC ] … BEL）被去掉；光标控制等 CSI 序列被去掉
            Assert.Equal("hello\r\nworld\r\n!\r\nnext", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void 被拆开的多字节字符与转义序列能接上()
    {
        string path = TempFile();
        try
        {
            byte[] text = Encoding.UTF8.GetBytes("\x1b[31m中文\x1b[0m");
            using (var log = new SessionLog(path, append: false, includeTerminalCode: false, withTimestamps: false))
            {
                // 每次只送 2 个字节：汉字的 3 个字节、转义序列都被拆在两块里
                for (int i = 0; i < text.Length; i += 2) log.Write(text.AsSpan(i, Math.Min(2, text.Length - i)));
            }
            Assert.Equal("中文", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void 覆盖与追加_每行前面可以写时间()
    {
        string path = TempFile();
        try
        {
            using (var log = new SessionLog(path, append: false, includeTerminalCode: false, withTimestamps: true))
                log.Write(Encoding.UTF8.GetBytes("one\r\ntwo\r\n"));
            string[] lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Matches(@"^\[\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\] one$", lines[0]);
            Assert.Matches(@"^\[\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\] two$", lines[1]);

            using (var log = new SessionLog(path, append: true, includeTerminalCode: false, withTimestamps: false))
                log.Write(Encoding.UTF8.GetBytes("three"));
            Assert.EndsWith("three", File.ReadAllText(path));

            using (var log = new SessionLog(path, append: false, includeTerminalCode: false, withTimestamps: false))
                log.Write(Encoding.UTF8.GetBytes("new"));
            Assert.Equal("new", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void 包括终端代码时原样写()
    {
        string path = TempFile();
        try
        {
            using (var log = new SessionLog(path, append: false, includeTerminalCode: true, withTimestamps: false))
                log.Write(Encoding.UTF8.GetBytes("\x1b[31mred\x1b[0m\r\n"));
            Assert.Equal("\x1b[31mred\x1b[0m\r\n", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}