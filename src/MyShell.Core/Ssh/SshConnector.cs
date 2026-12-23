using Renci.SshNet;
using Renci.SshNet.Common;

namespace MyShell.Core.Ssh;

/// <summary>服务器在键盘交互式认证里的一个问题。</summary>
/// <param name="Prompt">问题文字。</param>
/// <param name="Echo">回答是否显示出来（密码类问题不显示）。</param>
public readonly record struct AuthenticationQuestion(string Prompt, bool Echo);

/// <summary>
/// 认证过程中需要人来回答的环节。界面层实现成对话框，脚本或测试可以实现成自动回答。
/// 只会在后台线程上调用，实现里可以放心等待异步操作。
/// </summary>
public interface IAuthenticationPrompter
{
    /// <summary>键盘交互式认证：服务器给出一段说明和若干问题，返回每个问题的回答；返回空表示放弃。</summary>
    Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken);

    /// <summary>凭据里没有密码，或者密码被服务器拒绝了：向用户要一个密码；返回空表示放弃。</summary>
    Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken);
}

/// <summary>不问任何人：没有凭据就直接失败。脚本与自动化场景用。</summary>
public sealed class SilentPrompter : IAuthenticationPrompter
{
    public static readonly SilentPrompter Instance = new();

    public Task<IReadOnlyList<string>?> AnswerAsync(string instruction, IReadOnlyList<AuthenticationQuestion> questions, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> RequestPasswordAsync(string host, string userName, string reason, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}

/// <summary>连接失败、认证失败等原因，供界面显示合适的提示。</summary>
public enum SshConnectFailure
{
    None,
    InvalidTarget,
    HostKeyRejected,
    AuthenticationFailed,
    TimedOut,
    Unreachable,
    Cancelled,
    Unknown,
}

public sealed class SshConnectException : Exception
{
    public SshConnectFailure Failure { get; }
    public string Host { get; }
    public int Port { get; }

    public SshConnectException(SshConnectFailure failure, string host, int port, string message, Exception? inner = null) : base(message, inner)
    {
        Failure = failure;
        Host = host;
        Port = port;
    }
}

/// <summary>
/// 建立安全外壳协议连接：按目标里的跳板链逐台连接并认证，每台主机的密钥都经过核对。
/// </summary>
public sealed class SshConnector
{
    /// <summary>终端类型，远端程序据此决定能发哪些转义序列。</summary>
    public string TerminalName { get; init; } = "xterm-256color";

    /// <summary>
    /// 连接并认证。<paramref name="hostKeyOverride"/> 非空时用它核对这一跳的密钥（经跳板转发时，网络上的目标地址是本地端口，
    /// 但要核对的是真实主机）。
    /// </summary>
    public async Task<SshConnection> ConnectAsync(SshTarget target, IHostKeyVerifier verifier, IAuthenticationPrompter prompter,
        CancellationToken cancellationToken = default)
    {
        if (target.Validate() is { } problem)
            throw new SshConnectException(SshConnectFailure.InvalidTarget, target.Destination.Host, target.Destination.Port, problem);

        var clients = new List<SshClient>();
        var forwards = new List<ForwardedPortLocal>();
        string host = target.JumpHosts.Count > 0 ? target.JumpHosts[0].Host : target.Destination.Host;
        int port = target.JumpHosts.Count > 0 ? target.JumpHosts[0].Port : target.Destination.Port;
        try
        {
            for (int hop = 0; hop <= target.JumpHosts.Count; hop++)
            {
                var to = hop < target.JumpHosts.Count ? target.JumpHosts[hop] : target.Destination;
                bool last = hop == target.JumpHosts.Count;
                var client = await ConnectHopAsync(to, host, port, target, verifier, prompter, cancellationToken).ConfigureAwait(false);
                clients.Add(client);
                if (!last)
                {
                    // 在这台跳板机上开一个本地端口，通往下一跳；之后的连接都走这个端口
                    var next = hop + 1 < target.JumpHosts.Count ? target.JumpHosts[hop + 1] : target.Destination;
                    var forward = new ForwardedPortLocal("127.0.0.1", 0, next.Host, (uint)next.Port);
                    client.AddForwardedPort(forward);
                    forward.Start();
                    forwards.Add(forward);
                    host = "127.0.0.1";
                    port = checked((int)forward.BoundPort);
                }
            }
            return new SshConnection(clients.ToArray(), forwards.ToArray(), target);
        }
        catch
        {
            foreach (var forward in forwards) forward.Dispose();
            foreach (var client in clients) client.Dispose();
            throw;
        }
    }

    /// <summary>一跳上最多尝试几次（每向用户要一次口令或密码算一次）。</summary>
    const int MaxAttempts = 8;

    /// <summary>用户认真回答了服务器的问题但仍被拒时，最多再让服务器问几次（验证码之类可能输错）。</summary>
    const int MaxAnsweredRetries = 2;

    /// <summary>一次连接尝试里跟用户打交道的经过。</summary>
    sealed class Attempt
    {
        /// <summary>用户回答了服务器的问题。</summary>
        public bool Answered;

        /// <summary>用户在问题面前放弃了。</summary>
        public bool GaveUp;
    }

    async Task<SshClient> ConnectHopAsync(SshHost hop, string connectHost, int connectPort, SshTarget target,
        IHostKeyVerifier verifier, IAuthenticationPrompter prompter, CancellationToken cancellationToken)
    {
        var credentials = hop.Credentials ?? new SshCredentials();
        int answeredRetries = 0;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var round = new Attempt();
            ConnectionInfo info;
            try
            {
                info = BuildConnectionInfo(hop, credentials, connectHost, connectPort, target, prompter, round, cancellationToken);
            }
            catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
            {
                // 多半是私钥文件加了密而口令没给或不对：向用户要口令再试
                string reason = credentials.PrivateKeyPath is { } path ? $"无法打开私钥「{Path.GetFileName(path)}」" : error.Message;
                var passphrase = await prompter.RequestPasswordAsync(hop.Host, hop.UserName, reason, cancellationToken).ConfigureAwait(false);
                if (passphrase is null) throw new SshConnectException(SshConnectFailure.AuthenticationFailed, hop.Host, hop.Port, reason + "：" + error.Message, error);
                credentials = new SshCredentials
                {
                    Password = credentials.Password,
                    PrivateKeyPath = credentials.PrivateKeyPath,
                    KeyPassphrase = passphrase,
                    KeyboardInteractiveOnly = credentials.KeyboardInteractiveOnly,
                };
                continue;
            }

            var client = new SshClient(info);
            bool keyAccepted = true;
            client.HostKeyReceived += (_, e) =>
            {
                var key = new HostKeyInfo(hop.Host, hop.Port, e.HostKeyName, HostKeyStore.FingerprintSha256(e.HostKey), e.HostKey);
                keyAccepted = verifier.VerifyAsync(key, cancellationToken).GetAwaiter().GetResult();
                e.CanTrust = keyAccepted;
            };
            try
            {
                await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
                client.KeepAliveInterval = target.KeepAliveInterval;
                return client;
            }
            catch (SshAuthenticationException error)
            {
                client.Dispose();
                if (round.GaveUp)
                    throw new SshConnectException(SshConnectFailure.AuthenticationFailed, hop.Host, hop.Port, "用户取消了认证", error);
                if (round.Answered)
                {
                    // 用户认真回答了服务器的问题但仍被拒（例如验证码输错）：让服务器重新问，不另外索要密码
                    if (++answeredRetries > MaxAnsweredRetries)
                        throw new SshConnectException(SshConnectFailure.AuthenticationFailed, hop.Host, hop.Port, $"回答被服务器拒绝了 {answeredRetries} 次", error);
                    continue;
                }
                // 密码不对或没有密码：问用户要一个再试一次（先说清楚是哪种情况，再附服务器的原话）
                string reason = (string.IsNullOrEmpty(credentials.Password) ? "还没有保存密码。" : "服务器没有接受保存的密码。") +
                    "\n服务器的原话：" + error.Message;
                var password = await prompter.RequestPasswordAsync(hop.Host, hop.UserName, reason, cancellationToken).ConfigureAwait(false);
                if (password is null) throw new SshConnectException(SshConnectFailure.AuthenticationFailed, hop.Host, hop.Port, error.Message, error);
                credentials = new SshCredentials
                {
                    Password = password,
                    PrivateKeyPath = credentials.PrivateKeyPath,
                    KeyPassphrase = credentials.KeyPassphrase,
                    KeyboardInteractiveOnly = credentials.KeyboardInteractiveOnly,
                };
            }
            catch (Exception error) when (error is not SshConnectException and not OperationCanceledException)
            {
                client.Dispose();
                if (!keyAccepted) throw new SshConnectException(SshConnectFailure.HostKeyRejected, hop.Host, hop.Port, "主机密钥没有被接受", error);
                throw new SshConnectException(Classify(error), hop.Host, hop.Port, error.Message, error);
            }
        }
        throw new SshConnectException(SshConnectFailure.AuthenticationFailed, hop.Host, hop.Port, $"尝试了 {MaxAttempts} 次仍未通过认证");
    }

    ConnectionInfo BuildConnectionInfo(SshHost hop, SshCredentials credentials, string connectHost, int connectPort, SshTarget target,
        IAuthenticationPrompter prompter, Attempt round, CancellationToken cancellationToken)
    {
        var methods = new List<AuthenticationMethod>();
        if (credentials.PrivateKeyPath is { } keyPath)
        {
            var key = credentials.KeyPassphrase is { } passphrase ? new PrivateKeyFile(keyPath, passphrase) : new PrivateKeyFile(keyPath);
            methods.Add(new PrivateKeyAuthenticationMethod(hop.UserName, key));
        }
        if (credentials.Password is { } password && !credentials.KeyboardInteractiveOnly)
            methods.Add(new PasswordAuthenticationMethod(hop.UserName, password));

        // 总是附带键盘交互：很多服务器只以「提问」的方式接受密码，也有的要验证码或双因素
        var interactive = new KeyboardInteractiveAuthenticationMethod(hop.UserName);
        interactive.AuthenticationPrompt += (_, e) => AnswerPrompts(e, hop, credentials, prompter, round, cancellationToken);
        methods.Add(interactive);

        return new ConnectionInfo(connectHost, connectPort, hop.UserName, methods.ToArray())
        {
            Timeout = target.Timeout,
        };
    }

    /// <summary>回答服务器的提问：像密码的问题直接用已知密码，其余问用户。</summary>
    static void AnswerPrompts(AuthenticationPromptEventArgs e, SshHost hop, SshCredentials credentials, IAuthenticationPrompter prompter,
        Attempt round, CancellationToken cancellationToken)
    {
        var knownPassword = credentials.KeyboardInteractiveOnly ? null : credentials.Password;
        var questions = new List<AuthenticationQuestion>();
        var indices = new List<int>();
        for (int i = 0; i < e.Prompts.Count; i++)
        {
            var prompt = e.Prompts[i];
            if (!prompt.IsEchoed && knownPassword is { } password && LooksLikePassword(prompt.Request))
                prompt.Response = password;
            else
            {
                questions.Add(new AuthenticationQuestion(prompt.Request, prompt.IsEchoed));
                indices.Add(i);
            }
        }
        if (questions.Count == 0) return;
        var answers = prompter.AnswerAsync(e.Instruction ?? "", questions, cancellationToken).GetAwaiter().GetResult();
        if (answers is null)
        {
            // 用户放弃：发一个注定被拒的回答，让这一轮认证结束
            round.GaveUp = true;
            foreach (var index in indices) e.Prompts[index].Response = "\0abandoned";
            return;
        }
        round.Answered = true;
        for (int i = 0; i < indices.Count && i < answers.Count; i++) e.Prompts[indices[i]].Response = answers[i] ?? "";
    }

    /// <summary>提示文字是不是在要密码或口令。</summary>
    static bool LooksLikePassword(string request)
    {
        string lower = request.ToLowerInvariant();
        return lower.Contains("password") || lower.Contains("passphrase") || lower.Contains("口令") || lower.Contains("密码");
    }

    /// <summary>把底层异常归成界面能区分的几类。</summary>
    public static SshConnectFailure Classify(Exception error) => error switch
    {
        SshOperationTimeoutException => SshConnectFailure.TimedOut,
        System.Net.Sockets.SocketException socket when socket.SocketErrorCode is System.Net.Sockets.SocketError.ConnectionRefused
            or System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NetworkUnreachable
            or System.Net.Sockets.SocketError.TimedOut => SshConnectFailure.Unreachable,
        SshConnectionException => SshConnectFailure.Unreachable,
        OperationCanceledException => SshConnectFailure.Cancelled,
        _ => SshConnectFailure.Unknown,
    };
}
