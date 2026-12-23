using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Encodings.Web;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Core.Testing;

/// <summary>
/// 实验 3：对着一台测试服务端把连接层的各个环节跑一遍（认证方式、同一条连接上的终端与文件传输、跳板、重连、字节完整性、主机密钥）。
/// 每个环节独立记录通过与否与说明，不因为一个环节失败就不跑后面的。
/// </summary>
public static class SshSelfTest
{
    public sealed record Scenario(string Name, bool Passed, string Detail);

    /// <summary>记下被问到的问题，按配置自动回答；没配置的回答就放弃。</summary>
    sealed class RecordingPrompter : IAuthenticationPrompter
    {
        public string? Password;
        public string? Code;

        /// <summary>为真时在问题面前放弃（相当于用户点了取消）。</summary>
        public bool GiveUp;
        public int PasswordRequests;
        public int QuestionRounds;
        public string LastInstruction = "";
        public List<string> LastQuestions = new();

        public Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken)
        {
            QuestionRounds++;
            LastInstruction = instruction;
            LastQuestions = questions.Select(q => q.Prompt).ToList();
            if (GiveUp) return Task.FromResult<IReadOnlyList<string>?>(null);
            // 每个问题按文字回答：像密码的给密码，其余给验证码
            var answers = questions.Select(q => (q.Prompt.Contains("Code", StringComparison.OrdinalIgnoreCase) ? Code : Password) ?? "").ToList();
            return Task.FromResult<IReadOnlyList<string>?>(answers);
        }

