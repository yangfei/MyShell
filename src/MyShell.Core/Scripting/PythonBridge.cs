using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyShell.Core.Scripting;

/// <summary>
/// Python 脚本桥接：只监听本机回环地址的一个临时端口，用随机令牌鉴权，按 JSON 行协议（每行一个 JSON 请求 / 应答）
/// 把 Python 脚本里的 <c>xsh.*</c> 调用转给 <see cref="IScriptHost"/>。
/// <para>请求：<c>{"token":"…","method":"send","params":{"text":"…"}}</c>；
/// 应答：<c>{"ok":true,"result":…}</c> 或 <c>{"ok":false,"error":"…"}</c>。
/// 令牌不对的请求回一条错误后断开连接。</para>
/// <para>Python 客户端模块见 <see cref="ClientModuleSource"/>（由 <see cref="WriteClientModule"/> 写到脚本目录的 xsh.py）。</para>
/// </summary>
public sealed class PythonBridge : IDisposable
{
    readonly IScriptHost _host;
    readonly XshObject _xsh;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _cts = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<TcpClient, byte> _clients = new();
    readonly Task _acceptTask;
    int _disposed;

    public PythonBridge(IScriptHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _xsh = new XshObject(host);
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = AcceptLoopAsync();
    }

    /// <summary>监听的本机端口（只绑在 127.0.0.1 上）。</summary>
    public int Port { get; }

    /// <summary>每次启动随机生成的鉴权令牌（64 个十六进制字符）。</summary>
    public string Token { get; }

    /// <summary>处理一行请求，返回一行应答（JSON）。单元测试直接调用它核对协议。</summary>
    public string ProcessLine(string line) => ProcessLine(line, out _);

