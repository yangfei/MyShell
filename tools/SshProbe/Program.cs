using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

// 用法: dotnet SshProbe.dll 端口 步骤        跑连接步骤
//       dotnet SshProbe.dll import 会话目录  对「Xshell / Xftp 会话目录的副本」跑一遍导入
//   shell   连接 → 开外壳 → 写一行 → 读 1 秒
//   resize  连接 → 开外壳 → 改窗口大小（两种方式）→ 前后各问一次大小
//   exec    连接 → 执行一条命令 → 读输出
//   import  只打印统计与有/无，不显示名称、主机、用户名与任何密码
Console.OutputEncoding = Encoding.UTF8;
if (args.Length > 1 && args[0] == "import") { ImportProbe.Run(args[1]); return; }
int port = int.Parse(args[0]);
string step = args.Length > 1 ? args[1] : "shell";
var info = new ConnectionInfo("127.0.0.1", port, "tester", new PasswordAuthenticationMethod("tester", "secret"));
using var client = new SshClient(info);
client.ErrorOccurred += (_, e) => Console.WriteLine("[库] 连接出错：" + e.Exception);
var watch = Stopwatch.StartNew();
client.Connect();
Console.WriteLine($"连接完成 {watch.ElapsedMilliseconds} 毫秒，已连接={client.IsConnected}");

if (step == "resize")
{
    using var shell = client.CreateShellStream("xterm-256color", 100, 30, 800, 480, 8192);
    string Talk(string command)
    {
        shell.Write(Encoding.UTF8.GetBytes(command + "\r"));
        shell.Flush();
        Thread.Sleep(300);
        var buffer = new byte[65536];
        var text = new StringBuilder();
        while (shell.DataAvailable)
        {
            int got = shell.Read(buffer, 0, buffer.Length);
            if (got <= 0) break;
            text.Append(Encoding.UTF8.GetString(buffer, 0, got));
        }
        return text.ToString().Replace("\r\n", "⏎").Replace("\x1b", "^[");
    }
    Console.WriteLine("初始：" + Talk("stty size"));
    shell.ChangeWindowSize(160, 50, 1280, 800);
    Console.WriteLine("改窗口大小（不刷新）：" + Talk("stty size"));
    shell.ChangeWindowSize(120, 40, 960, 640);
    shell.Flush();
    Console.WriteLine("改窗口大小（之后刷新）：" + Talk("stty size"));
}
else if (step == "shell")
{
    using var shell = client.CreateShellStream("xterm-256color", 100, 30, 800, 480, 8192);
    var received = new StringBuilder();
    shell.DataReceived += (_, e) => { lock (received) received.Append(Encoding.UTF8.GetString(e.Data)); Console.WriteLine($"[库] 收到 {e.Data.Length} 字节，累计 {received.Length}"); };
    shell.Closed += (_, _) => Console.WriteLine("[库] 外壳关闭");
    shell.ErrorOccurred += (_, e) => Console.WriteLine("[库] 外壳出错：" + e.Exception);
    Thread.Sleep(300);
    Console.WriteLine($"可写={shell.CanWrite} 通道打开={shell.CanRead}");
    foreach (string how in new[] { "数组", "数组+刷新", "跨度", "异步", "异步+刷新" })
    {
        byte[] line = Encoding.UTF8.GetBytes($"echo via-{how}\r");
        watch.Restart();
        try
        {
            if (how.StartsWith("数组")) shell.Write(line, 0, line.Length);
            else if (how == "跨度") shell.Write(line.AsSpan());
            else await shell.WriteAsync(line);
            Console.WriteLine($"写入（{how}）{line.Length} 字节，耗时 {watch.ElapsedMilliseconds} 毫秒");
            if (how.EndsWith("刷新")) { shell.Flush(); Console.WriteLine("  已刷新"); }
        }
        catch (Exception error)
        {
            Console.WriteLine($"写入（{how}）出错：{error.GetType().Name}：{error.Message}");
        }
        Thread.Sleep(700);
    }
    lock (received) Console.WriteLine("收到的内容：" + Regex.Replace(received.ToString(), "\r\n", "⏎").Replace("\x1b", "^["));
    // 不靠事件，把缓冲里的也读出来
    var rest = new byte[65536];
    int got;
    while (shell.DataAvailable && (got = shell.Read(rest, 0, rest.Length)) > 0)
        Console.WriteLine("缓冲里读出：" + Encoding.UTF8.GetString(rest, 0, got).Replace("\r\n", "⏎").Replace("\x1b", "^["));
}
else
{
    using var command = client.RunCommand("echo via-exec");
    Console.WriteLine($"命令退出码 {command.ExitStatus}，输出：{command.Result.Replace("\r\n", "⏎")}，错误：{command.Error}");
}
client.Disconnect();
Console.WriteLine("完成");
