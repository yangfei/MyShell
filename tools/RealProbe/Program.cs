using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;

namespace RealProbe;

/// <summary>
/// 对一台真实的 SSH 服务器做连接层联调：认证、终端命令往返、窗口缩放、大输出回滚、全屏程序（top / vim）、
/// 同一连接上的文件传输（SFTP）、本地端口转发。
/// <para>密码只从环境变量 MYSHELL_PROBE_PASSWORD 读：不写进命令行，也不打印到任何输出里。</para>
/// <para>只在服务器上自己的临时位置写文件，测完删掉；不往服务器上装东西，也不改服务器配置。</para>
/// </summary>
public static class Program
{
    static readonly List<(string Name, bool Passed, string Detail)> Results = [];
    static string _host = "", _user = "", _kind = "linux", _password = "";
    static int _port = 22;
    static bool _linux;

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        _host = Arg(args, "--host", "");
        _user = Arg(args, "--user", "");
        _port = int.TryParse(Arg(args, "--port", "22"), out int port) ? port : 22;
        _kind = Arg(args, "--kind", "linux");
        _linux = _kind == "linux";
        _password = Environment.GetEnvironmentVariable("MYSHELL_PROBE_PASSWORD") ?? "";
        bool skipVim = args.Contains("--no-vim");
        if (_host.Length == 0 || _user.Length == 0 || _password.Length == 0)
        {
            Console.WriteLine("用法：MYSHELL_PROBE_PASSWORD=... RealProbe --host 主机 --user 用户名 --kind linux|windows [--port 22] [--no-vim]");
            return 2;
        }

        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        Console.WriteLine($"目标 {_host}:{_port}（{_kind}）");
        string knownPath = Path.Combine(Path.GetTempPath(), $"myshell-realprobe-{id}.known_hosts");
        try { File.Delete(knownPath); } catch { }
        var store = new HostKeyStore(knownPath);
        HostKeyInfo? seenKey = null;
        store.UnknownKeyHandler = (key, _) => { seenKey = key; return Task.FromResult(true); };
        var prompter = new ProbePrompter(_password);
        var target = new SshTarget
        {
            Destination = new SshHost { Host = _host, Port = _port, UserName = _user, Credentials = new SshCredentials { Password = _password } },
            Timeout = TimeSpan.FromSeconds(20),
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        };

        SshConnection? connection;
        try
        {
            var watch = Stopwatch.StartNew();
            connection = await new SshConnector().ConnectAsync(target, store, prompter, CancellationToken.None);
            Step("密码认证连接", true, $"服务器 {connection.ServerVersion}，用时 {watch.ElapsedMilliseconds} 毫秒");
            Step("首次连接确认主机密钥并记进名单", seenKey is not null && store.IsKnown(_host, _port),
                seenKey is null ? "没有走到主机密钥确认" : $"{seenKey.Algorithm} {seenKey.FingerprintSha256[..Math.Min(20, seenKey.FingerprintSha256.Length)]}…");
            Step("认证一次通过（没有再向用户索要凭据）", prompter.PasswordRequests == 0 && prompter.QuestionRounds == 0,
                $"要密码 {prompter.PasswordRequests} 次，服务器提问 {prompter.QuestionRounds} 轮");
        }
        catch (Exception error)
        {
            Step("连接与认证", false, Describe(error));
            Print();
            return 1;
        }