    string ProcessLine(string line, out bool unauthorized)
    {
        unauthorized = false;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return Failure("请求不是合法的 JSON");
        }
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Failure("请求必须是一个 JSON 对象");
            string? token = root.TryGetProperty("token", out JsonElement tokenElement) && tokenElement.ValueKind == JsonValueKind.String
                ? tokenElement.GetString()
                : null;
            if (!IsTokenValid(token))
            {
                unauthorized = true;
                return Failure("令牌不对");
            }
            string? method = root.TryGetProperty("method", out JsonElement methodElement) && methodElement.ValueKind == JsonValueKind.String
                ? methodElement.GetString()
                : null;
            JsonElement parameters = root.TryGetProperty("params", out JsonElement paramsElement) && paramsElement.ValueKind == JsonValueKind.Object
                ? paramsElement
                : default;
            try
            {
                return Dispatch(method ?? "", parameters);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return Failure(error.Message);
            }
        }
    }

    string Dispatch(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "send":
                _xsh.Session.Send(OptionalString(parameters, "text"));
                return Success(null);
            case "sendLine":
                _xsh.Session.SendLine(OptionalString(parameters, "text"));
                return Success(null);
            case "waitForString":
            {
                string text = RequiredString(parameters, "text");
                int? timeout = OptionalInt(parameters, "timeoutMs");
                bool found = timeout is { } ms ? _xsh.Session.WaitForString(text, ms) : _xsh.Session.WaitForString(text);
                return Success(found);
            }
            case "sleep":
            {
                int? milliseconds = OptionalInt(parameters, "ms");
                _xsh.Session.Sleep(milliseconds ?? 0);
                return Success(null);
            }
            case "disconnect":
                _xsh.Session.Disconnect();
                return Success(null);
            case "screen.send":
                _xsh.Screen.Send(OptionalString(parameters, "text"));
                return Success(null);
            case "screen.get":
                return Success(_xsh.Screen.Get());
            case "screen.getLines":
                return Success(_xsh.Screen.GetLines());
            case "screen.waitForString":
            {
                string text = RequiredString(parameters, "text");
                int? timeout = OptionalInt(parameters, "timeoutMs");
                bool found = timeout is { } ms ? _xsh.Screen.WaitForString(text, ms) : _xsh.Screen.WaitForString(text);
                return Success(found);
            }
            case "dialog.msgBox":
                _xsh.Dialog.MsgBox(OptionalString(parameters, "text"), OptionalString(parameters, "title"));
                return Success(null);
            case "dialog.prompt":
                return Success(_xsh.Dialog.Prompt(OptionalString(parameters, "text"), OptionalString(parameters, "title")));
            default:
                return Failure("不认识的方法：" + method);
        }
    }

    static string? OptionalString(JsonElement parameters, string name) =>
        parameters.ValueKind == JsonValueKind.Object
        && parameters.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    static string RequiredString(JsonElement parameters, string name) =>
        OptionalString(parameters, name) ?? throw new ArgumentException("缺少参数：" + name);

    static int? OptionalInt(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object) return null;
        if (!parameters.TryGetProperty(name, out JsonElement value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double real) && real is >= int.MinValue and <= int.MaxValue)
            return (int)Math.Round(real);
        return null;
    }

    static string Success(object? result) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["ok"] = true, ["result"] = result });

    static string Failure(string error) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["ok"] = false, ["error"] = error });

    bool IsTokenValid(string? token)
    {
        if (token is null) return false;
        byte[] expected = Encoding.UTF8.GetBytes(Token);
        byte[] actual = Encoding.UTF8.GetBytes(token);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }
            _clients[client] = 0;
            _ = HandleClientAsync(client);
        }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            while (!_cts.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    break;
                }
                if (line is null) break;
                if (line.Length == 0) continue;
                string response = ProcessLine(line, out bool unauthorized);
                try
                {
                    await writer.WriteLineAsync(response.AsMemory(), _cts.Token).ConfigureAwait(false);
                    await writer.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    break;
                }
                if (unauthorized) break;
            }
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            // 对端提前关掉连接不影响主程序
        }
        finally
        {
            _clients.TryRemove(client, out _);
            try { client.Close(); }
            catch (Exception) { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _listener.Stop(); }
        catch (SocketException) { }
        foreach (TcpClient client in _clients.Keys)
        {
            try { client.Close(); }
            catch (Exception) { }
        }
        try { _acceptTask.Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception error) when (error is AggregateException or OperationCanceledException) { }
    }

    /// <summary>写到脚本目录里的 Python 客户端模块源码。</summary>
    public const string ClientModuleSource = """
'''MyShell 脚本桥接模块（xsh 对象模型）。

在 MyShell 里运行 Python 脚本（工具 → 脚本 → 运行脚本文件…）时，主程序会把本文件所在目录加进
PYTHONPATH，并通过环境变量 MYSHELL_SCRIPT_PORT / MYSHELL_SCRIPT_TOKEN 告诉脚本桥接的本机回环
端口与令牌。脚本里这样用：

    import xsh

    xsh.Session.Send("echo 你好\\r")
    xsh.Session.WaitForString("你好", 5000)
    answer = xsh.Dialog.Prompt("请输入名字")
    xsh.Dialog.MsgBox("完成：" + str(answer))

脚本通过本机回环 TCP 端口与主程序通信，每行一个 JSON 请求/应答；令牌不对或没有连接信息时
调用会抛出 XshError。没有活动会话时发送、读屏幕、等待也会抛出 XshError。
'''
import json
import os
import socket
import threading

__all__ = ["Session", "Screen", "Dialog", "XshError"]


class XshError(Exception):
    '''xsh 接口调用失败（没有连接、参数不对，或者主程序那边出错）。'''


class _Client:
    def __init__(self):
        self._lock = threading.Lock()
        self._sock = None
        self._reader = None

    def _connect(self):
        host = os.environ.get("MYSHELL_SCRIPT_HOST", "127.0.0.1")
        port_text = os.environ.get("MYSHELL_SCRIPT_PORT", "")
        token = os.environ.get("MYSHELL_SCRIPT_TOKEN", "")
        if not port_text or not token:
            raise XshError("没有连接到 MyShell 主程序：请在 MyShell 里运行脚本。")
        try:
            port = int(port_text)
            sock = socket.create_connection((host, port), timeout=10)
        except (OSError, ValueError) as error:
            raise XshError("连不上 MyShell 主程序：%s" % error) from error
        sock.settimeout(None)
        self._sock = sock
        self._reader = sock.makefile("rb")
        self._token = token

    def _close(self):
        if self._reader is not None:
            try:
                self._reader.close()
            except OSError:
                pass
            self._reader = None
        if self._sock is not None:
            try:
                self._sock.close()
            except OSError:
                pass
            self._sock = None

    def call(self, method, params=None):
        with self._lock:
            if self._sock is None:
                self._connect()
            message = {"token": self._token, "method": method, "params": params or {}}
            try:
                data = (json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8")
                self._sock.sendall(data)
                line = self._reader.readline()
            except OSError as error:
                self._close()
                raise XshError("与 MyShell 主程序通信失败：%s" % error) from error
            if not line:
                self._close()
                raise XshError("MyShell 主程序关闭了脚本连接。")
            try:
                reply = json.loads(line.decode("utf-8"))
            except ValueError as error:
                raise XshError("主程序的应答不是合法的 JSON：%s" % error) from error
            if not reply.get("ok"):
                raise XshError(reply.get("error") or "未知错误")
            return reply.get("result")


_client = _Client()


class _Session:
    def Send(self, text):
        '''把文字原样发给当前会话（要提交命令请自己带上回车 \\r）。'''
        _client.call("send", {"text": str(text)})

    def SendLine(self, text=""):
        '''把文字发给当前会话，并在后面补一个回车。'''
        _client.call("sendLine", {"text": str(text)})

    def WaitForString(self, text, timeout_ms=30000):
        '''等当前屏幕出现指定文字；出现返回 True，超时返回 False。'''
        params = {"text": str(text)}
        if timeout_ms is not None:
            params["timeoutMs"] = int(timeout_ms)
        return bool(_client.call("waitForString", params))

    def Sleep(self, milliseconds):
        '''暂停若干毫秒。'''
        _client.call("sleep", {"ms": int(milliseconds)})

    def Disconnect(self):
        '''断开当前活动的会话。'''
        _client.call("disconnect", {})


class _Screen:
    def Send(self, text):
        '''把文字原样发给当前会话（与 xsh.Session.Send 相同）。'''
        _client.call("screen.send", {"text": str(text)})

    def Get(self):
        '''当前屏幕上的文字（不含回滚区），按行用换行分开。'''
        return _client.call("screen.get", {})

    def GetLines(self):
        '''当前屏幕的每一行文字（字符串列表）。'''
        return list(_client.call("screen.getLines", {}) or [])

    def WaitForString(self, text, timeout_ms=30000):
        '''等当前屏幕出现指定文字；出现返回 True，超时返回 False。'''
        params = {"text": str(text)}
        if timeout_ms is not None:
            params["timeoutMs"] = int(timeout_ms)
        return bool(_client.call("screen.waitForString", params))


class _Dialog:
    def MsgBox(self, text, title="MyShell 脚本"):
        '''弹一个消息框，等用户点「确定」后返回。'''
        _client.call("dialog.msgBox", {"text": str(text), "title": str(title)})

    def Prompt(self, text, title="MyShell 脚本"):
        '''弹一个输入框，返回用户输入的文字；用户取消时返回 None。'''
        return _client.call("dialog.prompt", {"text": str(text), "title": str(title)})


Session = _Session()
Screen = _Screen()
Dialog = _Dialog()
""";

    /// <summary>把 Python 桥接模块写到 <paramref name="directory"/>/xsh.py（内容没变就不重写），返回文件路径。</summary>
    public static string WriteClientModule(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("脚本目录不能是空的", nameof(directory));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ScriptLibrary.BridgeModuleName);
        string? existing = null;
        try
        {
            if (File.Exists(path)) existing = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        if (!string.Equals(existing, ClientModuleSource, StringComparison.Ordinal))
            File.WriteAllText(path, ClientModuleSource, new UTF8Encoding(false));
        return path;
    }
}