        public Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken)
        {
            PasswordRequests++;
            return Task.FromResult(Password);
        }
    }

    /// <summary>全部接受的主机密钥核对器（测试服务端的密钥每次都是临时生成的）。</summary>
    sealed class AcceptingVerifier : IHostKeyVerifier
    {
        public Task<bool> VerifyAsync(HostKeyInfo key, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    const string Loopback = "127.0.0.1", User = "tester", Password = "secret", InteractiveUser = "interactive", Code = "424242";
    static readonly byte[] RawMagic = "MYSHRAW"u8.ToArray();

    /// <summary>
    /// 跑一遍。<paramref name="port"/> 是测试服务端的端口，<paramref name="workDir"/> 用来放测试私钥与名单文件
    /// （里面应有 <c>id_ed25519_test</c> 与口令为 keypass 的 <c>id_ed25519_locked_test</c>）。
    /// <paramref name="only"/> 非空时只跑名字包含这段文字的环节。
    /// </summary>
    public static async Task<List<Scenario>> RunAsync(int port, string workDir, string? only = null, CancellationToken cancellationToken = default)
    {
        var results = new List<Scenario>();
        var verifier = new AcceptingVerifier();
        var connector = new SshConnector();

        SshHost Host(string user, SshCredentials credentials) => new() { Host = Loopback, Port = port, UserName = user, Credentials = credentials };
        SshTarget Target(params SshHost[] jumps) => new() { Destination = Host(User, new SshCredentials { Password = Password }), JumpHosts = jumps };

        async Task Run(string name, Func<Task<string>> body)
        {
            if (only is { } filter && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) return;
            var watch = Stopwatch.StartNew();
            try
            {
                string detail = await body();
                results.Add(new Scenario(name, true, $"{detail}（{watch.ElapsedMilliseconds} 毫秒）"));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                results.Add(new Scenario(name, false, error.GetType().Name + "：" + error.Message));
            }
        }

        // 连接、打开外壳、等到提示符
        async Task<Shell> OpenAsync(SshTarget target, IAuthenticationPrompter prompter)
        {
            var connection = await connector.ConnectAsync(target, verifier, prompter, cancellationToken);
            var shell = new Shell(connection);
            shell.Reattach(100, 30);
            await shell.WaitForAsync("test$", TimeSpan.FromSeconds(10));
            return shell;
        }

        async Task ExpectFailureAsync(SshTarget target, IAuthenticationPrompter prompter, SshConnectFailure expected, IHostKeyVerifier? keyVerifier = null)
        {
            try
            {
                using var connection = await connector.ConnectAsync(target, keyVerifier ?? verifier, prompter, cancellationToken);
            }
            catch (SshConnectException error) when (error.Failure == expected)
            {
                return;
            }
            throw new InvalidOperationException("应当报告「" + expected + "」，却连上了");
        }

        // ---------------------------------------------------------------- 认证

        await Run("密码认证：密码错误后向用户要密码", async () =>
        {
            var prompter = new RecordingPrompter { Password = Password };
            var wrong = new SshTarget { Destination = Host(User, new SshCredentials { Password = "wrong" }) };
            await using var shell = await OpenAsync(wrong, prompter);
            shell.Run("echo mark:password-retry");
            await shell.WaitForAsync("mark:password-retry", TimeSpan.FromSeconds(5));
            if (!shell.Screen.Contains("user=" + User, StringComparison.Ordinal)) throw new InvalidOperationException("没有看到登录成功的横幅");
            return prompter.PasswordRequests == 1 ? "第一次被拒，问了一次密码后通过" : $"被要求输入密码 {prompter.PasswordRequests} 次";
        });

        await Run("密码认证：用户放弃", async () =>
        {
            var wrong = new SshTarget { Destination = Host(User, new SshCredentials { Password = "wrong" }) };
            await ExpectFailureAsync(wrong, new RecordingPrompter { Password = null }, SshConnectFailure.AuthenticationFailed);
            return "密码错误且用户放弃：报告认证失败";
        });

        string plainKey = Path.Combine(workDir, "id_ed25519_test");
        string lockedKey = Path.Combine(workDir, "id_ed25519_locked_test");
        if (File.Exists(plainKey) && File.Exists(lockedKey))
        {
            await Run("公钥认证：私钥没有口令", async () =>
            {
                await using var shell = await OpenAsync(new SshTarget { Destination = Host(User, new SshCredentials { PrivateKeyPath = plainKey }) }, SilentPrompter.Instance);
                return "只用私钥登录成功";
            });

            await Run("公钥认证：私钥有口令", async () =>
            {
                await using var shell = await OpenAsync(new SshTarget { Destination = Host(User, new SshCredentials { PrivateKeyPath = lockedKey, KeyPassphrase = "keypass" }) }, SilentPrompter.Instance);
                return "带口令的私钥登录成功";
            });

            await Run("公钥认证：私钥口令错误、用户放弃", async () =>
            {
                await ExpectFailureAsync(new SshTarget { Destination = Host(User, new SshCredentials { PrivateKeyPath = lockedKey, KeyPassphrase = "nope" }) },
                    SilentPrompter.Instance, SshConnectFailure.AuthenticationFailed);
                return "口令不对：向用户要口令，用户放弃后报告认证失败";
            });

            await Run("公钥认证：没有给口令时向用户要", async () =>
            {
                var prompter = new RecordingPrompter { Password = "keypass" };
                await using var shell = await OpenAsync(new SshTarget { Destination = Host(User, new SshCredentials { PrivateKeyPath = lockedKey }) }, prompter);
                return prompter.PasswordRequests == 1 ? "要了一次口令后登录成功" : $"被要求输入口令 {prompter.PasswordRequests} 次";
            });
        }

        await Run("键盘交互认证：双因素", async () =>
        {
            var prompter = new RecordingPrompter { Password = Password, Code = Code };
            await using var shell = await OpenAsync(new SshTarget { Destination = Host(InteractiveUser, new SshCredentials { KeyboardInteractiveOnly = true }) }, prompter);
            if (prompter.QuestionRounds == 0) throw new InvalidOperationException("没有被问到问题");
            return $"问了 {prompter.LastQuestions.Count} 个问题（{prompter.LastInstruction}；{string.Join(" / ", prompter.LastQuestions)}），回答后通过";
        });

        await Run("键盘交互认证：验证码错误后被拒", async () =>
        {
            var prompter = new RecordingPrompter { Password = Password, Code = "000000" };
            await ExpectFailureAsync(new SshTarget { Destination = Host(InteractiveUser, new SshCredentials { KeyboardInteractiveOnly = true }) },
                prompter, SshConnectFailure.AuthenticationFailed);
            if (prompter.PasswordRequests != 0) throw new InvalidOperationException("验证码错误时不应另外索要密码，实际索要了 " + prompter.PasswordRequests + " 次");
            return $"验证码连续答错 {prompter.QuestionRounds} 次后报告认证失败，期间没有另外索要密码";
        });

        await Run("键盘交互认证：用户取消", async () =>
        {
            var prompter = new RecordingPrompter { GiveUp = true };
            await ExpectFailureAsync(new SshTarget { Destination = Host(InteractiveUser, new SshCredentials { KeyboardInteractiveOnly = true }) },
                prompter, SshConnectFailure.AuthenticationFailed);
            return prompter.QuestionRounds == 1 ? "问了一次，用户取消后立即报告认证失败" : $"用户取消后仍被问了 {prompter.QuestionRounds} 次";
        });

        // ---------------------------------------------------------------- 同一条连接上的终端与文件传输

        await Run("同一条连接：终端与文件传输并行", async () =>
        {
            await using var shell = await OpenAsync(Target(), SilentPrompter.Instance);
            shell.Run("echo mark:shared-connection");
            await shell.WaitForAsync("mark:shared-connection", TimeSpan.FromSeconds(5));
            // 终端里让服务端连续吐一段数据；同时经同一条连接做文件传输
            long before = shell.Transport.BytesReceived;
            shell.Run("flood 300000");
            var sftp = shell.Connection.OpenSftp();
            string listing = string.Join(", ", sftp.ListDirectory(sftp.WorkingDirectory).Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).Take(8));
            string remote = "selftest-" + Guid.NewGuid().ToString("N") + ".bin";
            var payload = RandomNumberGenerator.GetBytes(1024 * 1024);
            using (var upload = new MemoryStream(payload, writable: false))
                await sftp.UploadFileAsync(upload, remote, cancellationToken);
            using var download = new MemoryStream();
            await sftp.DownloadFileAsync(remote, download, cancellationToken);
            sftp.DeleteFile(remote);
            await shell.WaitForBytesAsync(before + 300_000, TimeSpan.FromSeconds(15));
            if (!download.ToArray().AsSpan().SequenceEqual(payload)) throw new InvalidOperationException("下载回来的内容与上传的不一样");
            if (SharedSftp.LastError is { } why) throw new InvalidOperationException("文件传输没能共用终端的连接：" + why);
            // 关掉文件传输通道之后，终端必须还在
            sftp.Dispose();
            shell.Run("echo still-alive");
            await shell.WaitForAsync("still-alive", TimeSpan.FromSeconds(5));
            return $"上传下载 1 MB 内容一致，与终端共用同一条连接；期间终端收到 {shell.Transport.BytesReceived - before:N0} 字节；列目录：{listing}；关掉文件传输后终端照常可用";
        });

        await Run("共用不了时退回另开连接", async () =>
        {
            SharedSftp.Disabled = true;
            try
            {
                await using var shell = await OpenAsync(Target(), SilentPrompter.Instance);
                shell.Run("echo mark:separate-connection");
                await shell.WaitForAsync("mark:separate-connection", TimeSpan.FromSeconds(5));
                var sftp = shell.Connection.OpenSftp();
                int entries;
                try { entries = sftp.ListDirectory(sftp.WorkingDirectory).Count(); }
                finally { sftp.Dispose(); }
                shell.Run("echo still-alive");
                await shell.WaitForAsync("still-alive", TimeSpan.FromSeconds(5));
                return $"文件传输另开了一条连接（凭据已在连接信息里，没有再问用户），列到 {entries} 项；终端照常可用";
            }
            finally { SharedSftp.Disabled = false; }
        });

        // ---------------------------------------------------------------- 跳板

        await Run("两级跳板", async () =>
        {
            var password = new SshCredentials { Password = Password };
            await using var shell = await OpenAsync(Target(Host("jump1", password), Host("jump2", password)), SilentPrompter.Instance);
            if (!shell.Screen.Contains("user=" + User, StringComparison.Ordinal)) throw new InvalidOperationException("终点登录的不是 " + User);
            shell.Run("stty size");
            await shell.WaitForAsync("30 100", TimeSpan.FromSeconds(5));
            // 文件传输也应当直接用终点上的这条连接：不再经过跳板链，也不再多认证三次
            using var sftp = shell.Connection.OpenSftp();
            int entries = sftp.ListDirectory(sftp.WorkingDirectory).Count();
            return $"依次经 jump1、jump2 到达 tester，终点外壳可用（100×30）；文件传输共用终点连接，列到 {entries} 项";
        });

        // ---------------------------------------------------------------- 窗口缩放

        await Run("窗口缩放通知远端", async () =>
        {
            await using var shell = await OpenAsync(Target(), SilentPrompter.Instance);
            shell.Session.Resize(160, 50, 1280, 800);
            await Task.Delay(200, cancellationToken);
            shell.Run("stty size");
            await shell.WaitForAsync("50 160", TimeSpan.FromSeconds(5));
            return "初始 100×30，改成 160×50 后远端报告 50 160";
        });

        // ---------------------------------------------------------------- 字节完整性（rz/sz 这类二进制传输靠它）

        await Run("原始字节往返不丢不乱（256 KB）", async () =>
        {
            await using var shell = await OpenAsync(Target(), SilentPrompter.Instance);
            var payload = new byte[RawMagic.Length + 256 * 1024];
            RawMagic.CopyTo(payload, 0);
            for (int i = RawMagic.Length; i < payload.Length; i++) payload[i] = (byte)i;   // 256 种字节值循环
            byte[] got = await shell.RawEchoAsync(payload, TimeSpan.FromSeconds(20));
            if (!got.AsSpan().SequenceEqual(payload))
            {
                int at = 0;
                while (at < got.Length && got[at] == payload[at]) at++;
                throw new InvalidOperationException($"收到的内容从第 {at} 字节起与发送的不同（收到 {got.Length:N0} 字节）");
            }
            return $"{payload.Length / 1024:N0} KB、全部 256 种字节值循环，原样返回";
        });

        // ---------------------------------------------------------------- 吞吐

        await Run("吞吐：接收 4 MB", async () =>
        {
            await using var shell = await OpenAsync(Target(), SilentPrompter.Instance);
            long before = shell.Transport.BytesReceived;
            var stopwatch = Stopwatch.StartNew();
            shell.Run("flood 4194304");
            await shell.WaitForBytesAsync(before + 4_190_000, TimeSpan.FromSeconds(60));
            stopwatch.Stop();
            double megabytes = (shell.Transport.BytesReceived - before) / 1024.0 / 1024.0;
            return $"{megabytes:F1} MB 用了 {stopwatch.Elapsed.TotalSeconds:F2} 秒，{megabytes / stopwatch.Elapsed.TotalSeconds:F1} MB/秒";
        });

        // ---------------------------------------------------------------- 断线重连

        await Run("断线后自动重连", async () =>
        {
            var shell = await OpenAsync(Target(), SilentPrompter.Instance);
            await using (shell)
            {
                int closed = 0;
                string? reason = null;
                shell.Transport.Closed += (_, why) => { reason = why; Interlocked.Increment(ref closed); };
                var watch = Stopwatch.StartNew();
                shell.Run("drop");
                while (Volatile.Read(ref closed) == 0 && watch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(20, cancellationToken);
                watch.Stop();
                if (closed == 0) throw new InvalidOperationException("连接被掐断后没有收到断开通知");
                // 按重连节奏等一等，再重新连接并把外壳接回同一个会话（屏幕内容得以保留）
                var policy = new RetryPolicy(maxAttempts: 5, initialDelay: TimeSpan.FromMilliseconds(100), maxDelay: TimeSpan.FromSeconds(2));
                await Task.Delay(policy.Delay(0), cancellationToken);
                var connection = await connector.ConnectAsync(Target(), verifier, SilentPrompter.Instance, cancellationToken);
                shell.Reuse(connection, 100, 30);
                string tag = "reconnected-" + Guid.NewGuid().ToString("N")[..8];
                shell.Run("echo " + tag);
                await shell.WaitForAsync(tag, TimeSpan.FromSeconds(5));
                if (!shell.Screen.Contains("dropping connection", StringComparison.Ordinal)) throw new InvalidOperationException("重连后旧屏幕内容丢了");
                return $"断开原因「{reason}」，{watch.ElapsedMilliseconds} 毫秒后发现；重新连上并接回原会话，旧屏幕内容保留";
            }
        });

        // ---------------------------------------------------------------- 会话条目 → 终端连接运行时（界面层用的就是它）

        var protector = new DpapiSecretProtector();
        var entries = new Dictionary<string, SessionEntry>(StringComparer.Ordinal);
        SessionEntry Make(string name, string user, string password, params SessionEntry[] jumps)
        {
            var entry = new SessionEntry
            {
                Name = name, Host = Loopback, Port = port, UserName = user, Password = protector.Protect(password),
                JumpSessionIds = [.. jumps.Select(j => j.Id)], ConnectTimeoutSeconds = 10, ReconnectIntervalSeconds = 1,
            };
            entries[entry.Id] = entry;
            return entry;
        }
        SessionEntry? Resolve(string id) => entries.TryGetValue(id, out var found) ? found : null;

        async Task<TerminalConnection> OpenConnectionAsync(SessionEntry entry)
        {
            var connection = new TerminalConnection(entry, Resolve, protector, verifier, SilentPrompter.Instance);
            ConnectionState state = await connection.ConnectAsync(100, 30);
            if (state != ConnectionState.Connected) { connection.Dispose(); throw new InvalidOperationException($"没连上：{state}，{connection.Message}"); }
            return connection;
        }

        static async Task WaitForStateAsync(TerminalConnection connection, ConnectionState state, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (connection.State != state && watch.Elapsed < timeout) await Task.Delay(20);
            if (connection.State != state) throw new TimeoutException($"等待「{state}」超时，现在是「{connection.State}」：{connection.Message}");
        }

        static async Task WaitForTextAsync(TerminalConnection connection, string text, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (connection.Session.ScreenText.Contains(text, StringComparison.Ordinal)) return;
                await Task.Delay(20);
            }
            throw new TimeoutException($"等待「{text}」超时");
        }

        await Run("会话条目：连上、能收能发", async () =>
        {
            using var connection = await OpenConnectionAsync(Make("条目", User, Password));
            connection.Session.Send("echo from-entry\r");
            await WaitForTextAsync(connection, "from-entry", TimeSpan.FromSeconds(5));
            if (connection.Connection is not { IsConnected: true }) throw new InvalidOperationException("连上之后没有可用的连接对象");
            return $"状态「{connection.State}」，服务器版本 {connection.Message}";
        });

        await Run("会话条目：断了自动重连、屏幕保留", async () =>
        {
            using var connection = await OpenConnectionAsync(Make("条目-重连", User, Password));
            connection.Session.Send("echo before-drop\r");
            await WaitForTextAsync(connection, "before-drop", TimeSpan.FromSeconds(5));
            var states = new List<ConnectionState>();
            connection.Changed += c => { lock (states) states.Add(c.State); };
            connection.Session.Send("drop\r");
            var watch = Stopwatch.StartNew();
            bool recovered = false;
            while (watch.Elapsed < TimeSpan.FromSeconds(15) && !recovered)
            {
                await Task.Delay(20);
                lock (states)
                {
                    int reconnecting = states.IndexOf(ConnectionState.Reconnecting);
                    recovered = reconnecting >= 0 && states.IndexOf(ConnectionState.Connected, reconnecting + 1) >= 0;
                }
            }
            if (!recovered) throw new TimeoutException($"没有看到「重连中 → 已连接」：{string.Join(" → ", states)}");
            connection.Session.Send("echo after-reconnect\r");
            await WaitForTextAsync(connection, "after-reconnect", TimeSpan.FromSeconds(5));
            if (!connection.Session.ScreenText.Contains("before-drop", StringComparison.Ordinal)) throw new InvalidOperationException("重连后旧屏幕内容丢了");
            return "重连中 → 已连接；断开前后的内容都还在屏幕上";
        });

        await Run("会话条目：关掉自动重连就停在断开", async () =>
        {
            var entry = Make("条目-不重连", User, Password);
            entry.AutoReconnect = false;
            using var connection = await OpenConnectionAsync(entry);
            connection.Session.Send("drop\r");
            await WaitForStateAsync(connection, ConnectionState.Disconnected, TimeSpan.FromSeconds(10));
            return $"停在「{connection.State}」：{connection.Message}";
        });

        await Run("会话条目：密码错又没人回答：报告登录失败", async () =>
        {
            using var connection = new TerminalConnection(Make("条目-密码错", User, "wrong"), Resolve, protector, verifier, SilentPrompter.Instance);
            ConnectionState state = await connection.ConnectAsync(100, 30);
            if (state != ConnectionState.Failed || connection.Message?.Contains("登录失败", StringComparison.Ordinal) != true)
                throw new InvalidOperationException($"状态「{state}」：{connection.Message}");
            return connection.Message!;
        });

        await Run("会话条目：跳板机按编号引用别的会话", async () =>
        {
            var jump1 = Make("跳板一", "jump1", Password);
            var jump2 = Make("跳板二", "jump2", Password);
            using var connection = await OpenConnectionAsync(Make("终点", User, Password, jump1, jump2));
            if (!connection.Session.ScreenText.Contains("user=" + User, StringComparison.Ordinal)) throw new InvalidOperationException("终点登录的不是 " + User);
            return "经两个被引用的会话到达终点";
        });

        await Run("会话条目：跳板机设置成循环就报错", async () =>
        {
            var a = Make("甲", User, Password);
            var b = Make("乙", User, Password);
            a.JumpSessionIds.Add(b.Id);
            b.JumpSessionIds.Add(a.Id);
            using var connection = new TerminalConnection(a, Resolve, protector, verifier, SilentPrompter.Instance);
            ConnectionState state = await connection.ConnectAsync(100, 30);
            if (state != ConnectionState.Failed || connection.Message?.Contains("循环", StringComparison.Ordinal) != true)
                throw new InvalidOperationException($"状态「{state}」：{connection.Message}");
            return connection.Message!;
        });

        await Run("会话条目：还没实现的协议直接说明", async () =>
        {
            var entry = Make("串口设备", User, Password);
            entry.Protocol = SessionProtocol.Serial;
            using var connection = new TerminalConnection(entry, Resolve, protector, verifier, SilentPrompter.Instance);
            ConnectionState state = await connection.ConnectAsync(100, 30);
            if (state != ConnectionState.Failed || connection.Message?.Contains("后面的版本", StringComparison.Ordinal) != true)
                throw new InvalidOperationException($"状态「{state}」：{connection.Message}");
            return connection.Message!;
        });

        // ---------------------------------------------------------------- 主机密钥

        await Run("主机密钥：首次询问、之后记住、变了就拒绝", async () =>
        {
            string file = Path.Combine(workDir, "known_hosts_test");
            File.Delete(file);
            var store = new HostKeyStore(file);
            int asked = 0;
            store.UnknownKeyHandler = (_, _) => { Interlocked.Increment(ref asked); return Task.FromResult(true); };
            using (await connector.ConnectAsync(Target(), store, SilentPrompter.Instance, cancellationToken)) { }
            using (await connector.ConnectAsync(Target(), store, SilentPrompter.Instance, cancellationToken)) { }
            if (asked != 1) throw new InvalidOperationException($"应当只在第一次询问，实际询问了 {asked} 次");
            if (!new HostKeyStore(file).IsKnown(Loopback, port)) throw new InvalidOperationException("没有写进名单文件");

            // 一份记着另一把密钥的名单：应当拒绝并报告密钥变了
            var changed = new HostKeyStore();
            changed.Trust(new HostKeyInfo(Loopback, port, "ssh-rsa", "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", []));
            HostKeyInfo? reported = null;
            changed.KeyChanged += key => reported = key;
            await ExpectFailureAsync(Target(), SilentPrompter.Instance, SshConnectFailure.HostKeyRejected, changed);
            if (reported is null) throw new InvalidOperationException("密钥变了却没有报告");
            return $"第一次询问一次，第二次直接通过，名单写进了文件；密钥与记录的不同时拒绝并报告（{reported.Algorithm} {reported.FingerprintSha256[..17]}…）";
        });

        await Run("连不上的端口：报告不可达", async () =>
        {
            var watch = Stopwatch.StartNew();
            await ExpectFailureAsync(new SshTarget { Destination = new SshHost { Host = Loopback, Port = 1, UserName = User, Credentials = new SshCredentials { Password = Password } }, Timeout = TimeSpan.FromSeconds(5) },
                SilentPrompter.Instance, SshConnectFailure.Unreachable);
            return $"端口被拒绝后 {watch.ElapsedMilliseconds} 毫秒内报告不可达";
        });

        return results;
    }

    /// <summary>
    /// 一个打开了的终端外壳：会话、传输、连接绑在一起。重连时换一条连接继续用同一个会话，屏幕内容得以保留。
    /// </summary>
    sealed class Shell : IAsyncDisposable
    {
        readonly List<byte> _raw = new();
        bool _collecting;

        public Shell(SshConnection connection)
        {
            Connection = connection;
            Session = new TerminalSession(new TerminalOptions { Cols = 100, Rows = 30, Scrollback = 5000 });
        }

        public SshConnection Connection { get; private set; }
        public TerminalSession Session { get; }
        public SshTerminalTransport Transport { get; private set; } = null!;

        /// <summary>屏幕上的文字（不带回滚）。</summary>
        public string Screen { get { lock (Session.Sync) return Session.Terminal.ExportText(false); } }

        /// <summary>在当前连接上打开外壳并接到会话上（第一次连接与重连都用它）。</summary>
        public void Reattach(int columns, int rows)
        {
            Transport?.Dispose();
            Transport = SshTerminalTransport.Attach(Connection, Session, columns, rows, columns * 8, rows * 16);
            Transport.Output += OnOutput;
        }

        public void Reuse(SshConnection connection, int columns, int rows)
        {
            Connection.Dispose();
            Connection = connection;
            Reattach(columns, rows);
        }

        void OnOutput(SshTerminalTransport transport, byte[] buffer, int count)
        {
            lock (_raw)
            {
                if (_collecting && _raw.Count < 64 * 1024 * 1024) _raw.AddRange(new ReadOnlySpan<byte>(buffer, 0, count).ToArray());
            }
        }

        public void Run(string command) => Session.Send(command + "\r");

        public async Task WaitForAsync(string text, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (Screen.Contains(text, StringComparison.Ordinal)) return;
                await Task.Delay(20);
            }
            throw new TimeoutException($"等待「{text}」超时（已发 {Transport.BytesSent:N0} 字节、收到 {Transport.BytesReceived:N0} 字节，{(Transport.IsClosed ? "连接已断开" : "连接未断开")}）；屏幕最后是：{Tail(Screen)}");
        }

        public async Task WaitForBytesAsync(long atLeast, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (Transport.BytesReceived < atLeast && watch.Elapsed < timeout) await Task.Delay(20);
            if (Transport.BytesReceived < atLeast) throw new TimeoutException($"等待收到 {atLeast:N0} 字节超时，只收到 {Transport.BytesReceived:N0}");
        }

        /// <summary>
        /// 让服务端进入「原样回显 N 字节」模式，把 <paramref name="payload"/> 发过去收回来。
        /// 这些字节不经过终端引擎（它们不是终端转义序列），只在外壳传输层比对。
        /// </summary>
        public async Task<byte[]> RawEchoAsync(byte[] payload, TimeSpan timeout)
        {
            lock (_raw) { _raw.Clear(); _collecting = true; }
            try
            {
                Run("raw on " + payload.Length);
                await WaitForAsync("RAW MODE", TimeSpan.FromSeconds(5));
                var watch = Stopwatch.StartNew();
                Transport.Send(payload);
                while (watch.Elapsed < timeout)
                {
                    lock (_raw)
                    {
                        int at = IndexOf(_raw, RawMagic);
                        if (at >= 0 && _raw.Count >= at + payload.Length) return _raw.GetRange(at, payload.Length).ToArray();
                    }
                    await Task.Delay(10);
                }
                throw new TimeoutException($"等原始回显超时，只收到 {_raw.Count:N0} 字节");
            }
            finally { lock (_raw) _collecting = false; }
        }

        static int IndexOf(List<byte> hay, byte[] needle)
        {
            for (int i = 0; i <= hay.Count - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        static string Tail(string text) => text.Length <= 160 ? text.Replace("\n", "⏎") : text[^160..].Replace("\n", "⏎");

        public async ValueTask DisposeAsync()
        {
            try { Transport.Dispose(); } catch { }
            try { Connection.Dispose(); } catch { }
        }
    }

    /// <summary>把结果写成 JSON，供脚本核对。</summary>
    public static string ToJson(IEnumerable<Scenario> results) =>
        JsonSerializer.Serialize(results.Select(r => new { r.Name, passed = r.Passed, r.Detail }),
            new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