        using (connection)
        {
            var session = new TerminalSession(new TerminalOptions { Cols = 100, Rows = 30, Scrollback = 5000 });
            var transport = SshTerminalTransport.Attach(connection, session, 100, 30, 800, 480, "xterm-256color");
            try
            {
                // 终端外壳
                string Screen() { lock (session.Sync) return session.Terminal.ExportText(false); }
                int Scrollback() { lock (session.Sync) return session.Terminal.Buffer.ScrollbackCount; }
                async Task<bool> WaitFor(string text, int milliseconds = 15000) => await WaitUntil(() => Screen().Contains(text, StringComparison.Ordinal), milliseconds);
                async Task Send(string line) { session.Send(line + "\r"); }

                await Task.Delay(1500);   // 等登录提示符、欢迎信息安定下来
                string marker = "MYSHELL_PROBE_" + id;

                // 1. 终端命令往返：命令行里 marker 出现一次，远端输出一次
                await Send($"echo {marker}");
                bool echoed = await WaitUntil(() => Occurrences(Screen(), marker) >= 2, 15000);
                Step("终端命令往返（输入送去远端、远端回显）", echoed, echoed ? $"屏幕里出现 {Occurrences(Screen(), marker)} 处「{marker}」" : "屏幕末尾：" + Tail(Screen()));

                // 2. 窗口缩放
                if (_linux)
                {
                    await Send("stty size");
                    bool first = await WaitFor("30 100", 10000);
                    session.Resize(120, 40, 960, 640);
                    await Task.Delay(500);
                    await Send("stty size");
                    bool second = await WaitUntil(() => Occurrences(Screen(), "40 120") >= 1, 10000);
                    Step("窗口缩放通知远端（stty size）", first && second,
                        first && second ? "初始 30 100 → 改成 120×40 后远端报告 40 120" : $"初始 {(first ? "对" : "没看到 30 100")}；缩放后 {(second ? "对" : "没看到 40 120")}；屏幕末尾：{Tail(Screen())}");
                }

                // 3. 大输出与回滚缓冲
                if (_linux)
                {
                    await Send("seq 1 3000");
                    bool big = await WaitFor("3000", 20000);
                    int lines = Scrollback();
                    Step("大输出与回滚缓冲（seq 1 3000）", big && lines > 100, $"看到 3000：{big}；回滚缓冲 {lines} 行");
                }
                else
                {
                    await Send(@"dir C:\Windows");
                    await Task.Delay(1500);
                    int lines = Scrollback();
                    Step("大输出与回滚缓冲（dir C:\\Windows）", lines > 20, $"回滚缓冲 {lines} 行");
                }

                // 4. 全屏程序
                if (_linux)
                {
                    string tools = "LC_ALL=C command -v top >/dev/null 2>&1; LC_ALL=C command -v vi >/dev/null 2>&1 || LC_ALL=C command -v vim >/dev/null 2>&1";
                    await Send($"if {tools}; then echo HAS_BOTH; else echo MISSING_one; fi");
                    bool both = await WaitFor("HAS_BOTH", 10000);
                    await WaitFor("MISSING_one", 200);
                    if (both)
                    {
                        await Send("LC_ALL=C top");
                        bool topUp = await WaitFor("load average", 15000);
                        if (topUp)
                        {
                            session.Send("q");
                            await Task.Delay(400);
                            await Send($"echo {marker}_AFTER_TOP");
                            bool backAfterTop = await WaitUntil(() => Occurrences(Screen(), marker + "_AFTER_TOP") >= 2, 10000);
                            Step("全屏程序 top：进入、显示、退出", backAfterTop, backAfterTop ? "看到 load average，按 q 退出后回到提示符" : "top 退出后没有回到提示符：" + Tail(Screen()));
                        }
                        else Step("全屏程序 top：进入、显示、退出", false, "没有看到 load average：" + Tail(Screen()));

                        if (!skipVim)
                        {
                            string remoteFile = $"/tmp/myshell_probe_{id}.txt";
                            string vimMarker = "MYSHELL_VIM_" + id;
                            await Send($"vi -u NONE -i NONE {remoteFile}");
                            await Task.Delay(1500);
                            session.Send("i" + vimMarker);
                            await Task.Delay(400);
                            session.Send("\x1b");
                            await Task.Delay(300);
                            await Send(":wq");
                            await Task.Delay(600);
                            await Send($"cat {remoteFile}; rm -f {remoteFile}");
                            // 命令行里没有这个字符串（文件名是另一个）：屏幕上出现它，只可能是 cat 把文件内容读出来了
                            bool saved = await WaitUntil(() => Occurrences(Screen(), vimMarker) >= 1, 10000);
                            Step("全屏程序 vim：输入文字、保存、退出", saved, saved ? "在 vim 里输入的文字写进了文件，退出后读了出来" : "屏幕末尾：" + Tail(Screen()));
                        }
                    }
                    else
                    {
                        Step("全屏程序 top / vim", false, "服务器上缺少 top 或 vi（未安装）");
                    }
                }

                // 5. 同一条连接上的文件传输
                try
                {
                    using var sftp = connection.OpenSftp();
                    var files = sftp.ListDirectory(".").Take(50).ToList();
                    byte[] payload = RandomNumberGenerator.GetBytes(64 * 1024);
                    string remote = $".myshell_probe_{id}.bin";
                    using (var upload = new MemoryStream(payload)) sftp.UploadFile(upload, remote, canOverride: true);
                    byte[] back;
                    using (var download = new MemoryStream())
                    {
                        sftp.DownloadFile(remote, download);
                        back = download.ToArray();
                    }
                    sftp.DeleteFile(remote);
                    bool same = back.AsSpan().SequenceEqual(payload);
                    Step("同一条连接上的文件传输（SFTP）：列目录、上传下载 64 KB、删除", same, $"列到 {files.Count} 项；上传 64 KB 后下载回来逐字节一致：{same}");
                }
                catch (Exception error)
                {
                    Step("同一条连接上的文件传输（SFTP）", false, Describe(error));
                }

                // 6. 本地端口转发：把本机端口经服务器转到服务器自己的 SSH 端口，读到版本串
                try
                {
                    var forward = connection.ForwardLocal("127.0.0.1", 0, "127.0.0.1", (uint)_port);
                    string banner;
                    using (var tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", (int)forward.BoundPort).WaitAsync(TimeSpan.FromSeconds(10));
                        var buffer = new byte[4];
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await tcp.GetStream().ReadExactlyAsync(buffer, cts.Token);
                        banner = Encoding.ASCII.GetString(buffer);
                    }
                    connection.StopForward(forward);
                    Step("本地端口转发（本机端口 → 服务器 127.0.0.1:" + _port + "，读到版本串）", banner == "SSH-", $"经转发读到以「{banner}」开头的版本串");
                }
                catch (Exception error)
                {
                    Step("本地端口转发", false, Describe(error));
                }

                // 7. 正常断开
                bool wasClosed = false;
                try
                {
                    transport.Dispose();
                    wasClosed = transport.IsClosed;
                }
                catch (Exception error) { Step("关闭终端外壳", false, Describe(error)); }
                if (wasClosed) Step("关闭终端外壳", true, "已关闭");
            }
            finally
            {
                try { transport.Dispose(); } catch { }
            }
        }

        try { File.Delete(knownPath); } catch { }
        Print();
        return Results.All(r => r.Passed) ? 0 : 1;
    }

    static void Step(string name, bool passed, string detail)
    {
        Results.Add((name, passed, detail));
        Console.WriteLine($"{(passed ? "通过" : "失败")}  {name}：{detail}");
    }

    static void Print()
    {
        int failed = Results.Count(r => !r.Passed);
        Console.WriteLine($"共 {Results.Count} 项，失败 {failed} 项");
    }

    static string Arg(string[] args, string name, string fallback)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }

    static string Describe(Exception error) => error switch
    {
        SshConnectException connect => $"{connect.Failure}：{connect.Message}",
        _ => error.GetType().Name + "：" + error.Message,
    };

    static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    static string Tail(string screen)
    {
        screen = screen.Replace("\r", "").Replace("\n", "⏎");
        return screen.Length <= 240 ? screen : "…" + screen[^240..];
    }

    static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            if (condition()) return true;
            await Task.Delay(30);
        }
        return condition();
    }

    /// <summary>自动回答认证提示：不索要新密码（保存的密码应该一次通过），服务器提问就按密码回答。</summary>
    sealed class ProbePrompter(string password) : IAuthenticationPrompter
    {
        public int PasswordRequests, QuestionRounds;

        public Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken)
        {
            PasswordRequests++;
            return Task.FromResult<string?>(null);
        }

        public Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken)
        {
            QuestionRounds++;
            return Task.FromResult<IReadOnlyList<string>?>(questions.Select(_ => password).ToList());
        }
    }
}